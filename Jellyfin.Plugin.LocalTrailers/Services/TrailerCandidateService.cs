using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.LocalTrailers.Services;

public sealed record TrailerCandidate(string Id, string Title, string Channel, int? DurationSeconds, string Url, int Score, bool Eligible, string Reason);

public sealed class TrailerCandidateService
{
    private readonly TrailerInventory _inventory;
    private readonly ILogger<TrailerCandidateService> _logger;
    public TrailerCandidateService(TrailerInventory inventory, ILogger<TrailerCandidateService> logger)
    {
        _inventory = inventory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<TrailerCandidate>> SearchAsync(string moviePath, CancellationToken ct)
    {
        // Never accept a client-supplied arbitrary search string or filesystem path for execution.
        var movie = _inventory.Scan().FirstOrDefault(x =>
            string.Equals(x.Path, moviePath, StringComparison.OrdinalIgnoreCase) && !x.HasTrailer);
        if (movie is null) throw new ArgumentException("Movie is not in the missing-trailer inventory.");
        var cfg = Plugin.Instance?.Configuration;
        var configured = cfg?.YtDlpPath;
        var exe = !string.IsNullOrWhiteSpace(configured) ? configured : "yt-dlp";
        var match = Regex.Match(movie.Name, @"^(.*?)\s*\((\d{4})\)$");
        var title = match.Success ? match.Groups[1].Value : movie.Name;
        var year = match.Success ? match.Groups[2].Value : string.Empty;
        var query = $"{title} {year} official trailer".Trim();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--skip-download");
        psi.ArgumentList.Add("--flat-playlist");
        psi.ArgumentList.Add("--dump-single-json");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("ytsearch5:" + query);
        using var process = new Process { StartInfo = psi };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        process.Start();
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var json = await stdout.ConfigureAwait(false);
            var error = await stderr.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("yt-dlp search failed: " + error[..Math.Min(error.Length, 300)]);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                return [];
            var candidates = new List<TrailerCandidate>();
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var id = ReadString(entry, "id");
                if (!Regex.IsMatch(id, "^[A-Za-z0-9_-]{11}$")) continue;
                var videoTitle = ReadString(entry, "title");
                var channel = ReadString(entry, "channel");
                if (string.IsNullOrWhiteSpace(channel)) channel = ReadString(entry, "uploader");
                int? duration = null;
                if (entry.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var seconds))
                    duration = seconds;
                                var expectedTokens = Words(title);
                var candidateTokens = Words(videoTitle);
                var overlap = expectedTokens.Count == 0 ? 0 : expectedTokens.Count(t => candidateTokens.Contains(t));
                var titleMatch = expectedTokens.Count > 0 && overlap == expectedTokens.Count;
                var yearConflict = !string.IsNullOrEmpty(year) && Regex.Matches(videoTitle, @"\b(?:19|20)\d{2}\b")
                    .Select(m => m.Value).Any(y => y != year);
                var eligible = titleMatch && !yearConflict;
                var reason = !titleMatch ? "Title mismatch" : yearConflict ? "Conflicting year" : "Title matched; manual identity review required";
                var score = 0;
                if (videoTitle.Contains(title, StringComparison.OrdinalIgnoreCase)) score += 3;
                if (videoTitle.Contains("trailer", StringComparison.OrdinalIgnoreCase)) score += 2;
                if (!string.IsNullOrEmpty(year) && videoTitle.Contains(year, StringComparison.OrdinalIgnoreCase)) score++;
                if (videoTitle.Contains("official", StringComparison.OrdinalIgnoreCase)) score++;
                candidates.Add(new TrailerCandidate(id, videoTitle, channel, duration,
                    "https://www.youtube.com/watch?v=" + id, score, eligible, reason));
            }
            return candidates.OrderByDescending(x => x.Eligible).ThenByDescending(x => x.Score).ThenBy(x => x.Title).ToList();
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            _logger.LogWarning("Trailer candidate search timed out or was cancelled for {Movie}", movie.Name);
            throw;
        }
    }

    private static HashSet<string> Words(string value) =>
        Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]+")
            .Select(m => m.Value)
            .Where(w => w.Length > 1 && w is not "the" and not "a" and not "an")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string ReadString(JsonElement e, string key) =>
        e.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty : string.Empty;
}

