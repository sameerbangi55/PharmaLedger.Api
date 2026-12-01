using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Options;
using PharmaLedger.Api.Infrastructure;

namespace PharmaLedger.Api.Services;

public sealed record StoredBlob(string BlobName, string Sha256, long SizeBytes);

/// <summary>Stores regulatory documents (licences, CoAs, invoices, e-way bills...) in Azure Blob Storage.</summary>
public sealed class DocumentStorage
{
    private readonly BlobContainerClient _container;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;

    public DocumentStorage(BlobServiceClient blobService, IOptions<AzureOptions> options)
        => _container = blobService.GetBlobContainerClient(options.Value.Blob.DocumentsContainer);

    private async Task EnsureContainerAsync(CancellationToken ct)
    {
        if (_ready) return;
        await _gate.WaitAsync(ct);
        try
        {
            if (_ready) return;
            await _container.CreateIfNotExistsAsync(cancellationToken: ct);
            _ready = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<StoredBlob> UploadAsync(Stream content, string folder, string fileName, string contentType, CancellationToken ct)
    {
        await EnsureContainerAsync(ct);

        // Buffered so we can hash before upload (upload size is capped by the controller).
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, ct);
        buffer.Position = 0;
        var hash = Convert.ToHexString(SHA256.HashData(buffer)).ToLowerInvariant();
        buffer.Position = 0;

        var safeName = Regex.Replace(Path.GetFileName(fileName), @"[^A-Za-z0-9._-]", "_");
        var now = DateTime.UtcNow;
        var blobName = $"{folder}/{now:yyyy}/{now:MM}/{Guid.NewGuid():N}-{safeName}";

        var blob = _container.GetBlobClient(blobName);
        await blob.UploadAsync(buffer, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
            Metadata = new Dictionary<string, string> { ["sha256"] = hash },
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All } // never overwrite
        }, ct);

        return new StoredBlob(blobName, hash, buffer.Length);
    }

    public async Task<Stream> OpenReadAsync(string blobName, CancellationToken ct)
    {
        await EnsureContainerAsync(ct);
        return await _container.GetBlobClient(blobName).OpenReadAsync(new BlobOpenReadOptions(false), ct);
    }
}
