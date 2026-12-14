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
}
