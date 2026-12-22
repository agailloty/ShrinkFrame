using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ShrinkFrame.Application;

namespace ShrinkFrame.Infrastructure.Media;

// Probes an image with `identify -verbose` (ImageMagick). The verbose report is parsed into
// scalar fields plus the full property/profile inventory so validation can prove that
// metadata survived the conversion.
public sealed class MagickImageProbe(MediaToolOptions options) : IImageProbe
{
    private const int MaximumRawOutputChars = 262_144;

    public async Task<ImageProbeResult> ProbeAsync(string inputPath, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(inputPath)) throw new ArgumentException("Probe path must be absolute and server-generated.", nameof(inputPath));
        options.Validate();
        using var process = MediaProcess.Start(options.IdentifyPath, ["-verbose", inputPath]);
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var tail = new BoundedLineTail(options.DiagnosticTailLines);
        var stderr = ReadLinesAsync(process.StandardError, tail);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            MediaProcess.KillTree(process);
            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(stdout, stderr);
            throw;
        }
        var verbose = await stdout;
        await stderr;
        if (process.ExitCode != 0) throw new MediaProcessException("identify", process.ExitCode, tail.ToString());
        return Map(verbose);
    }

    public static ImageProbeResult Map(string verbose)
    {
        string? format = null;
        int width = 0, height = 0;
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        var profiles = new List<string>();
        foreach (var rawLine in verbose.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var formatMatch = Regex.Match(line, @"^\s*Format:\s+(\S+)");
            if (formatMatch.Success) { format = formatMatch.Groups[1].Value; continue; }
            var geometryMatch = Regex.Match(line, @"^\s*Geometry:\s+(\d+)x(\d+)");
            if (geometryMatch.Success)
            {
                width = int.Parse(geometryMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                height = int.Parse(geometryMatch.Groups[2].Value, CultureInfo.InvariantCulture);
                continue;
            }
            var profileMatch = Regex.Match(line, @"^\s*Profile-([A-Za-z0-9]+):\s*\d+\s*bytes");
            if (profileMatch.Success) { profiles.Add(profileMatch.Groups[1].Value.ToLowerInvariant()); continue; }
            var propertyMatch = Regex.Match(line, @"^\s+([A-Za-z0-9:_-]+):\s*(.*)$");
            if (propertyMatch.Success && propertyMatch.Groups[1].Value.Contains(':', StringComparison.Ordinal))
                properties[propertyMatch.Groups[1].Value] = propertyMatch.Groups[2].Value.Trim();
        }
        if (string.IsNullOrWhiteSpace(format) || width <= 0 || height <= 0)
            throw new InvalidDataException("identify did not report a usable image format and geometry.");
        var capture = CaptureTime(properties);
        var (latitude, longitude) = Location(properties);
        var orientation = Orientation(properties);
        var raw = verbose.Length <= MaximumRawOutputChars ? verbose : verbose[..MaximumRawOutputChars];
        return new(format, width, height, orientation, capture, latitude, longitude, properties, profiles, raw);
    }

    private static int Orientation(Dictionary<string, string> properties)
    {
        if (properties.TryGetValue("exif:Orientation", out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            return value is >= 1 and <= 8 ? value : 1;
        return 1;
    }

    private static DateTimeOffset? CaptureTime(Dictionary<string, string> properties)
    {
        foreach (var key in new[] { "exif:DateTimeOriginal", "exif:CreateDate", "exif:DateTimeDigitized" })
            if (properties.TryGetValue(key, out var text) &&
                DateTime.TryParseExact(text.Trim(), "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out var value))
                return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.Zero);
        return null;
    }

    private static (double? Latitude, double? Longitude) Location(Dictionary<string, string> properties)
    {
        var latitude = Coordinate(properties, "exif:GPSLatitude", "exif:GPSLatitudeRef", 90);
        var longitude = Coordinate(properties, "exif:GPSLongitude", "exif:GPSLongitudeRef", 180);
        return (latitude, longitude);
    }

    private static double? Coordinate(Dictionary<string, string> properties, string valueKey, string refKey, double max)
    {
        if (!properties.TryGetValue(valueKey, out var text)) return null;
        try
        {
            var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            double degrees = 0;
            for (var i = 0; i < parts.Length && i < 3; i++)
            {
                var component = parts[i];
                var slash = component.IndexOf('/');
                if (!double.TryParse(slash > 0 ? component[..slash] : component, NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator))
                    return null;
                var denominator = slash > 0 && double.TryParse(component[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d != 0 ? d : 1d;
                degrees += numerator / denominator / Math.Pow(60, i);
            }
            if (properties.TryGetValue(refKey, out var reference) &&
                (reference.StartsWith('S') || reference.StartsWith('W'))) degrees = -degrees;
            return Math.Abs(degrees) <= max ? degrees : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task ReadLinesAsync(StreamReader reader, BoundedLineTail tail)
    {
        while (await reader.ReadLineAsync() is { } line) tail.Add(line);
    }
}
