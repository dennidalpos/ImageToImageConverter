using ImageMagick;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.IO;

namespace ImageToImageConverter.Core.Tests;

/// <summary>
/// HEIC in uscita passa dalla libheif inclusa con il codificatore HEVC kvazaar: deve funzionare
/// su ogni PC, senza estensioni di Windows.
/// </summary>
public class HeicOutputTests
{
    private static void RequireEncoder() =>
        Assert.True(LibHeifEncoder.IsAvailable, "Bundled heif.dll did not load or has no HEVC encoder.");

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
    public void Heic_IsWritableWithTheBundledEncoder()
    {
        var heic = FormatRegistry.GetById("heic")!;
        Assert.True(LibHeifEncoder.IsAvailable);
        Assert.True(heic.CanRead);
        Assert.True(heic.CanWrite);
        Assert.True(heic.UsesHeifEncoder);
        Assert.True(heic.SupportsAlpha);
        Assert.Contains(heic, FormatRegistry.Writable);
    }

    [Fact]
    public async Task Convert_ToHeic_WritesAReadableFileWithResizeAndExif()
    {
        RequireEncoder();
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
        RequireEncoder();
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
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("photo.jpg", 320, 240, MagickFormat.Jpeg, customize: AddExif);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", MetadataMode = MetadataMode.RemoveAll });

        using var result = new MagickImage(output);
        Assert.Null(result.GetExifProfile()?.GetValue(ExifTag.Make));
    }

    [Fact]
    public async Task Convert_ToHeic_TransparentPng_KeepsAlpha()
    {
        RequireEncoder();
        using var t = new TestFolder();
        // Metà sinistra rossa opaca, metà destra trasparente.
        string source = t.CreateImage("logo.png", 64, 64, MagickFormat.Png, alpha: true);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", Quality = 95 });

        using var result = new MagickImage(output);
        Assert.True(result.HasAlpha, "HEIC output lost the alpha channel.");
        var opaque = result.GetPixels().GetPixel(10, 32).ToColor()!;
        var clear = result.GetPixels().GetPixel(54, 32).ToColor()!;
        Assert.True(opaque.A > 60000 && opaque.R > 50000 && opaque.G < 15000, $"Expected opaque red, got {opaque}");
        Assert.True(clear.A < 5000, $"Expected transparent, got {clear}");
    }

    [Fact]
    public async Task Convert_ToHeic_OpaqueImage_HasNoAlpha()
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("foto.jpg", 64, 48, MagickFormat.Jpeg);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic" });

