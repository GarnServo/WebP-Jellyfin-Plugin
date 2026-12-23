using SkiaSharp;

namespace Jellyfin.Plugin.WebpArtwork;

public enum ConversionResult
{
    /// <summary>A complete WebP is in place, so the source is safe to delete.</summary>
    Ready,

    /// <summary>Neither the source nor a WebP exists.</summary>
    Missing,

    /// <summary>A sibling image would make the result ambiguous.</summary>
    Conflict,

    /// <summary>The image is animated or relies on EXIF rotation, which a re-encode would lose.</summary>
    Unsupported
}

/// <summary>Creates a WebP next to an image. Never deletes or modifies the source.</summary>
public static class WebpConverter
{
    public static string GetTargetPath(string source) => Path.ChangeExtension(source, ".webp");

    /// <param name="source">The image to convert.</param>
    /// <param name="quality">1 to 100, where 100 means lossless.</param>
    /// <param name="targetInUse">Whether the target path already holds a different image that is in use.</param>
    /// <exception cref="InvalidDataException">The source is damaged or cannot be encoded.</exception>
    public static ConversionResult Convert(string source, int quality, bool targetInUse)
    {
        var target = GetTargetPath(source);
        if (!File.Exists(source))
        {
            // An earlier run was interrupted, or someone else already swapped the file.
            return File.Exists(target) ? ConversionResult.Ready : ConversionResult.Missing;
        }

        if (targetInUse || HasPreferredSibling(source))
        {
            return ConversionResult.Conflict;
        }

        // Jellyfin's library monitor ignores dotfiles. The fixed name lets a later run overwrite leftovers from a crash.
        var temp = Path.Combine(Path.GetDirectoryName(source)!, $".{Path.GetFileName(target)}.tmp");
        try
        {
            // Opened before decoding so that a read-only folder fails without costing any CPU.
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (!Encode(source, output, quality))
                {
                    return ConversionResult.Unsupported;
                }

                output.Flush(flushToDisk: true);
            }

            File.Move(temp, target, overwrite: true);
            return ConversionResult.Ready;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// Jellyfin picks png, jpg and jpeg ahead of webp when names match. If poster.jpg and poster.png both exist,
    /// converting one would make the server switch to the other.
    /// </summary>
    private static bool HasPreferredSibling(string source)
    {
        var name = Path.GetFileNameWithoutExtension(source);
        return Directory.EnumerateFiles(Path.GetDirectoryName(source)!)
            .Any(file => !string.Equals(file, source, StringComparison.Ordinal)
                && string.Equals(Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase)
                && Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg");
    }

    private static bool Encode(string source, Stream output, int quality)
    {
        using var input = File.OpenRead(source);
        using var codec = SKCodec.Create(input) ?? throw new InvalidDataException("Not a readable image");
        if (codec.FrameCount > 1 || codec.EncodedOrigin != SKEncodedOrigin.TopLeft)
        {
            return false;
        }

        var alpha = codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        using var bitmap = new SKBitmap(new SKImageInfo(
            codec.Info.Width, codec.Info.Height, SKImageInfo.PlatformColorType, alpha, codec.Info.ColorSpace));

        // Anything but Success includes truncated files, which would otherwise convert to a half-grey image.
        var decoded = codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        if (decoded != SKCodecResult.Success)
        {
            throw new InvalidDataException($"Decoding failed: {decoded}");
        }

        // For lossless, the second value is compression effort rather than quality.
        var options = quality >= 100
            ? new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 75)
            : new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, Math.Max(quality, 1));
        using var pixels = bitmap.PeekPixels();
        if (!pixels.Encode(output, options))
        {
            throw new InvalidDataException($"WebP encoding failed at {bitmap.Width}x{bitmap.Height}");
        }

        return true;
    }
}
