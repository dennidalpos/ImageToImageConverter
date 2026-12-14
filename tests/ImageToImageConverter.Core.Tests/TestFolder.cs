using ImageMagick;

namespace ImageToImageConverter.Core.Tests;

/// <summary>Cartella temporanea con immagini di prova generate al volo.</summary>
public sealed class TestFolder : IDisposable
{
    public TestFolder()
    {
        Root = Path.Combine(Path.GetTempPath(), "i2ic-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

    public string CreateImage(string relativePath, uint width = 64, uint height = 48, MagickFormat format = MagickFormat.Png, bool alpha = false, Action<MagickImage>? customize = null)
    {
        string full = PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var image = new MagickImage(alpha ? MagickColors.Transparent : MagickColors.CornflowerBlue, width, height);
        if (alpha)
        {
            // Mezza immagine opaca rossa, mezza trasparente.
            using var red = new MagickImage(MagickColors.Red, width / 2, height);
            image.Composite(red, 0, 0, CompositeOperator.Over);
        }
        customize?.Invoke(image);
        image.Format = format;
        using var fs = File.Create(full);
        image.Write(fs);
        return full;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch
        {
        }
    }
}