        using var result = new MagickImage(output);
        Assert.False(result.HasAlpha);
    }

    private const string SampleXmp =
        "<?xpacket begin='﻿' id='W5M0MpCehiHzreSzNTczkc9d'?>" +
        "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>" +
        "<rdf:Description rdf:about='' xmlns:xmp='http://ns.adobe.com/xap/1.0/' xmlns:dc='http://purl.org/dc/elements/1.1/'" +
        " xmlns:photoshop='http://ns.adobe.com/photoshop/1.0/' xmlns:tiff='http://ns.adobe.com/tiff/1.0/' xmp:Rating='4'>" +
        "<photoshop:City>Milano</photoshop:City><tiff:Orientation>6</tiff:Orientation>" +
        "<dc:subject><rdf:Bag><rdf:li>lago</rdf:li><rdf:li>tramonto</rdf:li></rdf:Bag></dc:subject>" +
        "<dc:title><rdf:Alt><rdf:li xml:lang='x-default'>Titolo di prova</rdf:li></rdf:Alt></dc:title>" +
        "</rdf:Description></rdf:RDF></x:xmpmeta><?xpacket end='w'?>";

    private static void AddXmp(MagickImage image) =>
        image.SetProfile(new XmpProfile(System.Text.Encoding.UTF8.GetBytes(SampleXmp)));

    private static string? ReadXmp(string path)
    {
        using var image = new MagickImage(path);
        return image.GetXmpProfile() is { } xmp ? System.Text.Encoding.UTF8.GetString(xmp.ToByteArray()) : null;
    }

    [Theory]
    [InlineData(false, "Adobe RGB (1998)")]
    [InlineData(true, null)]
    public async Task Convert_ToHeic_ColorProfile_FollowsTheSrgbOption(bool convertToSrgb, string? expectedProfile)
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("wide.jpg", 64, 64, MagickFormat.Jpeg,
            customize: img => img.SetProfile(ColorProfiles.AdobeRGB1998));

        // Riferimento: la stessa pipeline in PNG, senza perdite e con il suo profilo.
        string reference = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "png", ConvertToSrgb = convertToSrgb });
        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", ConvertToSrgb = convertToSrgb, Quality = 95 });

        using var result = new MagickImage(output);
        Assert.Equal(expectedProfile, result.GetColorProfile()?.Description);
        using var expected = new MagickImage(reference);
        AssertClose(expected.GetPixels().GetPixel(32, 32).ToColor()!, result.GetPixels().GetPixel(32, 32).ToColor()!);
    }

    private static void AssertClose(IMagickColor<ushort> expected, IMagickColor<ushort> actual)
    {
        // Il passaggio RGB -> YUV 4:2:0 -> RGB lascia alcuni livelli di scarto sui colori saturi.
        const int tolerance = 12 * 257;
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance
            && Math.Abs(expected.B - actual.B) <= tolerance, $"Expected {expected}, got {actual}");
    }

    [Fact]
    public async Task Convert_ToHeic_KeepAll_CopiesXmpTextsAndListsButNotOrientation()
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("tagged.jpg", 64, 64, MagickFormat.Jpeg, customize: AddXmp);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic" });

        string? xmp = ReadXmp(output);
        Assert.NotNull(xmp);
        var props = Core.IO.XmpProperties.Read(System.Text.Encoding.UTF8.GetBytes(xmp));
        Assert.Contains(props, p => p.Name == "Rating" && p.Values[0] == "4");
        Assert.Contains(props, p => p.Name == "City" && p.Values[0] == "Milano");
        Assert.Contains(props, p => p.Name == "subject" && p.ArrayKind == Core.IO.XmpArrayKind.Bag && p.Values.SequenceEqual(["lago", "tramonto"]));
        Assert.Contains(props, p => p.Name == "title" && p.ArrayKind == Core.IO.XmpArrayKind.Alt && p.Values[0] == "Titolo di prova");
        Assert.DoesNotContain(props, p => p.Name == "Orientation");
    }

    [Theory]
    [InlineData(MetadataMode.RemoveGps)]
    [InlineData(MetadataMode.RemoveAll)]
    public async Task Convert_ToHeic_RemovingMetadata_WritesNoXmp(MetadataMode mode)
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("tagged.jpg", 64, 64, MagickFormat.Jpeg, customize: AddXmp);

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", MetadataMode = mode });

        Assert.Null(ReadXmp(output));
    }

    [Fact]
    public void XmpProperties_ReadsTextsAndListsAndSkipsStructures()
    {
        const string packet =
            "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>" +
            "<rdf:Description rdf:about='' xmlns:a='urn:a' a:Attr='1'>" +
            "<a:Text>t</a:Text>" +
            "<a:Seq><rdf:Seq><rdf:li>x</rdf:li><rdf:li>y</rdf:li></rdf:Seq></a:Seq>" +
            "<a:Link rdf:resource='urn:other'/>" +
            "<a:Struct rdf:parseType='Resource'><a:Inner>i</a:Inner></a:Struct>" +
            "<a:Nested><rdf:Bag><rdf:li><a:Inner>i</a:Inner></rdf:li></rdf:Bag></a:Nested>" +
            "</rdf:Description></rdf:RDF></x:xmpmeta>\0\0  ";

        var props = Core.IO.XmpProperties.Read(System.Text.Encoding.UTF8.GetBytes(packet));

        Assert.Equal(["Attr", "Text", "Seq"], props.Select(p => p.Name));
        Assert.Equal(Core.IO.XmpArrayKind.Seq, props[2].ArrayKind);
        Assert.Equal(["x", "y"], props[2].Values);
    }

    [Fact]
    public void XmpProperties_IgnoresInvalidXmlAndDtd()
    {
        Assert.Empty(Core.IO.XmpProperties.Read("not xml"u8.ToArray()));
        Assert.Empty(Core.IO.XmpProperties.Read("<!DOCTYPE x [<!ENTITY e 'v'>]><x>&e;</x>"u8.ToArray()));
    }

    [Fact]
    public async Task Convert_ToHeic_LowerQualityMakesSmallerFiles()
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("photo.png", 800, 600, MagickFormat.Png,
            customize: img => img.AddNoise(NoiseType.Gaussian, 2));

        var low = new FileInfo(await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", Quality = 20, NamePattern = "{name}_low" }));
        var high = new FileInfo(await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic", Quality = 95, NamePattern = "{name}_high" }));

        Assert.True(low.Length < high.Length, $"q20 {low.Length} B, q95 {high.Length} B");
    }

    private static void AddOrientedExif(MagickImage image, Orientation orientation, uint width, uint height)
    {
        AddExif(image);
        var exif = image.GetExifProfile()!;
        exif.SetValue(ExifTag.Orientation, (ushort)orientation);
        exif.SetValue(ExifTag.PixelXDimension, new Number(width));
        exif.SetValue(ExifTag.PixelYDimension, new Number(height));
        image.SetProfile(exif);
        image.Orientation = orientation;
    }

    [Theory]
    [InlineData(Orientation.RightTop)]
    [InlineData(Orientation.LeftBottom)]
    public async Task Convert_ToHeic_RotatedJpeg_ResetsExifOrientationAndUpdatesDimensions(Orientation orientation)
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("rotated.jpg", 120, 80, MagickFormat.Jpeg,
            customize: img => AddOrientedExif(img, orientation, 120, 80));

        string output = await ConvertAsync(t, source, new ConversionOptions { TargetFormatId = "heic" });

        using var result = new MagickImage(output);
        Assert.Equal(80u, result.Width);
        Assert.Equal(120u, result.Height);
        Assert.True(result.Orientation is Orientation.TopLeft or Orientation.Undefined, $"Unexpected orientation: {result.Orientation}");

        var exif = result.GetExifProfile();
        Assert.NotNull(exif);
        ushort? exifOrientation = exif.GetValue(ExifTag.Orientation)?.Value;
        Assert.True(exifOrientation is null or 1, $"Expected EXIF Orientation 1 or null, got {exifOrientation}");
        Assert.Equal(new Number(80), exif.GetValue(ExifTag.PixelXDimension)?.Value);
        Assert.Equal(new Number(120), exif.GetValue(ExifTag.PixelYDimension)?.Value);
        Assert.Equal("TestMaker", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("Model 7", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal("2024:07:15 18:30:00", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal(new Rational(45, 1), exif.GetValue(ExifTag.GPSLatitude)?.Value?[0]);
        Assert.Equal(new Rational(9, 1), exif.GetValue(ExifTag.GPSLongitude)?.Value?[0]);
    }

    [Fact]
    public async Task Convert_ToHeic_RotatedAndResizedJpeg_AlignsExifDimensionsWithResizedOutput()
    {
        RequireEncoder();
        using var t = new TestFolder();
        string source = t.CreateImage("rotated_resize.jpg", 120, 80, MagickFormat.Jpeg,
            customize: img =>
            {
                AddOrientedExif(img, Orientation.RightTop, 120, 80);
                var exif = img.GetExifProfile()!;
                exif.SetValue(ExifTag.ImageWidth, new Number(120));
                exif.SetValue(ExifTag.ImageLength, new Number(80));
                img.SetProfile(exif);
            });

        string output = await ConvertAsync(t, source, new ConversionOptions
        {
            TargetFormatId = "heic",
            ResizeMode = ResizeMode.LongestSide,
            ResizeLongestSide = 60,
        });

        using var result = new MagickImage(output);
        Assert.Equal(40u, result.Width);
        Assert.Equal(60u, result.Height);
        Assert.True(result.Orientation is Orientation.TopLeft or Orientation.Undefined, $"Unexpected orientation: {result.Orientation}");

        var exif = result.GetExifProfile();
        Assert.NotNull(exif);
        ushort? exifOrientation = exif.GetValue(ExifTag.Orientation)?.Value;
        Assert.True(exifOrientation is null or 1, $"Expected EXIF Orientation 1 or null, got {exifOrientation}");
        Assert.Equal(new Number(40), exif.GetValue(ExifTag.PixelXDimension)?.Value);
        Assert.Equal(new Number(60), exif.GetValue(ExifTag.PixelYDimension)?.Value);
        Assert.Equal(new Number(40), exif.GetValue(ExifTag.ImageWidth)?.Value);
        Assert.Equal(new Number(60), exif.GetValue(ExifTag.ImageLength)?.Value);
        Assert.Equal("TestMaker", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("Model 7", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal("2024:07:15 18:30:00", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal(new Rational(45, 1), exif.GetValue(ExifTag.GPSLatitude)?.Value?[0]);
    }
}
