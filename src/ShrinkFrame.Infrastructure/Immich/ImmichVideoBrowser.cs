using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using ShrinkFrame.Application;
using ShrinkFrame.Domain;

namespace ShrinkFrame.Infrastructure.Immich;

public sealed class ImmichVideoBrowser(IImmichConnectionRepository connections,
    IImmichBrowserSelectionRepository selections, IDataProtectionProvider protectionProvider,
    ImmichConnectionOptions options) : IImmichVideoBrowser
{
    private const int PageSize = 50;
    private const int MaximumThumbnailBytes = 5 * 1024 * 1024;
    private readonly IDataProtector protector = protectionProvider.CreateProtector("ShrinkFrame.Immich.ApiKey.v1");

    public async Task<ImmichVideoPage> SearchAsync(ImmichVideoSearch search, CancellationToken cancellationToken = default)
    {
        if (search.Page < 1) throw new ImmichConnectionException("immich.search.page_invalid", "Page must be at least one.");
        if (search.Page > int.MaxValue / PageSize) throw new ImmichConnectionException("immich.search.page_invalid", "Page is too large.");
        if (search.TakenAfter > search.TakenBefore) throw new ImmichConnectionException("immich.search.period_invalid", "Taken after must precede taken before.");
        return await WithAdapterAsync(search.ConnectionId, async (adapter, apiKey) =>
        {
            if (search.Sort is ImmichVideoSort.SizeLargest or ImmichVideoSort.SizeSmallest)
            {
                // Size sorting requires walking all pages before sorting locally.
                var all = new List<ImmichVideoSummary>();
                int? nextPage = 1;
                string? nextCursor = null;
                var seenCursors = new HashSet<string>(StringComparer.Ordinal);
                while (true)
                {
                    var requestPage = nextPage ?? 1;
                    var innerSortOrder = search.Sort == ImmichVideoSort.TakenOldest ? "asc" : "desc";
                    var apiRequest = new ImmichSearchRequest(requestPage, PageSize,
                        search.TakenAfter?.ToString("O"), search.TakenBefore?.ToString("O"),
                        search.AlbumId, innerSortOrder, nextCursor);
                    var result = await adapter.SearchMetadataAsync(apiRequest, apiKey, cancellationToken);
                    all.AddRange(result.Items.Select(MapSummary));
                    if (result.NextCursor is not null)
                    {
                        if (!seenCursors.Add(result.NextCursor))
                            throw new ImmichConnectionException("connection.version_mismatch", "Immich returned a repeated pagination cursor. Retest the connection.");
                        nextCursor = result.NextCursor;
                        nextPage = null;
                        continue;
                    }

                    nextCursor = null;
                    if (result.NextPage is int followingPage)
                    {
                        if (followingPage <= requestPage)
                            throw new ImmichConnectionException("connection.version_mismatch", "Immich returned an invalid next page value. Retest the connection.");
                        nextPage = followingPage;
                        continue;
                    }
                    break;
                }

                var sorted = SortBySize(all, search.Sort == ImmichVideoSort.SizeLargest);
                var items = sorted.Skip((search.Page - 1) * PageSize).Take(PageSize).ToArray();
                int? localNextPage = search.Page * PageSize < sorted.Count ? search.Page + 1 : null;
                return new ImmichVideoPage(items, search.Page, PageSize, sorted.Count, localNextPage, false);
            }

            var sortOrder = search.Sort == ImmichVideoSort.TakenOldest ? "asc" : "desc";
            var apiRequestSingle = new ImmichSearchRequest(search.Page, PageSize,
                search.TakenAfter?.ToString("O"), search.TakenBefore?.ToString("O"),
                search.AlbumId, sortOrder, search.Cursor);
            var resultSingle = await adapter.SearchMetadataAsync(apiRequestSingle, apiKey, cancellationToken);
            var mapped = resultSingle.Items.Select(MapSummary).ToArray();
            var refined = search.PageMinimumBytes is not null || search.PageMaximumBytes is not null;
            if (refined)
                mapped = mapped.Where(x => x.SizeBytes is not null
                    && (search.PageMinimumBytes is null || x.SizeBytes >= search.PageMinimumBytes)
                    && (search.PageMaximumBytes is null || x.SizeBytes <= search.PageMaximumBytes)).ToArray();
            return new ImmichVideoPage(mapped, search.Page, PageSize, resultSingle.Total, resultSingle.NextPage, refined, resultSingle.NextCursor);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<ImmichAlbum>> ListAlbumsAsync(ConnectionId connectionId, CancellationToken cancellationToken = default)
        => WithAdapterAsync<IReadOnlyList<ImmichAlbum>>(connectionId, async (adapter, apiKey) =>
        {
            var albums = await adapter.ListAlbumsAsync(apiKey, cancellationToken);
            return albums.Select(a => new ImmichAlbum(a.Id, a.Name, a.AssetCount)).ToArray();
        }, cancellationToken);

    public Task<ImmichVideoDetail> GetDetailAsync(ConnectionId connectionId, string assetId, CancellationToken cancellationToken = default)
        => WithAdapterAsync(connectionId, async (adapter, apiKey) =>
        {
            ValidateAssetId(assetId);
            var detail = await adapter.GetAssetDetailAsync(assetId, apiKey, cancellationToken);
            var albumIds = await adapter.GetAlbumsForAssetAsync(assetId, apiKey, cancellationToken);
            return new ImmichVideoDetail(assetId, detail.OriginalFileName, detail.OriginalMimeType,
                detail.FileCreatedAt, detail.FileModifiedAt, detail.Duration,
                detail.Width, detail.Height, detail.SizeBytes, detail.Description,
                detail.Latitude, detail.Longitude, albumIds);
        }, cancellationToken);

    public Task<ImmichThumbnail> OpenThumbnailAsync(ConnectionId connectionId, string assetId, CancellationToken cancellationToken = default)
        => WithAdapterAsync(connectionId, async (adapter, apiKey) =>
        {
            ValidateAssetId(assetId);
            var response = await adapter.OpenThumbnailAsync(assetId, apiKey, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                response.Dispose();
                throw new ImmichConnectionException("immich.asset.unavailable", "The video is no longer available.");
            }
            await RequireSuccessAsync(response);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type is not ("image/jpeg" or "image/png" or "image/webp" or "image/avif"))
            {
                response.Dispose();
                throw new ImmichConnectionException("immich.thumbnail.content_type", "Immich returned an unsupported thumbnail content type.");
            }
            if (response.Content.Headers.ContentLength > MaximumThumbnailBytes)
            {
                response.Dispose();
                throw new ImmichConnectionException("immich.thumbnail.too_large", "The thumbnail exceeds the response limit.");
            }
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            while (true)
            {
                var count = await source.ReadAsync(chunk, cancellationToken);
                if (count == 0) break;
                if (buffer.Length + count > MaximumThumbnailBytes)
                {
                    response.Dispose();
                    throw new ImmichConnectionException("immich.thumbnail.too_large", "The thumbnail exceeds the response limit.");
                }
                await buffer.WriteAsync(chunk.AsMemory(0, count), cancellationToken);
            }
            buffer.Position = 0;
            response.Dispose();
            return new ImmichThumbnail(buffer, type, buffer.Length);
        }, cancellationToken);

    public async Task<ImmichVideoContent> OpenVideoAsync(ConnectionId connectionId, string assetId,
        string? rangeHeader, CancellationToken cancellationToken = default)
    {
        ValidateAssetId(assetId);
        var stored = await RequireConnectionAsync(connectionId, cancellationToken);
        byte[]? keyBytes = null;
        IImmichApiAdapter? adapter = null;
        HttpResponseMessage? response = null;
        try
        {
            keyBytes = protector.Unprotect(stored.ApiKeyEnvelope!.Payload);
            var apiKey = Encoding.UTF8.GetString(keyBytes);
            var majorVersion = ImmichVersionParser.ParseMajorVersion(stored.Connection.DetectedVersion) ?? 3;
            adapter = ImmichApiAdapterFactory.Create(majorVersion, stored.Connection.BaseUrl,
                stored.Connection.AllowInvalidCertificate, options);
            var rangeShim = string.IsNullOrWhiteSpace(rangeHeader) ? null : new RangeHeaderValueShim(rangeHeader);
            response = await adapter.OpenOriginalAsync(assetId, apiKey, rangeShim, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new ImmichConnectionException("immich.asset.unavailable", "The video is no longer available.");
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                throw new ImmichConnectionException("immich.video.range_unsatisfiable", "The requested video byte range is unavailable.");
            await RequireSuccessAsync(response);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type is null || (!type.StartsWith("video/", StringComparison.OrdinalIgnoreCase)
                && type != "application/octet-stream"))
                throw new ImmichConnectionException("immich.video.content_type", "Immich returned an unsupported video content type.");
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var lifetime = new AdapterStreamLifetime(response, adapter);
            response = null;
            adapter = null;
            return new ImmichVideoContent(stream, type, lifetime.Response.Content.Headers.ContentLength,
                lifetime.Response.Content.Headers.ContentRange?.ToString(),
                lifetime.Response.StatusCode == HttpStatusCode.PartialContent, lifetime);
        }
        catch (CryptographicException exception)
        {
            throw new ImmichConnectionException("connection.api_key.unavailable", "The saved API key cannot be decrypted.", exception);
        }
        finally
        {
            response?.Dispose();
            adapter?.Dispose();
            if (keyBytes is not null) CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    public async Task<IReadOnlySet<string>> GetSelectionAsync(ConnectionId connectionId, CancellationToken cancellationToken = default)
    {
        await RequireConnectionAsync(connectionId, cancellationToken);
        return await selections.ListAsync(connectionId, cancellationToken);
    }

    public async Task SetSelectedAsync(ConnectionId connectionId, IEnumerable<string> assetIds, bool selected, CancellationToken cancellationToken = default)
    {
        await RequireConnectionAsync(connectionId, cancellationToken);
        var ids = assetIds.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var id in ids) ValidateAssetId(id);
        if (selected) await selections.AddAsync(connectionId, ids, cancellationToken);
        else await selections.RemoveAsync(connectionId, ids, cancellationToken);
    }

    public async Task ClearSelectionAsync(ConnectionId connectionId, CancellationToken cancellationToken = default)
    {
        await RequireConnectionAsync(connectionId, cancellationToken);
        await selections.ClearAsync(connectionId, cancellationToken);
    }

    private async Task<T> WithAdapterAsync<T>(ConnectionId id, Func<IImmichApiAdapter, string, Task<T>> action, CancellationToken cancellationToken)
    {
        var stored = await RequireConnectionAsync(id, cancellationToken);
        byte[]? keyBytes = null;
        IImmichApiAdapter? adapter = null;
        try
        {
            keyBytes = protector.Unprotect(stored.ApiKeyEnvelope!.Payload);
            var apiKey = Encoding.UTF8.GetString(keyBytes);
            var majorVersion = ImmichVersionParser.ParseMajorVersion(stored.Connection.DetectedVersion) ?? 3;
            adapter = ImmichApiAdapterFactory.Create(majorVersion, stored.Connection.BaseUrl,
                stored.Connection.AllowInvalidCertificate, options);
            return await action(adapter, apiKey);
        }
        catch (CryptographicException exception)
        {
            throw new ImmichConnectionException("connection.api_key.unavailable", "The saved API key cannot be decrypted.", exception);
        }
        finally
        {
            adapter?.Dispose();
            if (keyBytes is not null) CryptographicOperations.ZeroMemory(keyBytes);
        }
    }

    private async Task<StoredImmichConnection> RequireConnectionAsync(ConnectionId id, CancellationToken cancellationToken)
    {
        var stored = await connections.GetAsync(id, cancellationToken)
            ?? throw new ImmichConnectionException("connection.deleted", "The Immich connection was deleted. Choose another connection.");
        if (!stored.Connection.Enabled) throw new ImmichConnectionException("connection.disabled", "The Immich connection was disabled. Choose another connection.");
        if (stored.Connection.Compatibility != CompatibilityResult.Compatible)
            throw new ImmichConnectionException("connection.version_mismatch", "Retest this connection with a supported Immich server (v3 or v4) before browsing.");
        if (stored.ApiKeyEnvelope is null) throw new ImmichConnectionException("connection.api_key.required", "This connection has no saved API key.");
        return stored;
    }

    internal static IReadOnlyList<ImmichVideoSummary> SortBySize(IEnumerable<ImmichVideoSummary> items, bool descending)
        => (descending
                ? items.OrderByDescending(x => x.SizeBytes.HasValue).ThenByDescending(x => x.SizeBytes)
                : items.OrderByDescending(x => x.SizeBytes.HasValue).ThenBy(x => x.SizeBytes))
            .ThenBy(x => x.AssetId, StringComparer.Ordinal).ToArray();

    private static ImmichVideoSummary MapSummary(ImmichAssetSummary x) => new(
        x.Id, x.OriginalFileName, x.OriginalMimeType, x.FileCreatedAt, x.Duration,
        x.Width, x.Height, x.SizeBytes);

    private static void ValidateAssetId(string id)
    {
        if (!Guid.TryParse(id, out _)) throw new ImmichConnectionException("immich.asset_id.invalid", "The asset identifier is invalid.");
    }

    private static async Task RequireSuccessAsync(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ImmichConnectionException("connection.api_key.rejected", "Immich rejected the saved API key.");
        if (!response.IsSuccessStatusCode)
            throw new ImmichConnectionException("immich.http_error", $"Immich returned HTTP {(int)response.StatusCode}.");
        await Task.CompletedTask;
    }

    internal static int? ReadNullablePage(System.Text.Json.JsonElement x, string name)
    {
        if (!x.TryGetProperty(name, out var value) || value.ValueKind == System.Text.Json.JsonValueKind.Null) return null;
        if (value.ValueKind == System.Text.Json.JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == System.Text.Json.JsonValueKind.String && int.TryParse(value.GetString(), out number)) return number;
        return null;
    }

    private sealed class AdapterStreamLifetime(HttpResponseMessage response, IImmichApiAdapter adapter) : IAsyncDisposable
    {
        public HttpResponseMessage Response { get; } = response;
        public ValueTask DisposeAsync()
        {
            Response.Dispose();
            adapter.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
