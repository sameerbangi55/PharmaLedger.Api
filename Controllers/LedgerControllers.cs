using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Data;
using PharmaLedger.Api.Infrastructure;
using PharmaLedger.Api.Services;

namespace PharmaLedger.Api.Controllers;

[ApiController, Route("api/journal-entries")]
public class JournalEntriesController(LedgerService ledger) : ControllerBase
{
    /// <summary>Entries by posting date range (defaults to today). Capped at 500 rows.</summary>
    [HttpGet]
    public async Task<IReadOnlyList<JournalEntryDto>> List(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        return await ledger.ListAsync(from ?? today, to ?? from ?? today, ct);
    }

    [HttpGet("{id:guid}")]
    public async Task<JournalEntryDto> Get(Guid id, CancellationToken ct) => await ledger.GetAsync(id, ct);

    [HttpPost, Authorize(Policy = Policies.Accountant)]
    public async Task<ActionResult<JournalEntryDto>> Post(PostJournalRequest req, CancellationToken ct)
    {
        var entry = await ledger.PostAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = entry.Id }, entry);
    }

    /// <summary>Posted entries are immutable; this posts an equal-and-opposite entry instead.</summary>
    [HttpPost("{id:guid}/reverse"), Authorize(Policy = Policies.Accountant)]
    public async Task<ActionResult<JournalEntryDto>> Reverse(Guid id, ReverseRequest req, CancellationToken ct) =>
        await ledger.ReverseAsync(id, req.Reason, ct);
}

[ApiController, Route("api/reports")]
public class ReportsController(AppDbContext db) : ControllerBase
{
    /// <summary>Everything that happened on a given day: ledger totals, orders by status, documents uploaded.</summary>
    [HttpGet("daily-summary")]
    public async Task<IActionResult> DailySummary([FromQuery] DateOnly? date, CancellationToken ct)
    {
        var day = date ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var dayStart = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);

        var journalCount = await db.JournalEntries.CountAsync(e => e.PostingDate == day, ct);
        var totals = await db.JournalLines
            .Where(l => l.JournalEntry!.PostingDate == day)
            .GroupBy(_ => 1)
            .Select(g => new { Debit = g.Sum(x => x.Debit), Credit = g.Sum(x => x.Credit) })
            .FirstOrDefaultAsync(ct);

        var orders = await db.Orders
            .Where(o => o.OrderDate == day)
            .GroupBy(o => new { o.Direction, o.Status })
            .Select(g => new { g.Key.Direction, g.Key.Status, Count = g.Count(), Total = g.Sum(x => x.TotalAmount) })
            .ToListAsync(ct);

        var documents = await db.Documents
            .Where(d => d.UploadedAtUtc >= dayStart && d.UploadedAtUtc < dayEnd)
            .GroupBy(d => d.DocumentType)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        return Ok(new
        {
            date = day,
            note = "Journal entries and orders are grouped by their business date; documents by UTC upload day.",
            ledger = new { entries = journalCount, totalDebit = totals?.Debit ?? 0m, totalCredit = totals?.Credit ?? 0m },
            orders,
            documentsUploaded = documents
        });
    }

    /// <summary>Cumulative balances per account up to and including the given date. Debits must equal credits.</summary>
    [HttpGet("trial-balance")]
    public async Task<IActionResult> TrialBalance([FromQuery] DateOnly? asOf, CancellationToken ct)
    {
        var date = asOf ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var rows = await db.JournalLines
            .Where(l => l.JournalEntry!.PostingDate <= date)
            .GroupBy(l => new { l.Account!.Code, l.Account.Name, l.Account.Type })
            .Select(g => new
            {
                g.Key.Code, g.Key.Name, g.Key.Type,
                Debit = g.Sum(x => x.Debit),
                Credit = g.Sum(x => x.Credit)
            })
            .OrderBy(r => r.Code)
            .ToListAsync(ct);

        var totalDebit = rows.Sum(r => r.Debit);
        var totalCredit = rows.Sum(r => r.Credit);
        return Ok(new { asOf = date, rows, totalDebit, totalCredit, balanced = totalDebit == totalCredit });
    }
}
