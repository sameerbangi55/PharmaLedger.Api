using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Data;
using PharmaLedger.Api.Domain;
using PharmaLedger.Api.Infrastructure;
using PharmaLedger.Api.Services;

namespace PharmaLedger.Api.Controllers;

[ApiController, Route("api/accounts")]
public class AccountsController(AppDbContext db, AuditTrail audit) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<Account>> List(CancellationToken ct) =>
        await db.Accounts.OrderBy(a => a.Code).ToListAsync(ct);

    [HttpPost, Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<Account>> Create(CreateAccountRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Code) || string.IsNullOrWhiteSpace(req.Name))
            throw new DomainException("Account code and name are required.");
        if (await db.Accounts.AnyAsync(a => a.Code == req.Code.Trim(), ct))
            throw new DomainException($"Account code '{req.Code}' already exists.");

        var account = new Account { Id = Guid.NewGuid(), Code = req.Code.Trim(), Name = req.Name.Trim(), Type = req.Type };
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("Account.Created", nameof(Account), account.Code, new { account.Name, account.Type });
        return CreatedAtAction(nameof(List), new { id = account.Id }, account);
    }
}

[ApiController, Route("api/products")]
public class ProductsController(AppDbContext db, AuditTrail audit) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<Product>> List(CancellationToken ct) =>
        await db.Products.Where(p => p.IsActive).OrderBy(p => p.Sku).ToListAsync(ct);

    [HttpPost, Authorize(Policy = Policies.Admin)]
    public async Task<ActionResult<Product>> Create(CreateProductRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Sku) || string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.HsnCode))
            throw new DomainException("SKU, name and HSN code are required.");
        if (req.GstRatePercent < 0 || req.GstRatePercent > 100)
            throw new DomainException("GST rate must be between 0 and 100.");
        if (await db.Products.AnyAsync(p => p.Sku == req.Sku.Trim(), ct))
            throw new DomainException($"SKU '{req.Sku}' already exists.");

        var product = new Product
        {
            Id = Guid.NewGuid(), Sku = req.Sku.Trim(), Name = req.Name.Trim(), HsnCode = req.HsnCode.Trim(),
            Schedule = req.Schedule, GstRatePercent = req.GstRatePercent, ListPrice = req.ListPrice
        };
        db.Products.Add(product);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("Product.Created", nameof(Product), product.Sku, new { product.Name });
        return CreatedAtAction(nameof(List), new { id = product.Id }, product);
    }
}

[ApiController, Route("api/partners")]
public partial class PartnersController(AppDbContext db, ICurrentUser user, AuditTrail audit) : ControllerBase
{
    [GeneratedRegex(@"^\d{2}[A-Z]{5}\d{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")]
    private static partial Regex GstinRegex();

    [HttpGet]
    public async Task<IReadOnlyList<Partner>> List([FromQuery] bool? approved, CancellationToken ct)
    {
        var q = db.Partners.AsQueryable();
        if (approved is not null) q = q.Where(p => p.IsApproved == approved);
        return await q.OrderBy(p => p.Name).ToListAsync(ct);
    }

    [HttpGet("{id:guid}")]
    public async Task<Partner> Get(Guid id, CancellationToken ct) =>
        await db.Partners.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new NotFoundException("Partner not found.");

    /// <summary>Onboard a partner. They stay unapproved (cannot trade) until Compliance approves them.</summary>
    [HttpPost]
    public async Task<ActionResult<Partner>> Create(CreatePartnerRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name)) throw new DomainException("Partner name is required.");
        var gst = (req.GstNumber ?? "").Trim().ToUpperInvariant();
        if (!GstinRegex().IsMatch(gst)) throw new DomainException("GSTIN is not in a valid 15-character format.");
        if (string.IsNullOrWhiteSpace(req.DrugLicenseNumber)) throw new DomainException("Drug licence number is required.");

        var partner = new Partner
        {
            Id = Guid.NewGuid(), Name = req.Name.Trim(), Type = req.Type, GstNumber = gst,
            DrugLicenseNumber = req.DrugLicenseNumber.Trim(), DrugLicenseExpiry = req.DrugLicenseExpiry,
            Email = req.Email, IsApproved = false, CreatedAtUtc = DateTime.UtcNow
        };
        db.Partners.Add(partner);
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("Partner.Created", nameof(Partner), partner.Id.ToString(), new { partner.Name, partner.GstNumber });
        return CreatedAtAction(nameof(Get), new { id = partner.Id }, partner);
    }

    [HttpPost("{id:guid}/approve"), Authorize(Policy = Policies.Compliance)]
    public async Task<Partner> Approve(Guid id, CancellationToken ct)
    {
        var partner = await Get(id, ct);
        if (partner.DrugLicenseExpiry is null || partner.DrugLicenseExpiry < DateOnly.FromDateTime(DateTime.UtcNow))
            throw new DomainException("Cannot approve a partner whose drug licence is missing or expired.");

        partner.IsApproved = true;
        partner.ApprovedBy = user.Name;
        partner.ApprovedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("Partner.Approved", nameof(Partner), partner.Id.ToString(), new { partner.Name });
        return partner;
    }

    /// <summary>Record a licence renewal. Approval is withdrawn until Compliance re-approves.</summary>
    [HttpPut("{id:guid}/license"), Authorize(Policy = Policies.Compliance)]
    public async Task<Partner> UpdateLicense(Guid id, UpdateLicenseRequest req, CancellationToken ct)
    {
        var partner = await Get(id, ct);
        if (string.IsNullOrWhiteSpace(req.DrugLicenseNumber)) throw new DomainException("Drug licence number is required.");

        partner.DrugLicenseNumber = req.DrugLicenseNumber.Trim();
        partner.DrugLicenseExpiry = req.DrugLicenseExpiry;
        partner.IsApproved = false;
        partner.ApprovedBy = null;
        partner.ApprovedAtUtc = null;
        await db.SaveChangesAsync(ct);
        await audit.RecordAsync("Partner.LicenseUpdated", nameof(Partner), partner.Id.ToString(),
            new { partner.DrugLicenseNumber, partner.DrugLicenseExpiry });
        return partner;
    }
}
