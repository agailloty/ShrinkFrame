using System.Net;
using ShrinkFrame.Application;
using ShrinkFrame.Domain;

namespace ShrinkFrame.Infrastructure.Immich;

/// <summary>
/// Abstraction over Immich API versions. Implementations exist for v3.x and v4.x.
/// The adapter is selected at connection test time based on the detected server version.
/// </summary>
public interface IImmichApiAdapter : IDisposable
{
    /// <summary>Immich major version this adapter targets (3 or 4).</summary>
    int MajorVersion { get; }

    Task PingAsync(CancellationToken cancellationToken);
    Task<ServerVersionInfo> GetVersionAsync(CancellationToken cancellationToken);
    Task<CurrentApiKeyInfo> GetCurrentApiKeyAsync(string apiKey, CancellationToken cancellationToken);

    Task<ImmichSearchResult> SearchMetadataAsync(ImmichSearchRequest request, string apiKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<ImmichAlbumInfo>> ListAlbumsAsync(string apiKey, CancellationToken cancellationToken);
    Task<ImmichAssetDetail> GetAssetDetailAsync(string assetId, string apiKey, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> GetAlbumsForAssetAsync(string assetId, string apiKey, CancellationToken cancellationToken);

    Task<HttpResponseMessage> OpenThumbnailAsync(string assetId, string apiKey, CancellationToken cancellationToken);
    Task<HttpResponseMessage> OpenOriginalAsync(string assetId, string apiKey, RangeHeaderValueShim? range, CancellationToken cancellationToken);

    Task<ImmichUploadCheckResult> CheckBulkUploadAsync(string clientAttemptId, string sha1Checksum, string apiKey, CancellationToken cancellationToken);
    Task<ImmichUploadResultInfo> UploadAssetAsync(ImmichUploadPayload payload, string apiKey, CancellationToken cancellationToken);
    Task AddToAlbumAsync(string albumId, string assetId, string apiKey, CancellationToken cancellationToken);
}

/// <summary>Simplified range header carrier to avoid leaking HTTP types across the adapter boundary.</summary>
public sealed record RangeHeaderValueShim(string? Range);

public sealed record ServerVersionInfo(int Major, int Minor, int Patch);

public sealed record CurrentApiKeyInfo(string Id, string Name, IReadOnlyList<string> Permissions);

public sealed record ImmichSearchRequest(
    int Page,
    int PageSize,
    string? TakenAfter,
    string? TakenBefore,
    string? AlbumId,
    string SortOrder, // "asc" or "desc"
    string? Cursor = null
);

public sealed record ImmichSearchResult(
    IReadOnlyList<ImmichAssetSummary> Items,
    int? Total,
    int? NextPage,      // v3: numeric page
    string? NextCursor  // v4: opaque cursor
);

public sealed record ImmichAssetSummary(
    string Id,
    string OriginalFileName,
    string? OriginalMimeType,
    DateTimeOffset FileCreatedAt,
    TimeSpan? Duration,
    int? Width,
    int? Height,
    long? SizeBytes
);

public sealed record ImmichAlbumInfo(string Id, string Name, int AssetCount);

public sealed record ImmichAssetDetail(
    string Id,
    string OriginalFileName,
    string? OriginalMimeType,
    DateTimeOffset FileCreatedAt,
    DateTimeOffset FileModifiedAt,
    TimeSpan? Duration,
    int? Width,
    int? Height,
    long? SizeBytes,
    string? Description,
    double? Latitude,
    double? Longitude
);

public sealed record ImmichUploadCheckResult(string? AssetId, bool IsTrashed);

public sealed record ImmichUploadResultInfo(string Id, string Status);

public sealed record ImmichUploadPayload(
    Stream Content,
    string FileName,
    DateTimeOffset FileCreatedAt,
    DateTimeOffset FileModifiedAt
);
