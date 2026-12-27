using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.LocalTrailers.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.LocalTrailers.Api;

[ApiController]
[Route("LocalTrailers/admin")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class AdminController : ControllerBase
{
    private readonly YtDlpManager _ytDlp;
    private readonly TrailerInventory _inventory;
    private readonly TrailerCandidateService _candidates;
    private readonly TrailerApprovalStore _approvals;

    public AdminController(YtDlpManager ytDlp, TrailerInventory inventory, TrailerCandidateService candidates, TrailerApprovalStore approvals)
    {
        _ytDlp = ytDlp;
        _inventory = inventory;
        _candidates = candidates;
        _approvals = approvals;
    }

    [HttpGet("approval/list")]
    public IActionResult ListApprovals() => Ok(_approvals.List());

    public sealed record ApprovalRequest(string MoviePath, string VideoId);

    [HttpPost("approval/save")]
    public async Task<IActionResult> Approve([FromBody] ApprovalRequest request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.MoviePath) ||
            !System.Text.RegularExpressions.Regex.IsMatch(request.VideoId ?? "", "^[A-Za-z0-9_-]{11}$"))
            return BadRequest("Invalid approval request");
        try
        {
            var candidates = await _candidates.SearchAsync(request.MoviePath, ct).ConfigureAwait(false);
            var candidate = candidates.FirstOrDefault(x => x.Id == request.VideoId && x.Eligible);
            if (candidate is null) return BadRequest("Candidate not eligible or no longer in current search results");
            _approvals.Approve(new TrailerDecision(request.MoviePath, candidate.Id, candidate.Title, DateTimeOffset.UtcNow));
            return Ok(new { Message = "Approved for future processing; no download started" });
        }
        catch (ArgumentException) { return BadRequest("Movie not in missing-trailer inventory"); }
        catch (OperationCanceledException) { return StatusCode(504, "Search timed out"); }
        catch (Exception) { return StatusCode(503, "Approval unavailable; check logs"); }
    }
    [HttpGet("candidates/search")]
    public async Task<IActionResult> SearchCandidates([FromQuery] string moviePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(moviePath)) return BadRequest("Missing moviePath");
        try { return Ok(await _candidates.SearchAsync(moviePath, ct).ConfigureAwait(false)); }
        catch (ArgumentException) { return BadRequest("Movie not found in missing-trailer inventory"); }
        catch (OperationCanceledException) { return StatusCode(504, "Candidate search timed out"); }
        catch (Exception) { return StatusCode(503, "Candidate search unavailable; check server logs and yt-dlp path"); }
    }
    [HttpGet("inventory")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Inventory()
    {
        var items = _inventory.Scan();
        return Ok(new
        {
            Total = items.Count,
            Existing = items.Count(x => x.HasTrailer),
            Missing = items.Count(x => !x.HasTrailer),
            Items = items.Where(x => !x.HasTrailer).ToArray()
        });
    }

    [HttpPost("ytdlp/update")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<string>> UpdateYtDlp(CancellationToken ct)
    {
        var (ok, message) = await _ytDlp.DownloadAsync(ct).ConfigureAwait(false);
        return ok ? Ok(message) : StatusCode(500, message);
    }

    [HttpGet("ytdlp/version")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<string>> YtDlpVersion(CancellationToken ct)
    {
        var version = await _ytDlp.VersionAsync(ct).ConfigureAwait(false);
        return Ok(version);
    }
}



