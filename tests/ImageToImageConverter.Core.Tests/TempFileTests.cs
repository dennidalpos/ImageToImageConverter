using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.IO;
using ImageToImageConverter.Core.Scanning;

namespace ImageToImageConverter.Core.Tests;

public class TempFileTests
{
    /// <summary>IProgress sincrono: la callback gira sul thread del lavoratore, senza contesto di sincronizzazione.</summary>
    private sealed class SyncProgress(Action<ConversionProgress> report) : IProgress<ConversionProgress>
    {
        public void Report(ConversionProgress value) => report(value);
    }

    private static string[] TempFiles(string root) =>
        Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories);

    [Fact]
    public async Task CancellingMidBatch_LeavesNoTempFiles()
    {
        using var t = new TestFolder();
        var sources = Enumerable.Range(0, 24).Select(i => t.CreateImage($"img{i:00}.png", 600, 400)).ToList();
        var items = sources.Select(f => ImageInspector.Inspect(f, t.Root)).ToList();

        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.LastOutcome != null)
            {
                cts.Cancel();
            }
        });

        var options = new ConversionOptions { TargetFormatId = "tiff", MaxParallelism = 4 };
        var summary = await ConversionEngine.ConvertAsync(items, options, progress, cts.Token);

        Assert.True(summary.Cancelled);
        Assert.Contains(summary.Outcomes, o => o.Status == OutcomeStatus.Cancelled);
        Assert.Empty(TempFiles(t.Root));
        foreach (var outcome in summary.Outcomes)
        {
            string expected = Path.ChangeExtension(outcome.Item.FullPath, ".tiff");
            // Ogni uscita esiste solo se la conversione è stata completata.
            Assert.Equal(outcome.Status == OutcomeStatus.Converted, File.Exists(expected));
        }
    }

    [Fact]
    public void WriteAtomically_CancelledDuringWrite_RemovesTemp()
    {
        using var t = new TestFolder();
        string output = t.PathOf("out.png");

        Assert.Throws<OperationCanceledException>(() => SafeFile.WriteAtomically(output, stream =>
        {
            stream.Write(new byte[4096]);
            throw new OperationCanceledException();
        }));

        Assert.False(File.Exists(output));
        Assert.Empty(TempFiles(t.Root));
    }

    [Theory]
    [InlineData(".photo.jpg.0a1b2c3d.tmp", true)]
    [InlineData(".photo (1).webp.ABCDEF12.tmp", true)]
    [InlineData(".photo.jpg.tmp", false)]
    [InlineData("photo.jpg.0a1b2c3d.tmp", false)]
    [InlineData(".photo.jpg.0a1b2c3z.tmp", false)]
    [InlineData("~WRL0001.tmp", false)]
    public void IsOwnTempFile_MatchesOnlyTheAppPattern(string name, bool expected)
    {
        Assert.Equal(expected, SafeFile.IsOwnTempFile(Path.Combine("C:\\x", name)));
    }

    [Fact]
    public void GetTempPath_ProducesAnOwnTempName()
    {
        Assert.True(SafeFile.IsOwnTempFile(SafeFile.GetTempPath(Path.Combine("C:\\x", "a b.jpg"))));
    }

    [Fact]
    public void Scan_DeletesOnlyStaleOwnTemps()
    {
        using var t = new TestFolder();
        t.CreateImage("a.png");
        string stale = t.PathOf("sub", ".a.jpg.0a1b2c3d.tmp");
        string recent = t.PathOf(".a.jpg.11223344.tmp");
        string foreignOld = t.PathOf("other.tmp");
        Directory.CreateDirectory(t.PathOf("sub"));
        foreach (string f in new[] { stale, recent, foreignOld })
        {
            File.WriteAllText(f, "x");
        }
        var old = DateTime.UtcNow - SafeFile.StaleTempAge - TimeSpan.FromHours(1);
        File.SetLastWriteTimeUtc(stale, old);
        File.SetLastWriteTimeUtc(foreignOld, old);

        var found = FileScanner.Scan([t.Root], includeSubfolders: true, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(found);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(foreignOld));
    }

    [Fact]
    public async Task Convert_ToOutputFolder_DeletesOnlyStaleOwnTempsThere()
    {
        using var t = new TestFolder();
        string source = t.CreateImage(Path.Combine("in", "a.png"));
        var item = ImageInspector.Inspect(source, t.PathOf("in"), cancellationToken: TestContext.Current.CancellationToken);
        string outDir = t.PathOf("out");
        Directory.CreateDirectory(outDir);
        string stale = Path.Combine(outDir, ".old.jpg.0a1b2c3d.tmp");
        string recent = Path.Combine(outDir, ".new.jpg.11223344.tmp");
        string foreignOld = Path.Combine(outDir, "other.tmp");
        foreach (string f in new[] { stale, recent, foreignOld })
        {
            File.WriteAllText(f, "x");
        }
        var old = DateTime.UtcNow - SafeFile.StaleTempAge - TimeSpan.FromHours(1);
        File.SetLastWriteTimeUtc(stale, old);
        File.SetLastWriteTimeUtc(foreignOld, old);

        var options = new ConversionOptions
        {
            TargetFormatId = "jpeg",
            DestinationMode = DestinationMode.OutputFolder,
            OutputFolder = outDir,
        };
        var summary = await ConversionEngine.ConvertAsync([item], options, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(1, summary.Converted);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(foreignOld));
    }

    [Fact]
    public void Scan_WithoutSubfolders_LeavesTempsInSubfolders()
    {
        using var t = new TestFolder();
        string stale = t.PathOf("sub", ".a.jpg.0a1b2c3d.tmp");
        Directory.CreateDirectory(t.PathOf("sub"));
        File.WriteAllText(stale, "x");
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - TimeSpan.FromDays(3));

        FileScanner.Scan([t.Root], includeSubfolders: false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(File.Exists(stale));
    }
}
