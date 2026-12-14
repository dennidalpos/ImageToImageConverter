using ImageMagick;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.IO;

namespace ImageToImageConverter.Core.Tests;

/// <summary>
/// HEIC in uscita passa dal codificatore HEIF di Windows, presente solo con l'estensione HEVC Video.
/// Senza codificatore i test che convertono terminano subito: xUnit 2 non permette di saltarli a runtime.
/// </summary>
public class HeicOutputTests
{
    private static void AddExif(MagickImage image)
    {
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "TestMaker");
        exif.SetValue(ExifTag.Model, "Model 7");
        exif.SetValue(ExifTag.DateTimeOriginal, "2024:07:15 18:30:00");
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(45, 1), new Rational(30, 1), new Rational(0, 1)]);
        exif.SetValue(ExifTag.GPSLongitudeRef, "E");
        exif.SetValue(ExifTag.GPSLongitude, [new Rational(9, 1), new Rational(10, 1), new Rational(0, 1)]);
        image.SetProfile(exif);
    }

    private static async Task<string> ConvertAsync(TestFolder t, string source, ConversionOptions options)
    {
        var item = ImageInspector.Inspect(source, t.Root);
        var summary = await ConversionEngine.ConvertAsync([item], options);
        var outcome = Assert.Single(summary.Outcomes);
        Assert.True(outcome.Status == OutcomeStatus.Converted, outcome.Message.ToString());
        return outcome.OutputPath!;
    }

    [Fact]
    public void Heic_IsWritableOnlyWithTheWindowsEncoder()
    {
        var heic = FormatRegistry.GetById("heic")!;
        Assert.True(heic.CanRead);
        Assert.Equal(WicHeifEncoder.IsAvailable, heic.CanWrite);
        Assert.Equal(WicHeifEncoder.IsAvailable, heic.UsesWindowsEncoder);
        Assert.False(heic.SupportsAlpha);
        Assert.Equal(WicHeifEncoder.IsAvailable, FormatRegistry.Writable.Contains(heic));
    }

    [Fact]
    public async Task Convert_ToHeic_WritesAReadableFileWithResizeAndExif()
    {
        if (!WicHeifEncoder.IsAvailable)
        {
            return;
        }
        using var t = new TestFolder();
        string source = t.CreateImage("photo.jpg", 1200, 800, MagickFormat.Jpeg, customize: AddExif);

        string output = await ConvertAsync(t, source, new ConversionOptions
        {
            TargetFormatId = "heic",
            ResizeMode = ResizeMode.LongestSide,
            ResizeLongestSide = 600,
        });

        Assert.Equal(".heic", Path.GetExtension(output));
        byte[] head = File.ReadAllBytes(output)[..12];
        Assert.Equal("ftypheic", System.Text.Encoding.ASCII.GetString(head, 4, 8));
        using var result = new MagickImage(output);
        Assert.Equal(600u, result.Width);
        Assert.Equal(400u, result.Height);
        var exif = result.GetExifProfile();
        Assert.NotNull(exif);
        Assert.Equal("TestMaker", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("Model 7", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal("2024:07:15 18:30:00", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal(new Rational(45, 1), exif.GetValue(ExifTag.GPSLatitude)?.Value?[0]);
    }

    [Fact]
    public async Task Convert_ToHeic_RemoveGps_KeepsCameraButDropsPosition()
    {
        if (!WicHeifEncoder.IsAvailable)
        {
            return;
        }
        using var t = new TestFolder();
        string source = t.CreateImage("photo.jpg", 320, 240, MagickFormat.Jpeg, customize: AddExif);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", MetadataMode = MetadataMode.RemoveGps });

        using var result = new MagickImage(output);
        var exif = result.GetExifProfile();
        Assert.Equal("TestMaker", exif?.GetValue(ExifTag.Make)?.Value);
        Assert.Null(exif?.GetValue(ExifTag.GPSLatitude));
    }

    [Fact]
    public async Task Convert_ToHeic_RemoveAll_WritesNoExif()
    {
        if (!WicHeifEncoder.IsAvailable)
        {
            return;
        }
        using var t = new TestFolder();
        string source = t.CreateImage("photo.jpg", 320, 240, MagickFormat.Jpeg, customize: AddExif);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", MetadataMode = MetadataMode.RemoveAll });

        using var result = new MagickImage(output);
        Assert.Null(result.GetExifProfile()?.GetValue(ExifTag.Make));
    }

    [Fact]
    public async Task Convert_ToHeic_TransparentPng_IsFlattenedOnWhite()
    {
        if (!WicHeifEncoder.IsAvailable)
        {
            return;
        }
        using var t = new TestFolder();
        string source = t.CreateImage("logo.png", 64, 64, MagickFormat.Png, alpha: true,
            customize: img => img.ColorAlpha(MagickColors.Transparent));

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic" });

        using var result = new MagickImage(output);
        var pixel = result.GetPixels().GetPixel(32, 32).ToColor()!;
        Assert.True(pixel.R > 60000 && pixel.G > 60000 && pixel.B > 60000, $"Expected white, got {pixel}");
    }

    [Fact]
    public async Task Convert_ToHeic_LowerQualityMakesSmallerFiles()
    {
        if (!WicHeifEncoder.IsAvailable)
        {
            return;
        }
        using var t = new TestFolder();
        string source = t.CreateImage("photo.png", 800, 600, MagickFormat.Png,
            customize: img => img.AddNoise(NoiseType.Gaussian, 2));

        var low = new FileInfo(await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", Quality = 20, NamePattern = "{name}_low" }));
        var high = new FileInfo(await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", Quality = 95, NamePattern = "{name}_high" }));

        Assert.True(low.Length < high.Length, $"q20 {low.Length} B, q95 {high.Length} B");
    }
}
