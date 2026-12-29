using ImageMagick;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;

namespace ImageToImageConverter.Core.Tests;

public class ConversionEngineTests
{
    private static async Task<ConversionSummary> Convert(TestFolder t, ConversionOptions options, params string[] files)
    {
        var items = files.Select(f => ImageInspector.Inspect(f, t.Root)).ToList();
        return await ConversionEngine.ConvertAsync(items, options);
    }

    [Theory]
    [InlineData("jpeg", ".jpg", MagickFormat.Jpeg)]
    [InlineData("png", ".png", MagickFormat.Png)]
    [InlineData("webp", ".webp", MagickFormat.WebP)]
    [InlineData("avif", ".avif", MagickFormat.Avif)]
    [InlineData("jxl", ".jxl", MagickFormat.Jxl)]
    [InlineData("tiff", ".tiff", MagickFormat.Tiff)]
    [InlineData("bmp", ".bmp", MagickFormat.Bmp)]
    [InlineData("gif", ".gif", MagickFormat.Gif)]
    [InlineData("ico", ".ico", MagickFormat.Ico)]
    public async Task ConvertsToEachWritableFormat(string formatId, string ext, MagickFormat expected)
    {
        using var t = new TestFolder();
        string src = t.CreateImage("a.png", 80, 60);
        var summary = await Convert(t, new ConversionOptions { TargetFormatId = formatId }, src);

        Assert.Equal(1, summary.Converted);
        string output = t.PathOf("a" + ext);
        Assert.True(File.Exists(output));
        using var result = new MagickImage(output);
        Assert.Equal(expected, result.Format);
        Assert.Equal(80u, result.Width);
        Assert.Empty(Directory.GetFiles(t.Root, "*.tmp"));
    }

    [Fact]
    public async Task Transparency_IsFlattenedOnWhite_ForJpeg()
    {
        using var t = new TestFolder();
        string src = t.CreateImage("alpha.png", 40, 20, alpha: true);
        await Convert(t, new ConversionOptions { TargetFormatId = "jpeg", Quality = 95 }, src);

        using var result = new MagickImage(t.PathOf("alpha.jpg"));
        Assert.False(result.HasAlpha);
        var right = result.GetPixels().GetPixel(35, 10).ToColor()!;
        Assert.True(right.R > 60000 && right.G > 60000 && right.B > 60000, "lato trasparente diventato bianco");
    }

    [Fact]
    public async Task Resize_LongestSide_NeverUpscales()
    {
        using var t = new TestFolder();
        string big = t.CreateImage("big.png", 400, 200);
        string small = t.CreateImage("small.png", 50, 30);
        var options = new ConversionOptions { TargetFormatId = "png", ResizeMode = ResizeMode.LongestSide, ResizeLongestSide = 100 };
        await Convert(t, options, big, small);

        using var b = new MagickImage(t.PathOf("big (1).png"));
        using var s = new MagickImage(t.PathOf("small (1).png"));
        Assert.Equal((100u, 50u), (b.Width, b.Height));
        Assert.Equal((50u, 30u), (s.Width, s.Height));
    }

    [Theory]
    [InlineData(ResizeMode.Percentage, 1000u, 500u, 250u, 125u)]
    [InlineData(ResizeMode.FitBox, 1000u, 500u, 200u, 100u)]
    [InlineData(ResizeMode.FitBox, 100u, 50u, 0u, 0u)]
    public void ComputeResize_Modes(ResizeMode mode, uint w, uint h, uint ew, uint eh)
    {
        var o = new ConversionOptions { ResizeMode = mode, ResizePercentage = 25, ResizeBoxWidth = 200, ResizeBoxHeight = 150 };
        var r = ConversionEngine.ComputeResize(w, h, o);
        if (ew == 0)
        {
            Assert.Null(r);
        }
        else
        {
            Assert.Equal((ew, eh), r);
        }
    }

