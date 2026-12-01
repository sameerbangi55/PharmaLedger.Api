using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PharmaLedger.Api.Infrastructure;
using PharmaLedger.Api.Services;

namespace PharmaLedger.Api.Controllers;

[ApiController, Route("api/audit-logs")]
public class AuditLogsController(AuditLogArchive archive) : ControllerBase
{
    /// <summary>Reads the day's audit trail from Blob Storage (UTC day, defaults to today). Compliance/Admin only.</summary>
    [HttpGet, Authorize(Policy = Policies.Compliance)]
    public async Task<IActionResult> Get(
        [FromQuery] DateOnly? date, [FromQuery] string? user, [FromQuery] string? action,
        [FromQuery] int take = 500, CancellationToken ct = default)
    {
        var day = date ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var events = await archive.ReadDayAsync(day, ct);

        var query = events.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(user))
            query = query.Where(e => e.User.Equals(user, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(action))
            query = query.Where(e => e.Action.StartsWith(action, StringComparison.OrdinalIgnoreCase));

        var result = query.OrderBy(e => e.TimestampUtc).Take(Math.Clamp(take, 1, 5000)).ToList();
        return Ok(new { date = day, count = result.Count, events = result });
    }
}
