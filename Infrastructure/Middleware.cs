using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using PharmaLedger.Api.Domain;
using PharmaLedger.Api.Services;

namespace PharmaLedger.Api.Infrastructure;

/// <summary>Publishes one audit event per API request (who, what, status, duration) to the audit pipeline.</summary>
public class AuditLoggingMiddleware(RequestDelegate next, IAuditLogPublisher publisher, ILogger<AuditLoggingMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (!ctx.Request.Path.StartsWithSegments("/api"))
        {
            await next(ctx);
            return;
        }

        var sw = Stopwatch.StartNew();
        int? statusOverride = null;
        try
        {
            await next(ctx);
        }
        catch
        {
            statusOverride = StatusCodes.Status500InternalServerError;
            throw;
        }
        finally
        {
            sw.Stop();
            try
            {
                var identity = ctx.User.Identity;
                var user = identity?.IsAuthenticated == true ? identity.Name ?? "unknown" : "anonymous";
                await publisher.PublishAsync(new AuditLogEvent(
                    Id: Guid.NewGuid(),
                    TimestampUtc: DateTime.UtcNow,
                    User: user,
                    Action: $"Http.{ctx.Request.Method}",
                    EntityType: null,
                    EntityId: null,
                    HttpMethod: ctx.Request.Method,
                    Path: ctx.Request.Path.Value,
                    StatusCode: statusOverride ?? ctx.Response.StatusCode,
                    DurationMs: sw.ElapsedMilliseconds,
                    CorrelationId: ctx.TraceIdentifier,
                    Details: null), CancellationToken.None);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Failed to publish request audit event for {Path}", ctx.Request.Path);
            }
        }
    }
}

/// <summary>Maps domain/validation errors to clean HTTP problem responses.</summary>
public class ApiExceptionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        try
        {
            await next(ctx);
        }
        catch (NotFoundException ex) when (!ctx.Response.HasStarted)
        {
            await Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound, title: "Not found")
                .ExecuteAsync(ctx);
        }
        catch (DomainException ex) when (!ctx.Response.HasStarted)
        {
            await Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Business rule violated")
                .ExecuteAsync(ctx);
        }
        catch (DbUpdateConcurrencyException) when (!ctx.Response.HasStarted)
        {
            await Results.Problem(detail: "The record was changed by someone else. Reload and try again.",
                statusCode: StatusCodes.Status409Conflict, title: "Concurrency conflict").ExecuteAsync(ctx);
        }
    }
}
