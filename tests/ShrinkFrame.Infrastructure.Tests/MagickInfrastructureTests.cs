using ShrinkFrame.Application;
using ShrinkFrame.Domain;
using ShrinkFrame.Infrastructure.Media;

namespace ShrinkFrame.Infrastructure.Tests;

[TestClass]
public sealed class MagickInfrastructureTests
{
    private static ImageProcessingOptions Options(ImageTargetFormat format = ImageTargetFormat.WebP, int quality = 80,
        MaximumResolution max = MaximumResolution.Keep) => new(format, quality, max, "_I");

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "shrinkframe-magick-tests");

    private static string Abs(string name) => Path.Combine(Root, name);

    private static ImageProcessingRequest Request(string input, string output, ImageProcessingOptions options,
        int width = 4000, int height = 3000, string format = "JPEG")
        => new(Abs(input), Abs(output), width, height, format, options, "out" + Path.GetExtension(output));

    [TestMethod]
    public void Builder_resizes_without_upscaling_and_applies_quality_for_lossy_formats()
    {
        var builder = new MagickArgumentBuilder(new MediaToolOptions());
        var args = builder.Build(Request("in.jpg", "out.partial.webp", Options(max: MaximumResolution.P1080)));
        Assert.AreEqual(Abs("in.jpg"), args[0]);
        Assert.AreEqual(Abs("out.partial.webp"), args[^1]);
        AssertSequence(args, "-resize", "1080x810>");
        AssertSequence(args, "-quality", "80");
    }

    [TestMethod]
    public void Builder_omits_quality_for_png_and_never_upscales_with_keep()
    {
        var builder = new MagickArgumentBuilder(new MediaToolOptions());
        var args = builder.Build(Request("in.png", "out.partial.png",
            Options(ImageTargetFormat.Png, 85), 640, 480, "PNG"));
        Assert.IsFalse(args.Contains("-quality"));
        AssertSequence(args, "-resize", "640x480>");
    }

    [TestMethod]
    public void Builder_rejects_non_partial_output_paths()
    {
        var builder = new MagickArgumentBuilder(new MediaToolOptions());
        Assert.ThrowsExactly<ArgumentException>(() => builder.Build(Request("in.jpg", "out.webp", Options())));
        var relative = new ImageProcessingRequest("relative.jpg", Abs("out.partial.webp"), 100, 100, "JPEG", Options(), "out.webp");
        Assert.ThrowsExactly<ArgumentException>(() => builder.Build(relative));
    }

    [TestMethod]
    public void Probe_parses_verbose_report_with_exif_gps_and_profiles()
    {
        const string verbose = """
        Image: photo.jpg
          Format: JPEG (Joint Photographic Experts Group JFIF format)
          Geometry: 4032x3024+0+0
          Quality: 92
          Properties:
            exif:DateTimeOriginal: 2024:05:06 07:08:09
            exif:Make: TestCam
            exif:Orientation: 6
            exif:GPSLatitude: 48/1,51/1,225/100
            exif:GPSLatitudeRef: N
            exif:GPSLongitude: 2/1,21/1,79/100
            exif:GPSLongitudeRef: E
          Profiles:
            Profile-exif: 26734 bytes
            Profile-xmp: 1204 bytes
            Profile-icc: 560 bytes
          Filesize: 8.5MB
        """;
        var result = MagickImageProbe.Map(verbose);
        Assert.AreEqual("JPEG", result.Format);
        Assert.AreEqual(4032, result.Width);
        Assert.AreEqual(3024, result.Height);
        Assert.AreEqual(6, result.Orientation);
        Assert.AreEqual(90, result.EffectiveRotation);
        Assert.AreEqual(new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero), result.CaptureTime);
        Assert.IsNotNull(result.Latitude);
        Assert.AreEqual(48.850625, result.Latitude!.Value, 0.0001);
        Assert.AreEqual(2.3502194, result.Longitude!.Value, 0.0001);
        Assert.AreEqual("TestCam", result.Properties["exif:Make"]);
        CollectionAssert.AreEquivalent(new[] { "exif", "xmp", "icc" }, result.Profiles.ToArray());
    }

    [TestMethod]
    public void Probe_rejects_reports_without_geometry()
    {
        Assert.ThrowsExactly<InvalidDataException>(() => MagickImageProbe.Map("Image: x.jpg\n  Format: PNG\n"));
    }

    [TestMethod]
    public void Ffmpeg_builder_maps_global_chapters_and_stream_metadata()
    {
        var builder = new FfmpegArgumentBuilder(new MediaToolOptions());
        var request = new MediaCompressionRequest(Abs("in.mov"), Abs("out.partial.mp4"), TimeSpan.FromSeconds(10),
            1280, 720, 0, 2, 4, "aac", new CompressionOptions(24, EncoderPreset.Medium, MaximumResolution.Keep, AudioMode.Auto, "_V"));
        var args = builder.Build(request);
        AssertSequence(args, "-map_metadata", "0");
        AssertSequence(args, "-map_chapters", "0");
        AssertSequence(args, "-map_metadata:s:v:0", "0:s:2");
        AssertSequence(args, "-map_metadata:s:a:0", "0:s:4");
    }

    private static void AssertSequence(IReadOnlyList<string> arguments, string first, string second)
    {
        Assert.IsTrue(arguments.Select((value, index) => (value, index))
            .Any(x => x.value == first && x.index + 1 < arguments.Count && arguments[x.index + 1] == second),
            $"Expected '{first} {second}' in: {string.Join(' ', arguments)}");
    }
}
