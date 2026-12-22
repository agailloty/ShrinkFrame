using System.Text.Json;
using ShrinkFrame.Application;
using ShrinkFrame.Infrastructure.Immich;

namespace ShrinkFrame.Infrastructure.Tests;

[TestClass]
public sealed class ImmichVideoBrowserTests
{
    [DataRow("{\"nextPage\":2}", 2)]
    [DataRow("{\"nextPage\":\"3\"}", 3)]
    [DataRow("{\"nextPage\":null}", null)]
    [TestMethod]
    public void NextPageAcceptsImmichNumberAndStringRepresentations(string json, int? expected)
    {
        using var document = JsonDocument.Parse(json);
        Assert.AreEqual(expected, ImmichVideoBrowser.ReadNullablePage(document.RootElement, "nextPage"));
    }

    [TestMethod]
    public void SizeSortIsGlobalAndPlacesUnknownSizesLast()
    {
        var items = new[] { Video("b", 10), Video("unknown", null), Video("a", 20) };

        CollectionAssert.AreEqual(new[] { "a", "b", "unknown" },
            ImmichVideoBrowser.SortBySize(items, descending: true).Select(x => x.AssetId).ToArray());
        CollectionAssert.AreEqual(new[] { "b", "a", "unknown" },
            ImmichVideoBrowser.SortBySize(items, descending: false).Select(x => x.AssetId).ToArray());
    }

    [TestMethod]
    public void V4SearchResponseWithoutTotalKeepsTotalUnknown()
    {
        using var document = JsonDocument.Parse("{\"assets\":{\"count\":0,\"items\":[],\"nextCursor\":\"opaque\"}}");

        var result = ImmichV4ApiAdapter.ParseSearchResult(document.RootElement);

        Assert.IsNull(result.Total);
        Assert.AreEqual("opaque", result.NextCursor);
        Assert.IsNull(result.NextPage);
    }

    [TestMethod]
    public void V4SearchRequestUsesStructuredFiltersAndOpaqueCursor()
    {
        var request = new ImmichSearchRequest(2, 50, "2026-01-01T00:00:00.0000000+00:00",
            "2026-01-31T23:59:59.9999999+00:00", "album-id", "desc", "opaque-cursor");

        var body = ImmichV4ApiAdapter.BuildSearchBody(request);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(body));
        var root = document.RootElement;
        var filter = root.GetProperty("filter");

        Assert.IsFalse(root.TryGetProperty("type", out _));
        Assert.IsFalse(root.TryGetProperty("order", out _));
        Assert.IsFalse(root.TryGetProperty("page", out _));
        Assert.IsFalse(root.TryGetProperty("withDeleted", out _));
        Assert.AreEqual("VIDEO", filter.GetProperty("type").GetProperty("eq").GetString());
        Assert.AreEqual(JsonValueKind.Null, filter.GetProperty("trashedAt").GetProperty("eq").ValueKind);
        Assert.AreEqual("2026-01-01T00:00:00.0000000+00:00", filter.GetProperty("takenAt").GetProperty("gte").GetString());
        Assert.AreEqual("album-id", filter.GetProperty("albumIds").GetProperty("any")[0].GetString());
        Assert.AreEqual("fileCreatedAt", root.GetProperty("orderBy").GetProperty("field").GetString());
        Assert.AreEqual("desc", root.GetProperty("orderBy").GetProperty("direction").GetString());
        Assert.AreEqual("opaque-cursor", root.GetProperty("cursor").GetString());
    }

    [TestMethod]
    public void V4SearchRequestRequiresCursorAfterFirstPage()
    {
        var request = new ImmichSearchRequest(2, 50, null, null, null, "desc");

        var exception = Assert.ThrowsExactly<ImmichConnectionException>(
            () => ImmichV4ApiAdapter.BuildSearchBody(request));

        Assert.AreEqual("immich.search.cursor_required", exception.Code);
    }

    [TestMethod]
    public void V4SearchResponseContractErrorsHaveStableErrorCode()
    {
        using var document = JsonDocument.Parse("{\"assets\":{}}");

        var exception = Assert.ThrowsExactly<ImmichConnectionException>(
            () => ImmichV4ApiAdapter.ParseSearchResult(document.RootElement));

        Assert.AreEqual("connection.contract.invalid", exception.Code);
    }

    private static ImmichVideoSummary Video(string id, long? size) => new(id, $"{id}.mp4", "video/mp4",
        DateTimeOffset.UnixEpoch, null, null, null, size);
}
