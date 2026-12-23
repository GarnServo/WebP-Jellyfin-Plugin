using Jellyfin.Database.Implementations;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.WebpArtwork;

public class ConvertArtworkTask(
    IDbContextFactory<JellyfinDbContext> dbContextFactory,
    IServerApplicationHost applicationHost,
    ILibraryManager libraryManager,
    ILibraryMonitor libraryMonitor,
    IItemPersistenceService persistence,
    ILogger<ConvertArtworkTask> logger) : IScheduledTask
{
    // An allowlist, so People, Photos, Genres, Studios, users and library tiles stay out by default.
    private static readonly string[] _mediaTypes = new[]
    {
        typeof(Movie), typeof(BoxSet), typeof(Trailer),
        typeof(Series), typeof(Season), typeof(Episode),
        typeof(Video), typeof(MusicVideo),
        typeof(MusicArtist), typeof(MusicAlbum), typeof(Audio), typeof(AudioBook),
        typeof(Book)
    }.Select(type => type.FullName!).ToArray();

    public string Name => "Convert artwork to WebP";

    public string Key => "WebpArtworkConvert";

    public string Description => "Replaces posters, logos, backdrops and other media artwork with WebP versions.";

    public string Category => "Library";

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(4).Ticks,
            MaxRuntimeTicks = TimeSpan.FromHours(4).Ticks
        }
    ];

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var quality = Plugin.Instance!.Configuration.Quality;
        var work = await FindWorkAsync(cancellationToken).ConfigureAwait(false);
        int converted = 0, skipped = 0, failed = 0, inaccessible = 0;
        long bytesSaved = 0;

        try
        {
            // One file at a time caps the task at a single CPU core.
            foreach (var (path, itemIds) in work)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await ConvertAsync(path, itemIds, quality).ConfigureAwait(false) is { } saved)
                    {
                        converted++;
                        bytesSaved += saved;
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A read-only library fails for every file, so only the first one is worth a warning.
                    logger.Log(inaccessible++ == 0 ? LogLevel.Warning : LogLevel.Debug, ex, "Cannot replace {Path}", path);
                }
                catch (Exception ex)
                {
                    failed++;
                    logger.LogWarning(ex, "Cannot convert {Path}", path);
                }

                progress.Report(100d * (converted + skipped + failed + inaccessible) / work.Count);
            }
        }
        finally
        {
            logger.LogInformation(
                "Artwork to WebP: {Converted} of {Total} converted, {Skipped} skipped, {Failed} failed, {Inaccessible} not accessible, {Megabytes:F1} MB saved",
                converted, work.Count, skipped, failed, inaccessible, bytesSaved / 1048576d);
        }
    }

    /// <summary>
    /// Maps each unconverted file to the items that show it. Files that any non-media item also uses are left out,
    /// because converting removes the original.
    /// </summary>
    private async Task<Dictionary<string, Guid[]>> FindWorkAsync(CancellationToken cancellationToken)
    {
        var context = await dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var rows = await context.BaseItemImageInfos
                .Where(image => EF.Functions.Like(image.Path, "%.jpg")
                    || EF.Functions.Like(image.Path, "%.jpeg")
                    || EF.Functions.Like(image.Path, "%.png")
                    || EF.Functions.Like(image.Path, "%.tbn"))
                .Where(image => !EF.Functions.Like(image.Path, "http%"))
                .Select(image => new { image.Path, image.ItemId, IsMedia = _mediaTypes.Contains(image.Item.Type) })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return rows
                .GroupBy(row => row.Path, StringComparer.Ordinal)
                .Where(users => users.All(row => row.IsMedia))
                .ToDictionary(
                    users => applicationHost.ExpandVirtualPath(users.Key),
                    users => users.Select(row => row.ItemId).Distinct().ToArray());
        }
    }

    /// <summary>
    /// Writes the WebP, points every item at it, then deletes the original. Stopping between any two steps leaves
    /// all items with a working image, and the next run finishes the job.
    /// </summary>
    /// <returns>The number of bytes saved, or null if the file was left alone.</returns>
    private async Task<long?> ConvertAsync(string source, Guid[] itemIds, int quality)
    {
        var items = itemIds
            .Select(libraryManager.GetItemById)
            .OfType<BaseItem>()
            .Where(item => item.ImageInfos.Any(image => image.Path == source))
            .ToList();
        if (items.Count == 0)
        {
            return null;
        }

        var target = WebpConverter.GetTargetPath(source);
        libraryMonitor.ReportFileSystemChangeBeginning(source);
        libraryMonitor.ReportFileSystemChangeBeginning(target);
        try
        {
            var targetInUse = items.Any(item => item.ImageInfos.Any(image => image.Path == target));
            var result = WebpConverter.Convert(source, quality, targetInUse);
            if (result != ConversionResult.Ready)
            {
                logger.LogDebug("Left {Path} alone: {Reason}", source, result);
                return null;
            }

            foreach (var item in items)
            {
                await RepointAsync(item, source, target).ConfigureAwait(false);
            }

            var original = new FileInfo(source);
            var saved = original.Exists ? original.Length - new FileInfo(target).Length : 0;
            original.Delete();
            return saved;
        }
        finally
        {
            libraryMonitor.ReportFileSystemChangeComplete(source, false);
            libraryMonitor.ReportFileSystemChangeComplete(target, false);
        }
    }

    private async Task RepointAsync(BaseItem item, string source, string target)
    {
        var previous = item.ImageInfos;
        item.ImageInfos = previous.Select(image => image.Path != source ? image : new ItemImageInfo
        {
            Path = target,
            Type = image.Type,
            DateModified = File.GetLastWriteTimeUtc(target),
            Width = image.Width,
            Height = image.Height,
            BlurHash = image.BlurHash
        }).ToArray();

        try
        {
            // UpdateImagesAsync would decode every image of the item again to recompute a size and blurhash we already have.
            await persistence.SaveImagesAsync(item, CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            item.ImageInfos = previous;
            throw;
        }
    }
}
