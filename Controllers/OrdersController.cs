using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using PharmaLedger.Api.Domain;
using PharmaLedger.Api.Infrastructure;
using PharmaLedger.Api.Services;

namespace PharmaLedger.Api.Controllers;

[ApiController, Route("api/orders")]
public class OrdersController(OrderService orders, IAuthorizationService authorization) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<OrderDto>> List(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] OrderStatus? status, [FromQuery] Guid? partnerId, CancellationToken ct) =>
        await orders.ListAsync(from, to, status, partnerId, ct);

    [HttpGet("{id:guid}")]
    public async Task<OrderDto> Get(Guid id, CancellationToken ct) => await orders.GetAsync(id, ct);

    [HttpPost]
    public async Task<ActionResult<OrderDto>> Create(CreateOrderRequest req, CancellationToken ct)
    {
        var order = await orders.CreateAsync(req, ct);
        return CreatedAtAction(nameof(Get), new { id = order.Id }, order);
    }

    /// <summary>Workflow: Draft → Submitted → Approved → Fulfilled → Invoiced (Cancelled allowed before fulfilment).</summary>
    [HttpPost("{id:guid}/transition")]
    public async Task<ActionResult<OrderDto>> Transition(Guid id, TransitionRequest req, CancellationToken ct)
    {
        // Invoicing posts to the ledger, so it needs the Accountant role.
        if (req.Target == OrderStatus.Invoiced)
        {
            var result = await authorization.AuthorizeAsync(User, Policies.Accountant);
            if (!result.Succeeded) return Forbid();
        }
        return await orders.TransitionAsync(id, req.Target, ct);
    }
}
