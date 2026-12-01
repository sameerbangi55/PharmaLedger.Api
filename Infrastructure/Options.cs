using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;

namespace PharmaLedger.Api.Infrastructure;

public class AzureOptions
{
    public BlobOptions Blob { get; set; } = new();
    public ServiceBusOptions ServiceBus { get; set; } = new();
}

public class BlobOptions
{
    /// <summary>Use for local dev (Azurite: "UseDevelopmentStorage=true"). In Azure prefer AccountUrl + managed identity.</summary>
    public string? ConnectionString { get; set; }
    public string? AccountUrl { get; set; }
    public string DocumentsContainer { get; set; } = "regulatory-documents";
    public string AuditLogsContainer { get; set; } = "audit-logs";

    public BlobServiceClient CreateClient()
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString))
            return new BlobServiceClient(ConnectionString);
        if (!string.IsNullOrWhiteSpace(AccountUrl))
            return new BlobServiceClient(new Uri(AccountUrl), new DefaultAzureCredential());
        throw new InvalidOperationException("Configure Azure:Blob:ConnectionString or Azure:Blob:AccountUrl.");
    }
}

public class ServiceBusOptions
{
    public string? ConnectionString { get; set; }
    /// <summary>e.g. "my-namespace.servicebus.windows.net" (uses managed identity / DefaultAzureCredential).</summary>
    public string? FullyQualifiedNamespace { get; set; }
    public string QueueName { get; set; } = "audit-logs";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ConnectionString) || !string.IsNullOrWhiteSpace(FullyQualifiedNamespace);

    public ServiceBusClient CreateClient() =>
        !string.IsNullOrWhiteSpace(ConnectionString)
            ? new ServiceBusClient(ConnectionString)
            : new ServiceBusClient(FullyQualifiedNamespace, new DefaultAzureCredential());
}
