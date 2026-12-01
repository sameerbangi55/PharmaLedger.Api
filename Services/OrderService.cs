using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Data;
using PharmaLedger.Api.Domain;
using PharmaLedger.Api.Infrastructure;

namespace PharmaLedger.Api.Services;

/// <summary>B2B order lifecycle with regulatory checks. Invoicing posts to the ledger in the same DB transaction.</summary>
public class OrderService(AppDbContext db, LedgerService ledger, ICurrentUser user, AuditTrail audit)
{
    private static readonly Dictionary<OrderStatus, OrderStatus[]> Transitions = new()
    {
        [OrderStatus.Draft] = [OrderStatus.Submitted, OrderStatus.Cancelled],
        [OrderStatus.Submitted] = [OrderStatus.Approved, OrderStatus.Cancelled],
        [OrderStatus.Approved] = [OrderStatus.Fulfilled, OrderStatus.Cancelled],
        [OrderStatus.Fulfilled] = [OrderStatus.Invoiced],
    };

    private IQueryable<B2BOrder> Query() =>
        db.Orders.Include(o => o.Partner).Include(o => o.Lines).ThenInclude(l => l.Product);

    public async Task<OrderDto> GetAsync(Guid id, CancellationToken ct)
    {
        var order = await Query().FirstOrDefaultAsync(o => o.Id == id, ct)
                    ?? throw new NotFoundException("Order not found.");
        return OrderDto.From(order);
    }

    public async Task<IReadOnlyList<OrderDto>> ListAsync(
        DateOnly? from, DateOnly? to, OrderStatus? status, Guid? partnerId, CancellationToken ct)
    {
        var q = Query();
        if (from is not null) q = q.Where(o => o.OrderDate >= from);
        if (to is not null) q = q.Where(o => o.OrderDate <= to);
        if (status is not null) q = q.Where(o => o.Status == status);
        if (partnerId is not null) q = q.Where(o => o.PartnerId == partnerId);

        var orders = await q.OrderByDescending(o => o.OrderDate).ThenBy(o => o.OrderNumber).Take(500).ToListAsync(ct);
        return orders.Select(OrderDto.From).ToList();
    }

    public async Task<OrderDto> CreateAsync(CreateOrderRequest req, CancellationToken ct)
    {
        var partner = await db.Partners.FirstOrDefaultAsync(p => p.Id == req.PartnerId, ct)
                      ?? throw new NotFoundException("Partner not found.");

        // Regulatory gate: only approved partners with a valid drug licence can trade.
        if (!partner.IsActive || !partner.IsApproved)
            throw new DomainException("Partner is not approved for trading. Compliance approval is required.");
        if (partner.DrugLicenseExpiry is null || partner.DrugLicenseExpiry < req.OrderDate)
            throw new DomainException("Partner's drug licence is missing or expired as of the order date.");

        if (req.Lines is null || req.Lines.Count == 0)
            throw new DomainException("An order needs at least one line.");

        var productIds = req.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products
            .Where(p => productIds.Contains(p.Id) && p.IsActive)
            .ToDictionaryAsync(p => p.Id, ct);

        var lines = new List<B2BOrderLine>();
        foreach (var l in req.Lines)
        {
            if (!products.TryGetValue(l.ProductId, out var product))
                throw new DomainException($"Product {l.ProductId} was not found or is inactive.");
            if (string.IsNullOrWhiteSpace(l.BatchNumber))
                throw new DomainException("Batch number is required on every line (traceability).");
            if (l.Quantity <= 0)
                throw new DomainException("Quantity must be greater than zero.");
            if (l.UnitPrice < 0)
                throw new DomainException("Unit price cannot be negative.");
            if (l.ExpiryDate <= req.OrderDate)
                throw new DomainException($"Batch {l.BatchNumber} is expired or expires on the order date.");

            var net = decimal.Round(l.Quantity * l.UnitPrice, 2);
            var tax = decimal.Round(net * product.GstRatePercent / 100m, 2);
            lines.Add(new B2BOrderLine
            {
                Id = Guid.NewGuid(),
                ProductId = product.Id,
                Product = product,
                BatchNumber = l.BatchNumber.Trim(),
                ExpiryDate = l.ExpiryDate,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                NetAmount = net,
                TaxAmount = tax
            });
        }

        var seq = await db.NextAsync(Sequences.Order, ct);
        var prefix = req.Direction == OrderDirection.Sale ? "SO" : "PO";
        var netTotal = lines.Sum(l => l.NetAmount);
        var taxTotal = lines.Sum(l => l.TaxAmount);

        var order = new B2BOrder
        {
            Id = Guid.NewGuid(),
            OrderNumber = $"{prefix}-{req.OrderDate:yyyy}-{seq:D6}",
            PartnerId = partner.Id,
            Partner = partner,
            Direction = req.Direction,
            Status = OrderStatus.Draft,
            OrderDate = req.OrderDate,
            NetTotal = netTotal,
            TaxTotal = taxTotal,
            TotalAmount = netTotal + taxTotal,
            CreatedBy = user.Name,
            CreatedAtUtc = DateTime.UtcNow,
            Lines = lines
        };

        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);

