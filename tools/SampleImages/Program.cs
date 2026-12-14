// Writes the sample images shown in the README screenshots into the folder given as the first argument.
// Each file exercises one state of the file list: misnamed, animated, same format, unreadable, empty, subfolders.
using ImageMagick;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: SampleImages <output folder>");
    return 2;
}

string root = Path.GetFullPath(args[0]);
Directory.CreateDirectory(root);

string PathOf(string relative)
{
    string full = Path.Combine(root, relative);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    return full;
}

MagickImage Gradient(string colors, uint width, uint height)
{
    var image = new MagickImage($"gradient:{colors}", new MagickReadSettings { Width = width, Height = height });
    // Light grain so that file sizes look like real photos rather than flat gradients.
    image.AddNoise(NoiseType.Gaussian, 0.4);
    image.Format = MagickFormat.Png;
    return image;
}

void Save(string relative, string colors, uint width, uint height, MagickFormat format, int quality = 90)
{
    using var image = Gradient(colors, width, height);
    image.Quality = (uint)quality;
    image.Write(PathOf(relative), format);
}

// A JPEG named .heic: shown as "Wrong extension".
Save(Path.Combine("2024", "summer", "fake_iphone.heic"), "#2b5876-#4e4376", 900, 1200, MagickFormat.Jpeg, 85);
Save(Path.Combine("2024", "summer", "sunset.webp"), "#ff7e5f-#feb47b", 1200, 800, MagickFormat.WebP, 80);
Save("beach_photo.jpg", "#56ccf2-#f2e8cf", 1600, 1000, MagickFormat.Jpeg, 92);
Save(Path.Combine("icons", "logo.png"), "#8e2de2-#4a00e0", 512, 512, MagickFormat.Png);
Save("old.bmp", "#c9d6ff-#e2e2e2", 300, 200, MagickFormat.Bmp);
Save("panorama.avif", "#134e5e-#71b280", 2000, 1500, MagickFormat.Avif, 60);
Save("scan.tiff", "#ece9e6-#ffffff", 640, 480, MagickFormat.Tiff);

using (var frames = new MagickImageCollection())
{
    foreach (var color in new[] { MagickColors.OrangeRed, MagickColors.Gold, MagickColors.MediumSeaGreen, MagickColors.RoyalBlue })
    {
        frames.Add(new MagickImage(color, 120, 120) { AnimationDelay = 20 });
    }
    frames.Write(PathOf("animation.gif"), MagickFormat.Gif);
}

// Truncated PNG signature (11 bytes) and an empty file: both "Unreadable".
File.WriteAllBytes(PathOf("broken.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00]);
File.WriteAllBytes(PathOf("empty.jpg"), []);

Console.WriteLine($"Samples written to {root}");
return 0;
