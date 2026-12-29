using ImageMagick;
using ImageToImageConverter.Core.IO;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Formats;

/// <summary>
/// Elenco dei formati supportati, verificato a runtime contro i codec inclusi in Magick.NET.
/// </summary>
public static class FormatRegistry
{
    private static readonly Lazy<IReadOnlyList<ImageFormat>> _all = new(Build);
    private static readonly Lazy<Dictionary<string, ImageFormat>> _byExtension = new(() =>
    {
        var map = new Dictionary<string, ImageFormat>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in All)
        {
            foreach (var ext in f.Extensions)
            {
                map.TryAdd(ext, f);
            }
        }
        return map;
    });

    /// <summary>Tutti i formati noti (leggibili e/o scrivibili).</summary>
    public static IReadOnlyList<ImageFormat> All => _all.Value;

    /// <summary>Formati che si possono leggere.</summary>
    public static IEnumerable<ImageFormat> Readable => All.Where(f => f.CanRead);

    /// <summary>Formati proponibili come destinazione.</summary>
    public static IEnumerable<ImageFormat> Writable => All.Where(f => f.CanWrite);

    public static ImageFormat? GetById(string? id) =>
        id == null ? null : All.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

    public static ImageFormat? GetByExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension))
        {
            return null;
        }
        if (!extension.StartsWith('.'))
        {
            extension = "." + extension;
        }
        return _byExtension.Value.TryGetValue(extension, out var f) ? f : null;
    }

    public static ImageFormat? GetByPath(string path) => GetByExtension(Path.GetExtension(path));

    /// <summary>True se l'estensione del file corrisponde a un formato leggibile.</summary>
    public static bool IsReadablePath(string path)
    {
        var f = GetByPath(path);
        return f != null && f.CanRead;
    }

    /// <summary>Filtro per le finestre di dialogo "Apri file".</summary>
    public static string BuildOpenFileFilter()
    {
        var readable = Readable.ToList();
        string allPatterns = string.Join(";", readable.SelectMany(f => f.Extensions).Select(e => "*" + e));
        var parts = new List<string> { CoreText.Get("Filter_AllSupported") + "|" + allPatterns };
        foreach (var f in readable)
        {
            string patterns = string.Join(";", f.Extensions.Select(e => "*" + e));
            parts.Add(f.DisplayName + " (" + string.Join(", ", f.Extensions) + ")|" + patterns);
        }
        parts.Add(CoreText.Get("Filter_AllFiles") + "|*.*");
        return string.Join("|", parts);
    }

    /// <summary>Raises change notifications for the localized names and notes of every format.</summary>
    public static void NotifyLanguageChanged()
    {
        foreach (var f in All)
        {
            f.NotifyLanguageChanged();
        }
    }

    private static IReadOnlyList<ImageFormat> Build()
    {
        static LocalizedText T(string key) => LocalizedText.Of(key);

        var list = new List<ImageFormat>
        {
            new("jpeg", "JPEG", MagickFormat.Jpeg, [".jpg", ".jpeg", ".jpe", ".jfif"],
                supportsQuality: true, defaultQuality: 90, note: T("Format_Jpeg_Note")),
            new("png", "PNG", MagickFormat.Png, [".png"],
                supportsAlpha: true, note: T("Format_Png_Note")),
            new("webp", "WebP", MagickFormat.WebP, [".webp"],
                supportsQuality: true, supportsLossless: true, supportsAlpha: true, supportsAnimation: true, defaultQuality: 85,
                note: T("Format_Webp_Note")),
            new("avif", "AVIF", MagickFormat.Avif, [".avif"],
                supportsQuality: true, supportsLossless: true, supportsAlpha: true, defaultQuality: 70,
                note: T("Format_Avif_Note")),
            new("jxl", "JPEG XL", MagickFormat.Jxl, [".jxl"],
                supportsQuality: true, supportsLossless: true, supportsAlpha: true, defaultQuality: 90,
                note: T("Format_Jxl_Note")),
            // Scritto da libheif con kvazaar (vedi sotto), a 8 bit e con supporto alla trasparenza.
            new("heic", "HEIC / HEIF", MagickFormat.Heic, [".heic", ".heif", ".hif"],
                supportsQuality: true, supportsAlpha: true, defaultQuality: 85, note: T("Format_Heic_Note")),
            new("tiff", "TIFF", MagickFormat.Tiff, [".tiff", ".tif"],
                supportsAlpha: true, note: T("Format_Tiff_Note")),
            new("bmp", "BMP", MagickFormat.Bmp, [".bmp", ".dib"], note: T("Format_Bmp_Note")),
            new("gif", "GIF", MagickFormat.Gif, [".gif"],
                supportsAlpha: true, supportsAnimation: true, note: T("Format_Gif_Note")),
            new("ico", T("Format_Ico_Name"), MagickFormat.Ico, [".ico"],
                supportsAlpha: true, note: T("Format_Ico_Note")),
            new("tga", "TGA", MagickFormat.Tga, [".tga"], supportsAlpha: true),
            new("jp2", "JPEG 2000", MagickFormat.Jp2, [".jp2", ".j2k", ".jpf"], supportsQuality: true, defaultQuality: 90),
            new("qoi", "QOI", MagickFormat.Qoi, [".qoi"], supportsAlpha: true),
            new("psd", "Photoshop", MagickFormat.Psd, [".psd"], supportsAlpha: true, readOnly: true),
            new("svg", T("Format_Svg_Name"), MagickFormat.Svg, [".svg"], supportsAlpha: true, readOnly: true),
            new("raw", T("Format_Raw_Name"), MagickFormat.Dng,
                [".dng", ".cr2", ".cr3", ".nef", ".nrw", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw", ".dcr", ".kdc", ".mrw", ".erf", ".mef", ".mos", ".x3f"],
                readOnly: true),
        };

        var supported = new Dictionary<MagickFormat, IMagickFormatInfo>();
        try
        {
            foreach (var info in MagickNET.SupportedFormats)
            {
                supported[info.Format] = info;
            }
        }
        catch
        {
            // Se i codec nativi non si caricano lasciamo tutti i formati disabilitati:
            // l'interfaccia mostrerà un errore chiaro.
        }

        foreach (var f in list)
        {
            if (supported.TryGetValue(f.MagickFormat, out var info))
            {
                f.CanRead = info.SupportsReading;
                f.CanWrite = info.SupportsWriting && !f.ReadOnly;
            }
        }

        // Magick.NET legge HEIC ma non lo scrive: lo scrive la libheif inclusa, con il codificatore HEVC kvazaar.
        var heic = list.First(f => f.Id == "heic");
        if (heic.CanRead && !heic.CanWrite && LibHeifEncoder.IsAvailable)
        {
            heic.EnableHeifEncoder(T("Format_Heic_EncoderNote"));
        }

        return list;
    }
}
