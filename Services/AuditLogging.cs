using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using Microsoft.Extensions.Options;
using PharmaLedger.Api.Infrastructure;

namespace PharmaLedger.Api.Services;

public sealed record AuditLogEvent(
    Guid Id,
    DateTime TimestampUtc,
    string User,
    string Action,
    string? EntityType,
    string? EntityId,
    string? HttpMethod,
    string? Path,
    int? StatusCode,
    long? DurationMs,
    string? CorrelationId,
    string? Details);

public interface IAuditLogPublisher
{
    Task PublishAsync(AuditLogEvent evt, CancellationToken ct = default);
}

/// <summary>Producer side: sends audit events to an Azure Service Bus queue.</summary>
public sealed class ServiceBusAuditLogPublisher : IAuditLogPublisher, IAsyncDisposable
{
    private readonly ServiceBusSender _sender;

    public ServiceBusAuditLogPublisher(ServiceBusClient client, IOptions<AzureOptions> options)
        => _sender = client.CreateSender(options.Value.ServiceBus.QueueName);

    public Task PublishAsync(AuditLogEvent evt, CancellationToken ct = default)
    {
        var message = new ServiceBusMessage(BinaryData.FromObjectAsJson(evt))
        {
            MessageId = evt.Id.ToString(),
            ContentType = "application/json",
            Subject = evt.Action,
            CorrelationId = evt.CorrelationId
        };
        return _sender.SendMessageAsync(message, ct);
    }

    public ValueTask DisposeAsync() => _sender.DisposeAsync();
}

/// <summary>Local-development fallback when Service Bus is not configured: writes straight to the blob archive.</summary>
public sealed class DirectArchiveAuditLogPublisher(AuditLogArchive archive) : IAuditLogPublisher
{
    public Task PublishAsync(AuditLogEvent evt, CancellationToken ct = default) => archive.AppendAsync(evt, ct);
}

/// <summary>
/// Long-term audit store: one append blob per UTC day, one JSON object per line (JSONL).
/// For regulatory retention, apply a time-based immutability (WORM) policy to the container.
/// </summary>
public sealed class AuditLogArchive
{
    private readonly BlobContainerClient _container;
    private readonly ConcurrentDictionary<string, bool> _created = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _containerReady;

    public AuditLogArchive(BlobServiceClient blobService, IOptions<AzureOptions> options)
        => _container = blobService.GetBlobContainerClient(options.Value.Blob.AuditLogsContainer);

    private static string BlobName(DateTime utc) =>
        $"{utc:yyyy}/{utc:MM}/{utc:dd}/audit-{utc:yyyyMMdd}.jsonl";

    private async Task EnsureContainerAsync(CancellationToken ct)
    {
        if (_containerReady) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_containerReady) return;
            await _container.CreateIfNotExistsAsync(cancellationToken: ct);
            _containerReady = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AppendAsync(AuditLogEvent evt, CancellationToken ct)
    {
        await EnsureContainerAsync(ct);
        var name = BlobName(evt.TimestampUtc.ToUniversalTime());
        var blob = _container.GetAppendBlobClient(name);
        if (_created.TryAdd(name, true))
            await blob.CreateIfNotExistsAsync(cancellationToken: ct);

        var line = JsonSerializer.Serialize(evt) + "\n";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(line));
        await blob.AppendBlockAsync(stream, cancellationToken: ct);
    }

    public async Task<IReadOnlyList<AuditLogEvent>> ReadDayAsync(DateOnly day, CancellationToken ct)
    {
        await EnsureContainerAsync(ct);
        var blob = _container.GetBlobClient(BlobName(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
        if (!(await blob.ExistsAsync(ct)).Value) return Array.Empty<AuditLogEvent>();

        var content = await blob.DownloadContentAsync(ct);
        return content.Value.Content.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonSerializer.Deserialize<AuditLogEvent>(l))
            .Where(e => e is not null)
            .Select(e => e!)
            .ToList();
    }
}

/// <summary>
/// Consumer side: drains the Service Bus queue and archives each event to Blob Storage.
/// A message is completed only after the blob write succeeds; failures are retried by Service Bus
/// and end up in the dead-letter queue after the queue's max delivery count.
/// </summary>
public sealed class AuditLogConsumerService(
    ServiceBusClient client,
    AuditLogArchive archive,
    IOptions<AzureOptions> options,
    ILogger<AuditLogConsumerService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var processor = client.CreateProcessor(options.Value.ServiceBus.QueueName, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            MaxConcurrentCalls = 4,
            PrefetchCount = 20
        });

        processor.ProcessMessageAsync += async args =>
        {
            var evt = args.Message.Body.ToObjectFromJson<AuditLogEvent>()
                      ?? throw new InvalidOperationException("Empty audit message.");
            await archive.AppendAsync(evt, args.CancellationToken);
            await args.CompleteMessageAsync(args.Message, args.CancellationToken);
        };

        processor.ProcessErrorAsync += args =>
        {
            log.LogError(args.Exception, "Audit log consumer error ({Source})", args.ErrorSource);
            return Task.CompletedTask;
        };

        await processor.StartProcessingAsync(stoppingToken);
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // host is shutting down
        }
        await processor.StopProcessingAsync(CancellationToken.None);
    }
}

/// <summary>Business-event audit helper. Never lets an audit-pipeline failure break the business operation.</summary>
public class AuditTrail(IAuditLogPublisher publisher, ICurrentUser user, ILogger<AuditTrail> log)
{
    public async Task RecordAsync(string action, string? entityType, string? entityId, object? details = null)
    {
        try
        {
            await publisher.PublishAsync(new AuditLogEvent(
                Id: Guid.NewGuid(),
                TimestampUtc: DateTime.UtcNow,
                User: user.Name,
                Action: action,
                EntityType: entityType,
                EntityId: entityId,
                HttpMethod: null,
                Path: null,
                StatusCode: null,
                DurationMs: null,
                CorrelationId: user.CorrelationId,
                Details: details is null ? null : JsonSerializer.Serialize(details)));
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Failed to publish audit event {Action} for {EntityId}", action, entityId);
        }
    }
}
