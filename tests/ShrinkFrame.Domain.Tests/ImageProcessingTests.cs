namespace ShrinkFrame.Domain.Tests;

[TestClass]
public sealed class ImageProcessingTests
{
    private static ImageProcessingOptions ImageOptions(ImageTargetFormat format = ImageTargetFormat.Keep,
        int quality = 85, MaximumResolution max = MaximumResolution.Keep, string suffix = "_I")
        => new(format, quality, max, suffix);

    [TestMethod]
    [DataRow(1)] [DataRow(100)]
    public void Image_quality_boundaries_are_valid(int quality)
        => Assert.AreEqual(quality, ImageOptions(quality: quality).Quality);

    [TestMethod]
    [DataRow(0)] [DataRow(101)]
    public void Image_quality_outside_range_is_rejected(int quality)
        => OptionsAndPolicyTests.AssertCode(DomainErrors.InvalidCrf, () => ImageOptions(quality: quality));

    [TestMethod]
    public void Image_suffix_must_be_safe()
    {
        _ = ImageOptions(suffix: "_web");
        OptionsAndPolicyTests.AssertCode(DomainErrors.InvalidSuffix, () => ImageOptions(suffix: "bad"));
        OptionsAndPolicyTests.AssertCode(DomainErrors.InvalidSuffix, () => ImageOptions(suffix: "_"));
    }

    [TestMethod]
    public void Image_presets_are_stable_and_snapshot_independently()
    {
        Assert.HasCount(4, BuiltInImagePresets.All);
        var preset = BuiltInImagePresets.Get(new PresetId("image-webp"));
        Assert.AreEqual(ImageTargetFormat.WebP, preset.Options.TargetFormat);
        var snapshot = BuiltInImagePresets.Snapshot(preset.Id);
        Assert.AreEqual(preset.Options, snapshot);
        Assert.IsTrue(BuiltInImagePresets.IsImagePreset(preset.Id));
        Assert.IsFalse(BuiltInImagePresets.IsImagePreset(new PresetId("compact")));
        OptionsAndPolicyTests.AssertCode(DomainErrors.InvalidIdentifier, () => BuiltInImagePresets.Get(new PresetId("nope")));
    }

    [TestMethod]
    public void Image_output_filename_keeps_or_converts_extension()
    {
        Assert.AreEqual("photo_I.jpg", MediaPolicies.BuildImageOutputFileName("photo.jpeg", ImageOptions(), "JPEG"));
        Assert.AreEqual("photo_I.webp", MediaPolicies.BuildImageOutputFileName("photo.png", ImageOptions(ImageTargetFormat.WebP), "PNG"));
        Assert.AreEqual("clip_I.png", MediaPolicies.BuildImageOutputFileName("clip", ImageOptions(ImageTargetFormat.Png), "PNG"));
        OptionsAndPolicyTests.AssertCode(DomainErrors.InvalidText, () => MediaPolicies.BuildImageOutputFileName("../photo.png", ImageOptions(), "PNG"));
    }

    [TestMethod]
    public void Image_validation_accepts_resized_same_format_with_metadata_intact()
    {
        var captured = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var properties = new Dictionary<string, string> { ["exif:DateTimeOriginal"] = "2024:05:06 07:08:09", ["exif:Make"] = "TestCam" };
        var input = new ImageValidationSnapshot("JPEG", 4000, 3000, 6, captured, 48.85, 2.35, properties, ["exif", "xmp", "icc"]);
        var output = new ImageValidationSnapshot("JPEG", 1080, 810, 6, captured, 48.85, 2.35,
            new Dictionary<string, string>(properties), ["exif", "xmp", "icc"]);
        var findings = ImageOutputValidationPolicy.Validate(input, output,
            ImageOptions(max: MaximumResolution.P1080));
        Assert.IsFalse(findings.Any(x => x.IsBlocking), string.Join(";", findings.Select(x => x.Code)));
    }

