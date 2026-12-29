using System.Buffers.Binary;
using System.Text;
using ImageMagick;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Scanning;

namespace ImageToImageConverter.Core.Tests;

public class InspectionTests
{
    [Fact]
    public void Registry_HasCommonReadableAndWritableFormats()
    {
        foreach (var id in new[] { "jpeg", "png", "webp", "avif", "tiff", "bmp", "gif", "jxl" })
        {
            var f = FormatRegistry.GetById(id);
            Assert.NotNull(f);
            Assert.True(f!.CanRead, id + " leggibile");
            Assert.True(f.CanWrite, id + " scrivibile");
        }
        Assert.True(FormatRegistry.GetById("heic")!.CanRead);
        Assert.False(FormatRegistry.GetById("raw")!.CanWrite);
        Assert.Equal("jpeg", FormatRegistry.GetByExtension(".JPEG")!.Id);
    }

    [Theory]
    [InlineData(MagickFormat.Jpeg, "jpeg")]
    [InlineData(MagickFormat.Png, "png")]
    [InlineData(MagickFormat.WebP, "webp")]
    [InlineData(MagickFormat.Gif, "gif")]
    [InlineData(MagickFormat.Bmp, "bmp")]
    [InlineData(MagickFormat.Tiff, "tiff")]
    [InlineData(MagickFormat.Avif, "avif")]
    [InlineData(MagickFormat.Jxl, "jxl")]
    public void MagicDetector_RecognizesFormats(MagickFormat format, string expectedId)
    {
        using var t = new TestFolder();
        string path = t.CreateImage("img.bin", format: format);
        Assert.Equal(expectedId, MagicDetector.Detect(path).FormatId);
    }

    [Fact]
    public void Inspect_ValidFile_ReadsDimensions()
    {
        using var t = new TestFolder();
        string path = t.CreateImage("a.png", 120, 80);
        var item = ImageInspector.Inspect(path, t.Root, deepCheck: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InspectionResult.Ok, item.Result);
        Assert.Equal(120u, item.Width);
        Assert.Equal(80u, item.Height);
        Assert.Equal("png", item.DetectedFormatId);
    }

    [Fact]
    public void Inspect_MisnamedFile_IsFlaggedButReadable()
    {
        using var t = new TestFolder();
        string path = t.CreateImage("foto.heic", format: MagickFormat.Jpeg);
        var item = ImageInspector.Inspect(path, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InspectionResult.ExtensionMismatch, item.Result);
        Assert.Equal("jpeg", item.DetectedFormatId);
        Assert.True(item.Width > 0);
    }

