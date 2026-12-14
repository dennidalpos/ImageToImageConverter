using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Planning;

namespace ImageToImageConverter.Core.Tests;

public class OutputPlannerTests
{
    private static ImageItem Item(string path, string root) => new()
    {
        FullPath = path,
        RootFolder = root,
        Width = 4032,
        Height = 3024,
        DateTaken = new DateTime(2024, 5, 17, 10, 30, 0),
        LastWriteTime = new DateTime(2024, 6, 1),
    };

    [Fact]
    public void NextToOriginal_UsesSourceFolder_AndTargetExtension()
    {
        using var t = new TestFolder();
        var item = Item(t.PathOf("sub", "IMG_0001.HEIC"), t.Root);
        var plan = OutputPlanner.Plan(item, new ConversionOptions { TargetFormatId = "jpeg" }, 0);
        Assert.Equal(t.PathOf("sub", "IMG_0001.jpg"), plan.OutputPath);
    }

    [Fact]
    public void OutputFolder_RecreatesRelativeStructure()
    {
        using var t = new TestFolder();
        var item = Item(t.PathOf("src", "2024", "maggio", "a.png"), t.PathOf("src"));
        var options = new ConversionOptions { TargetFormatId = "webp", DestinationMode = DestinationMode.OutputFolder, OutputFolder = t.PathOf("out") };
        var plan = OutputPlanner.Plan(item, options, 0);
        Assert.Equal(t.PathOf("out", "2024", "maggio", "a.webp"), plan.OutputPath);
    }

    [Fact]
    public void Pattern_ExpandsTokens_AndSanitizes()
    {
        var item = Item(@"C:\foto\vacanza.heic", @"C:\foto");
        var format = Formats.FormatRegistry.GetById("png")!;
        string name = OutputPlanner.ExpandPattern("{name}_{taken}_{w}x{h}_{n}_{fmt}:{ext}?", item, format, 4, new DateTime(2025, 1, 2));
        Assert.Equal("vacanza_20240517_103000_4032x3024_0005_png_heic_", name);
    }

    [Fact]
    public void EmptyPattern_FallsBackToOriginalName()
    {
        var item = Item(@"C:\foto\x.heic", @"C:\foto");
        var format = Formats.FormatRegistry.GetById("png")!;
        Assert.Equal("x", OutputPlanner.ExpandPattern("  ", item, format, 0, DateTime.Now));
        Assert.Equal("x", OutputPlanner.ExpandPattern(" . ", item, format, 0, DateTime.Now));
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip, null)]
    [InlineData(ConflictPolicy.Overwrite, "a.jpg")]
    [InlineData(ConflictPolicy.Rename, "a (1).jpg")]
    public void ExistingOutput_FollowsConflictPolicy(ConflictPolicy policy, string? expectedName)
    {
        using var t = new TestFolder();
        File.WriteAllText(t.PathOf("a.jpg"), "x");
        var item = Item(t.PathOf("a.png"), t.Root);
        var plan = OutputPlanner.Plan(item, new ConversionOptions { TargetFormatId = "jpeg", ConflictPolicy = policy }, 0);
        Assert.Equal(expectedName == null ? null : t.PathOf(expectedName), plan.OutputPath);
        Assert.Equal(policy == ConflictPolicy.Overwrite, plan.WillOverwrite);
    }

    [Fact]
    public void SameFormat_NeverOverwritesSource()
    {
        using var t = new TestFolder();
        File.WriteAllText(t.PathOf("a.jpg"), "x");
        var item = Item(t.PathOf("a.jpg"), t.Root);
        var plan = OutputPlanner.Plan(item, new ConversionOptions { TargetFormatId = "jpeg", ConflictPolicy = ConflictPolicy.Overwrite }, 0);
        Assert.Equal(t.PathOf("a (1).jpg"), plan.OutputPath);
    }

    [Theory]
    [InlineData(ConflictPolicy.Skip, null)]
    [InlineData(ConflictPolicy.Overwrite, "foto (1).heic")]
    [InlineData(ConflictPolicy.Rename, "foto (2).heic")]
    public void NameOfSource_WithExistingCopy_FollowsConflictPolicy(ConflictPolicy policy, string? expectedName)
    {
        // Un JPEG chiamato .heic convertito in HEIC: la prima conversione ha già creato "foto (1).heic".
        using var t = new TestFolder();
        File.WriteAllText(t.PathOf("foto.heic"), "x");
        File.WriteAllText(t.PathOf("foto (1).heic"), "x");
        var item = Item(t.PathOf("foto.heic"), t.Root);

        var plan = OutputPlanner.Plan(item, new ConversionOptions { TargetFormatId = "heic", ConflictPolicy = policy }, 0);

        Assert.Equal(expectedName == null ? null : t.PathOf(expectedName), plan.OutputPath);
        Assert.Equal(policy == ConflictPolicy.Overwrite, plan.WillOverwrite);
        if (policy == ConflictPolicy.Skip)
        {
            Assert.Contains("foto (1).heic", plan.SkipReason!.ToString());
        }
    }

    [Fact]
    public void NameOfSource_ReservedCopy_IsRenamedInsideBatch()
    {
        using var t = new TestFolder();
        File.WriteAllText(t.PathOf("foto.heic"), "x");
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { t.PathOf("foto (1).heic") };
        var item = Item(t.PathOf("foto.heic"), t.Root);

        var plan = OutputPlanner.Plan(item, new ConversionOptions { TargetFormatId = "heic" }, 0, reserved);

        Assert.Equal(t.PathOf("foto (2).heic"), plan.OutputPath);
    }

    [Fact]
    public void CollisionsInsideBatch_AreRenamed()
    {
        using var t = new TestFolder();
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new ConversionOptions { TargetFormatId = "jpeg", ConflictPolicy = ConflictPolicy.Skip };
        var p1 = OutputPlanner.Plan(Item(t.PathOf("foto.heic"), t.Root), options, 0, reserved);
        var p2 = OutputPlanner.Plan(Item(t.PathOf("foto.png"), t.Root), options, 1, reserved);
        Assert.Equal(t.PathOf("foto.jpg"), p1.OutputPath);
        Assert.Equal(t.PathOf("foto (1).jpg"), p2.OutputPath);
    }
}
