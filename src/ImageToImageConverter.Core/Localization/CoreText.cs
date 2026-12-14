using System.Globalization;
using System.Resources;

[assembly: NeutralResourcesLanguage("en")]

namespace ImageToImageConverter.Core.Localization;

/// <summary>Localized strings of the engine (Resources/Strings*.resx), resolved in the current UI culture.</summary>
public static class CoreText
{
    public static ResourceManager ResourceManager { get; } =
        new("ImageToImageConverter.Core.Resources.Strings", typeof(CoreText).Assembly);

    public static string Get(string key) => ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}

/// <summary>
/// A message resolved when it is displayed, so it follows a language change.
/// Arguments can be other <see cref="LocalizedText"/> values or plain values (file names, exception messages).
/// </summary>
public sealed class LocalizedText
{
    private readonly string? _key;
    private readonly string? _raw;
    private readonly object?[] _args;

    private LocalizedText(string? key, string? raw, object?[] args)
    {
        _key = key;
        _raw = raw;
        _args = args;
    }

    public static LocalizedText Empty { get; } = new(null, string.Empty, []);

    /// <summary>Text from the engine resources, optionally a composite format with arguments.</summary>
    public static LocalizedText Of(string key, params object?[] args) => new(key, null, args);

    /// <summary>Text that is not translated (technical names, messages from the system).</summary>
    public static LocalizedText Raw(string? text) => new(null, text ?? string.Empty, []);

    public static implicit operator LocalizedText(string? text) => Raw(text);

    public override string ToString() =>
        _key == null ? _raw! : _args.Length == 0 ? CoreText.Get(_key) : CoreText.Format(_key, _args);
}
