using System.Text.Json;
using System.Text.Json.Serialization;
using ImageToImageConverter.Core.Conversion;

namespace ImageToImageConverter.Core.Settings;

/// <summary>Preferenze utente salvate tra una sessione e l'altra.</summary>
public sealed class AppSettings
{
    public ConversionOptions Conversion { get; set; } = new();

    public bool IncludeSubfolders { get; set; } = true;

    public bool DeepCheck { get; set; }

    public string? LastSourceFolder { get; set; }

    public double WindowWidth { get; set; } = 1280;

    public double WindowHeight { get; set; } = 820;

    public bool WindowMaximized { get; set; }

    /// <summary>Riquadri del pannello opzioni aperti (true) o chiusi con il solo riassunto.</summary>
    public bool ResizeExpanded { get; set; }

    public bool MetadataExpanded { get; set; }

    public bool OriginalsExpanded { get; set; }

    /// <summary>Lingua dell'interfaccia: "auto" (lingua di Windows), "en" o "it".</summary>
    public string Language { get; set; } = "auto";
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ImageToImageConverter",
        "settings.json");

    public static AppSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            // Impostazioni danneggiate: si riparte dai valori predefiniti.
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch
        {
            // Il salvataggio delle preferenze non deve mai bloccare l'app.
        }
    }
}