    [Fact]
    public void Inspect_EmptyOrCorrupted_IsUnreadable()
    {
        using var t = new TestFolder();
        File.WriteAllBytes(t.PathOf("vuoto.jpg"), []);
        File.WriteAllBytes(t.PathOf("rotto.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4, 5, 6]);
        Assert.Equal(InspectionResult.Unreadable, ImageInspector.Inspect(t.PathOf("vuoto.jpg"), t.Root, cancellationToken: TestContext.Current.CancellationToken).Result);
        Assert.Equal(InspectionResult.Unreadable, ImageInspector.Inspect(t.PathOf("rotto.png"), t.Root, cancellationToken: TestContext.Current.CancellationToken).Result);
    }

    [Fact]
    public void Scanner_FindsSupportedFiles_RespectingRecursion()
    {
        using var t = new TestFolder();
        t.CreateImage("a.png");
        t.CreateImage(Path.Combine("sub", "b.jpg"), format: MagickFormat.Jpeg);
        File.WriteAllText(t.PathOf("note.txt"), "x");
        File.WriteAllText(t.PathOf(".a.jpg.1234.tmp"), "x");

        Assert.Single(FileScanner.Scan([t.Root], includeSubfolders: false, cancellationToken: TestContext.Current.CancellationToken));
        var all = FileScanner.Scan([t.Root, t.PathOf("a.png")], includeSubfolders: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, all.Count);
        Assert.All(all, f => Assert.Equal(t.Root, f.RootFolder));
    }

    [Fact]
    public void Inspect_WebpWithExif_ReadsMetadataAndSwapsDimensions()
    {
        using var t = new TestFolder();
        string path = t.CreateImage("foto.webp", 80, 40, MagickFormat.WebP, customize: img =>
        {
            img.Orientation = Orientation.RightTop;
            img.SetProfile(CreateSampleExif(orientation: 6));
        });

        var item = ImageInspector.Inspect(path, t.Root, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(InspectionResult.Ok, item.Result);
        Assert.Equal("webp", item.DetectedFormatId);
        Assert.Equal(40u, item.Width);
        Assert.Equal(80u, item.Height);
        Assert.Equal(new DateTime(2024, 5, 17, 14, 30, 45), item.DateTaken);
        Assert.Equal("Canon EOS R6", item.CameraModel);
        Assert.True(item.HasGps);
    }

    [Fact]
    public void Inspect_WebpWithoutExif_ReturnsDimensionsAndEmptyMetadata()
    {
        using var t = new TestFolder();
        string path = t.CreateImage("plain.webp", 80, 40, MagickFormat.WebP);

        var item = ImageInspector.Inspect(path, t.Root, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(InspectionResult.Ok, item.Result);
        Assert.Equal("webp", item.DetectedFormatId);
        Assert.Equal(80u, item.Width);
        Assert.Equal(40u, item.Height);
        Assert.Null(item.DateTaken);
        Assert.Null(item.CameraModel);
        Assert.False(item.HasGps);
    }

    [Fact]
    public void Inspect_AnimatedWebpWithExif_ReadsMetadataAndDimensions()
    {
        using var t = new TestFolder();
        string path = t.PathOf("anim.webp");
        using (var col = new MagickImageCollection())
        {
            var f1 = new MagickImage(MagickColors.Red, 80, 40) { AnimationDelay = 10, Orientation = Orientation.RightTop };
            f1.SetProfile(CreateSampleExif(orientation: 6));
            var f2 = new MagickImage(MagickColors.Green, 80, 40) { AnimationDelay = 10 };
            col.Add(f1);
            col.Add(f2);
            col.Write(path, MagickFormat.WebP);
        }

        var item = ImageInspector.Inspect(path, t.Root, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(InspectionResult.Ok, item.Result);
        Assert.Equal("webp", item.DetectedFormatId);
        Assert.Equal(40u, item.Width);
        Assert.Equal(80u, item.Height);
        Assert.Equal(new DateTime(2024, 5, 17, 14, 30, 45), item.DateTaken);
        Assert.Equal("Canon EOS R6", item.CameraModel);
        Assert.True(item.HasGps);
    }

    [Fact]
    public void Inspect_WebpExifChunk_HandlesBothPrefixedAndRawTiff()
    {
        using var t = new TestFolder();
        string basePath = t.CreateImage("base.webp", 80, 40, MagickFormat.WebP);
        byte[] baseWebp = File.ReadAllBytes(basePath);
        byte[] prefixedExif = CreateSampleExif(orientation: 6).ToByteArray()!;
        Assert.Equal("Exif\0\0"u8.ToArray(), prefixedExif[..6]);
        byte[] rawTiffExif = prefixedExif[6..];

        string rawPath = t.PathOf("raw_tiff.webp");
        string prefixedPath = t.PathOf("prefixed.webp");
        File.WriteAllBytes(rawPath, AppendRiffChunk(baseWebp, "EXIF"u8, rawTiffExif));
        File.WriteAllBytes(prefixedPath, AppendRiffChunk(baseWebp, "EXIF"u8, prefixedExif));

        var rawItem = ImageInspector.Inspect(rawPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        var prefixedItem = ImageInspector.Inspect(prefixedPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);

        foreach (var item in new[] { rawItem, prefixedItem })
        {
            Assert.Equal(InspectionResult.Ok, item.Result);
            Assert.Equal(40u, item.Width);
            Assert.Equal(80u, item.Height);
            Assert.Equal(new DateTime(2024, 5, 17, 14, 30, 45), item.DateTaken);
            Assert.Equal("Canon EOS R6", item.CameraModel);
            Assert.True(item.HasGps);
        }
    }

    [Fact]
    public void Inspect_WebpMalformedOrTruncated_DoesNotCrash()
    {
        using var t = new TestFolder();
        string basePath = t.CreateImage("base.webp", 80, 40, MagickFormat.WebP);
        byte[] baseWebp = File.ReadAllBytes(basePath);

        // Chunk EXIF con payload non-EXIF.
        string badPayloadPath = t.PathOf("bad_payload.webp");
        File.WriteAllBytes(badPayloadPath, AppendRiffChunk(baseWebp, "EXIF"u8, "NOT-EXIF-DATA"u8));

        // Chunk EXIF con chunkSize enorme (superiore alla lunghezza del file).
        string hugeChunkPath = t.PathOf("huge_chunk.webp");
        var huge = new byte[baseWebp.Length + 8];
        baseWebp.CopyTo(huge, 0);
        "EXIF"u8.CopyTo(huge.AsSpan(baseWebp.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(baseWebp.Length + 4), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(4), (uint)(huge.Length - 8));
        File.WriteAllBytes(hugeChunkPath, huge);

        // File RIFF troncato.
        string truncatedPath = t.PathOf("truncated.webp");
        File.WriteAllBytes(truncatedPath, baseWebp[..16]);

        // Prefisso "Exif\0\0" senza header TIFF valido.
        string badPrefixedPath = t.PathOf("bad_prefix.webp");
        File.WriteAllBytes(badPrefixedPath, AppendRiffChunk(baseWebp, "EXIF"u8, "Exif\0\0garbage!!"u8));

        Assert.Null(WebpMetadata.ReadExifProfile(badPayloadPath));
        Assert.Null(WebpMetadata.ReadExifProfile(hugeChunkPath));
        Assert.Null(WebpMetadata.ReadExifProfile(truncatedPath));
        Assert.Null(WebpMetadata.ReadExifProfile(badPrefixedPath));
        Assert.Null(WebpMetadata.ReadExifProfile(t.PathOf("missing.webp")));

        var badPayloadItem = ImageInspector.Inspect(badPayloadPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(badPayloadItem.DateTaken);
        Assert.Null(badPayloadItem.CameraModel);
        Assert.False(badPayloadItem.HasGps);

        var truncatedItem = ImageInspector.Inspect(truncatedPath, t.Root, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InspectionResult.Unreadable, truncatedItem.Result);
    }

    [Fact]
    public void Inspect_TiffWithExif_ReadsMetadataAndSwapsDimensions()
    {
        using var t = new TestFolder();
        string path = t.PathOf("foto.tiff");
        File.WriteAllBytes(path, CreateMinimalTiffWithExif(80, 40, orientation: 6, "Canon", "EOS R6", "2024:05:17 14:30:45"));

        var item = ImageInspector.Inspect(path, t.Root, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(InspectionResult.Ok, item.Result);
        Assert.Equal("tiff", item.DetectedFormatId);
        Assert.Equal(40u, item.Width);
        Assert.Equal(80u, item.Height);
        Assert.Equal(new DateTime(2024, 5, 17, 14, 30, 45), item.DateTaken);
        Assert.Equal("Canon EOS R6", item.CameraModel);
        Assert.True(item.HasGps);
    }

    private static ExifProfile CreateSampleExif(ushort orientation)
    {
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "Canon");
        exif.SetValue(ExifTag.Model, "EOS R6");
        exif.SetValue(ExifTag.DateTimeOriginal, "2024:05:17 14:30:45");
        exif.SetValue(ExifTag.Orientation, orientation);
        exif.SetValue(ExifTag.GPSLatitude, [new Rational(45, 1), new Rational(28, 1), new Rational(0, 1)]);
        exif.SetValue(ExifTag.GPSLatitudeRef, "N");
        return exif;
    }

    private static byte[] AppendRiffChunk(byte[] webp, ReadOnlySpan<byte> fourCc, ReadOnlySpan<byte> payload)
    {
        int pad = payload.Length & 1;
        var result = new byte[webp.Length + 8 + payload.Length + pad];
        webp.CopyTo(result, 0);
        fourCc.CopyTo(result.AsSpan(webp.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(webp.Length + 4), (uint)payload.Length);
        payload.CopyTo(result.AsSpan(webp.Length + 8));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        return result;
    }

    private static byte[] CreateMinimalTiffWithExif(uint width, uint height, ushort orientation, string make, string model, string dateTimeOriginal)
    {
        byte[] pixels = new byte[width * height * 3];
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        using var data = new MemoryStream();
        using var dw = new BinaryWriter(data);

        const uint ifd0Count = 14;
        const uint ifd0Offset = 8;
        const uint ifd0Size = 2 + ifd0Count * 12 + 4;
        const uint exifIfdOffset = ifd0Offset + ifd0Size;
        const uint exifIfdSize = 2 + 1 * 12 + 4;
        const uint gpsIfdOffset = exifIfdOffset + exifIfdSize;
        const uint gpsIfdSize = 2 + 2 * 12 + 4;
        const uint dataOffset = gpsIfdOffset + gpsIfdSize;

        uint AddData(byte[] bytes)
        {
            uint off = dataOffset + (uint)data.Position;
            dw.Write(bytes);
            if ((bytes.Length & 1) != 0)
            {
                dw.Write((byte)0);
            }
            return off;
        }

        static void WriteEntry(BinaryWriter w, ushort tag, ushort type, uint count, uint valueOrOffset)
        {
            w.Write(tag);
            w.Write(type);
            w.Write(count);
            w.Write(valueOrOffset);
        }

        uint bpsOff = AddData([8, 0, 8, 0, 8, 0]);
        byte[] makeBytes = Encoding.ASCII.GetBytes(make + '\0');
        uint makeOff = AddData(makeBytes);
        byte[] modelBytes = Encoding.ASCII.GetBytes(model + '\0');
        uint modelOff = AddData(modelBytes);
        byte[] dateBytes = Encoding.ASCII.GetBytes(dateTimeOriginal + '\0');
        uint dateOff = AddData(dateBytes);
        byte[] latBytes = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(latBytes.AsSpan(0), 45);
        BinaryPrimitives.WriteUInt32LittleEndian(latBytes.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(latBytes.AsSpan(8), 28);
        BinaryPrimitives.WriteUInt32LittleEndian(latBytes.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(latBytes.AsSpan(16), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(latBytes.AsSpan(20), 1);
        uint latOff = AddData(latBytes);
        uint stripOff = AddData(pixels);

        bw.Write("II*\0"u8);
        bw.Write(ifd0Offset);

        bw.Write((ushort)ifd0Count);
        WriteEntry(bw, 0x0100, 4, 1, width);
        WriteEntry(bw, 0x0101, 4, 1, height);
        WriteEntry(bw, 0x0102, 3, 3, bpsOff);
        WriteEntry(bw, 0x0103, 3, 1, 1);
        WriteEntry(bw, 0x0106, 3, 1, 2);
        WriteEntry(bw, 0x010F, 2, (uint)makeBytes.Length, makeOff);
        WriteEntry(bw, 0x0110, 2, (uint)modelBytes.Length, modelOff);
        WriteEntry(bw, 0x0111, 4, 1, stripOff);
        WriteEntry(bw, 0x0112, 3, 1, orientation);
        WriteEntry(bw, 0x0115, 3, 1, 3);
        WriteEntry(bw, 0x0116, 4, 1, height);
        WriteEntry(bw, 0x0117, 4, 1, (uint)pixels.Length);
        WriteEntry(bw, 0x8769, 4, 1, exifIfdOffset);
        WriteEntry(bw, 0x8825, 4, 1, gpsIfdOffset);
        bw.Write(0u);

        bw.Write((ushort)1);
        WriteEntry(bw, 0x9003, 2, (uint)dateBytes.Length, dateOff);
        bw.Write(0u);

        bw.Write((ushort)2);
        WriteEntry(bw, 0x0001, 2, 2, 'N');
        WriteEntry(bw, 0x0002, 5, 3, latOff);
        bw.Write(0u);

        bw.Write(data.ToArray());
        return ms.ToArray();
    }
}
