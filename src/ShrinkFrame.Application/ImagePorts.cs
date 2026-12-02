using ShrinkFrame.Domain;

namespace ShrinkFrame.Application;

public sealed record ImageProbeResult(
    string Format, int Width, int Height, int Orientation, DateTimeOffset? CaptureTime,
    double? Latitude, double? Longitude,
    IReadOnlyDictionary<string, string> Properties,
    IReadOnlyList<string> Profiles, string RawOutput)
{
    public int EffectiveRotation => Orientation switch
    {
        3 => 180,
        6 => 90,
        8 => 270,
        _ => 0,
    };
}

public sealed record ImageProcessingRequest(
    string InputPath, string PartialOutputPath, int InputWidth, int InputHeight,
    string InputFormat, ImageProcessingOptions Options, string OutputFileName);

public interface IImageProbe
{
    Task<ImageProbeResult> ProbeAsync(string inputPath, CancellationToken cancellationToken = default);
}

public interface IImageProcessor
{
    Task<MediaProcessResult> ProcessAsync(ImageProcessingRequest request, CancellationToken cancellationToken = default);
}
