using ImageMagick;
using ImageToImageConverter.Core.Formats;

namespace ImageToImageConverter.Core.Inspection;

/// <summary>Impostazioni di lettura condivise da analisi, anteprima e conversione.</summary>
public static class ImageLoader
{
    /// <summary>
    /// Crea le impostazioni di lettura. Se l'estensione è sbagliata forza il formato reale,
    /// così un ".heic" che contiene un JPEG viene letto come JPEG.
    /// </summary>
    public static MagickReadSettings CreateReadSettings(string path, string? detectedFormatId, bool forceDetected)
    {
        var settings = new MagickReadSettings();
        if (forceDetected && detectedFormatId != null && detectedFormatId != "raw")
        {
            var f = FormatRegistry.GetById(detectedFormatId);
            if (f != null)
            {
                settings.Format = f.MagickFormat;
            }
        }

        if (FormatRegistry.GetByPath(path)?.Id == "svg")
        {
            settings.Density = new Density(144);
            settings.BackgroundColor = MagickColors.Transparent;
        }
        return settings;
    }

    public static MagickReadSettings CreateReadSettings(ImageItem item) =>
        CreateReadSettings(item.FullPath, item.DetectedFormatId, item.Result == InspectionResult.ExtensionMismatch);

    /// <summary>Genera una miniatura PNG (orientata correttamente, in sRGB) per l'anteprima.</summary>
    public static byte[] CreateThumbnailPng(ImageItem item, uint maxSize)
    {
        using var image = new MagickImage(item.FullPath, CreateReadSettings(item));
        image.AutoOrient();
        image.Thumbnail(new MagickGeometry(maxSize, maxSize) { Greater = true });
        try
        {
            if (image.ColorSpace == ColorSpace.CMYK)
            {
                image.TransformColorSpace(image.GetColorProfile() ?? ColorProfiles.USWebCoatedSWOP, ColorProfiles.SRGB);
            }
            else if (image.GetColorProfile() != null)
            {
                image.TransformColorSpace(ColorProfiles.SRGB);
            }
        }
        catch
        {
            // Anteprima comunque utilizzabile senza gestione colore.
        }
        image.Strip();
        image.Format = MagickFormat.Png;
        return image.ToByteArray();
    }
}