        await audit.RecordAsync("Order.Created", nameof(B2BOrder), order.OrderNumber,
            new { order.Direction, Partner = partner.Name, order.TotalAmount });
        return OrderDto.From(order);
    }

    public async Task<OrderDto> TransitionAsync(Guid id, OrderStatus target, CancellationToken ct)
    {
        var order = await Query().FirstOrDefaultAsync(o => o.Id == id, ct)
                    ?? throw new NotFoundException("Order not found.");

        if (!Transitions.TryGetValue(order.Status, out var allowed) || !allowed.Contains(target))
            throw new DomainException($"Cannot move order {order.OrderNumber} from {order.Status} to {target}.");

        // Maker-checker: the person who created an order cannot approve it.
        if (target == OrderStatus.Approved && !user.IsDevBypass && order.CreatedBy == user.Name)
            throw new DomainException("Maker-checker rule: an order cannot be approved by the user who created it.");

        var from = order.Status;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        order.Status = target;
        order.UpdatedAtUtc = DateTime.UtcNow;

        if (target == OrderStatus.Invoiced)
        {
            var entry = await PostInvoiceJournalAsync(order, ct);
            order.InvoiceJournalEntryId = entry.Id;
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await audit.RecordAsync("Order.StatusChanged", nameof(B2BOrder), order.OrderNumber,
            new { From = from, To = target });
        return OrderDto.From(order);
    }

    private Task<JournalEntryDto> PostInvoiceJournalAsync(B2BOrder order, CancellationToken ct)
    {
        var lines = new List<JournalLineRequest>();
        if (order.Direction == OrderDirection.Sale)
        {
            // Dr Accounts Receivable (gross) / Cr Sales (net) / Cr GST Output (tax)
            lines.Add(new JournalLineRequest("1200", order.TotalAmount, 0, $"Sales invoice {order.OrderNumber}"));
            lines.Add(new JournalLineRequest("4000", 0, order.NetTotal, null));
            if (order.TaxTotal > 0) lines.Add(new JournalLineRequest("2200", 0, order.TaxTotal, null));
        }
        else
        {
            // Dr Inventory (net) / Dr GST Input (tax) / Cr Accounts Payable (gross)
            lines.Add(new JournalLineRequest("1300", order.NetTotal, 0, $"Purchase invoice {order.OrderNumber}"));
            if (order.TaxTotal > 0) lines.Add(new JournalLineRequest("1400", order.TaxTotal, 0, null));
            lines.Add(new JournalLineRequest("2000", 0, order.TotalAmount, null));
        }

        var description = $"{order.Direction} invoice for {order.OrderNumber} ({order.Partner?.Name})";
        return ledger.PostAsync(new PostJournalRequest(
            DateOnly.FromDateTime(DateTime.UtcNow), description, nameof(B2BOrder), order.OrderNumber, lines), ct);
    }
}
