using CommunityToolkit.Mvvm.ComponentModel;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.ViewModels;

/// <summary>An option of a combo box; its label is looked up again when the language changes.</summary>
public sealed class Choice<T> : ObservableObject
{
    private readonly string? _key;
    private readonly string? _fixedLabel;

    private Choice(T value, string? key, string? fixedLabel)
    {
        Value = value;
        _key = key;
        _fixedLabel = fixedLabel;
    }

    /// <summary>Option whose label is the localized string <paramref name="key"/>.</summary>
    public static Choice<T> Of(T value, string key) => new(value, key, null);

    /// <summary>Option with a label that is never translated (for example a language name).</summary>
    public static Choice<T> Fixed(T value, string label) => new(value, null, label);

    public T Value { get; }

    public string Label => _fixedLabel ?? Loc.Get(_key!);

    public void RefreshLabel() => OnPropertyChanged(nameof(Label));

    /// <summary>UI Automation names combo box items after ToString: screen readers read the label.</summary>
    public override string ToString() => Label;
}

public enum ListFilter
{
    All,
    Checked,
    ToConvert,
    Problems,
    Converted,
    Failed,
}

public enum BannerKind
{
    Info,
    Success,
    Warning,
    Error,
}

public static class Formatting
{
    public static string Bytes(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes + " B";
        }
        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return kb.ToString("0.0") + " KB";
        }
        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return mb.ToString("0.0") + " MB";
        }
        return (mb / 1024.0).ToString("0.00") + " GB";
    }

    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s"
        : $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))}s";
}
