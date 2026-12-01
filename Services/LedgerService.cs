using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Data;
using PharmaLedger.Api.Domain;
using PharmaLedger.Api.Infrastructure;

namespace PharmaLedger.Api.Services;

/// <summary>Double-entry ledger. Entries must balance and, once posted, are immutable (reverse to correct).</summary>
public class LedgerService(AppDbContext db, ICurrentUser user, AuditTrail audit)
{
    public Task<JournalEntryDto> PostAsync(PostJournalRequest req, CancellationToken ct) =>
        PostInternalAsync(req, reversalOfId: null, ct);

    public async Task<JournalEntryDto> ReverseAsync(Guid id, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("A reason is required to reverse a journal entry.");

        var original = await db.JournalEntries
            .Include(e => e.Lines).ThenInclude(l => l.Account)
            .FirstOrDefaultAsync(e => e.Id == id, ct)
            ?? throw new NotFoundException("Journal entry not found.");

        if (original.ReversalOfId is not null)
            throw new DomainException("A reversal entry cannot itself be reversed.");
        if (await db.JournalEntries.AnyAsync(e => e.ReversalOfId == id, ct))
            throw new DomainException("This entry has already been reversed.");

        var request = new PostJournalRequest(
            DateOnly.FromDateTime(DateTime.UtcNow),
            $"Reversal of {original.EntryNumber}: {reason.Trim()}",
            original.ReferenceType,
            original.ReferenceId,
            original.Lines.Select(l => new JournalLineRequest(l.Account!.Code, l.Credit, l.Debit, l.Narration)).ToList());

        var result = await PostInternalAsync(request, id, ct);
        await audit.RecordAsync("Ledger.JournalReversed", nameof(JournalEntry), original.EntryNumber,
            new { reversedBy = result.EntryNumber, reason });
        return result;
    }

    public async Task<JournalEntryDto> GetAsync(Guid id, CancellationToken ct)
    {
        var entry = await db.JournalEntries
            .Include(e => e.Lines).ThenInclude(l => l.Account)
            .FirstOrDefaultAsync(e => e.Id == id, ct)
            ?? throw new NotFoundException("Journal entry not found.");
        return JournalEntryDto.From(entry);
    }

    public async Task<IReadOnlyList<JournalEntryDto>> ListAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var entries = await db.JournalEntries
            .Include(e => e.Lines).ThenInclude(l => l.Account)
            .Where(e => e.PostingDate >= from && e.PostingDate <= to)
            .OrderBy(e => e.PostingDate).ThenBy(e => e.EntryNumber)
            .Take(500)
            .ToListAsync(ct);
        return entries.Select(JournalEntryDto.From).ToList();
    }

    private async Task<JournalEntryDto> PostInternalAsync(PostJournalRequest req, Guid? reversalOfId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Description))
            throw new DomainException("Description is required.");
        if (req.Lines is null || req.Lines.Count < 2)
            throw new DomainException("A journal entry needs at least two lines.");
        if (req.PostingDate > DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1))
            throw new DomainException("Posting date cannot be in the future.");

        foreach (var l in req.Lines)
        {
            if (l.Debit < 0 || l.Credit < 0)
                throw new DomainException("Amounts cannot be negative.");
            if ((l.Debit > 0) == (l.Credit > 0))
                throw new DomainException("Each line must have either a debit or a credit amount (not both, not neither).");
            if (decimal.Round(l.Debit, 2) != l.Debit || decimal.Round(l.Credit, 2) != l.Credit)
                throw new DomainException("Amounts support at most 2 decimal places.");
        }

        var totalDebit = req.Lines.Sum(l => l.Debit);
        var totalCredit = req.Lines.Sum(l => l.Credit);
        if (totalDebit != totalCredit)
            throw new DomainException($"Entry is not balanced: debits {totalDebit:0.00} vs credits {totalCredit:0.00}.");

        var codes = req.Lines.Select(l => l.AccountCode).Distinct().ToList();
        var accounts = await db.Accounts.Where(a => codes.Contains(a.Code)).ToDictionaryAsync(a => a.Code, ct);
        foreach (var code in codes)
        {
            if (!accounts.TryGetValue(code, out var account) || !account.IsActive)
                throw new DomainException($"Account '{code}' does not exist or is inactive.");
        }

        var seq = await db.NextAsync(Sequences.Journal, ct);
        var entry = new JournalEntry
        {
            Id = Guid.NewGuid(),
            EntryNumber = $"JE-{req.PostingDate:yyyyMMdd}-{seq:D6}",
            PostingDate = req.PostingDate,
            Description = req.Description.Trim(),
            ReferenceType = req.ReferenceType,
            ReferenceId = req.ReferenceId,
            ReversalOfId = reversalOfId,
            CreatedBy = user.Name,
            CreatedAtUtc = DateTime.UtcNow,
            Lines = req.Lines.Select(l => new JournalLine
            {
                Id = Guid.NewGuid(),
                AccountId = accounts[l.AccountCode].Id,
                Account = accounts[l.AccountCode],
                Debit = l.Debit,
                Credit = l.Credit,
                Narration = l.Narration
            }).ToList()
        };

        db.JournalEntries.Add(entry);
        await db.SaveChangesAsync(ct);

        if (reversalOfId is null)
        {
            await audit.RecordAsync("Ledger.JournalPosted", nameof(JournalEntry), entry.EntryNumber,
                new { entry.PostingDate, TotalDebit = totalDebit, entry.ReferenceType, entry.ReferenceId });
        }

        return JournalEntryDto.From(entry);
    }
}
