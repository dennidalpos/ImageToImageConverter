namespace ImageToImageConverter.Core.Conversion;

public enum DestinationMode
{
    /// <summary>Salva il file convertito nella stessa cartella dell'originale.</summary>
    NextToOriginal,

    /// <summary>Salva in una cartella scelta, ricreando la struttura delle sottocartelle.</summary>
    OutputFolder,
}

public enum ConflictPolicy
{
    Skip,
    Overwrite,
    Rename,
}

public enum ResizeMode
{
    None,
    LongestSide,
    Percentage,
    FitBox,
}

public enum MetadataMode
{
    KeepAll,
    RemoveGps,
    RemoveAll,
}

public enum OriginalsMode
{
    Keep,
    RecycleBin,
    DeletePermanently,
}

/// <summary>Opzioni di conversione (serializzate anche nelle impostazioni utente).</summary>
public sealed class ConversionOptions
{
    public string TargetFormatId { get; set; } = "jpeg";

    /// <summary>Qualità 1–100 per i formati con perdita.</summary>
    public int Quality { get; set; } = 90;

    /// <summary>Compressione senza perdita (WebP, AVIF, JPEG XL).</summary>
    public bool Lossless { get; set; }

    public ResizeMode ResizeMode { get; set; } = ResizeMode.None;

    public int ResizeLongestSide { get; set; } = 2048;

    public int ResizePercentage { get; set; } = 50;

    public int ResizeBoxWidth { get; set; } = 1920;

    public int ResizeBoxHeight { get; set; } = 1080;

    public MetadataMode MetadataMode { get; set; } = MetadataMode.KeepAll;

    /// <summary>Converte il profilo colore in sRGB (evita colori spenti su foto Display P3 / Adobe RGB).</summary>
    public bool ConvertToSrgb { get; set; } = true;

    /// <summary>Copia data di creazione e modifica dell'originale sul nuovo file.</summary>
    public bool PreserveFileDates { get; set; } = true;

    public DestinationMode DestinationMode { get; set; } = DestinationMode.NextToOriginal;

    public string? OutputFolder { get; set; }

    /// <summary>Schema del nome di uscita, vedi <see cref="Planning.OutputPlanner"/> per i segnaposto.</summary>
    public string NamePattern { get; set; } = "{name}";

    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.Skip;

    public OriginalsMode OriginalsMode { get; set; } = OriginalsMode.Keep;

    /// <summary>Numero di file elaborati in parallelo.</summary>
    public int MaxParallelism { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    public ConversionOptions Clone() => (ConversionOptions)MemberwiseClone();
}
