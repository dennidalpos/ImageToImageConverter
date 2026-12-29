using System.Buffers.Binary;
using System.Text;
using ImageMagick;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;

namespace ImageToImageConverter.Core.Tests;

public class RawMetadataTests
{
    [Theory]
    [InlineData("foto.dng")]
    [InlineData("foto.nef")]
    public async Task Raw_DateAndCamera_AreReadAndKept(string name)
    {
        using var t = new TestFolder();
        WriteDng(t.PathOf(name));
        var taken = new DateTime(2017, 1, 12, 9, 31, 42);
        const string camera = "Acme Modello 7";

        var item = ImageInspector.Inspect(t.PathOf(name), t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(taken, item.DateTaken);
        Assert.Equal(camera, item.CameraModel);

        var options = new ConversionOptions { TargetFormatId = "jpeg", DestinationMode = DestinationMode.OutputFolder, OutputFolder = t.PathOf("out") };
        var summary = await ConversionEngine.ConvertAsync([item], options, cancellationToken: TestContext.Current.CancellationToken);
        var output = ImageInspector.Inspect(summary.Outcomes[0].OutputPath!, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(taken, output.DateTaken);
        Assert.Equal(camera, output.CameraModel);
    }

    [Theory]
    [InlineData("foto.dng")]
    [InlineData("foto.nef")]
    [InlineData("foto.arw")]
    public async Task Raw_TiffBased_PreservesGpsAndShootingData_AndRespectsMetadataModes(string name)
    {
        using var t = new TestFolder();
        string rawPath = t.PathOf(name);
        WriteDng(rawPath, includeExifAndGps: true);
        var taken = new DateTime(2017, 1, 12, 9, 31, 42);

        var item = ImageInspector.Inspect(rawPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InspectionResult.Ok, item.Result);
        Assert.Equal(taken, item.DateTaken);
        Assert.Equal("Acme Modello 7", item.CameraModel);
        Assert.True(item.HasGps);

        // KeepAll -> JPEG
        var keepSummary = await ConversionEngine.ConvertAsync([item], new ConversionOptions
        {
            TargetFormatId = "jpeg",
            MetadataMode = MetadataMode.KeepAll,
            DestinationMode = DestinationMode.OutputFolder,
            OutputFolder = t.PathOf("keep"),
        }, cancellationToken: TestContext.Current.CancellationToken);
        string keepPath = keepSummary.Outcomes[0].OutputPath!;
        var keepItem = ImageInspector.Inspect(keepPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(taken, keepItem.DateTaken);
        Assert.Equal("Acme Modello 7", keepItem.CameraModel);
        Assert.True(keepItem.HasGps);

        using (var keepImg = new MagickImage(keepPath))
        {
            var exif = keepImg.GetExifProfile();
            Assert.NotNull(exif);
            Assert.Equal("Acme", exif.GetValue(ExifTag.Make)?.Value);
            Assert.Equal("Modello 7", exif.GetValue(ExifTag.Model)?.Value);
            Assert.Equal("2017:01:12 09:31:42", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
            Assert.Equal(new Rational(1, 250, false), exif.GetValue(ExifTag.ExposureTime)?.Value);
            Assert.Equal(new Rational(28, 10, false), exif.GetValue(ExifTag.FNumber)?.Value);
            Assert.Equal([(ushort)400], exif.GetValue(ExifTag.ISOSpeedRatings)?.Value!);
            Assert.Equal(new Rational(50, 1, false), exif.GetValue(ExifTag.FocalLength)?.Value);
            Assert.Equal((ushort)50, exif.GetValue(ExifTag.FocalLengthIn35mmFilm)?.Value);
            Assert.Equal("Acme", exif.GetValue(ExifTag.LensMake)?.Value);
            Assert.Equal("Acme 50mm f/1.8", exif.GetValue(ExifTag.LensModel)?.Value);
            Assert.Equal(new SignedRational(-1, 3, false), exif.GetValue(ExifTag.ExposureBiasValue)?.Value);
            Assert.Equal("N", exif.GetValue(ExifTag.GPSLatitudeRef)?.Value);
            Assert.Equal([new Rational(45, 1, false), new Rational(28, 1, false), new Rational(1234, 100, false)],
                exif.GetValue(ExifTag.GPSLatitude)?.Value!);
            Assert.Equal("E", exif.GetValue(ExifTag.GPSLongitudeRef)?.Value);
            Assert.Equal([new Rational(9, 1, false), new Rational(11, 1, false), new Rational(5678, 100, false)],
                exif.GetValue(ExifTag.GPSLongitude)?.Value!);
            Assert.Equal((byte)0, exif.GetValue(ExifTag.GPSAltitudeRef)?.Value);
            Assert.Equal(new Rational(1225, 10, false), exif.GetValue(ExifTag.GPSAltitude)?.Value);
        }

        // RemoveGps -> JPEG
        var noGpsSummary = await ConversionEngine.ConvertAsync([item], new ConversionOptions
        {
            TargetFormatId = "jpeg",
            MetadataMode = MetadataMode.RemoveGps,
            DestinationMode = DestinationMode.OutputFolder,
            OutputFolder = t.PathOf("nogps"),
        }, cancellationToken: TestContext.Current.CancellationToken);
        string noGpsPath = noGpsSummary.Outcomes[0].OutputPath!;
        var noGpsItem = ImageInspector.Inspect(noGpsPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(taken, noGpsItem.DateTaken);
        Assert.Equal("Acme Modello 7", noGpsItem.CameraModel);
        Assert.False(noGpsItem.HasGps);

        using (var noGpsImg = new MagickImage(noGpsPath))
        {
            var exif = noGpsImg.GetExifProfile();
            Assert.NotNull(exif);
            Assert.Equal("Acme", exif.GetValue(ExifTag.Make)?.Value);
            Assert.Equal(new Rational(1, 250, false), exif.GetValue(ExifTag.ExposureTime)?.Value);
            Assert.Equal(new Rational(50, 1, false), exif.GetValue(ExifTag.FocalLength)?.Value);
            Assert.Equal("Acme 50mm f/1.8", exif.GetValue(ExifTag.LensModel)?.Value);
            Assert.Null(exif.GetValue(ExifTag.GPSLatitude));
            Assert.Null(exif.GetValue(ExifTag.GPSLongitude));
            Assert.Null(exif.GetValue(ExifTag.GPSAltitude));
        }

        // RemoveAll -> WebP
        var strippedSummary = await ConversionEngine.ConvertAsync([item], new ConversionOptions
        {
            TargetFormatId = "webp",
            MetadataMode = MetadataMode.RemoveAll,
            DestinationMode = DestinationMode.OutputFolder,
            OutputFolder = t.PathOf("stripped"),
        }, cancellationToken: TestContext.Current.CancellationToken);
        using var strippedImg = new MagickImage(strippedSummary.Outcomes[0].OutputPath!);
        Assert.Null(strippedImg.GetExifProfile());
    }

    [Fact]
    public void Raw_BigEndianTiff_ReadsInlineShortsAndMetadata()
    {
        using var t = new TestFolder();
        string path = t.PathOf("bigendian.pef");
        WriteBigEndianMetadataTiff(path);

        var exif = RawMetadata.ReadExifFromFile(path);

        Assert.NotNull(exif);
        Assert.Equal("Pentax", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("K-1 Mark II", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal("2025:03:10 11:22:33", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal(new Rational(1, 500, false), exif.GetValue(ExifTag.ExposureTime)?.Value);
        Assert.Equal([(ushort)800], exif.GetValue(ExifTag.ISOSpeedRatings)?.Value!);
        Assert.Equal((ushort)35, exif.GetValue(ExifTag.FocalLengthIn35mmFilm)?.Value);
        Assert.Equal("N", exif.GetValue(ExifTag.GPSLatitudeRef)?.Value);
        Assert.Equal((byte)0, exif.GetValue(ExifTag.GPSAltitudeRef)?.Value);
    }

    [Fact]
    public void Raw_CanonCr3_ReadsCmt1Cmt2Cmt4Metadata()
    {
        using var t = new TestFolder();
        string path = t.PathOf("sample.cr3");
        File.WriteAllBytes(path, BuildSyntheticCr3());

        var exif = RawMetadata.ReadExifFromFile(path);

        Assert.NotNull(exif);
        Assert.Equal("Canon", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("EOS R6", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal("2024:09:05 16:45:10", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal(new Rational(1, 125, false), exif.GetValue(ExifTag.ExposureTime)?.Value);
        Assert.Equal(new Rational(40, 10, false), exif.GetValue(ExifTag.FNumber)?.Value);
        Assert.Equal([(ushort)200], exif.GetValue(ExifTag.ISOSpeedRatings)?.Value!);
        Assert.Equal(new Rational(35, 1, false), exif.GetValue(ExifTag.FocalLength)?.Value);
        Assert.Equal("Canon", exif.GetValue(ExifTag.LensMake)?.Value);
        Assert.Equal("RF35mm F1.8 MACRO IS STM", exif.GetValue(ExifTag.LensModel)?.Value);
        Assert.Equal("N", exif.GetValue(ExifTag.GPSLatitudeRef)?.Value);
        Assert.Equal([new Rational(45, 1, false), new Rational(28, 1, false), new Rational(0, 1, false)],
            exif.GetValue(ExifTag.GPSLatitude)?.Value!);
        Assert.Equal("E", exif.GetValue(ExifTag.GPSLongitudeRef)?.Value);
        Assert.Equal([new Rational(9, 1, false), new Rational(11, 1, false), new Rational(0, 1, false)],
            exif.GetValue(ExifTag.GPSLongitude)?.Value!);
    }

    [Fact]
    public void Raw_MalformedTiffAndCr3_DoNotThrowOrHang()
    {
        using var t = new TestFolder();

        // TIFF troncato con offset fuori scala.
        string badTiff = t.PathOf("bad.nef");
        File.WriteAllBytes(badTiff, [(byte)'I', (byte)'I', 42, 0, 0xFF, 0xFF, 0xFF, 0x7F]);
        Assert.Null(RawMetadata.ReadExifFromFile(badTiff));

        // TIFF con razionale a denominatore zero e count enorme.
        string zeroDenTiff = t.PathOf("zeroden.dng");
        File.WriteAllBytes(zeroDenTiff, BuildFullTiff(littleEndian: true, [],
        [
            (0x829A, 5, 1, Rat(1, 0, true)),      // ExposureTime 1/0 -> ignorato
            (0x829D, 5, 1, Rat(28, 10, true)),    // FNumber 2.8 -> valido
            (0x9003, 2, 500_000, [0]),            // count enorme -> ignorato
        ], []));
        var zeroDenExif = RawMetadata.ReadExifFromFile(zeroDenTiff);
        Assert.NotNull(zeroDenExif);
        Assert.Null(zeroDenExif.GetValue(ExifTag.ExposureTime));
        Assert.Equal(new Rational(28, 10, false), zeroDenExif.GetValue(ExifTag.FNumber)?.Value);

        // CR3 con box di dimensione inferiore a 8 (malformato).
        string badCr3 = t.PathOf("bad.cr3");
        using (var ms = new MemoryStream())
        {
            ms.Write(IsoBox("ftyp", [..(Encoding.ASCII.GetBytes("crx ")), 0, 0, 0, 0]));
            ms.Write([0, 0, 0, 4, (byte)'m', (byte)'o', (byte)'o', (byte)'v']);
            File.WriteAllBytes(badCr3, ms.ToArray());
        }
        Assert.Null(RawMetadata.ReadExifFromFile(badCr3));

        // File inesistente.
        Assert.Null(RawMetadata.ReadExifFromFile(t.PathOf("missing.arw")));

        // RAF con offset JPEG fuori scala.
        string badRaf = t.PathOf("bad.raf");
        var rafHeader = new byte[96];
        "FUJIFILMCCD-RAW"u8.CopyTo(rafHeader);
        BinaryPrimitives.WriteUInt32BigEndian(rafHeader.AsSpan(84, 4), 148);
        BinaryPrimitives.WriteUInt32BigEndian(rafHeader.AsSpan(88, 4), 10_000);
        File.WriteAllBytes(badRaf, rafHeader);
        Assert.Null(RawMetadata.ReadExifFromFile(badRaf));
    }

    [Fact]
    public void Raw_FujifilmRaf_ReadsEmbeddedJpegApp1Exif()
    {
        using var t = new TestFolder();
        string path = t.PathOf("sample.raf");
        byte[] jpeg = BuildJpegWithApp1Exif(BuildFullTiff(
            littleEndian: true,
            [
                (0x010F, 2, 9, Ascii("FUJIFILM")),
                (0x0110, 2, 5, Ascii("X-E1")),
            ],
            [
                (0x829A, 5, 1, Rat(1, 30, true)),
                (0x829D, 5, 1, Rat(80, 10, true)),
                (0x8827, 3, 1, U16(3200, true)),
                (0x9003, 2, 20, Ascii("2012:11:08 14:57:15")),
                (0x920A, 5, 1, Rat(55, 1, true)),
                (0xA433, 2, 9, Ascii("FUJIFILM")),
                (0xA434, 2, 25, Ascii("XF18-55mmF2.8-4 R LM OIS")),
            ],
            []));

        var raf = new byte[148 + jpeg.Length];
        "FUJIFILMCCD-RAW"u8.CopyTo(raf);
        BinaryPrimitives.WriteUInt32BigEndian(raf.AsSpan(84, 4), 148);
        BinaryPrimitives.WriteUInt32BigEndian(raf.AsSpan(88, 4), (uint)jpeg.Length);
        jpeg.CopyTo(raf, 148);
        File.WriteAllBytes(path, raf);

        var exif = RawMetadata.ReadExifFromFile(path);

        Assert.NotNull(exif);
        Assert.Equal("FUJIFILM", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("X-E1", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal("2012:11:08 14:57:15", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        Assert.Equal(new Rational(1, 30, false), exif.GetValue(ExifTag.ExposureTime)?.Value);
        Assert.Equal(new Rational(80, 10, false), exif.GetValue(ExifTag.FNumber)?.Value);
        Assert.Equal([(ushort)3200], exif.GetValue(ExifTag.ISOSpeedRatings)?.Value!);
        Assert.Equal(new Rational(55, 1, false), exif.GetValue(ExifTag.FocalLength)?.Value);
        Assert.Equal("FUJIFILM", exif.GetValue(ExifTag.LensMake)?.Value);
        Assert.Equal("XF18-55mmF2.8-4 R LM OIS", exif.GetValue(ExifTag.LensModel)?.Value);
    }

    [Fact]
    public void Raw_PanasonicRw2_FillsMissingIsoFromJpgFromRaw()
    {
        using var t = new TestFolder();
        string path = t.PathOf("sample.rw2");
        byte[] embeddedJpeg = BuildJpegWithApp1Exif(BuildFullTiff(
            littleEndian: true,
            [
                (0x010F, 2, 10, Ascii("Panasonic")),
                (0x0110, 2, 8, Ascii("DMC-LX7")),
            ],
            [
                (0x829A, 5, 1, Rat(1, 60, true)),
                (0x829D, 5, 1, Rat(14, 10, true)),
                (0x8827, 3, 1, U16(160, true)),
                (0x9003, 2, 20, Ascii("2014:11:19 23:07:44")),
                (0x920A, 5, 1, Rat(47, 10, true)),
            ],
            []));

        // Costruisce un contenitore RW2 minimale ("IIU\0") con IFD0 contenente tag 0x002E (JpgFromRaw) e ExifIFD senza ISO.
        const uint ifd0Off = 8;
        const int ifd0Count = 4; // Make, Model, JpgFromRaw (0x002E), ExifIFD (0x8769)
        uint exifOff = ifd0Off + 2 + ifd0Count * 12 + 4;
        const int exifCount = 1; // ExposureTime soltanto
        uint dataStart = exifOff + 2 + exifCount * 12 + 4;

        using var ms = new MemoryStream();
        using var data = new MemoryStream();
        void WriteU16(Stream s, ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(b, v); s.Write(b); }
        void WriteU32(Stream s, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, v); s.Write(b); }
        uint AddData(byte[] bytes)
        {
            uint off = dataStart + (uint)data.Position;
            data.Write(bytes);
            if ((bytes.Length & 1) != 0) data.WriteByte(0);
            return off;
        }

        byte[] makeB = Ascii("Panasonic");
        uint makeOff = AddData(makeB);
        byte[] modelB = Ascii("DMC-LX7");
        uint modelOff = AddData(modelB);
        uint expOff = AddData(Rat(10, 600, true));
        uint jpgOff = AddData(embeddedJpeg);

        ms.Write("IIU\0"u8);
        WriteU32(ms, ifd0Off);
        WriteU16(ms, ifd0Count);
        WriteU16(ms, 0x002E); WriteU16(ms, 7); WriteU32(ms, (uint)embeddedJpeg.Length); WriteU32(ms, jpgOff);
        WriteU16(ms, 0x010F); WriteU16(ms, 2); WriteU32(ms, (uint)makeB.Length); WriteU32(ms, makeOff);
        WriteU16(ms, 0x0110); WriteU16(ms, 2); WriteU32(ms, (uint)modelB.Length); WriteU32(ms, modelOff);
        WriteU16(ms, 0x8769); WriteU16(ms, 4); WriteU32(ms, 1); WriteU32(ms, exifOff);
        WriteU32(ms, 0);

        WriteU16(ms, exifCount);
        WriteU16(ms, 0x829A); WriteU16(ms, 5); WriteU32(ms, 1); WriteU32(ms, expOff);
        WriteU32(ms, 0);

        ms.Write(data.ToArray());
        File.WriteAllBytes(path, ms.ToArray());

        var exif = RawMetadata.ReadExifFromFile(path);

        Assert.NotNull(exif);
        Assert.Equal("Panasonic", exif.GetValue(ExifTag.Make)?.Value);
        Assert.Equal("DMC-LX7", exif.GetValue(ExifTag.Model)?.Value);
        Assert.Equal(new Rational(10, 600, false), exif.GetValue(ExifTag.ExposureTime)?.Value);
        Assert.Equal([(ushort)160], exif.GetValue(ExifTag.ISOSpeedRatings)?.Value!);
        Assert.Equal(new Rational(14, 10, false), exif.GetValue(ExifTag.FNumber)?.Value);
        Assert.Equal("2014:11:19 23:07:44", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
    }

    private static byte[] BuildJpegWithApp1Exif(byte[] tiffPayload)
    {
        int segLen = 2 + 6 + tiffPayload.Length;
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8, 0xFF, 0xE1]);
        Span<byte> lenBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lenBuf, (ushort)segLen);
        ms.Write(lenBuf);
        ms.Write("Exif\0\0"u8);
        ms.Write(tiffPayload);
        ms.Write([0xFF, 0xD9]);
        return ms.ToArray();
    }

    /// <summary>DNG minimo (mosaico a 16 bit non compresso) con marca, modello, data e opzionalmente ExifIFD + GPSIFD.</summary>
    internal static void WriteDng(string path, bool includeExifAndGps = false)
    {
        const int width = 64, height = 48;
        static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s + "\0");
        static byte[] Short(params int[] v) => v.SelectMany(x => BitConverter.GetBytes((ushort)x)).ToArray();
        static byte[] Long(params int[] v) => v.SelectMany(BitConverter.GetBytes).ToArray();
        static byte[] Fraction(params int[] v) => Long(v.SelectMany(x => new[] { x, 1 }).ToArray());

        // Tipi TIFF: 1 byte, 2 testo, 3 short, 4 long, 5 razionale, 10 razionale con segno.
        var ifd0 = new List<(int Tag, int Type, int Count, byte[] Data)>
        {
            (254, 4, 1, Long(0)),
            (256, 4, 1, Long(width)),
            (257, 4, 1, Long(height)),
            (258, 3, 1, Short(16)),
            (259, 3, 1, Short(1)),
            (262, 3, 1, Short(32803)),
            (271, 2, 5, Ascii("Acme")),
            (272, 2, 10, Ascii("Modello 7")),
            (273, 4, 1, Long(0)),
            (274, 3, 1, Short(1)),
            (277, 3, 1, Short(1)),
            (278, 4, 1, Long(height)),
            (279, 4, 1, Long(width * height * 2)),
            (306, 2, 20, Ascii("2017:01:12 09:31:42")),
            (33421, 3, 2, Short(2, 2)),
            (33422, 1, 4, [0, 1, 1, 2]),
            (50706, 1, 4, [1, 4, 0, 0]),
            (50708, 2, 14, Ascii("Acme Sensore7")),
            (50721, 10, 9, Fraction(1, 0, 0, 0, 1, 0, 0, 0, 1)),
            (50728, 5, 3, Fraction(1, 1, 1)),
        };

        var exifIfd = new List<(int Tag, int Type, int Count, byte[] Data)>();
        var gpsIfd = new List<(int Tag, int Type, int Count, byte[] Data)>();
        if (includeExifAndGps)
        {
            ifd0.Add((0x8769, 4, 1, Long(0)));
            ifd0.Add((0x8825, 4, 1, Long(0)));

            exifIfd.AddRange([
                (0x829A, 5, 1, Rat(1, 250, true)),
                (0x829D, 5, 1, Rat(28, 10, true)),
                (0x8827, 3, 1, Short(400)),
                (0x9003, 2, 20, Ascii("2017:01:12 09:31:42")),
                (0x9204, 10, 1, SRat(-1, 3, true)),
                (0x920A, 5, 1, Rat(50, 1, true)),
                (0xA405, 3, 1, Short(50)),
                (0xA433, 2, 5, Ascii("Acme")),
                (0xA434, 2, 16, Ascii("Acme 50mm f/1.8")),
            ]);

            gpsIfd.AddRange([
                (0x0001, 2, 2, Ascii("N")),
                (0x0002, 5, 3, [.. Rat(45, 1, true), .. Rat(28, 1, true), .. Rat(1234, 100, true)]),
                (0x0003, 2, 2, Ascii("E")),
                (0x0004, 5, 3, [.. Rat(9, 1, true), .. Rat(11, 1, true), .. Rat(5678, 100, true)]),
                (0x0005, 1, 1, [0]),
                (0x0006, 5, 1, Rat(1225, 10, true)),
            ]);
        }

        static int Padded(int len) => len > 4 ? len + (len % 2) : 0;

        int ifd0Offset = 8;
        int ifd0Size = 2 + ifd0.Count * 12 + 4;
        int exifIfdOffset = ifd0Offset + ifd0Size;
        int exifIfdSize = includeExifAndGps ? 2 + exifIfd.Count * 12 + 4 : 0;
        int gpsIfdOffset = exifIfdOffset + exifIfdSize;
        int gpsIfdSize = includeExifAndGps ? 2 + gpsIfd.Count * 12 + 4 : 0;
        int extraStart = gpsIfdOffset + gpsIfdSize;
        int extraSize = ifd0.Sum(e => Padded(e.Data.Length))
            + exifIfd.Sum(e => Padded(e.Data.Length))
            + gpsIfd.Sum(e => Padded(e.Data.Length));
        int pixelStart = extraStart + extraSize;

        using var writer = new BinaryWriter(File.Create(path));
        var extra = new MemoryStream();

        void WriteIfd(List<(int Tag, int Type, int Count, byte[] Data)> entries)
        {
            writer.Write((ushort)entries.Count);
            foreach (var (tag, type, count, data) in entries)
            {
                writer.Write((ushort)tag);
                writer.Write((ushort)type);
                writer.Write(count);
                if (tag == 273)
                {
                    writer.Write(pixelStart);
                }
                else if (tag == 0x8769)
                {
                    writer.Write(exifIfdOffset);
                }
                else if (tag == 0x8825)
                {
                    writer.Write(gpsIfdOffset);
                }
                else if (data.Length <= 4)
                {
                    writer.Write(data);
                    writer.Write(new byte[4 - data.Length]);
                }
                else
                {
                    writer.Write(extraStart + (int)extra.Length);
                    extra.Write(data);
                    extra.Write(new byte[data.Length % 2]);
                }
            }
            writer.Write(0);
        }

        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(ifd0Offset);
        WriteIfd(ifd0);
        if (includeExifAndGps)
        {
            WriteIfd(exifIfd);
            WriteIfd(gpsIfd);
        }
        writer.Write(extra.ToArray());
        for (int i = 0; i < width * height; i++)
        {
            writer.Write((ushort)20000);
        }
    }

    private static void WriteBigEndianMetadataTiff(string path)
    {
        byte[] bytes = BuildFullTiff(
            littleEndian: false,
            [
                (0x010F, 2, 7, Ascii("Pentax")),
                (0x0110, 2, 12, Ascii("K-1 Mark II")),
            ],
            [
                (0x829A, 5, 1, Rat(1, 500, false)),
                (0x8827, 3, 1, U16(800, false)),
                (0x9003, 2, 20, Ascii("2025:03:10 11:22:33")),
                (0xA405, 3, 1, U16(35, false)),
            ],
            [
                (0x0001, 2, 2, Ascii("N")),
                (0x0005, 1, 1, [0]),
            ]);
        File.WriteAllBytes(path, bytes);
    }

    private static byte[] BuildSyntheticCr3()
    {
        byte[] ftyp = IsoBox("ftyp", [.. Encoding.ASCII.GetBytes("crx "), 0, 0, 0, 1, .. Encoding.ASCII.GetBytes("crx "), .. Encoding.ASCII.GetBytes("isom")]);

        // Un UUID estraneo prima di quello Canon: deve essere ignorato.
        byte[] dummyUuid = IsoBox("uuid", [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 0xAA, 0xBB]);

        byte[] canonUuidId =
        [
            0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0,
            0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48,
        ];

        byte[] cmt1 = IsoBox("CMT1", BuildSingleIfdTiff(true,
        [
            (0x010F, 2, 6, Ascii("Canon")),
            (0x0110, 2, 7, Ascii("EOS R6")),
        ], isRootIfd0: true));

        byte[] cmt2 = IsoBox("CMT2", BuildSingleIfdTiff(true,
        [
            (0x829A, 5, 1, Rat(1, 125, true)),
            (0x829D, 5, 1, Rat(40, 10, true)),
            (0x8827, 3, 1, U16(200, true)),
            (0x9003, 2, 20, Ascii("2024:09:05 16:45:10")),
            (0x920A, 5, 1, Rat(35, 1, true)),
            (0xA433, 2, 6, Ascii("Canon")),
            (0xA434, 2, 25, Ascii("RF35mm F1.8 MACRO IS STM")),
        ], isRootIfd0: false));

        byte[] cmt4 = IsoBox("CMT4", BuildSingleIfdTiff(true,
        [
            (0x0001, 2, 2, Ascii("N")),
            (0x0002, 5, 3, [.. Rat(45, 1, true), .. Rat(28, 1, true), .. Rat(0, 1, true)]),
            (0x0003, 2, 2, Ascii("E")),
            (0x0004, 5, 3, [.. Rat(9, 1, true), .. Rat(11, 1, true), .. Rat(0, 1, true)]),
        ], isRootIfd0: false));

        // Usa un box largesize (64-bit) attorno a CMT1 per coprire anche il ramo size==1.
        byte[] canonUuid = IsoBoxLarge("uuid", [.. canonUuidId, .. cmt1, .. cmt2, .. cmt4]);
        byte[] moov = IsoBox("moov", [.. dummyUuid, .. canonUuid]);
        return [.. ftyp, .. moov];
    }

    private static byte[] IsoBox(string type, byte[] payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
        payload.CopyTo(box, 8);
        return box;
    }

    private static byte[] IsoBoxLarge(string type, byte[] payload)
    {
        var box = new byte[16 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), 1);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt64BigEndian(box.AsSpan(8, 8), (ulong)box.Length);
        payload.CopyTo(box, 16);
        return box;
    }

    private static byte[] BuildSingleIfdTiff(
        bool littleEndian, List<(ushort Tag, ushort Type, uint Count, byte[] Data)> entries, bool isRootIfd0)
    {
        _ = isRootIfd0;
        return BuildFullTiff(littleEndian, entries, [], []);
    }

    private static byte[] BuildFullTiff(
        bool littleEndian,
        List<(ushort Tag, ushort Type, uint Count, byte[] Data)> ifd0Base,
        List<(ushort Tag, ushort Type, uint Count, byte[] Data)> exifIfd,
        List<(ushort Tag, ushort Type, uint Count, byte[] Data)> gpsIfd)
    {
        var ifd0 = new List<(ushort Tag, ushort Type, uint Count, byte[] Data)>(ifd0Base);
        if (exifIfd.Count > 0)
        {
            ifd0.Add((0x8769, 4, 1, U32(0, littleEndian)));
        }
        if (gpsIfd.Count > 0)
        {
            ifd0.Add((0x8825, 4, 1, U32(0, littleEndian)));
        }

        int ifd0Off = 8;
        int ifd0Size = 2 + ifd0.Count * 12 + 4;
        int exifOff = ifd0Off + ifd0Size;
        int exifSize = exifIfd.Count > 0 ? 2 + exifIfd.Count * 12 + 4 : 0;
        int gpsOff = exifOff + exifSize;
        int gpsSize = gpsIfd.Count > 0 ? 2 + gpsIfd.Count * 12 + 4 : 0;
        int extraStart = gpsOff + gpsSize;

        using var ms = new MemoryStream();
        using var extra = new MemoryStream();

        void WriteU16(ushort v)
        {
            Span<byte> b = stackalloc byte[2];
            if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(b, v);
            else BinaryPrimitives.WriteUInt16BigEndian(b, v);
            ms.Write(b);
        }

        void WriteU32(uint v)
        {
            Span<byte> b = stackalloc byte[4];
            if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(b, v);
            else BinaryPrimitives.WriteUInt32BigEndian(b, v);
            ms.Write(b);
        }

        void WriteIfd(List<(ushort Tag, ushort Type, uint Count, byte[] Data)> entries)
        {
            WriteU16((ushort)entries.Count);
            foreach (var (tag, type, count, data) in entries)
            {
                WriteU16(tag);
                WriteU16(type);
                WriteU32(count);
                if (tag == 0x8769)
                {
                    WriteU32((uint)exifOff);
                }
                else if (tag == 0x8825)
                {
                    WriteU32((uint)gpsOff);
                }
                else if (data.Length <= 4)
                {
                    ms.Write(data);
                    for (int p = data.Length; p < 4; p++)
                    {
                        ms.WriteByte(0);
                    }
                }
                else
                {
                    WriteU32((uint)(extraStart + extra.Length));
                    extra.Write(data);
                    if ((data.Length & 1) != 0)
                    {
                        extra.WriteByte(0);
                    }
                }
            }
            WriteU32(0);
        }

        ms.Write(littleEndian ? "II*\0"u8 : "MM\0*"u8);
        WriteU32((uint)ifd0Off);
        WriteIfd(ifd0);
        if (exifIfd.Count > 0)
        {
            WriteIfd(exifIfd);
        }
        if (gpsIfd.Count > 0)
        {
            WriteIfd(gpsIfd);
        }
        ms.Write(extra.ToArray());
        return ms.ToArray();
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s + "\0");

    private static byte[] U16(ushort v, bool le)
    {
        var b = new byte[2];
        if (le) BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        else BinaryPrimitives.WriteUInt16BigEndian(b, v);
        return b;
    }

    private static byte[] U32(uint v, bool le)
    {
        var b = new byte[4];
        if (le) BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        else BinaryPrimitives.WriteUInt32BigEndian(b, v);
        return b;
    }

    private static byte[] Rat(uint num, uint den, bool le)
    {
        var b = new byte[8];
        if (le)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), num);
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4, 4), den);
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(0, 4), num);
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4, 4), den);
        }
        return b;
    }

    private static byte[] SRat(int num, int den, bool le)
    {
        var b = new byte[8];
        if (le)
        {
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0, 4), num);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4, 4), den);
        }
        else
        {
            BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(0, 4), num);
            BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4, 4), den);
        }
        return b;
    }
}
