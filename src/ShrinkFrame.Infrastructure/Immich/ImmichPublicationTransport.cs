using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using ShrinkFrame.Application;
using ShrinkFrame.Domain;

namespace ShrinkFrame.Infrastructure.Immich;

public sealed class ImmichPublicationTransport(IImmichConnectionRepository connections,
    IDataProtectionProvider protectionProvider, ImmichConnectionOptions options) : IImmichPublicationTransport
{
    private readonly IDataProtector protector = protectionProvider.CreateProtector("ShrinkFrame.Immich.ApiKey.v1");

    public Task<ImmichUploadCheck> CheckExistingAsync(ConnectionId connectionId, string clientAttemptId,
        string sha1Checksum, CancellationToken cancellationToken = default)
        => WithAdapterAsync(connectionId, async (adapter, apiKey) =>
        {
            var result = await adapter.CheckBulkUploadAsync(clientAttemptId, sha1Checksum, apiKey, cancellationToken);
            return new ImmichUploadCheck(result.AssetId, result.IsTrashed);
        }, cancellationToken);

    public Task<ImmichUploadResult> UploadAsync(ConnectionId connectionId, ImmichUploadRequest request,
        CancellationToken cancellationToken = default)
        => WithAdapterAsync(connectionId, async (adapter, apiKey) =>
        {
            await using var stream = await request.OpenContent(cancellationToken);
            var payload = new ImmichUploadPayload(stream, request.FileName,
                request.FileCreatedAt, request.FileModifiedAt);
            var result = await adapter.UploadAssetAsync(payload, apiKey, cancellationToken);
            return new ImmichUploadResult(result.Id, result.Status);
        }, cancellationToken);

    public Task AddToAlbumAsync(ConnectionId connectionId, string albumId, string assetId,
        CancellationToken cancellationToken = default)
        => WithAdapterAsync(connectionId, async (adapter, apiKey) =>
        {
            await adapter.AddToAlbumAsync(albumId, assetId, apiKey, cancellationToken);
            return true;
        }, cancellationToken);

    private async Task<T> WithAdapterAsync<T>(ConnectionId id, Func<IImmichApiAdapter, string, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        var stored = await connections.GetAsync(id, cancellationToken)
            ?? throw new ImmichPublicationTransportException("publication.connection.missing", "The Immich connection no longer exists.");
        var permissions = (stored.Connection.LastTestPermissions ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!stored.Connection.Enabled || stored.Connection.Compatibility != CompatibilityResult.Compatible || stored.ApiKeyEnvelope is null
            || !permissions.Contains("asset.upload", StringComparer.Ordinal) || !permissions.Contains("albumAsset.create", StringComparer.Ordinal))
            throw new ImmichPublicationTransportException("publication.connection.unavailable", "The Immich connection is not publish-capable.");
        byte[]? key = null;
        IImmichApiAdapter? adapter = null;
        try
        {
            key = protector.Unprotect(stored.ApiKeyEnvelope.Payload);
            var apiKey = Encoding.UTF8.GetString(key);
            var majorVersion = ImmichVersionParser.ParseMajorVersion(stored.Connection.DetectedVersion) ?? 3;
            adapter = ImmichApiAdapterFactory.Create(majorVersion, stored.Connection.BaseUrl,
                stored.Connection.AllowInvalidCertificate, options);
            return await operation(adapter, apiKey);
        }
        catch (CryptographicException exception)
        {
            throw new ImmichPublicationTransportException("connection.api_key.unavailable", "The saved API key cannot be decrypted.", false, exception);
        }
        finally
        {
            adapter?.Dispose();
            if (key is not null) CryptographicOperations.ZeroMemory(key);
        }
    }
}
