using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Data;
using PharmaLedger.Api.Domain;
using PharmaLedger.Api.Infrastructure;
using PharmaLedger.Api.Services;

namespace PharmaLedger.Api.Controllers;

/// <summary>Regulatory documents live in Blob Storage; metadata and a SHA-256 fingerprint live in SQL. No delete endpoint by design.</summary>
[ApiController, Route("api/documents")]
public class DocumentsController(
    AppDbContext db, DocumentStorage storage, ICurrentUser user, AuditTrail audit) : ControllerBase
{
    private const long MaxBytes = 25L * 1024 * 1024;

    private static readonly Dictionary<string, string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".csv"] = "text/csv",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
    };

    [HttpGet]
    public async Task<IReadOnlyList<DocumentDto>> List(
        [FromQuery] Guid? partnerId, [FromQuery] Guid? orderId, [FromQuery] RegulatoryDocumentType? type,
        CancellationToken ct)
    {
        var q = db.Documents.AsQueryable();
        if (partnerId is not null) q = q.Where(d => d.PartnerId == partnerId);
        if (orderId is not null) q = q.Where(d => d.OrderId == orderId);
        if (type is not null) q = q.Where(d => d.DocumentType == type);

        var docs = await q.OrderByDescending(d => d.UploadedAtUtc).Take(500).ToListAsync(ct);
        return docs.Select(DocumentDto.From).ToList();
    }

    [HttpGet("{id:guid}")]
    public async Task<DocumentDto> Get(Guid id, CancellationToken ct) =>
        DocumentDto.From(await Find(id, ct));

    [HttpPost, RequestSizeLimit(MaxBytes), Consumes("multipart/form-data")]
    public async Task<ActionResult<DocumentDto>> Upload([FromForm] UploadDocumentForm form, CancellationToken ct)
    {
        var file = form.File;
        if (file is null || file.Length == 0) throw new DomainException("A non-empty file is required.");
        if (file.Length > MaxBytes) throw new DomainException("File is larger than the 25 MB limit.");

        var ext = Path.GetExtension(file.FileName);
        if (!AllowedTypes.TryGetValue(ext, out var contentType))
            throw new DomainException($"File type '{ext}' is not allowed. Allowed: {string.Join(", ", AllowedTypes.Keys)}.");

        if (form.PartnerId is not null && !await db.Partners.AnyAsync(p => p.Id == form.PartnerId, ct))
            throw new NotFoundException("Partner not found.");
        if (form.OrderId is not null && !await db.Orders.AnyAsync(o => o.Id == form.OrderId, ct))
            throw new NotFoundException("Order not found.");

        await using var stream = file.OpenReadStream();
        var stored = await storage.UploadAsync(stream, form.DocumentType.ToString(), file.FileName, contentType, ct);

        var doc = new RegulatoryDocument
        {
            Id = Guid.NewGuid(),
            DocumentType = form.DocumentType,
            Title = string.IsNullOrWhiteSpace(form.Title) ? Path.GetFileNameWithoutExtension(file.FileName) : form.Title.Trim(),
            OriginalFileName = Path.GetFileName(file.FileName),
            PartnerId = form.PartnerId,
            OrderId = form.OrderId,
            BlobName = stored.BlobName,
            ContentType = contentType,
            SizeBytes = stored.SizeBytes,
            Sha256 = stored.Sha256,
            UploadedBy = user.Name,
            UploadedAtUtc = DateTime.UtcNow
        };
        db.Documents.Add(doc);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync("Document.Uploaded", nameof(RegulatoryDocument), doc.Id.ToString(),
            new { doc.DocumentType, doc.OriginalFileName, doc.Sha256, doc.PartnerId, doc.OrderId });
        return CreatedAtAction(nameof(Get), new { id = doc.Id }, DocumentDto.From(doc));
    }

    [HttpGet("{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var doc = await Find(id, ct);
        var stream = await storage.OpenReadAsync(doc.BlobName, ct);
        await audit.RecordAsync("Document.Downloaded", nameof(RegulatoryDocument), doc.Id.ToString(),
            new { doc.OriginalFileName });
        return File(stream, doc.ContentType, doc.OriginalFileName);
    }

    private async Task<RegulatoryDocument> Find(Guid id, CancellationToken ct) =>
        await db.Documents.FirstOrDefaultAsync(d => d.Id == id, ct)
        ?? throw new NotFoundException("Document not found.");
}
