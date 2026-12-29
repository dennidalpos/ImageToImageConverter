using ImageMagick;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Inspection;

public static class ImageInspector
{
    /// <summary>
    /// Analizza un file: firma reale, dimensioni, data di scatto EXIF.
    /// Con <paramref name="deepCheck"/> decodifica anche tutti i pixel (più lento, controllo d'integrità completo).
    /// </summary>
    public static ImageItem Inspect(string fullPath, string rootFolder, bool deepCheck = false, CancellationToken cancellationToken = default)
    {
        var item = new ImageItem { FullPath = fullPath, RootFolder = rootFolder };
        var extFormat = FormatRegistry.GetByPath(fullPath);
        item.ExtensionFormatId = extFormat?.Id;

        FileInfo fi;
        try
        {
            fi = new FileInfo(fullPath);
            item.SizeBytes = fi.Exists ? fi.Length : 0;
            item.LastWriteTime = fi.Exists ? fi.LastWriteTime : DateTime.MinValue;
        }
        catch (Exception ex)
        {
            return Fail(item, LocalizedText.Of("Inspect_NotAccessible", ex.Message));
        }

        if (!fi.Exists)
        {
            return Fail(item, LocalizedText.Of("Inspect_Missing"));
        }
        if (item.SizeBytes == 0)
        {
            item.DetectedFormatText = LocalizedText.Of("Inspect_EmptyFormat");
            return Fail(item, LocalizedText.Of("Inspect_Empty"));
        }

        MagicDetector.Detection detection;
        try
        {
            detection = MagicDetector.Detect(fullPath);
        }
        catch (Exception ex)
        {
            return Fail(item, LocalizedText.Of("Inspect_CannotRead", ex.Message));
        }

        item.DetectedFormatId = detection.FormatId ?? extFormat?.Id;
        item.DetectedFormatText = detection.FormatId != null || extFormat == null
            ? detection.Description
            : extFormat.DisplayNameText;
        bool mismatch = MagicDetector.IsMismatch(extFormat?.Id, detection.FormatId);
        if (extFormat?.Id == "raw")
        {
            item.DetectedFormatId = "raw";
            item.DetectedFormatText = "RAW " + Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var settings = ImageLoader.CreateReadSettings(fullPath, item.DetectedFormatId, mismatch);
            using var image = new MagickImage();
            image.Ping(fullPath, settings);

            uint w = image.Width;
            uint h = image.Height;
            var orientation = image.Orientation;
            IExifProfile? exif = image.GetExifProfile();
            if (exif == null && item.DetectedFormatId == "webp")
            {
                exif = WebpMetadata.ReadExifProfile(fullPath);
            }
            if (orientation is Orientation.LeftTop or Orientation.RightTop or Orientation.RightBottom or Orientation.LeftBottom)
            {
                (w, h) = (h, w);
            }
            else if (orientation == Orientation.Undefined && exif != null && HasSwappedOrientation(exif))
            {
                (w, h) = (h, w);
            }
            item.Width = w;
            item.Height = h;
            item.HasAlpha = image.HasAlpha;
            if (item.DetectedFormatId == "raw")
            {
                RawMetadata.AddExif(image, fullPath);
                exif = image.GetExifProfile();
            }
            if (exif != null)
            {
                ReadExif(exif, item);
            }
            else if (item.DetectedFormatId == "tiff")
            {
                ReadTiffAttributes(image, item);
            }

            if (w == 0 || h == 0)
            {
                return Fail(item, LocalizedText.Of("Inspect_InvalidSize"));
            }

            if (deepCheck)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var full = new MagickImage(fullPath, settings);
                if (full.Width == 0 || full.Height == 0)
                {
                    return Fail(item, LocalizedText.Of("Inspect_EmptyAfterDecode"));
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Fail(item, LocalizedText.Of("Inspect_CannotDecode", item.DetectedFormatText, Simplify(ex)));
        }

        if (mismatch)
        {
            var real = FormatRegistry.GetById(detection.FormatId);
            item.Result = InspectionResult.ExtensionMismatch;
            item.DetailsText = LocalizedText.Of("Inspect_Mismatch", Path.GetExtension(fullPath),
                real != null ? real.DisplayNameText : detection.Description);
        }
        else
        {
            item.Result = InspectionResult.Ok;
            item.DetailsText = LocalizedText.Of(deepCheck ? "Inspect_DeepOk" : "Inspect_Ok");
        }
        return item;
    }

    private static bool HasSwappedOrientation(IExifProfile exif)
    {
        try
        {
            return exif.GetValue(ExifTag.Orientation)?.Value is 5 or 6 or 7 or 8;
        }
        catch
        {
            return false;
        }
    }

    private static void ReadExif(IExifProfile? exif, ImageItem item)
    {
        if (exif == null)
        {
            return;
        }
        try
        {
            string? taken = exif.GetValue(ExifTag.DateTimeOriginal)?.Value ?? exif.GetValue(ExifTag.DateTime)?.Value;
            string? make = exif.GetValue(ExifTag.Make)?.Value;
            string? model = exif.GetValue(ExifTag.Model)?.Value;
            bool hasGps = exif.GetValue(ExifTag.GPSLatitude) != null || exif.GetValue(ExifTag.GPSLongitude) != null;
            ApplyMetadata(item, taken, make, model, hasGps);
        }
        catch
        {
            // Metadati assenti o non leggibili: non bloccano l'analisi.
        }
    }

    private static void ReadTiffAttributes(IMagickImage image, ImageItem item)
    {
        try
        {
            // Magick.NET Ping non espone un ExifProfile per TIFF, ma valorizza gli attributi tiff:*/exif:*.
            string? taken = image.GetAttribute("exif:DateTimeOriginal") ?? image.GetAttribute("tiff:timestamp");
            string? make = image.GetAttribute("tiff:make");
            string? model = image.GetAttribute("tiff:model");
            bool hasGps = image.GetAttribute("exif:GPSLatitude") != null || image.GetAttribute("exif:GPSLongitude") != null;
            ApplyMetadata(item, taken, make, model, hasGps);
        }
        catch
        {
            // Metadati assenti o non leggibili: non bloccano l'analisi.
        }
    }

    private static void ApplyMetadata(ImageItem item, string? taken, string? make, string? model, bool hasGps)
    {
        if (!string.IsNullOrWhiteSpace(taken) &&
            DateTime.TryParseExact(taken.Trim().TrimEnd('\0'), "yyyy:MM:dd HH:mm:ss",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
        {
            item.DateTaken = dt;
        }
        make = make?.Trim('\0', ' ');
        model = model?.Trim('\0', ' ');
        if (!string.IsNullOrEmpty(model))
        {
            item.CameraModel = !string.IsNullOrEmpty(make) && !model.StartsWith(make, StringComparison.OrdinalIgnoreCase)
                ? make + " " + model
                : model;
        }
        item.HasGps = hasGps;
    }

    private static ImageItem Fail(ImageItem item, LocalizedText details)
    {
        item.Result = InspectionResult.Unreadable;
        item.DetailsText = details;
        return item;
    }

    internal static string Simplify(Exception ex)
    {
        string msg = ex.Message;
        int idx = msg.IndexOf(" @ ", StringComparison.Ordinal);
        if (idx > 0)
        {
            msg = msg[..idx];
        }
        return msg.Trim();
    }
}
