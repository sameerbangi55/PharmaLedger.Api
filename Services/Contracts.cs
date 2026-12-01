using PharmaLedger.Api.Domain;

namespace PharmaLedger.Api.Services;

// ---------- Ledger ----------
public record JournalLineRequest(string AccountCode, decimal Debit, decimal Credit, string? Narration);

public record PostJournalRequest(
    DateOnly PostingDate,
    string Description,
    string? ReferenceType,
    string? ReferenceId,
    List<JournalLineRequest> Lines);

public record ReverseRequest(string Reason);

public record JournalLineDto(string AccountCode, string AccountName, decimal Debit, decimal Credit, string? Narration);

public record JournalEntryDto(
    Guid Id, string EntryNumber, DateOnly PostingDate, string Description,
    string? ReferenceType, string? ReferenceId, Guid? ReversalOfId,
    string CreatedBy, DateTime CreatedAtUtc, List<JournalLineDto> Lines)
{
    public static JournalEntryDto From(JournalEntry e) => new(
        e.Id, e.EntryNumber, e.PostingDate, e.Description, e.ReferenceType, e.ReferenceId, e.ReversalOfId,
        e.CreatedBy, e.CreatedAtUtc,
        e.Lines.Select(l => new JournalLineDto(
            l.Account?.Code ?? "", l.Account?.Name ?? "", l.Debit, l.Credit, l.Narration)).ToList());
}

// ---------- Master data ----------
public record CreateAccountRequest(string Code, string Name, AccountType Type);

public record CreatePartnerRequest(
    string Name, PartnerType Type, string GstNumber, string DrugLicenseNumber,
    DateOnly DrugLicenseExpiry, string? Email);

public record UpdateLicenseRequest(string DrugLicenseNumber, DateOnly DrugLicenseExpiry);

public record CreateProductRequest(
    string Sku, string Name, string HsnCode, string? Schedule, decimal GstRatePercent, decimal ListPrice);

// ---------- B2B orders ----------
public record OrderLineRequest(Guid ProductId, string BatchNumber, DateOnly ExpiryDate, decimal Quantity, decimal UnitPrice);

public record CreateOrderRequest(Guid PartnerId, OrderDirection Direction, DateOnly OrderDate, List<OrderLineRequest> Lines);

public record TransitionRequest(OrderStatus Target);

public record OrderLineDto(
    Guid ProductId, string Sku, string ProductName, string BatchNumber, DateOnly ExpiryDate,
    decimal Quantity, decimal UnitPrice, decimal NetAmount, decimal TaxAmount);

public record OrderDto(
    Guid Id, string OrderNumber, Guid PartnerId, string PartnerName, OrderDirection Direction,
    OrderStatus Status, DateOnly OrderDate, decimal NetTotal, decimal TaxTotal, decimal TotalAmount,
    Guid? InvoiceJournalEntryId, string CreatedBy, DateTime CreatedAtUtc, List<OrderLineDto> Lines)
{
    public static OrderDto From(B2BOrder o) => new(
        o.Id, o.OrderNumber, o.PartnerId, o.Partner?.Name ?? "", o.Direction, o.Status, o.OrderDate,
        o.NetTotal, o.TaxTotal, o.TotalAmount, o.InvoiceJournalEntryId, o.CreatedBy, o.CreatedAtUtc,
        o.Lines.Select(l => new OrderLineDto(
            l.ProductId, l.Product?.Sku ?? "", l.Product?.Name ?? "", l.BatchNumber, l.ExpiryDate,
            l.Quantity, l.UnitPrice, l.NetAmount, l.TaxAmount)).ToList());
}

// ---------- Documents ----------
public class UploadDocumentForm
{
    public IFormFile File { get; set; } = default!;
    public RegulatoryDocumentType DocumentType { get; set; }
    public string? Title { get; set; }
    public Guid? PartnerId { get; set; }
    public Guid? OrderId { get; set; }
}

public record DocumentDto(
    Guid Id, RegulatoryDocumentType DocumentType, string Title, string OriginalFileName,
    Guid? PartnerId, Guid? OrderId, string ContentType, long SizeBytes, string Sha256,
    string UploadedBy, DateTime UploadedAtUtc)
{
    public static DocumentDto From(RegulatoryDocument d) => new(
        d.Id, d.DocumentType, d.Title, d.OriginalFileName, d.PartnerId, d.OrderId,
        d.ContentType, d.SizeBytes, d.Sha256, d.UploadedBy, d.UploadedAtUtc);
}
