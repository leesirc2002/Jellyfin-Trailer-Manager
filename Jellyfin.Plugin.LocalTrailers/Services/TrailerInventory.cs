using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.LocalTrailers.Services;

public sealed record TrailerInventoryEntry(string Name, string Path, bool HasTrailer, bool HasYoutubeUrl);

public sealed class TrailerInventory
{
    private readonly ILibraryManager _library;
    public TrailerInventory(ILibraryManager library) => _library = library;

    public IReadOnlyList<TrailerInventoryEntry> Scan()
    {
        var results = new List<TrailerInventoryEntry>();
        var items = _library.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie],
            Recursive = true
        });
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Path)) continue;
            var dir = Path.GetDirectoryName(item.Path);
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            bool exists = false;
            try
            {
                exists = Directory.EnumerateFiles(dir).Any(f =>
                    IsTrailerFile(Path.GetFileName(f)));
                var sub = Path.Combine(dir, "trailers");
                if (!exists && Directory.Exists(sub))
                    exists = Directory.EnumerateFiles(sub).Any(f =>
                        IsVideo(Path.GetExtension(f)));
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            bool hasYoutube = item.RemoteTrailers?.Any(t =>
                t.Url?.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) == true ||
                t.Url?.Contains("youtu.be", StringComparison.OrdinalIgnoreCase) == true) == true;
            results.Add(new TrailerInventoryEntry(item.Name, item.Path, exists, hasYoutube));
        }
        return results.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsVideo(string ext) =>
        ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".mkv", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".webm", StringComparison.OrdinalIgnoreCase) ||
        ext.Equals(".mov", StringComparison.OrdinalIgnoreCase);

    private static bool IsTrailerFile(string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        return IsVideo(Path.GetExtension(name)) &&
            (stem.EndsWith("-trailer", StringComparison.OrdinalIgnoreCase) ||
             stem.EndsWith("_trailer", StringComparison.OrdinalIgnoreCase) ||
             stem.EndsWith(".trailer", StringComparison.OrdinalIgnoreCase) ||
             stem.Equals("trailer", StringComparison.OrdinalIgnoreCase));
    }
}
