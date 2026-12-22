namespace ShrinkFrame.Infrastructure.Immich;

/// <summary>
/// Parses the detected Immich version string (e.g. "3.1.0", "4.0.0") to extract the major version.
/// </summary>
public static class ImmichVersionParser
{
    public static int? ParseMajorVersion(string? detectedVersion)
    {
        if (string.IsNullOrWhiteSpace(detectedVersion)) return null;
        var parts = detectedVersion.Split('.');
        if (parts.Length == 0) return null;
        return int.TryParse(parts[0], out var major) ? major : null;
    }
}
