using ImageMagick;

namespace ImageToImageConverter.Core.Formats;

/// <summary>
/// Descrive un formato immagine gestito dall'applicazione.
/// </summary>
public sealed class ImageFormat
{
    public ImageFormat(
        string id,
        string displayName,
        MagickFormat magickFormat,
        string[] extensions,
        bool supportsQuality = false,
        bool supportsLossless = false,
        bool supportsAlpha = false,
        bool supportsAnimation = false,
        bool readOnly = false,
        int defaultQuality = 90,
        string? note = null)
    {
        Id = id;
        DisplayName = displayName;
        MagickFormat = magickFormat;
        Extensions = extensions;
        SupportsQuality = supportsQuality;
        SupportsLossless = supportsLossless;
        SupportsAlpha = supportsAlpha;
        SupportsAnimation = supportsAnimation;
        ReadOnly = readOnly;
        DefaultQuality = defaultQuality;
        Note = note;
    }

    /// <summary>Identificativo stabile (usato nelle impostazioni salvate).</summary>
    public string Id { get; }

    public string DisplayName { get; }

    public MagickFormat MagickFormat { get; }

    /// <summary>Estensioni riconosciute, con il punto, in minuscolo. La prima è quella usata in uscita.</summary>
    public string[] Extensions { get; }

    public string PrimaryExtension => Extensions[0];

    public bool SupportsQuality { get; }

    public bool SupportsLossless { get; }

    public bool SupportsAlpha { get; }

    public bool SupportsAnimation { get; }

    /// <summary>Il formato non va mai offerto in uscita (es. RAW, SVG).</summary>
    public bool ReadOnly { get; }

    public int DefaultQuality { get; }

    /// <summary>Breve nota mostrata nell'interfaccia.</summary>
    public string? Note { get; }

    /// <summary>Il codec incluso è in grado di leggere il formato.</summary>
    public bool CanRead { get; internal set; }

    /// <summary>Il codec incluso è in grado di scrivere il formato.</summary>
    public bool CanWrite { get; internal set; }

    public string Label => DisplayName + " (" + PrimaryExtension + ")";

    public override string ToString() => Label;
}
