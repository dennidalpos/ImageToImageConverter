using System.Globalization;
using ImageMagick;

namespace ImageToImageConverter.Core.Inspection;

/// <summary>
/// Il decoder RAW non restituisce un profilo EXIF: espone data e fotocamera solo come attributi "dng:*".
/// </summary>
internal static class RawMetadata
{
    private const string ExifDateFormat = "yyyy:MM:dd HH:mm:ss";

    /// <summary>Ricostruisce un profilo EXIF con data di scatto, marca e modello, se l'immagine non ne ha uno.</summary>
    public static void AddExif(IMagickImage<ushort> image, string path)
    {
        if (image.GetExifProfile() != null)
        {
            return;
        }

        string? make = image.GetAttribute("dng:make");
        string? model = image.GetAttribute("dng:camera.model.name");
        string? taken = null;
        // L'ora della fotocamera (senza fuso) viene letta come locale ed esposta in UTC: va riportata in locale.
        if (DateTimeOffset.TryParse(image.GetAttribute("dng:create.date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
            && created.ToUnixTimeSeconds() > 0)
        {
            taken = created.LocalDateTime.ToString(ExifDateFormat, CultureInfo.InvariantCulture);
        }

        // In un DNG il nome del decoder è l'identificativo tecnico (es. "iPhone9,4 back camera"):
        // i tag TIFF riportano il modello come lo ha scritto la fotocamera.
        if (Path.GetExtension(path).Equals(".dng", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var tiff = new MagickImage();
                tiff.Ping(path, new MagickReadSettings { Format = MagickFormat.Tiff });
                make = tiff.GetAttribute("tiff:make") ?? make;
                model = tiff.GetAttribute("tiff:model") ?? model;
                taken = tiff.GetAttribute("exif:DateTimeOriginal") ?? taken;
            }
            catch (MagickException)
            {
                // DNG non leggibile come TIFF: restano i valori del decoder RAW.
            }
        }

        if (string.IsNullOrWhiteSpace(model) && taken == null)
        {
            return;
        }

        var exif = new ExifProfile();
        if (!string.IsNullOrWhiteSpace(make))
        {
            exif.SetValue(ExifTag.Make, make);
        }
        if (!string.IsNullOrWhiteSpace(model))
        {
            exif.SetValue(ExifTag.Model, model);
        }
        if (taken != null)
        {
            exif.SetValue(ExifTag.DateTimeOriginal, taken);
            exif.SetValue(ExifTag.DateTime, taken);
        }
        image.SetProfile(exif);
    }
}
