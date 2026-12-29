using ImageMagick;

namespace ImageToImageConverter.Core.IO;

/// <summary>
/// Normalizza un profilo EXIF per immagini già raddrizzate e/o ridimensionate:
/// porta l'orientamento a 1 e allinea i tag dimensionali presenti alle dimensioni finali.
/// </summary>
internal static class ExifNormalizer
{
    public static byte[]? Normalize(IExifProfile? exif, uint width, uint height)
    {
        byte[]? bytes = exif?.ToByteArray();
        if (bytes is not { Length: > 0 })
        {
            return bytes;
        }

        // Lavora su una copia dai byte serializzati per non mutare il profilo del chiamante.
        var copy = new ExifProfile(bytes);
        bool changed = false;

        if (copy.GetValue(ExifTag.Orientation) is { } orientation && orientation.Value != 1)
        {
            copy.SetValue(ExifTag.Orientation, (ushort)1);
            changed = true;
        }

        var w = new Number(width);
        var h = new Number(height);
        changed |= UpdateDimension(copy, ExifTag.PixelXDimension, w);
        changed |= UpdateDimension(copy, ExifTag.PixelYDimension, h);
        changed |= UpdateDimension(copy, ExifTag.ImageWidth, w);
        changed |= UpdateDimension(copy, ExifTag.ImageLength, h);

        return changed ? copy.ToByteArray() : bytes;
    }

    private static bool UpdateDimension(ExifProfile profile, ExifTag<Number> tag, Number value)
    {
        if (profile.GetValue(tag) is { } current && current.Value != value)
        {
            profile.SetValue(tag, value);
            return true;
        }
        return false;
    }
}