    [Fact]
    public async Task Metadata_RemoveGps_KeepsOtherExif_RemoveAll_StripsEverything()
    {
        using var t = new TestFolder();
        string src = t.CreateImage("geo.jpg", format: MagickFormat.Jpeg, customize: img =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Model, "TestCam");
            exif.SetValue(ExifTag.GPSLatitudeRef, "N");
            exif.SetValue(ExifTag.GPSLatitude, [new Rational(45, 1), new Rational(0, 1), new Rational(0, 1)]);
            img.SetProfile(exif);
        });

        await Convert(t, new ConversionOptions { TargetFormatId = "png", MetadataMode = MetadataMode.RemoveGps }, src);
        using (var noGps = new MagickImage(t.PathOf("geo.png")))
        {
            var exif = noGps.GetExifProfile();
            Assert.NotNull(exif);
            Assert.Equal("TestCam", exif!.GetValue(ExifTag.Model)?.Value);
            Assert.Null(exif.GetValue(ExifTag.GPSLatitude));
        }

        await Convert(t, new ConversionOptions { TargetFormatId = "webp", MetadataMode = MetadataMode.RemoveAll }, src);
        using var stripped = new MagickImage(t.PathOf("geo.webp"));
        Assert.Null(stripped.GetExifProfile());
    }

    [Fact]
    public async Task ExistingOutput_IsSkipped_AndOriginalKept()
    {
        using var t = new TestFolder();
        string src = t.CreateImage("a.png");
        File.WriteAllText(t.PathOf("a.jpg"), "esistente");
        var summary = await Convert(t, new ConversionOptions { TargetFormatId = "jpeg", ConflictPolicy = ConflictPolicy.Skip, OriginalsMode = OriginalsMode.DeletePermanently }, src);

        Assert.Equal(1, summary.Skipped);
        Assert.Equal("esistente", File.ReadAllText(t.PathOf("a.jpg")));
        Assert.True(File.Exists(src));
    }

    [Fact]
    public async Task DeleteOriginal_OnlyAfterSuccess()
    {
        using var t = new TestFolder();
        string good = t.CreateImage("ok.png");
        string bad = t.PathOf("ko.png");
        File.WriteAllBytes(bad, [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 0, 0, 0]);

        var summary = await Convert(t, new ConversionOptions { TargetFormatId = "jpeg", OriginalsMode = OriginalsMode.DeletePermanently }, good, bad);

        Assert.Equal(1, summary.Converted);
        Assert.Equal(1, summary.Failed);
        Assert.False(File.Exists(good));
        Assert.True(File.Exists(t.PathOf("ok.jpg")));
        Assert.True(File.Exists(bad));
    }

    [Fact]
    public async Task MisnamedFile_IsConverted()
    {
        using var t = new TestFolder();
        string src = t.CreateImage("finto.heic", 30, 20, MagickFormat.Jpeg);
        var summary = await Convert(t, new ConversionOptions { TargetFormatId = "png" }, src);
        Assert.Equal(1, summary.Converted);
        using var r = new MagickImage(t.PathOf("finto.png"));
        Assert.Equal(30u, r.Width);
    }

    [Fact]
    public async Task OutputFolder_RecreatesStructure()
    {
        using var t = new TestFolder();
        string src = t.CreateImage(Path.Combine("in", "2024", "x.png"));
        var items = new[] { ImageInspector.Inspect(src, t.PathOf("in"), cancellationToken: TestContext.Current.CancellationToken) };
        var options = new ConversionOptions { TargetFormatId = "jpeg", DestinationMode = DestinationMode.OutputFolder, OutputFolder = t.PathOf("out") };
        var summary = await ConversionEngine.ConvertAsync(items, options, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, summary.Converted);
        Assert.True(File.Exists(t.PathOf("out", "2024", "x.jpg")));
    }

    /// <summary>
    /// Valori attesi calcolati a parte con le matrici standard Adobe RGB (1998) e sRGB (D65)
    /// e le rispettive curve di gamma, indipendenti da Magick.NET.
    /// </summary>
    [Theory]
    [InlineData(100, 149, 237, 67, 150, 240)]
    [InlineData(128, 128, 128, 129, 129, 129)]
    public async Task ConvertToSrgb_AdobeRgbSource_MatchesTheReferenceValues(int r, int g, int b, int er, int eg, int eb)
    {
        using var t = new TestFolder();
        string src = t.CreateImage("adobe.png", 32, 32, customize: img =>
        {
            img.Opaque(MagickColors.CornflowerBlue, MagickColor.FromRgb((byte)r, (byte)g, (byte)b));
            img.SetProfile(ColorProfiles.AdobeRGB1998);
        });

        var summary = await Convert(t, new ConversionOptions { TargetFormatId = "png", ConvertToSrgb = true, NamePattern = "{name}_srgb" }, src);

        Assert.Equal(1, summary.Converted);
        using var result = new MagickImage(t.PathOf("adobe_srgb.png"));
        var c = result.GetPixels().GetPixel(16, 16).ToColor()!;
        int[] actual = [c.R / 257, c.G / 257, c.B / 257];
        int[] expected = [er, eg, eb];
        for (int i = 0; i < 3; i++)
        {
            Assert.True(Math.Abs(expected[i] - actual[i]) <= 2, $"Expected ({er},{eg},{eb}), got ({actual[0]},{actual[1]},{actual[2]})");
        }
    }

    [Fact]
    public async Task AnimatedGif_KeepsFrames_ToWebP()
    {
        using var t = new TestFolder();
        string src = t.PathOf("anim.gif");
        using (var coll = new MagickImageCollection())
        {
            coll.Add(new MagickImage(MagickColors.Red, 20, 20) { AnimationDelay = 10 });
            coll.Add(new MagickImage(MagickColors.Blue, 20, 20) { AnimationDelay = 10 });
            coll.Write(src, MagickFormat.Gif);
        }

        await Convert(t, new ConversionOptions { TargetFormatId = "webp" }, src);
        using var result = new MagickImageCollection(t.PathOf("anim.webp"));
        Assert.Equal(2, result.Count);
    }

    [Theory]
    [InlineData("photo.jpg", MagickFormat.Jpeg, false)]
    [InlineData("photo.png", MagickFormat.Png, true)]
    public async Task Convert_ToTiff_KeepAll_PreservesExifGpsOrientationAndAlpha(string fileName, MagickFormat format, bool alpha)
    {
        using var t = new TestFolder();
        string src = t.CreateImage(fileName, 120, 80, format, alpha, img =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "Canon");
            exif.SetValue(ExifTag.Model, "EOS R6");
            exif.SetValue(ExifTag.DateTimeOriginal, "2024:05:17 14:30:45");
            exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
            exif.SetValue(ExifTag.PixelXDimension, new Number(120));
            exif.SetValue(ExifTag.PixelYDimension, new Number(80));
            exif.SetValue(ExifTag.ExposureTime, new Rational(1, 250, false));
            exif.SetValue(ExifTag.FNumber, new Rational(28, 10, false));
            exif.SetValue(ExifTag.ISOSpeedRatings, [(ushort)400]);
            exif.SetValue(ExifTag.FocalLength, new Rational(50, 1, false));
            exif.SetValue(ExifTag.LensModel, "RF50mm F1.8 STM");
            exif.SetValue(ExifTag.GPSLatitudeRef, "N");
            exif.SetValue(ExifTag.GPSLatitude, [new Rational(45, 1, false), new Rational(28, 1, false), new Rational(12, 1, false)]);
            exif.SetValue(ExifTag.GPSLongitudeRef, "E");
            exif.SetValue(ExifTag.GPSLongitude, [new Rational(9, 1, false), new Rational(11, 1, false), new Rational(56, 1, false)]);
            img.SetProfile(exif);
            img.Orientation = Orientation.RightTop;
        });

        var summary = await Convert(t, new ConversionOptions { TargetFormatId = "tiff", MetadataMode = MetadataMode.KeepAll }, src);
        string outputPath = summary.Outcomes[0].OutputPath!;

        var inspected = ImageInspector.Inspect(outputPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InspectionResult.Ok, inspected.Result);
        Assert.Equal(80u, inspected.Width);
        Assert.Equal(120u, inspected.Height);
        Assert.Equal(new DateTime(2024, 5, 17, 14, 30, 45), inspected.DateTaken);
        Assert.Equal("Canon EOS R6", inspected.CameraModel);
        Assert.True(inspected.HasGps);

        using var result = new MagickImage(outputPath);
        Assert.Equal(80u, result.Width);
        Assert.Equal(120u, result.Height);
        Assert.True(result.Orientation is Orientation.TopLeft or Orientation.Undefined, $"Unexpected orientation: {result.Orientation}");
        Assert.Equal(alpha, result.HasAlpha);
        Assert.Equal("Canon", result.GetAttribute("tiff:make"));
        Assert.Equal("EOS R6", result.GetAttribute("tiff:model"));
        Assert.Equal("2024:05:17 14:30:45", result.GetAttribute("exif:DateTimeOriginal"));
        Assert.NotNull(result.GetAttribute("exif:ExposureTime"));
        Assert.NotNull(result.GetAttribute("exif:FNumber"));
        Assert.Equal("400", result.GetAttribute("exif:ISOSpeedRatings"));
        Assert.NotNull(result.GetAttribute("exif:FocalLength"));
        Assert.Equal("RF50mm F1.8 STM", result.GetAttribute("exif:LensModel"));
        Assert.NotNull(result.GetAttribute("exif:GPSLatitude"));
        Assert.NotNull(result.GetAttribute("exif:GPSLongitude"));
    }

    [Fact]
    public async Task Convert_ToTiff_RotatedAndResized_UpdatesExifDimensions()
    {
        using var t = new TestFolder();
        string src = t.CreateImage("rotated.jpg", 120, 80, MagickFormat.Jpeg, customize: img =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "Canon");
            exif.SetValue(ExifTag.Model, "EOS R6");
            exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
            exif.SetValue(ExifTag.PixelXDimension, new Number(120));
            exif.SetValue(ExifTag.PixelYDimension, new Number(80));
            img.SetProfile(exif);
            img.Orientation = Orientation.RightTop;
        });

        var summary = await Convert(t, new ConversionOptions
        {
            TargetFormatId = "tiff",
            ResizeMode = ResizeMode.LongestSide,
            ResizeLongestSide = 60,
        }, src);

        string outputPath = summary.Outcomes[0].OutputPath!;
        using var result = new MagickImage(outputPath);
        Assert.Equal(40u, result.Width);
        Assert.Equal(60u, result.Height);
        Assert.True(result.Orientation is Orientation.TopLeft or Orientation.Undefined, $"Unexpected orientation: {result.Orientation}");

        // Magick.NET non espone PixelX/YDimension come attributi TIFF: verifica i tag 0xA002/0xA003 nell'ExifIFD su disco.
        byte[] tiffBytes = File.ReadAllBytes(outputPath);
        Assert.Equal(40u, ReadTiffExifTag(tiffBytes, 0xA002));
        Assert.Equal(60u, ReadTiffExifTag(tiffBytes, 0xA003));
    }

    private static uint? ReadTiffExifTag(byte[] tiff, ushort targetTag)
    {
        uint ifd0 = BitConverter.ToUInt32(tiff, 4);
        ushort count0 = BitConverter.ToUInt16(tiff, (int)ifd0);
        for (int i = 0; i < count0; i++)
        {
            int entry = (int)ifd0 + 2 + i * 12;
            if (BitConverter.ToUInt16(tiff, entry) != 0x8769)
            {
                continue;
            }
            uint exifIfd = BitConverter.ToUInt32(tiff, entry + 8);
            ushort countE = BitConverter.ToUInt16(tiff, (int)exifIfd);
            for (int j = 0; j < countE; j++)
            {
                int ee = (int)exifIfd + 2 + j * 12;
                if (BitConverter.ToUInt16(tiff, ee) != targetTag)
                {
                    continue;
                }
                ushort type = BitConverter.ToUInt16(tiff, ee + 2);
                return type == 3
                    ? BitConverter.ToUInt16(tiff, ee + 8)
                    : BitConverter.ToUInt32(tiff, ee + 8);
            }
        }
        return null;
    }

    [Fact]
    public async Task Convert_ToTiff_RemoveGpsAndRemoveAll_RespectMetadataMode()
    {
        using var t = new TestFolder();
        string src = t.CreateImage("geo.jpg", 64, 48, MagickFormat.Jpeg, customize: img =>
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Make, "Canon");
            exif.SetValue(ExifTag.Model, "EOS R6");
            exif.SetValue(ExifTag.DateTimeOriginal, "2024:05:17 14:30:45");
            exif.SetValue(ExifTag.ExposureTime, new Rational(1, 250, false));
            exif.SetValue(ExifTag.GPSLatitudeRef, "N");
            exif.SetValue(ExifTag.GPSLatitude, [new Rational(45, 1, false), new Rational(0, 1, false), new Rational(0, 1, false)]);
            exif.SetValue(ExifTag.GPSLongitudeRef, "E");
            exif.SetValue(ExifTag.GPSLongitude, [new Rational(9, 1, false), new Rational(0, 1, false), new Rational(0, 1, false)]);
            img.SetProfile(exif);
        });

        var noGpsSummary = await Convert(t, new ConversionOptions
        {
            TargetFormatId = "tiff",
            MetadataMode = MetadataMode.RemoveGps,
            NamePattern = "{name}_nogps",
        }, src);
        var noGpsPath = noGpsSummary.Outcomes[0].OutputPath!;
        var noGpsItem = ImageInspector.Inspect(noGpsPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new DateTime(2024, 5, 17, 14, 30, 45), noGpsItem.DateTaken);
        Assert.Equal("Canon EOS R6", noGpsItem.CameraModel);
        Assert.False(noGpsItem.HasGps);
        using (var noGpsImg = new MagickImage(noGpsPath))
        {
            Assert.Equal("EOS R6", noGpsImg.GetAttribute("tiff:model"));
            Assert.NotNull(noGpsImg.GetAttribute("exif:ExposureTime"));
            Assert.Null(noGpsImg.GetAttribute("exif:GPSLatitude"));
            Assert.Null(noGpsImg.GetAttribute("exif:GPSLongitude"));
        }

        var strippedSummary = await Convert(t, new ConversionOptions
        {
            TargetFormatId = "tiff",
            MetadataMode = MetadataMode.RemoveAll,
            NamePattern = "{name}_stripped",
        }, src);
        var strippedPath = strippedSummary.Outcomes[0].OutputPath!;
        var strippedItem = ImageInspector.Inspect(strippedPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(strippedItem.DateTaken);
        Assert.Null(strippedItem.CameraModel);
        Assert.False(strippedItem.HasGps);
        using (var strippedImg = new MagickImage(strippedPath))
        {
            Assert.Null(strippedImg.GetAttribute("tiff:make"));
            Assert.Null(strippedImg.GetAttribute("tiff:model"));
            Assert.Null(strippedImg.GetAttribute("exif:DateTimeOriginal"));
            Assert.Null(strippedImg.GetAttribute("exif:GPSLatitude"));
        }
    }

    [Fact]
    public async Task Convert_RawToTiff_KeepAll_PreservesCameraDateGpsAndExposure()
    {
        using var t = new TestFolder();
        string rawPath = t.PathOf("sample.dng");
        RawMetadataTests.WriteDng(rawPath, includeExifAndGps: true);

        var summary = await Convert(t, new ConversionOptions
        {
            TargetFormatId = "tiff",
            MetadataMode = MetadataMode.KeepAll,
            DestinationMode = DestinationMode.OutputFolder,
            OutputFolder = t.PathOf("out"),
        }, rawPath);

        string outputPath = summary.Outcomes[0].OutputPath!;
        var inspected = ImageInspector.Inspect(outputPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InspectionResult.Ok, inspected.Result);
        Assert.Equal(new DateTime(2017, 1, 12, 9, 31, 42), inspected.DateTaken);
        Assert.Equal("Acme Modello 7", inspected.CameraModel);
        Assert.True(inspected.HasGps);

        using var result = new MagickImage(outputPath);
        Assert.Equal("Acme", result.GetAttribute("tiff:make"));
        Assert.Equal("Modello 7", result.GetAttribute("tiff:model"));
        Assert.Equal("2017:01:12 09:31:42", result.GetAttribute("exif:DateTimeOriginal"));
        Assert.NotNull(result.GetAttribute("exif:ExposureTime"));
        Assert.NotNull(result.GetAttribute("exif:FNumber"));
        Assert.Equal("400", result.GetAttribute("exif:ISOSpeedRatings"));
        Assert.NotNull(result.GetAttribute("exif:FocalLength"));
        Assert.Equal("Acme 50mm f/1.8", result.GetAttribute("exif:LensModel"));
        Assert.NotNull(result.GetAttribute("exif:GPSLatitude"));
        Assert.NotNull(result.GetAttribute("exif:GPSLongitude"));
    }
}
