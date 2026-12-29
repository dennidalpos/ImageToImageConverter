using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Planning;
using ImageToImageConverter.Core.Settings;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.ViewModels;

public sealed partial class MainViewModel
{
    // ------------------------------------------------------------------ Opzioni

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowQuality), nameof(ShowLossless), nameof(FormatNote), nameof(QualityEnabled))]
    private ImageFormat? _targetFormat;

    [ObservableProperty]
    private int _quality = 90;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QualityEnabled))]
    private bool _lossless;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResizeLongest), nameof(IsResizePercent), nameof(IsResizeBox), nameof(IsResizing))]
    private ResizeMode _resizeMode;

    [ObservableProperty]
    private int _resizeLongestSide = 2048;

    [ObservableProperty]
    private int _resizePercentage = 50;

    [ObservableProperty]
    private int _resizeBoxWidth = 1920;

    [ObservableProperty]
    private int _resizeBoxHeight = 1080;

    [ObservableProperty]
    private MetadataMode _metadataMode;

    [ObservableProperty]
    private bool _convertToSrgb = true;

    [ObservableProperty]
    private bool _preserveFileDates = true;

    [ObservableProperty]
    private bool _useOutputFolder;

    [ObservableProperty]
    private string? _outputFolder;

    [ObservableProperty]
    private string _namePattern = OutputPlanner.DefaultPattern;

    [ObservableProperty]
    private string _namePreview = string.Empty;

    [ObservableProperty]
    private ConflictPolicy _conflictPolicy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OriginalsWarning), nameof(HasOriginalsWarning))]
    private OriginalsMode _originalsMode;

    [ObservableProperty]
    private int _maxParallelism = 2;

    [ObservableProperty]
    private bool _includeSubfolders = true;

    [ObservableProperty]
    private bool _deepCheck;

    public bool ShowQuality => TargetFormat?.SupportsQuality == true;

    public bool ShowLossless => TargetFormat?.SupportsLossless == true;

    public bool QualityEnabled => !(Lossless && ShowLossless);

    public string? FormatNote => TargetFormat?.Note;

    public bool IsResizing => ResizeMode != ResizeMode.None;

    public bool IsResizeLongest => ResizeMode == ResizeMode.LongestSide;

    public bool IsResizePercent => ResizeMode == ResizeMode.Percentage;

    public bool IsResizeBox => ResizeMode == ResizeMode.FitBox;

    public bool HasOriginalsWarning => OriginalsMode != OriginalsMode.Keep;

    public string OriginalsWarning => OriginalsMode switch
    {
        OriginalsMode.RecycleBin => Loc.Get("Originals_Recycle_Warning"),
        OriginalsMode.DeletePermanently => Loc.Get("Originals_Delete_Warning"),
        _ => string.Empty,
    };

    partial void OnTargetFormatChanged(ImageFormat? oldValue, ImageFormat? newValue)
    {
        if (!_loadingSettings && newValue != null && oldValue != null && oldValue.DefaultQuality != newValue.DefaultQuality && Quality == oldValue.DefaultQuality)
        {
            Quality = newValue.DefaultQuality;
        }
        OptionsChanged();
    }

    partial void OnQualityChanged(int value) => OptionsChanged(replan: false);

    partial void OnLosslessChanged(bool value) => OptionsChanged(replan: false);

    partial void OnResizeModeChanged(ResizeMode value) => OptionsChanged();

    partial void OnResizeLongestSideChanged(int value) => OptionsChanged(replan: false);

    partial void OnResizePercentageChanged(int value) => OptionsChanged(replan: false);

    partial void OnResizeBoxWidthChanged(int value) => OptionsChanged(replan: false);

    partial void OnResizeBoxHeightChanged(int value) => OptionsChanged(replan: false);

    partial void OnMetadataModeChanged(MetadataMode value) => OptionsChanged();

    partial void OnUseOutputFolderChanged(bool value) => OptionsChanged();

    partial void OnOutputFolderChanged(string? value) => OptionsChanged();

    partial void OnNamePatternChanged(string value) => OptionsChanged();

    partial void OnConflictPolicyChanged(ConflictPolicy value) => OptionsChanged();

    partial void OnConvertToSrgbChanged(bool value) => OnPropertyChanged(nameof(MetadataSummary));

    partial void OnOriginalsModeChanged(OriginalsMode value) => RefreshSummaries();

    private void OptionsChanged(bool replan = true)
    {
        RefreshSummaries();
        if (_loadingSettings)
        {
            return;
        }
        UpdateNamePreview();
        if (replan)
        {
            _reevaluateTimer.Stop();
            _reevaluateTimer.Start();
        }
    }

    // ------------------------------------------------------------------ Riassunti delle opzioni

    [ObservableProperty]
    private bool _resizeExpanded;

    [ObservableProperty]
    private bool _metadataExpanded;

    [ObservableProperty]
    private bool _originalsExpanded;

    /// <summary>Riassunto del riquadro Ridimensiona quando è chiuso.</summary>
    public string ResizeSummary => Capitalize(ResizeText());

    /// <summary>Riassunto del riquadro Metadati e colori quando è chiuso.</summary>
    public string MetadataSummary
    {
        get
        {
            string text = MetadataModes.FirstOrDefault(m => m.Value == MetadataMode)?.Label ?? string.Empty;
            return ConvertToSrgb ? text + " · sRGB" : text;
        }
    }

    /// <summary>Riassunto del riquadro Originali quando è chiuso.</summary>
    public string OriginalsSummary => OriginalsModes.FirstOrDefault(m => m.Value == OriginalsMode)?.Label ?? string.Empty;

    /// <summary>Cosa farà Converti con le opzioni correnti, mostrato nella barra inferiore ad app ferma.</summary>
    public string SettingsSummary
    {
        get
        {
            var format = TargetFormat;
            if (format == null)
            {
                return string.Empty;
            }
            var parts = new List<string>();
            string target = "→ " + format.Label;
            if (ShowLossless && Lossless)
            {
                target += " " + Loc.Get("Sum_Lossless");
            }
            else if (ShowQuality)
            {
                target += " " + Quality;
            }
            parts.Add(target);
            parts.Add(ResizeText());
            if (MetadataMode == MetadataMode.RemoveGps)
            {
                parts.Add(Loc.Get("Sum_NoGps"));
            }
            else if (MetadataMode == MetadataMode.RemoveAll)
            {
                parts.Add(Loc.Get("Sum_NoMetadata"));
            }
            if (!UseOutputFolder)
            {
                parts.Add(Loc.Get("Sum_NextTo"));
            }
            else if (string.IsNullOrWhiteSpace(OutputFolder))
            {
                parts.Add(Loc.Get("Sum_NoFolder"));
            }
            else
            {
                string folder = OutputFolder.TrimEnd('\\', '/');
                parts.Add(Loc.Format("Sum_Folder", Path.GetFileName(folder) is { Length: > 0 } name ? name : folder));
            }
            if (OriginalsMode == OriginalsMode.RecycleBin)
            {
                parts.Add(Loc.Get("Sum_Recycle"));
            }
            else if (OriginalsMode == OriginalsMode.DeletePermanently)
            {
                parts.Add(Loc.Get("Sum_Delete"));
            }
            return string.Join(" · ", parts);
        }
    }

    public string SettingsSummaryTip => Loc.Format("Sum_Tip", StatusText);

    private string ResizeText() => ResizeMode switch
    {
        ResizeMode.LongestSide => Loc.Format("Sum_ResizeLongest", ResizeLongestSide),
        ResizeMode.Percentage => Loc.Format("Sum_ResizePercent", ResizePercentage),
        ResizeMode.FitBox => Loc.Format("Sum_ResizeBox", ResizeBoxWidth, ResizeBoxHeight),
        _ => Loc.Get("Sum_ResizeNone"),
    };

    private static string Capitalize(string text) =>
        text.Length > 0 ? char.ToUpper(text[0], System.Globalization.CultureInfo.CurrentCulture) + text[1..] : text;

    private void RefreshSummaries()
    {
        OnPropertyChanged(nameof(ResizeSummary));
        OnPropertyChanged(nameof(MetadataSummary));
        OnPropertyChanged(nameof(OriginalsSummary));
        OnPropertyChanged(nameof(SettingsSummary));
    }

    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(SettingsSummaryTip));

    public ConversionOptions BuildOptions() => new()
    {
        TargetFormatId = TargetFormat?.Id ?? "jpeg",
        Quality = Quality,
        Lossless = Lossless,
        ResizeMode = ResizeMode,
        ResizeLongestSide = ResizeLongestSide,
        ResizePercentage = ResizePercentage,
        ResizeBoxWidth = ResizeBoxWidth,
        ResizeBoxHeight = ResizeBoxHeight,
        MetadataMode = MetadataMode,
        ConvertToSrgb = ConvertToSrgb,
        PreserveFileDates = PreserveFileDates,
        DestinationMode = UseOutputFolder ? DestinationMode.OutputFolder : DestinationMode.NextToOriginal,
        OutputFolder = OutputFolder,
        NamePattern = NamePattern,
        ConflictPolicy = ConflictPolicy,
        OriginalsMode = OriginalsMode,
        MaxParallelism = Math.Clamp(MaxParallelism, 1, MaxParallelismLimit),
    };

    private void ApplySettings(AppSettings s)
    {
        _loadingSettings = true;
        try
        {
            var c = s.Conversion;
            TargetFormat = FormatRegistry.GetById(c.TargetFormatId) is { CanWrite: true } f ? f : WritableFormats.FirstOrDefault();
            Quality = Math.Clamp(c.Quality, 1, 100);
            Lossless = c.Lossless;
            ResizeMode = c.ResizeMode;
            ResizeLongestSide = c.ResizeLongestSide;
            ResizePercentage = c.ResizePercentage;
            ResizeBoxWidth = c.ResizeBoxWidth;
            ResizeBoxHeight = c.ResizeBoxHeight;
            MetadataMode = c.MetadataMode;
            ConvertToSrgb = c.ConvertToSrgb;
            PreserveFileDates = c.PreserveFileDates;
            UseOutputFolder = c.DestinationMode == DestinationMode.OutputFolder;
            OutputFolder = c.OutputFolder;
            NamePattern = string.IsNullOrWhiteSpace(c.NamePattern) ? OutputPlanner.DefaultPattern : c.NamePattern;
            ConflictPolicy = c.ConflictPolicy;
            // Per sicurezza l'eliminazione degli originali non viene mai ripristinata all'avvio.
            OriginalsMode = OriginalsMode.Keep;
            MaxParallelism = Math.Clamp(c.MaxParallelism, 1, MaxParallelismLimit);
            IncludeSubfolders = s.IncludeSubfolders;
            DeepCheck = s.DeepCheck;
            Language = s.Language is "en" or "it" ? s.Language : Loc.Auto;
            ResizeExpanded = s.ResizeExpanded;
            MetadataExpanded = s.MetadataExpanded;
            OriginalsExpanded = s.OriginalsExpanded;
        }
        finally
        {
            _loadingSettings = false;
        }
        UpdateNamePreview();
        RefreshSummaries();
    }

    public AppSettings Settings => _settings;

    public void SaveSettings()
    {
        _settings.Conversion = BuildOptions();
        _settings.IncludeSubfolders = IncludeSubfolders;
        _settings.DeepCheck = DeepCheck;
        _settings.Language = Language;
        _settings.ResizeExpanded = ResizeExpanded;
        _settings.MetadataExpanded = MetadataExpanded;
        _settings.OriginalsExpanded = OriginalsExpanded;
        SettingsStore.Save(_settings);
    }

    private void UpdateNamePreview()
    {
        var format = TargetFormat;
        if (format == null)
        {
            NamePreview = string.Empty;
            return;
        }
        var sample = SelectedItem?.Item ?? new ImageItem
        {
            FullPath = Loc.Get("Sample_Path"),
            RootFolder = Path.GetDirectoryName(Loc.Get("Sample_Path"))!,
            Width = 4032,
            Height = 3024,
            DateTaken = new DateTime(2024, 7, 14, 18, 30, 5),
        };
        NamePreview = Loc.Format("NamePreview", OutputPlanner.ExpandPattern(NamePattern, sample, format, 0, DateTime.Now) + format.PrimaryExtension);
    }

    private void ReevaluateAll()
    {
        var options = BuildOptions();
        var format = TargetFormat;
        for (int i = 0; i < Items.Count; i++)
        {
            Items[i].Evaluate(options, format, i);
        }
        ItemsView.Refresh();
        UpdateSummary();
    }
}
