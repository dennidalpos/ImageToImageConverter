using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Inspection;

/// <summary>Risultato intrinseco dell'analisi di un file (indipendente dalle opzioni di conversione).</summary>
public enum InspectionResult
{
    /// <summary>File leggibile, estensione coerente con il contenuto.</summary>
    Ok,

    /// <summary>File leggibile ma l'estensione non corrisponde al contenuto reale.</summary>
    ExtensionMismatch,

    /// <summary>File vuoto, corrotto o formato non decodificabile.</summary>
    Unreadable,
}

/// <summary>Informazioni su un file sorgente ottenute dall'analisi.</summary>
public sealed class ImageItem
{
    public required string FullPath { get; init; }

    /// <summary>Cartella da cui il file è stato aggiunto (per ricreare la struttura in uscita).</summary>
    public required string RootFolder { get; init; }

    public string FileName => Path.GetFileName(FullPath);

    public string Directory => Path.GetDirectoryName(FullPath) ?? string.Empty;

    /// <summary>Percorso della cartella relativo alla radice ("." se coincide).</summary>
    public string RelativeFolder
    {
        get
        {
            string rel = Path.GetRelativePath(RootFolder, Directory);
            return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? Directory : rel;
        }
    }

    public long SizeBytes { get; set; }

    public DateTime LastWriteTime { get; set; }

    public uint Width { get; set; }

    public uint Height { get; set; }

    /// <summary>Id del formato reale (da magic bytes o, in mancanza, dal decoder).</summary>
    public string? DetectedFormatId { get; set; }

    /// <summary>Descrizione leggibile del formato reale (risolta nella lingua corrente).</summary>
    public LocalizedText DetectedFormatText { get; set; } = LocalizedText.Raw("-");

    public string DetectedFormat => DetectedFormatText.ToString();

    /// <summary>Id del formato atteso dall'estensione.</summary>
    public string? ExtensionFormatId { get; set; }

    public bool HasAlpha { get; set; }

    public DateTime? DateTaken { get; set; }

    public string? CameraModel { get; set; }

    public bool HasGps { get; set; }

    public InspectionResult Result { get; set; }

    /// <summary>Dettaglio leggibile (motivo dell'errore, avviso estensione, ecc.), risolto nella lingua corrente.</summary>
    public LocalizedText DetailsText { get; set; } = LocalizedText.Empty;

    public string Details => DetailsText.ToString();

    public bool IsReadable => Result != InspectionResult.Unreadable;

    public string ResolutionText => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "-";
}
