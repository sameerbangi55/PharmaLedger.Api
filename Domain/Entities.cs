using System.ComponentModel.DataAnnotations;

namespace PharmaLedger.Api.Domain;

public enum AccountType { Asset, Liability, Equity, Revenue, Expense }
public enum PartnerType { Distributor, Wholesaler, Hospital, Pharmacy, Manufacturer, Supplier }
public enum OrderDirection { Sale, Purchase }
public enum OrderStatus { Draft, Submitted, Approved, Fulfilled, Invoiced, Cancelled }
public enum RegulatoryDocumentType
{
    DrugLicense, GstCertificate, CertificateOfAnalysis, BatchRecord,
    Invoice, EWayBill, QualityAgreement, Other
}

public class Account
{
    public Guid Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public AccountType Type { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>Posted journal entries are immutable. Corrections are made by posting a reversal.</summary>
public class JournalEntry
{
    public Guid Id { get; set; }
    public string EntryNumber { get; set; } = "";
    public DateOnly PostingDate { get; set; }
    public string Description { get; set; } = "";
    public string? ReferenceType { get; set; }
    public string? ReferenceId { get; set; }
    public Guid? ReversalOfId { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public List<JournalLine> Lines { get; set; } = new();
}

public class JournalLine
{
    public Guid Id { get; set; }
    public Guid JournalEntryId { get; set; }
    public JournalEntry? JournalEntry { get; set; }
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string? Narration { get; set; }
}

public class Partner
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public PartnerType Type { get; set; }
    public string GstNumber { get; set; } = "";
    public string DrugLicenseNumber { get; set; } = "";
    public DateOnly? DrugLicenseExpiry { get; set; }
    public string? Email { get; set; }
    /// <summary>Set by compliance after verifying licences. Unapproved partners cannot trade.</summary>
    public bool IsApproved { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

public class Product
{
    public Guid Id { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public string HsnCode { get; set; } = "";
    public string? Schedule { get; set; }
    public decimal GstRatePercent { get; set; }
    public decimal ListPrice { get; set; }
    public bool IsActive { get; set; } = true;
}

public class B2BOrder
{
    public Guid Id { get; set; }
    public string OrderNumber { get; set; } = "";
    public Guid PartnerId { get; set; }
    public Partner? Partner { get; set; }
    public OrderDirection Direction { get; set; }
    public OrderStatus Status { get; set; }
    public DateOnly OrderDate { get; set; }
    public decimal NetTotal { get; set; }
    public decimal TaxTotal { get; set; }
    public decimal TotalAmount { get; set; }
    public Guid? InvoiceJournalEntryId { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    [Timestamp] public byte[] RowVersion { get; set; } = Array.Empty<byte>();
    public List<B2BOrderLine> Lines { get; set; } = new();
}

public class B2BOrderLine
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public string BatchNumber { get; set; } = "";
    public DateOnly ExpiryDate { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal NetAmount { get; set; }
    public decimal TaxAmount { get; set; }
}

public class RegulatoryDocument
{
    public Guid Id { get; set; }
    public RegulatoryDocumentType DocumentType { get; set; }
    public string Title { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public Guid? PartnerId { get; set; }
    public Guid? OrderId { get; set; }
    public string BlobName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string UploadedBy { get; set; } = "";
    public DateTime UploadedAtUtc { get; set; }
}

public class DomainException(string message) : Exception(message);
public class NotFoundException(string message) : Exception(message);
