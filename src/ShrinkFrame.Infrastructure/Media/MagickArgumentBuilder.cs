using System.Globalization;
using ShrinkFrame.Application;
using ShrinkFrame.Domain;

namespace ShrinkFrame.Infrastructure.Media;

// Builds arguments for the ImageMagick entry point. The same argument shape works for the
// ImageMagick 7 `magick` binary and the ImageMagick 6 `convert` binary shipped by Ubuntu Noble.
// Metadata preservation is the default: no -strip, no profile removal, and EXIF orientation
// is kept as a tag instead of being baked into pixels.
public sealed class MagickArgumentBuilder(MediaToolOptions options)
{
    public IReadOnlyList<string> Build(ImageProcessingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        options.Validate();
        if (!Path.IsPathFullyQualified(request.InputPath) || !Path.IsPathFullyQualified(request.PartialOutputPath))
            throw new ArgumentException("Image process paths must be absolute and server-generated.");
        if (!Path.GetFileName(request.PartialOutputPath).Contains(".partial.", StringComparison.Ordinal))
            throw new ArgumentException("Image output must be a server-generated partial path.", nameof(request));
        if (request.InputWidth <= 0 || request.InputHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(request), "Input dimensions must be positive.");

        var target = MediaPolicies.TargetDimensions(request.InputWidth, request.InputHeight, request.Options.MaximumResolution);
        var args = new List<string> { request.InputPath };
        if (options.ThreadCount is int threads)
            args.AddRange(["-limit", "thread", threads.ToString(CultureInfo.InvariantCulture)]);
        // The ">" flag never upscales.
        args.AddRange(["-resize", string.Create(CultureInfo.InvariantCulture, $"{target.Width}x{target.Height}>")]);
        var outputFormat = request.Options.TargetFormat == ImageTargetFormat.Keep
            ? ImageOutputValidationPolicy.NormalizeFormat(request.InputFormat)
            : ImageOutputValidationPolicy.NormalizeFormat(request.Options.TargetFormat.ToString());
        // Verify the output file extension matches the expected format.
        var outputExtension = Path.GetExtension(request.PartialOutputPath).TrimStart('.').ToLowerInvariant();
        var expectedExtension = MediaPolicies.ImageOutputExtension(
            request.Options.TargetFormat == ImageTargetFormat.Keep
                ? FormatToTargetFormat(outputFormat)
                : request.Options.TargetFormat);
        if (!string.IsNullOrEmpty(expectedExtension) && outputExtension != expectedExtension)
            throw new ArgumentException(
                $"Output file extension '{outputExtension}' does not match expected format '{outputFormat}' (expected extension '{expectedExtension}').",
                nameof(request));
        if (outputFormat is "jpeg" or "webp" or "tiff")
            args.AddRange(["-quality", request.Options.Quality.ToString(CultureInfo.InvariantCulture)]);
        args.Add(request.PartialOutputPath);
        return args;
    }

    private static ImageTargetFormat FormatToTargetFormat(string format) => format switch
    {
        "jpeg" => ImageTargetFormat.Jpeg,
        "png" => ImageTargetFormat.Png,
        "webp" => ImageTargetFormat.WebP,
        "gif" => ImageTargetFormat.Gif,
        "tiff" => ImageTargetFormat.Tiff,
        _ => ImageTargetFormat.Keep,
    };
}
