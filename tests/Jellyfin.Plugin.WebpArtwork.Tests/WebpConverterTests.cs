using SkiaSharp;
using Xunit;

namespace Jellyfin.Plugin.WebpArtwork.Tests;

public sealed class WebpConverterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("webp-artwork-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("poster.jpg", SKEncodedImageFormat.Jpeg)]
    [InlineData("poster.PNG", SKEncodedImageFormat.Png)]
    [InlineData("Amélie 映画.tbn", SKEncodedImageFormat.Jpeg)]
    public void Writes_a_webp_of_the_same_size_and_keeps_the_source(string name, SKEncodedImageFormat format)
    {
        var source = Save(name, format, SKColors.Red);

        Assert.Equal(ConversionResult.Ready, WebpConverter.Convert(source, 90, targetInUse: false));

        using var codec = SKCodec.Create(new MemoryStream(File.ReadAllBytes(PathOf(Path.ChangeExtension(name, ".webp")))));
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal((64, 96), (codec.Info.Width, codec.Info.Height));
        Assert.True(File.Exists(source));
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Theory]
    [InlineData(90, 6)]
    [InlineData(100, 0)]
    public void Keeps_colour_and_transparency(int quality, int tolerance)
    {
        var colour = new SKColor(200, 40, 60, 128);
        var source = Save("logo.png", SKEncodedImageFormat.Png, colour);

        WebpConverter.Convert(source, quality, targetInUse: false);

        var actual = PixelOf("logo.webp");
        Assert.Equal(128, actual.Alpha);
        Assert.InRange(actual.Red, colour.Red - tolerance, colour.Red + tolerance);
        Assert.InRange(actual.Green, colour.Green - tolerance, colour.Green + tolerance);
        Assert.InRange(actual.Blue, colour.Blue - tolerance, colour.Blue + tolerance);
    }

    [Fact]
    public void Truncated_source_is_rejected_and_leaves_nothing_behind()
    {
        var source = Save("poster.jpg", SKEncodedImageFormat.Jpeg, SKColors.Red);
        var bytes = File.ReadAllBytes(source);
        File.WriteAllBytes(source, bytes[..(bytes.Length * 3 / 4)]);

        Assert.Throws<InvalidDataException>(() => WebpConverter.Convert(source, 90, targetInUse: false));
        Assert.Equal([source], Directory.GetFiles(_dir));
    }

    [Fact]
    public void Same_name_in_another_preferred_format_is_a_conflict()
    {
        var jpg = Save("poster.jpg", SKEncodedImageFormat.Jpeg, SKColors.Red);
        Save("Poster.png", SKEncodedImageFormat.Png, SKColors.Blue);

        Assert.Equal(ConversionResult.Conflict, WebpConverter.Convert(jpg, 90, targetInUse: false));
        Assert.False(File.Exists(PathOf("poster.webp")));
    }

    [Fact]
    public void Webp_in_use_is_never_overwritten_but_a_stale_one_is()
    {
        var source = Save("fanart.png", SKEncodedImageFormat.Png, SKColors.Red);
        var webp = Save("fanart.webp", SKEncodedImageFormat.Webp, SKColors.Blue);

        Assert.Equal(ConversionResult.Conflict, WebpConverter.Convert(source, 90, targetInUse: true));
        Assert.True(PixelOf("fanart.webp").Blue > 200);

        Assert.Equal(ConversionResult.Ready, WebpConverter.Convert(source, 90, targetInUse: false));
        Assert.True(PixelOf("fanart.webp").Red > 200);
    }

    [Fact]
    public void Finishes_an_interrupted_run_and_reports_a_missing_file()
    {
        Save("poster.webp", SKEncodedImageFormat.Webp, SKColors.Red);

        Assert.Equal(ConversionResult.Ready, WebpConverter.Convert(PathOf("poster.jpg"), 90, targetInUse: false));
        Assert.Equal(ConversionResult.Missing, WebpConverter.Convert(PathOf("logo.png"), 90, targetInUse: false));
    }

    [Fact]
    public void Image_that_depends_on_exif_rotation_is_left_alone()
    {
        var source = Save("poster.jpg", SKEncodedImageFormat.Jpeg, SKColors.Red);
        byte[] rotate90 =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0
        ];
        var bytes = File.ReadAllBytes(source);
        File.WriteAllBytes(source, [.. bytes[..2], .. rotate90, .. bytes[2..]]);

        Assert.Equal(ConversionResult.Unsupported, WebpConverter.Convert(source, 90, targetInUse: false));
        Assert.Equal([source], Directory.GetFiles(_dir));
    }

    private string PathOf(string name) => Path.Combine(_dir, name);

    private string Save(string name, SKEncodedImageFormat format, SKColor colour)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(64, 96, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(colour);
        using var data = bitmap.Encode(format, 95);
        File.WriteAllBytes(PathOf(name), data.ToArray());
        return PathOf(name);
    }

    private SKColor PixelOf(string name)
    {
        using var codec = SKCodec.Create(new MemoryStream(File.ReadAllBytes(PathOf(name))));
        using var bitmap = new SKBitmap(codec.Info.WithAlphaType(SKAlphaType.Unpremul));
        codec.GetPixels(bitmap.Info, bitmap.GetPixels());
        return bitmap.GetPixel(32, 48);
    }
}