    [TestMethod]
    public void Image_validation_blocks_format_mismatch_upscale_capture_and_orientation_loss()
    {
        var captured = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var input = new ImageValidationSnapshot("PNG", 1000, 800, 6, captured);
        var output = new ImageValidationSnapshot("JPEG", 1200, 900, 1, null);
        var codes = ImageOutputValidationPolicy.Validate(input, output, ImageOptions(ImageTargetFormat.WebP))
            .Where(x => x.IsBlocking).Select(x => x.Code).ToHashSet();
        foreach (var code in new[] { "validation.image.format", "validation.image.dimensions",
            "validation.capture_date.lost", "validation.rotation.changed" })
            Assert.Contains(code, codes);
    }

    [TestMethod]
    public void Image_validation_warns_when_metadata_properties_or_profiles_are_lost()
    {
        var captured = new DateTimeOffset(2024, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var input = new ImageValidationSnapshot("JPEG", 1000, 800, 1, captured,
            48.85, 2.35,
            new Dictionary<string, string> { ["exif:Make"] = "TestCam", ["exif:Model"] = "X100" }, ["exif", "icc"]);
        var output = new ImageValidationSnapshot("JPEG", 1000, 800, 1, captured, 48.85, 2.35,
            new Dictionary<string, string> { ["exif:Make"] = "TestCam" }, ["exif"]);
        var findings = ImageOutputValidationPolicy.Validate(input, output, ImageOptions());
        Assert.IsFalse(findings.Any(x => x.IsBlocking));
        var codes = findings.Select(x => x.Code).ToHashSet();
        Assert.Contains("validation.image.metadata_lost", codes);
        Assert.Contains("validation.image.profile_lost", codes);
    }

    [TestMethod]
    public void Video_validation_warns_when_container_tags_are_lost()
    {
        var input = new VideoValidationSnapshot("mov", TimeSpan.FromSeconds(10), 640, 360, "h264", null, 0,
            FormatTags: new Dictionary<string, string> { ["com.apple.quicktime.creator"] = "MyCam", ["major_brand"] = "qt" });
        var output = new VideoValidationSnapshot("mp4", TimeSpan.FromSeconds(10), 640, 360, "h264", null, 0,
            FormatTags: new Dictionary<string, string> { ["major_brand"] = "isom" });
        var findings = OutputValidationPolicy.Validate(input, output,
            new CompressionOptions(24, EncoderPreset.Medium, MaximumResolution.Keep, AudioMode.Auto, "_V"));
        Assert.IsFalse(findings.Any(x => x.IsBlocking));
        Assert.AreEqual(1, findings.Count(x => x.Code == "validation.metadata.tag_lost"));
    }

    [TestMethod]
    public void Image_jobs_require_image_options_and_use_image_selection()
    {
        var job = new CompressionJob(JobId.New(), BatchId.New(), VideoSourceRef.Browser("photo.jpg"),
            new PresetId("image-webp"), new CompressionOptions(24, EncoderPreset.Medium, MaximumResolution.Keep, AudioMode.Auto, "_V"),
            DateTimeOffset.UtcNow, MediaKind.Image, ImageOptions(ImageTargetFormat.WebP, 80));
        Assert.AreEqual(MediaKind.Image, job.Kind);
        Assert.IsNotNull(job.ImageOptions);
        job.SelectImageOptions(new PresetId("image-jpeg"), ImageOptions(ImageTargetFormat.Jpeg, 82), DateTimeOffset.UtcNow);
        Assert.AreEqual("image-jpeg", job.PresetId.Value);
        OptionsAndPolicyTests.AssertCode(DomainErrors.InvalidText, () => new CompressionJob(JobId.New(), BatchId.New(),
            VideoSourceRef.Browser("photo.jpg"), new PresetId("image-webp"),
            new CompressionOptions(24, EncoderPreset.Medium, MaximumResolution.Keep, AudioMode.Auto, "_V"),
            DateTimeOffset.UtcNow, MediaKind.Image));
    }
}
