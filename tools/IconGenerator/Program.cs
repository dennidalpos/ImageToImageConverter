// Renders the app icon SVG at every Windows icon size and writes them into one .ico.
// Usage: dotnet run --project tools/IconGenerator [-- <svg> <ico> [<png preview folder>]]
using ImageMagick;

var root = FindRepoRoot();
var svg = args.Length > 0 ? args[0] : Path.Combine(root, "src", "ImageToImageConverter", "Assets", "app.svg");
var ico = args.Length > 1 ? args[1] : Path.ChangeExtension(svg, ".ico");
var previews = args.Length > 2 ? args[2] : null;

uint[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

using var icon = new MagickImageCollection();
foreach (var size in sizes)
{
    // Render each size from the vector source instead of downscaling one bitmap: small sizes stay sharp.
    var settings = new MagickReadSettings
    {
        BackgroundColor = MagickColors.Transparent,
        Density = new Density(96.0 * size / 256.0),
    };
    var frame = new MagickImage(svg, settings);
    if (frame.Width != size || frame.Height != size)
        frame.Resize(new MagickGeometry(size, size) { IgnoreAspectRatio = true });
    frame.Format = MagickFormat.Ico;
    icon.Add(frame);

    if (previews is not null)
    {
        Directory.CreateDirectory(previews);
        frame.Write(Path.Combine(previews, $"app-{size}.png"), MagickFormat.Png);
    }
}

icon.Write(ico, MagickFormat.Ico);
Console.WriteLine($"{ico}: {string.Join(", ", sizes)} px");

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "build.ps1")))
        dir = dir.Parent;
    return dir?.FullName ?? throw new InvalidOperationException("Repository root (build.ps1) not found.");
}
