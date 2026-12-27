using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.LocalTrailers.Services;

public sealed record TrailerDecision(string MoviePath, string VideoId, string Title, DateTimeOffset ApprovedUtc);

public sealed class TrailerApprovalStore
{
    private readonly string _file;
    private readonly object _gate = new();
    public TrailerApprovalStore(IApplicationPaths paths)
    {
        var dir = Path.Combine(paths.DataPath, "TrailerManagerReview");
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "approvals.json");
    }

    public IReadOnlyList<TrailerDecision> List()
    {
        lock (_gate) return Read().OrderBy(x => x.Title).ToArray();
    }

    public void Approve(TrailerDecision decision)
    {
        if (!Regex.IsMatch(decision.VideoId, "^[A-Za-z0-9_-]{11}$")) throw new ArgumentException("Invalid YouTube ID");
        lock (_gate)
        {
            var list = Read();
            list.RemoveAll(x => string.Equals(x.MoviePath, decision.MoviePath, StringComparison.OrdinalIgnoreCase));
            list.Add(decision);
            var temp = _file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _file, true);
        }
    }

    private List<TrailerDecision> Read() => File.Exists(_file)
        ? JsonSerializer.Deserialize<List<TrailerDecision>>(File.ReadAllText(_file)) ?? []
        : [];
}
