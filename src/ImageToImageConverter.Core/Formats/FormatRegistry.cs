using ImageMagick;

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
        var parts = new List<string> { "Tutte le immagini supportate|" + allPatterns };
        foreach (var f in readable)
        {
            string patterns = string.Join(";", f.Extensions.Select(e => "*" + e));
            parts.Add(f.DisplayName + " (" + string.Join(", ", f.Extensions) + ")|" + patterns);
        }
        parts.Add("Tutti i file|*.*");
        return string.Join("|", parts);
    }

    private static IReadOnlyList<ImageFormat> Build()
    {
        var list = new List<ImageFormat>
        {
            new("jpeg", "JPEG", MagickFormat.Jpeg, [".jpg", ".jpeg", ".jpe", ".jfif"],
                supportsQuality: true, defaultQuality: 90, note: "Compatibilità universale, senza trasparenza."),
            new("png", "PNG", MagickFormat.Png, [".png"],
                supportsAlpha: true, note: "Senza perdita, con trasparenza."),
            new("webp", "WebP", MagickFormat.WebP, [".webp"],
                supportsQuality: true, supportsLossless: true, supportsAlpha: true, supportsAnimation: true, defaultQuality: 85,
                note: "Leggero, ideale per il web. Supporta animazioni."),
            new("avif", "AVIF", MagickFormat.Avif, [".avif"],
                supportsQuality: true, supportsLossless: true, supportsAlpha: true, defaultQuality: 70,
                note: "Compressione molto efficiente (codifica lenta)."),
            new("jxl", "JPEG XL", MagickFormat.Jxl, [".jxl"],
                supportsQuality: true, supportsLossless: true, supportsAlpha: true, defaultQuality: 90,
                note: "Formato moderno di nuova generazione."),
            new("heic", "HEIC / HEIF", MagickFormat.Heic, [".heic", ".heif", ".hif"],
                supportsQuality: true, supportsAlpha: true, defaultQuality: 85, note: "Foto iPhone e fotocamere moderne."),
            new("tiff", "TIFF", MagickFormat.Tiff, [".tiff", ".tif"],
                supportsAlpha: true, note: "Senza perdita, per archiviazione e stampa."),
            new("bmp", "BMP", MagickFormat.Bmp, [".bmp", ".dib"], note: "Bitmap Windows non compressa."),
            new("gif", "GIF", MagickFormat.Gif, [".gif"],
                supportsAlpha: true, supportsAnimation: true, note: "256 colori, supporta animazioni."),
            new("ico", "Icona Windows", MagickFormat.Ico, [".ico"],
                supportsAlpha: true, note: "Ridimensionata automaticamente a max 256 px."),
            new("tga", "TGA", MagickFormat.Tga, [".tga"], supportsAlpha: true),
            new("jp2", "JPEG 2000", MagickFormat.Jp2, [".jp2", ".j2k", ".jpf"], supportsQuality: true, defaultQuality: 90),
            new("qoi", "QOI", MagickFormat.Qoi, [".qoi"], supportsAlpha: true),
            new("psd", "Photoshop", MagickFormat.Psd, [".psd"], supportsAlpha: true, readOnly: true),
            new("svg", "SVG (rasterizzato)", MagickFormat.Svg, [".svg"], supportsAlpha: true, readOnly: true),
            new("raw", "RAW fotocamera", MagickFormat.Dng,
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

        return list;
    }
}
