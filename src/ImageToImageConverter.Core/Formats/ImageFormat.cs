using System.ComponentModel;
using ImageMagick;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Formats;

/// <summary>
/// Descrive un formato immagine gestito dall'applicazione.
/// </summary>
public sealed class ImageFormat : INotifyPropertyChanged
{
    public ImageFormat(
        string id,
        LocalizedText displayName,
        MagickFormat magickFormat,
        string[] extensions,
        bool supportsQuality = false,
        bool supportsLossless = false,
        bool supportsAlpha = false,
        bool supportsAnimation = false,
        bool readOnly = false,
        int defaultQuality = 90,
        LocalizedText? note = null)
    {
        Id = id;
        _displayName = displayName;
        MagickFormat = magickFormat;
        Extensions = extensions;
        SupportsQuality = supportsQuality;
        SupportsLossless = supportsLossless;
        SupportsAlpha = supportsAlpha;
        SupportsAnimation = supportsAnimation;
        ReadOnly = readOnly;
        DefaultQuality = defaultQuality;
        _note = note;
    }

    /// <summary>Identificativo stabile (usato nelle impostazioni salvate).</summary>
    public string Id { get; }

    private readonly LocalizedText _displayName;
    private LocalizedText? _note;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DisplayName => _displayName.ToString();

    /// <summary>Display name resolved when shown, for messages that must follow a language change.</summary>
    public LocalizedText DisplayNameText => _displayName;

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
    public string? Note => _note?.ToString();

    /// <summary>Il codec incluso è in grado di leggere il formato.</summary>
    public bool CanRead { get; internal set; }

    /// <summary>Il codec incluso è in grado di scrivere il formato.</summary>
    public bool CanWrite { get; internal set; }

    /// <summary>L'uscita usa un codificatore di Windows (WIC) invece di Magick.NET.</summary>
    public bool UsesWindowsEncoder { get; private set; }

    public string Label => DisplayName + " (" + PrimaryExtension + ")";

    /// <summary>Abilita la scrittura tramite un codificatore di Windows, con la nota che lo spiega.</summary>
    internal void EnableWindowsEncoder(LocalizedText note)
    {
        CanWrite = true;
        UsesWindowsEncoder = true;
        _note = note;
    }

    public override string ToString() => Label;

    /// <summary>Tells bound views that the localized texts changed.</summary>
    public void NotifyLanguageChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
    }
}
