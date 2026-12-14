using System.ComponentModel;
using System.Globalization;
using System.Resources;
using System.Windows.Data;
using System.Windows.Markup;
using ImageToImageConverter.Core.Formats;

namespace ImageToImageConverter.Localization;

/// <summary>
/// Interface strings (Resources/Strings*.resx) and the current language.
/// XAML binds to the indexer, so changing language updates every bound text without a restart.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public const string Auto = "auto";

    private static readonly ResourceManager Resources =
        new("ImageToImageConverter.Resources.Strings", typeof(Loc).Assembly);

    /// <summary>Windows display language, captured before the app changes the UI culture.</summary>
    private static readonly CultureInfo SystemUiCulture = CultureInfo.CurrentUICulture;

    private Loc()
    {
    }

    public static Loc Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, once bound texts have been refreshed.</summary>
    public event EventHandler? LanguageChanged;

    public string this[string key] => Get(key);

    /// <summary>Language actually in use: "en" or "it".</summary>
    public string Current { get; private set; } = "en";

    public static string Get(string key) => Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>"auto" follows Windows: Italian for an Italian display language, English otherwise.</summary>
    public static string Resolve(string? setting) => setting switch
    {
        "en" or "it" => setting,
        _ => SystemUiCulture.TwoLetterISOLanguageName == "it" ? "it" : "en",
    };

    /// <summary>Switches the UI culture of the whole app (UI thread and worker threads).</summary>
    public void Apply(string? setting)
    {
        string language = Resolve(setting);
        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
        bool changed = Current != language;
        Current = language;
        if (!changed)
        {
            return;
        }
        FormatRegistry.NotifyLanguageChanged();
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>XAML shortcut: <c>Text="{l:Tr Key}"</c> binds to the localized string and follows language changes.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding("[" + Key + "]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
