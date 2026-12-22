using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ShrinkFrame.Application;

namespace ShrinkFrame.Infrastructure.Immich;

/// <summary>
/// Immich API v4.x adapter. Uses cursor/nextCursor pagination and v4 request/response contracts.
/// Key differences from v3:
/// - Search uses cursor-based pagination instead of page-based
/// - Form body parsing is disabled; Content-Type: application/json is required
/// - AssetResponseDto no longer includes 'resized' property
/// </summary>
public sealed class ImmichV4ApiAdapter : IImmichApiAdapter
{
    private readonly HttpClient client;
    private readonly Uri origin;
    private readonly ImmichConnectionOptions options;

    public int MajorVersion => 4;

    public ImmichV4ApiAdapter(Uri origin, bool allowInvalidCertificate, ImmichConnectionOptions options)
    {
        this.origin = origin;
        this.options = options;
        var handler = new HttpClientHandler { AllowAutoRedirect = false };
        if (allowInvalidCertificate)
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds) };
    }

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("api/server/ping", null, cancellationToken);
        if (!document.RootElement.TryGetProperty("res", out var result) || result.ValueKind != JsonValueKind.String)
            throw new ImmichConnectionException("connection.contract.invalid", "Immich ping returned an unexpected response.");
    }

    public async Task<ServerVersionInfo> GetVersionAsync(CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("api/server/version", null, cancellationToken);
        try
        {
            return new ServerVersionInfo(
                document.RootElement.GetProperty("major").GetInt32(),
                document.RootElement.GetProperty("minor").GetInt32(),
                document.RootElement.GetProperty("patch").GetInt32());
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new ImmichConnectionException("connection.contract.invalid", "Immich version returned an unexpected response.", exception);
        }
    }

    public async Task<CurrentApiKeyInfo> GetCurrentApiKeyAsync(string apiKey, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("api/api-keys/me", apiKey, cancellationToken);
        try
        {
            return new CurrentApiKeyInfo(
                document.RootElement.GetProperty("id").GetString() ?? "",
                document.RootElement.GetProperty("name").GetString() ?? "",
                document.RootElement.GetProperty("permissions").EnumerateArray()
                    .Select(x => x.GetString() ?? "").Where(x => x.Length != 0).ToArray());
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException)
        {
            throw new ImmichConnectionException("connection.contract.invalid", "Current API key returned an unexpected response.", exception);
        }
    }

    public async Task<ImmichSearchResult> SearchMetadataAsync(ImmichSearchRequest request, string apiKey, CancellationToken cancellationToken)
    {
        var body = BuildSearchBody(request);
        using var document = await PostJsonAsync("api/search/metadata", body, apiKey, cancellationToken);
        return ParseSearchResult(document.RootElement);
    }

    internal static Dictionary<string, object?> BuildSearchBody(ImmichSearchRequest request)
    {
        if (request.Page > 1 && request.Cursor is null)
            throw new ImmichConnectionException("immich.search.cursor_required", "Immich v4 requires a cursor for pages after the first.");

        var filter = new Dictionary<string, object?>
        {
            ["type"] = new Dictionary<string, object?> { ["eq"] = "VIDEO" },
            ["trashedAt"] = new Dictionary<string, object?> { ["eq"] = null },
        };
        var takenAt = new Dictionary<string, object?>();
        if (request.TakenAfter is not null) takenAt["gte"] = request.TakenAfter;
        if (request.TakenBefore is not null) takenAt["lte"] = request.TakenBefore;
        if (takenAt.Count > 0) filter["takenAt"] = takenAt;
        if (!string.IsNullOrWhiteSpace(request.AlbumId))
            filter["albumIds"] = new Dictionary<string, object?> { ["any"] = new[] { request.AlbumId } };

        var body = new Dictionary<string, object?>
        {
            ["filter"] = filter,
            ["orderBy"] = new Dictionary<string, object?>
            {
                ["field"] = "fileCreatedAt",
                ["direction"] = request.SortOrder,
            },
            ["withExif"] = true,
            ["size"] = request.PageSize,
        };
        if (request.Cursor is not null) body["cursor"] = request.Cursor;
        return body;
    }

    internal static ImmichSearchResult ParseSearchResult(JsonElement root)
    {
        try
        {
            var assets = root.GetProperty("assets");
            var items = assets.GetProperty("items").EnumerateArray()
                .Where(IsVisibleVideo)
                .Select(MapSummary)
                .ToArray();
            // Immich v4 deprecates total and may omit it. Keep the total unknown rather
            // than mistaking the page count for the number of matching assets.
            var total = ReadOptionalInt32(assets, "total");
            string? nextCursor = null;
            if (assets.TryGetProperty("nextCursor", out var nc) && nc.ValueKind == JsonValueKind.String)
                nextCursor = nc.GetString();
            int? nextPage = ImmichVideoBrowser.ReadNullablePage(assets, "nextPage");
            return new ImmichSearchResult(items, total, nextPage, nextCursor);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or JsonException)
        {
            throw new ImmichConnectionException("connection.contract.invalid", "Immich returned an unexpected search response.", exception);
        }
    }

    private static int? ReadOptionalInt32(JsonElement x, string name)
    {
        if (!x.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
    }

    public async Task<IReadOnlyList<ImmichAlbumInfo>> ListAlbumsAsync(string apiKey, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync("api/albums", apiKey, cancellationToken);
        return document.RootElement.EnumerateArray()
            .Select(x => new ImmichAlbumInfo(
                RequiredString(x, "id"),
                RequiredString(x, "albumName"),
                x.GetProperty("assetCount").GetInt32()))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public async Task<ImmichAssetDetail> GetAssetDetailAsync(string assetId, string apiKey, CancellationToken cancellationToken)
    {
        using var asset = await GetJsonAsync($"api/assets/{Uri.EscapeDataString(assetId)}", apiKey, cancellationToken);
        if (!IsVisibleVideo(asset.RootElement))
            throw new ImmichConnectionException("immich.asset.unavailable", "The video is no longer available.");
        var x = asset.RootElement;
        var exif = x.TryGetProperty("exifInfo", out var e) && e.ValueKind == JsonValueKind.Object ? e : default;
        return new ImmichAssetDetail(
            assetId,
            RequiredString(x, "originalFileName"),
            OptionalString(x, "originalMimeType"),
            RequiredDate(x, "fileCreatedAt"),
            RequiredDate(x, "fileModifiedAt"),
            ReadDuration(x),
            OptionalInt(x, "width"),
            OptionalInt(x, "height"),
            ReadFileSize(exif),
            OptionalString(exif, "description"),
            OptionalDouble(exif, "latitude"),
            OptionalDouble(exif, "longitude"));
    }

    public async Task<IReadOnlyList<string>> GetAlbumsForAssetAsync(string assetId, string apiKey, CancellationToken cancellationToken)
    {
        using var albums = await GetJsonAsync($"api/albums?assetId={Uri.EscapeDataString(assetId)}", apiKey, cancellationToken);
        return albums.RootElement.EnumerateArray()
            .Select(a => RequiredString(a, "id"))
            .ToArray();
    }

    public async Task<HttpResponseMessage> OpenThumbnailAsync(string assetId, string apiKey, CancellationToken cancellationToken)
    {
        return await SendAsync(HttpMethod.Get, $"api/assets/{Uri.EscapeDataString(assetId)}/thumbnail", apiKey, cancellationToken);
    }

    public async Task<HttpResponseMessage> OpenOriginalAsync(string assetId, string apiKey, RangeHeaderValueShim? range, CancellationToken cancellationToken)
    {
        RangeHeaderValue? rangeValue = null;
        if (range?.Range is not null && !string.IsNullOrWhiteSpace(range.Range))
        {
            if (!RangeHeaderValue.TryParse(range.Range, out rangeValue) || rangeValue.Ranges.Count != 1)
                throw new ImmichConnectionException("immich.video.range_invalid", "The requested video byte range is invalid.");
        }
        return await SendAsync(HttpMethod.Get, $"api/assets/{Uri.EscapeDataString(assetId)}/original", apiKey, cancellationToken, rangeValue);
    }

    public async Task<ImmichUploadCheckResult> CheckBulkUploadAsync(string clientAttemptId, string sha1Checksum, string apiKey, CancellationToken cancellationToken)
    {
        var body = new { assets = new[] { new { id = clientAttemptId, checksum = sha1Checksum } } };
        using var document = await PostJsonAsync("api/assets/bulk-upload-check", body, apiKey, cancellationToken);
        var result = document.RootElement.GetProperty("results").EnumerateArray()
            .SingleOrDefault(x => string.Equals(x.GetProperty("id").GetString(), clientAttemptId, StringComparison.Ordinal));
        if (result.ValueKind != JsonValueKind.Object)
            throw new ImmichConnectionException("publication.contract.invalid", "Immich did not correlate the upload check response.");
        var assetId = result.TryGetProperty("assetId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        var trashed = result.TryGetProperty("isTrashed", out var value) && value.ValueKind == JsonValueKind.True;
        return new ImmichUploadCheckResult(assetId, trashed);
    }

    public async Task<ImmichUploadResultInfo> UploadAssetAsync(ImmichUploadPayload payload, string apiKey, CancellationToken cancellationToken)
    {
        // v4 requires multipart for upload endpoints (explicitly allowed)
        using var multipart = new MultipartFormDataContent();
        using var file = new StreamContent(payload.Content, 128 * 1024);
        file.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
        multipart.Add(file, "assetData", payload.FileName);
        multipart.Add(new StringContent(payload.FileCreatedAt.ToString("O"), Encoding.UTF8), "fileCreatedAt");
        multipart.Add(new StringContent(payload.FileModifiedAt.ToString("O"), Encoding.UTF8), "fileModifiedAt");
        multipart.Add(new StringContent(payload.FileName, Encoding.UTF8), "filename");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "api/assets"));
        request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = multipart;

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await RequireSuccessAsync(response);
        using var document = await ReadJsonAsync(response, cancellationToken);
        var id = document.RootElement.GetProperty("id").GetString();
        var status = document.RootElement.GetProperty("status").GetString();
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(status))
            throw new ImmichConnectionException("publication.contract.invalid", "Immich returned an invalid upload response.");
        return new ImmichUploadResultInfo(id, status);
    }

    public async Task AddToAlbumAsync(string albumId, string assetId, string apiKey, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(albumId, out _) || !Guid.TryParse(assetId, out _))
            throw new ImmichConnectionException("publication.album.invalid", "An album or asset identifier is invalid.");
        var body = JsonContent.Create(new { ids = new[] { assetId } });
        using var response = await SendAsync(HttpMethod.Put, $"api/albums/{Uri.EscapeDataString(albumId)}/assets", apiKey, cancellationToken, null, body);
        await RequireSuccessAsync(response);
    }

    // --- HTTP helpers ---

    private async Task<JsonDocument> GetJsonAsync(string path, string? apiKey, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, path, apiKey, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ImmichConnectionException("immich.asset.unavailable", "The requested Immich resource is no longer available.");
        await RequireSuccessAsync(response);
        return await ReadJsonAsync(response, cancellationToken);
    }

    private async Task<JsonDocument> PostJsonAsync(string path, object body, string? apiKey, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Post, path, apiKey, cancellationToken, null, JsonContent.Create(body));
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            throw new ImmichConnectionException("connection.version_mismatch", "Immich rejected the documented v4 request contract. Retest the connection.");
        await RequireSuccessAsync(response);
        return await ReadJsonAsync(response, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? apiKey,
        CancellationToken cancellationToken, RangeHeaderValue? range = null, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(origin, path));
        var accept = method == HttpMethod.Get && path.EndsWith("thumbnail", StringComparison.Ordinal) ? "image/*"
            : method == HttpMethod.Get && path.EndsWith("original", StringComparison.Ordinal) ? "video/*"
            : "application/json";
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (apiKey is not null) request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        request.Headers.Range = range;
        request.Content = content;
        // v4: explicitly set Content-Type for JSON bodies (form body parsing is disabled)
        if (content is JsonContent && request.Content is not null)
        {
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ImmichConnectionException("connection.timeout", "The Immich request timed out.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new ImmichConnectionException("connection.unreachable", "The Immich server could not be reached.", exception);
        }
    }

    private static async Task RequireSuccessAsync(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new ImmichConnectionException("connection.api_key.rejected", "Immich rejected the saved API key.");
        if (!response.IsSuccessStatusCode)
            throw new ImmichConnectionException("immich.http_error", $"Immich returned HTTP {(int)response.StatusCode}.");
        await Task.CompletedTask;
    }

    private async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > options.MaximumResponseBytes)
            throw new ImmichConnectionException("connection.response_too_large", "Immich returned an unexpectedly large response.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var limited = new LimitedReadStream(stream, options.MaximumResponseBytes);
        try { return await JsonDocument.ParseAsync(limited, cancellationToken: cancellationToken); }
        catch (JsonException exception)
        {
            throw new ImmichConnectionException("connection.contract.invalid", "Immich returned an unexpected response.", exception);
        }
    }

    // --- JSON mapping helpers ---

    private static bool IsVisibleVideo(JsonElement x) => OptionalString(x, "type") == "VIDEO"
        && (!x.TryGetProperty("isTrashed", out var trashed) || trashed.ValueKind != JsonValueKind.True);

    private static ImmichAssetSummary MapSummary(JsonElement x) => new(
        RequiredString(x, "id"),
        RequiredString(x, "originalFileName"),
        OptionalString(x, "originalMimeType"),
        RequiredDate(x, "fileCreatedAt"),
        ReadDuration(x),
        OptionalInt(x, "width"),
        OptionalInt(x, "height"),
        x.TryGetProperty("exifInfo", out var exif) ? ReadFileSize(exif) : null);

    private static string RequiredString(JsonElement x, string name) => x.GetProperty(name).GetString()
        ?? throw new JsonException($"{name} is missing.");

    private static string? OptionalString(JsonElement x, string name) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int? OptionalInt(JsonElement x, string name) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32() : null;

    private static double? OptionalDouble(JsonElement x, string name) =>
        x.ValueKind == JsonValueKind.Object && x.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble() : null;

    private static long? ReadFileSize(JsonElement x) =>
        x.ValueKind == JsonValueKind.Object
        && x.TryGetProperty("fileSizeInByte", out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var bytes) && bytes >= 0 ? bytes : null;

    private static DateTimeOffset RequiredDate(JsonElement x, string name) => x.GetProperty(name).GetDateTimeOffset();

    private static TimeSpan? ReadDuration(JsonElement x) =>
        x.TryGetProperty("duration", out var value) && value.ValueKind == JsonValueKind.Number
            ? TimeSpan.FromMilliseconds(value.GetDouble()) : null;

    public void Dispose() => client.Dispose();
}
