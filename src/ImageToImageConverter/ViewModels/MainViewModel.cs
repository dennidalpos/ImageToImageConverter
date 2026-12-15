using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Planning;
using ImageToImageConverter.Core.Reporting;
using ImageToImageConverter.Core.Scanning;
using ImageToImageConverter.Core.Settings;
using ImageToImageConverter.Localization;
using ImageToImageConverter.Services;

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

public sealed partial class MainViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _reevaluateTimer;
    private readonly Dictionary<string, BitmapSource> _previewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _previewOrder = new();
    private readonly HashSet<string> _knownPaths = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _workCts;
    private CancellationTokenSource? _previewCts;
    private bool _loadingSettings;
    private string? _lastOutputFolder;

    private Func<string>? _status;
    private Func<string>? _banner;
    private Func<string>? _previewErrorText;

    public MainViewModel(IDialogService dialogs, AppSettings settings)
    {
        _dialogs = dialogs;
        _settings = settings;
        Loc.Instance.LanguageChanged += (_, _) => RefreshLanguage();

        WritableFormats = FormatRegistry.Writable.ToList();
        Items = new ObservableCollection<ItemViewModel>();
        ItemsView = CreateView(Items);

        _reevaluateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _reevaluateTimer.Tick += (_, _) =>
        {
            _reevaluateTimer.Stop();
            ReevaluateAll();
        };

        ApplySettings(_settings);
        SetStatus(() => Loc.Get("Status_Start"));
        UpdateSummary();
    }

    // ------------------------------------------------------------------ Liste di scelta

    public IReadOnlyList<ImageFormat> WritableFormats { get; }

    public IReadOnlyList<Choice<ResizeMode>> ResizeModes { get; } =
    [
        Choice<ResizeMode>.Of(ResizeMode.None, "Resize_None"),
        Choice<ResizeMode>.Of(ResizeMode.LongestSide, "Resize_Longest"),
        Choice<ResizeMode>.Of(ResizeMode.Percentage, "Resize_Percent"),
        Choice<ResizeMode>.Of(ResizeMode.FitBox, "Resize_Box"),
    ];

    public IReadOnlyList<Choice<MetadataMode>> MetadataModes { get; } =
    [
        Choice<MetadataMode>.Of(MetadataMode.KeepAll, "Metadata_Keep"),
        Choice<MetadataMode>.Of(MetadataMode.RemoveGps, "Metadata_RemoveGps"),
        Choice<MetadataMode>.Of(MetadataMode.RemoveAll, "Metadata_RemoveAll"),
    ];

    public IReadOnlyList<Choice<ConflictPolicy>> ConflictPolicies { get; } =
    [
        Choice<ConflictPolicy>.Of(ConflictPolicy.Skip, "Conflict_Skip"),
        Choice<ConflictPolicy>.Of(ConflictPolicy.Rename, "Conflict_Rename"),
        Choice<ConflictPolicy>.Of(ConflictPolicy.Overwrite, "Conflict_Overwrite"),
    ];

    public IReadOnlyList<Choice<OriginalsMode>> OriginalsModes { get; } =
    [
        Choice<OriginalsMode>.Of(OriginalsMode.Keep, "Originals_Keep"),
        Choice<OriginalsMode>.Of(OriginalsMode.RecycleBin, "Originals_Recycle"),
        Choice<OriginalsMode>.Of(OriginalsMode.DeletePermanently, "Originals_Delete"),
    ];

    public IReadOnlyList<Choice<ListFilter>> Filters { get; } =
    [
        Choice<ListFilter>.Of(ListFilter.All, "Filter_All"),
        Choice<ListFilter>.Of(ListFilter.Checked, "Filter_Checked"),
        Choice<ListFilter>.Of(ListFilter.ToConvert, "Filter_ToConvert"),
        Choice<ListFilter>.Of(ListFilter.Problems, "Filter_Problems"),
        Choice<ListFilter>.Of(ListFilter.Converted, "Filter_Converted"),
        Choice<ListFilter>.Of(ListFilter.Failed, "Filter_Failed"),
    ];

    public IReadOnlyList<Choice<string>> Languages { get; } =
    [
        Choice<string>.Of(Loc.Auto, "Language_Auto"),
        Choice<string>.Fixed("en", "English"),
        Choice<string>.Fixed("it", "Italiano"),
    ];

    public int MaxParallelismLimit { get; } = Math.Max(1, Environment.ProcessorCount);

    public string NameTokensHelp => string.Join("  ", OutputPlanner.Tokens.Select(t => t.Token + " " + t.Description));

    [ObservableProperty]
    private string _language = Loc.Auto;

    partial void OnLanguageChanged(string value)
    {
        if (_loadingSettings)
        {
            return;
        }
        _settings.Language = value;
        Loc.Instance.Apply(value);
    }

    // ------------------------------------------------------------------ Elenco file

    public ObservableCollection<ItemViewModel> Items { get; private set; }

    [ObservableProperty]
    private ICollectionView _itemsView;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ListFilter _filter = ListFilter.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ItemViewModel? _selectedItem;

    public bool HasItems => Items.Count > 0;

    public bool HasSelection => SelectedItem != null;

    partial void OnSearchTextChanged(string value) => ItemsView.Refresh();

    partial void OnFilterChanged(ListFilter value) => ItemsView.Refresh();

    partial void OnSelectedItemChanged(ItemViewModel? value) => _ = LoadPreviewAsync(value);

    private ICollectionView CreateView(ObservableCollection<ItemViewModel> source)
    {
        var view = CollectionViewSource.GetDefaultView(source);
        view.Filter = o => o is ItemViewModel vm && vm.MatchesSearch(SearchText) && MatchesFilter(vm);
        return view;
    }

    private bool MatchesFilter(ItemViewModel vm) => Filter switch
    {
        ListFilter.Checked => vm.IsChecked,
        ListFilter.ToConvert => vm.State is ItemState.Ready or ItemState.Mismatch,
        ListFilter.Problems => vm.State is ItemState.Unreadable or ItemState.Mismatch,
        ListFilter.Converted => vm.Outcome == OutcomeKind.Converted,
        ListFilter.Failed => vm.Outcome == OutcomeKind.Failed,
        _ => true,
    };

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

    // ------------------------------------------------------------------ Stato e riepilogo

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand), nameof(CancelCommand), nameof(AddFilesCommand), nameof(AddFoldersCommand), nameof(ClearCommand), nameof(RemoveItemsCommand), nameof(UndoRemoveCommand))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private double _progressMaximum = 1;

    // ------------------------------------------------------------------ Barra delle applicazioni

    /// <summary>Stato dell'avanzamento sull'icona della barra delle applicazioni.</summary>
    [ObservableProperty]
    private TaskbarItemProgressState _taskbarState;

    /// <summary>Avanzamento sull'icona della barra delle applicazioni, da 0 a 1.</summary>
    [ObservableProperty]
    private double _taskbarProgress;

    /// <summary>La conversione in corso ha già almeno un errore: l'avanzamento diventa rosso.</summary>
    private bool _workHasErrors;

    /// <summary>Un'analisi o una conversione è finita: la finestra può attirare l'attenzione.</summary>
    public event EventHandler? WorkCompleted;

    partial void OnIsBusyChanged(bool value)
    {
        UpdateTaskbar();
        if (!value)
        {
            WorkCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnIsProgressIndeterminateChanged(bool value) => UpdateTaskbar();

    partial void OnProgressValueChanged(double value) => UpdateTaskbar();

    partial void OnProgressMaximumChanged(double value) => UpdateTaskbar();

    private void UpdateTaskbar()
    {
        if (!IsBusy)
        {
            TaskbarState = TaskbarItemProgressState.None;
            TaskbarProgress = 0;
            return;
        }
        if (IsProgressIndeterminate)
        {
            TaskbarState = TaskbarItemProgressState.Indeterminate;
            return;
        }
        TaskbarState = _workHasErrors ? TaskbarItemProgressState.Error : TaskbarItemProgressState.Normal;
        TaskbarProgress = ProgressMaximum > 0 ? Math.Clamp(ProgressValue / ProgressMaximum, 0, 1) : 0;
    }

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    private int _checkedCount;

    [ObservableProperty]
    private string _convertButtonText = string.Empty;

    [ObservableProperty]
    private string? _bannerText;

    [ObservableProperty]
    private BannerKind _bannerKind;

    [ObservableProperty]
    private bool _canOpenOutput;

    /// <summary>Il banner annuncia una rimozione che si può annullare.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoRemoveCommand))]
    private bool _canUndoRemove;

    /// <summary>Righe tolte dall'elenco con la loro posizione, una voce per ogni rimozione.</summary>
    private readonly List<List<(ItemViewModel Item, int Index)>> _removedBatches = new();

    public void UpdateSummary()
    {
        int total = Items.Count;
        int checkedCount = 0;
        int problems = 0;
        long checkedBytes = 0;
        foreach (var vm in Items)
        {
            if (vm.IsChecked)
            {
                checkedCount++;
                checkedBytes += vm.SizeBytes;
            }
            if (vm.State == ItemState.Unreadable)
            {
                problems++;
            }
        }
        CheckedCount = checkedCount;
        ConvertButtonText = checkedCount switch
        {
            0 => Loc.Get("Convert"),
            1 => Loc.Get("Convert_1"),
            _ => Loc.Format("Convert_N", checkedCount),
        };
        SummaryText = total == 0
            ? Loc.Get("Summary_None")
            : Loc.Format("Summary", total, checkedCount, Formatting.Bytes(checkedBytes))
              + (problems > 0 ? Loc.Format("Summary_Unreadable", problems) : string.Empty);
        OnPropertyChanged(nameof(HasItems));
    }

    /// <summary>
    /// Shows a banner. Its buttons (open destination, undo) start hidden: the caller shows the one
    /// that belongs to this message, so a later banner never offers an action of an earlier one.
    /// </summary>
    private void ShowBanner(Func<string> text, BannerKind kind)
    {
        ResetBannerActions();
        _banner = text;
        BannerText = text();
        BannerKind = kind;
    }

    private void ClearBanner()
    {
        ResetBannerActions();
        _banner = null;
        BannerText = null;
    }

    private void ResetBannerActions()
    {
        CanOpenOutput = false;
        CanUndoRemove = false;
        _removedBatches.Clear();
    }

    /// <summary>Sets the status line; the text is rebuilt if the language changes.</summary>
    private void SetStatus(Func<string> text)
    {
        _status = text;
        StatusText = text();
    }

    private void SetPreviewError(Func<string>? text)
    {
        _previewErrorText = text;
        PreviewError = text?.Invoke();
    }

    /// <summary>Rebuilds every text produced by the view model in the new language.</summary>
    private void RefreshLanguage()
    {
        foreach (var choice in ResizeModes) { choice.RefreshLabel(); }
        foreach (var choice in MetadataModes) { choice.RefreshLabel(); }
        foreach (var choice in ConflictPolicies) { choice.RefreshLabel(); }
        foreach (var choice in OriginalsModes) { choice.RefreshLabel(); }
        foreach (var choice in Filters) { choice.RefreshLabel(); }
        foreach (var choice in Languages) { choice.RefreshLabel(); }
        OnPropertyChanged(nameof(FormatNote));
        OnPropertyChanged(nameof(OriginalsWarning));
        OnPropertyChanged(nameof(NameTokensHelp));
        RefreshSummaries();
        if (_status != null) { StatusText = _status(); }
        if (_banner != null) { BannerText = _banner(); }
        if (_previewErrorText != null) { PreviewError = _previewErrorText(); }
        foreach (var vm in Items)
        {
            vm.RefreshLanguage();
        }
        ReevaluateAll();
        UpdateNamePreview();
        DetailsText = SelectedItem != null ? BuildDetails(SelectedItem) : string.Empty;
    }

    [RelayCommand]
    private void CloseBanner() => ClearBanner();

    // ------------------------------------------------------------------ Aggiunta e analisi

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task AddFiles()
    {
        var files = _dialogs.PickFiles(_settings.LastSourceFolder);
        if (files.Length > 0)
        {
            _settings.LastSourceFolder = Path.GetDirectoryName(files[0]);
            await AddPathsAsync(files);
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task AddFolders()
    {
        var folders = _dialogs.PickFolders(Loc.Get("Dialog_PickFolders"), _settings.LastSourceFolder, multiselect: true);
        if (folders.Length > 0)
        {
            _settings.LastSourceFolder = folders[0];
            await AddPathsAsync(folders);
        }
    }

    /// <summary>Aggiunge file e/o cartelle all'elenco e li analizza in background.</summary>
    public async Task AddPathsAsync(IEnumerable<string> paths)
    {
        if (IsBusy)
        {
            return;
        }

        var pathList = paths.ToList();
        _workHasErrors = false;
        IsBusy = true;
        ClearBanner();
        IsProgressIndeterminate = true;
        SetStatus(() => Loc.Get("Status_Scanning"));
        _workCts = new CancellationTokenSource();
        var token = _workCts.Token;
        bool includeSub = IncludeSubfolders;
        bool deep = DeepCheck;
        int added = 0;
        int skippedKnown = 0;

        try
        {
            var found = await Task.Run(() => FileScanner.Scan(pathList, includeSub, token), token);
            var files = found.Where(f => !_knownPaths.Contains(f.FullPath)).ToList();
            skippedKnown = found.Count - files.Count;

            if (files.Count == 0)
            {
                bool none = found.Count == 0;
                SetStatus(() => Loc.Get(none ? "Status_NoneFound" : "Status_AlreadyListed"));
                if (none)
                {
                    ShowBanner(() => Loc.Get("Banner_NoneFound"), BannerKind.Warning);
                }
                return;
            }

            foreach (var f in files)
            {
                _knownPaths.Add(f.FullPath);
            }

            IsProgressIndeterminate = false;
            ProgressMaximum = files.Count;
            ProgressValue = 0;

            var options = BuildOptions();
            var format = TargetFormat;
            var sw = Stopwatch.StartNew();
            var progress = new Progress<ImageItem>(item =>
            {
                var vm = new ItemViewModel(item, OnItemCheckedChanged);
                vm.Evaluate(options, format, Items.Count);
                Items.Add(vm);
                added++;
                ProgressValue = added;
                int n = added;
                SetStatus(() => Loc.Format("Status_Analysing", n, files.Count, item.FileName));
                if (added % 25 == 0 || added == files.Count)
                {
                    UpdateSummary();
                }
            });
            IProgress<ImageItem> reporter = progress;

            await Task.Run(() => Parallel.ForEachAsync(
                files,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = token },
                (f, ct) =>
                {
                    reporter.Report(ImageInspector.Inspect(f.FullPath, f.RootFolder, deep, ct));
                    return ValueTask.CompletedTask;
                }), token);

            // L'ordine di completamento è casuale: riordina per percorso.
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            SortItemsByPath();
            var elapsed = sw.Elapsed;
            int analysed = files.Count;
            int known = skippedKnown;
            SetStatus(() => Loc.Format("Status_AnalysisDone", analysed, Formatting.Duration(elapsed))
                + (known > 0 ? Loc.Format("Status_AlreadyListedN", known) : string.Empty));
        }
        catch (OperationCanceledException)
        {
            SetStatus(() => Loc.Get("Status_AnalysisCancelled"));
        }
        catch (Exception ex)
        {
            SetStatus(() => Loc.Get("Status_AnalysisError"));
            ShowBanner(() => Loc.Format("Banner_AnalysisError", ex.Message), BannerKind.Error);
        }
        finally
        {
            _workCts?.Dispose();
            _workCts = null;
            IsProgressIndeterminate = false;
            IsBusy = false;
            ReevaluateAll();
        }
    }

    private void SortItemsByPath()
    {
        var sorted = Items.OrderBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
        var selected = SelectedItem;
        Items = new ObservableCollection<ItemViewModel>(sorted);
        OnPropertyChanged(nameof(Items));
        ItemsView = CreateView(Items);
        SelectedItem = selected;
    }

    private void OnItemCheckedChanged()
    {
        if (!IsBusy)
        {
            UpdateSummary();
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Clear()
    {
        Items.Clear();
        _knownPaths.Clear();
        SelectedItem = null;
        ClearBanner();
        SetStatus(() => Loc.Get("Status_Cleared"));
        UpdateSummary();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void RemoveItems(IList? selection)
    {
        var toRemove = (selection?.OfType<ItemViewModel>() ?? (SelectedItem != null ? [SelectedItem] : [])).ToList();
        if (toRemove.Count == 0)
        {
            return;
        }

        // Remember each row and where it was, so Undo can put it back without a new analysis.
        var batch = toRemove
            .Select(vm => (Item: vm, Index: Items.IndexOf(vm)))
            .Where(r => r.Index >= 0)
            .OrderBy(r => r.Index)
            .ToList();
        foreach (var vm in toRemove)
        {
            Items.Remove(vm);
            _knownPaths.Remove(vm.FullPath);
        }
        ReevaluateAll();

        // Consecutive removals add up: one Undo restores all of them.
        var earlier = CanUndoRemove ? _removedBatches.ToList() : [];
        earlier.Add(batch);
        int count = earlier.Sum(b => b.Count);
        ShowBanner(() => Loc.Format("Banner_Removed", count), BannerKind.Info);
        _removedBatches.AddRange(earlier);
        CanUndoRemove = true;
    }

    private bool CanUndo() => CanUndoRemove && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void UndoRemove()
    {
        // Undo the latest removal first: each batch's indices refer to the list as it was then.
        for (int b = _removedBatches.Count - 1; b >= 0; b--)
        {
            foreach (var (vm, index) in _removedBatches[b])
            {
                Items.Insert(Math.Min(index, Items.Count), vm);
                _knownPaths.Add(vm.FullPath);
            }
        }
        ClearBanner();
        ReevaluateAll();
    }

    [RelayCommand]
    private void CheckToConvert()
    {
        foreach (var vm in ItemsView.Cast<ItemViewModel>())
        {
            vm.IsChecked = vm.CanConvert && vm.State is ItemState.Ready or ItemState.Mismatch;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private void CheckAll()
    {
        foreach (var vm in ItemsView.Cast<ItemViewModel>())
        {
            vm.IsChecked = vm.CanConvert;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private void CheckNone()
    {
        foreach (var vm in ItemsView.Cast<ItemViewModel>())
        {
            vm.IsChecked = false;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private void OpenItem(ItemViewModel? vm)
    {
        vm ??= SelectedItem;
        if (vm != null)
        {
            _dialogs.OpenWithShell(vm.FullPath);
        }
    }

    [RelayCommand]
    private void ShowItemInExplorer(ItemViewModel? vm)
    {
        vm ??= SelectedItem;
        if (vm != null)
        {
            _dialogs.ShowInExplorer(vm.OutputPath != null && File.Exists(vm.OutputPath) ? vm.OutputPath : vm.FullPath);
        }
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        var picked = _dialogs.PickFolders(Loc.Get("Dialog_PickOutput"), OutputFolder ?? _settings.LastSourceFolder, multiselect: false);
        if (picked.Length > 0)
        {
            OutputFolder = picked[0];
            UseOutputFolder = true;
        }
    }

    [RelayCommand]
    private void InsertToken(string token) => NamePattern = (NamePattern ?? string.Empty) + token;

    [RelayCommand]
    private void ResetNamePattern() => NamePattern = OutputPlanner.DefaultPattern;

    // ------------------------------------------------------------------ Anteprima

    [ObservableProperty]
    private BitmapSource? _preview;

    [ObservableProperty]
    private bool _isPreviewLoading;

    [ObservableProperty]
    private string? _previewError;

    [ObservableProperty]
    private string _detailsText = string.Empty;

    private async Task LoadPreviewAsync(ItemViewModel? vm)
    {
        _previewCts?.Cancel();
        Preview = null;
        SetPreviewError(null);
        UpdateNamePreview();

        if (vm == null)
        {
            DetailsText = string.Empty;
            IsPreviewLoading = false;
            return;
        }

        DetailsText = BuildDetails(vm);

        if (!vm.Item.IsReadable)
        {
            SetPreviewError(() => Loc.Get("Preview_Unreadable"));
            return;
        }

        if (_previewCache.TryGetValue(vm.FullPath, out var cached))
        {
            Preview = cached;
            return;
        }

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        IsPreviewLoading = true;
        try
        {
            await Task.Delay(120, cts.Token); // evita lavoro inutile scorrendo velocemente l'elenco
            var item = vm.Item;
            byte[] png = await Task.Run(() => ImageLoader.CreateThumbnailPng(item, 720), cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(png);
            bmp.EndInit();
            bmp.Freeze();
            AddToCache(vm.FullPath, bmp);
            Preview = bmp;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                SetPreviewError(() => Loc.Format("Preview_Error", ex.Message));
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                IsPreviewLoading = false;
            }
        }
    }

    private void AddToCache(string key, BitmapSource bmp)
    {
        if (_previewCache.ContainsKey(key))
        {
            return;
        }
        _previewCache[key] = bmp;
        _previewOrder.AddLast(key);
        while (_previewOrder.Count > 60)
        {
            _previewCache.Remove(_previewOrder.First!.Value);
            _previewOrder.RemoveFirst();
        }
    }

    private static string BuildDetails(ItemViewModel vm)
    {
        var i = vm.Item;
        var lines = new List<string>
        {
            i.FullPath,
            $"{i.DetectedFormat} · {vm.Resolution} · {Formatting.Bytes(i.SizeBytes)}" + (i.HasAlpha ? Loc.Get("Details_Alpha") : string.Empty),
        };
        if (i.DateTaken.HasValue)
        {
            lines.Add(Loc.Format("Details_Taken", i.DateTaken.Value));
        }
        if (!string.IsNullOrEmpty(i.CameraModel))
        {
            lines.Add(Loc.Format("Details_Camera", i.CameraModel));
        }
        if (i.HasGps)
        {
            lines.Add(Loc.Get("Details_Gps"));
        }
        if (!string.IsNullOrEmpty(vm.StateTooltip))
        {
            lines.Add(vm.StateTooltip);
        }
        if (!string.IsNullOrEmpty(vm.OutcomeText))
        {
            lines.Add(vm.OutcomeText);
        }
        return string.Join(Environment.NewLine, lines);
    }

    // ------------------------------------------------------------------ Conversione

    private bool CanConvert() => !IsBusy && CheckedCount > 0;

    [RelayCommand(CanExecute = nameof(CanConvert))]
    private async Task Convert()
    {
        var format = TargetFormat;
        if (format == null)
        {
            _dialogs.ShowError(Loc.Get("Error_NoFormat"), Loc.Get("Error_NoFormat_Title"));
            return;
        }

        if (UseOutputFolder)
        {
            if (string.IsNullOrWhiteSpace(OutputFolder))
            {
                BrowseOutputFolder();
                if (string.IsNullOrWhiteSpace(OutputFolder))
                {
                    return;
                }
            }
            try
            {
                Directory.CreateDirectory(OutputFolder!);
            }
            catch (Exception ex)
            {
                _dialogs.ShowError(Loc.Format("Error_OutputFolder", ex.Message), Loc.Get("Error_OutputFolder_Title"));
                return;
            }
        }

        var selected = Items.Where(i => i.IsChecked && i.CanConvert).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var options = BuildOptions();
        if (options.OriginalsMode != OriginalsMode.Keep)
        {
            string message = Loc.Format(
                options.OriginalsMode == OriginalsMode.RecycleBin ? "Confirm_Recycle" : "Confirm_Delete", selected.Count);
            if (!_dialogs.Confirm(message, Loc.Get("Confirm_Title"), warning: true))
            {
                return;
            }
        }

        _workHasErrors = false;
        IsBusy = true;
        ClearBanner();
        IsProgressIndeterminate = false;
        ProgressMaximum = selected.Count;
        ProgressValue = 0;
        SetStatus(() => Loc.Get("Status_Converting"));
        _workCts = new CancellationTokenSource();
        var map = selected.ToDictionary(v => v.Item);
        var sw = Stopwatch.StartNew();

        var progress = new Progress<ConversionProgress>(p =>
        {
            if (p.LastOutcome is { } outcome && map.TryGetValue(outcome.Item, out var vm))
            {
                vm.SetOutcome(outcome);
                if (outcome.Status == OutcomeStatus.Failed && !_workHasErrors)
                {
                    _workHasErrors = true;
                    UpdateTaskbar();
                }
            }
            ProgressValue = p.Completed;
            if (p.Completed > 0 && p.Completed < p.Total)
            {
                var remaining = TimeSpan.FromTicks(sw.Elapsed.Ticks / p.Completed * (p.Total - p.Completed));
                SetStatus(() => Loc.Format("Status_ConvertedEta", p.Completed, p.Total, Formatting.Duration(remaining)) +
                                (p.CurrentFile != null ? " · " + p.CurrentFile : string.Empty));
            }
            else if (p.CurrentFile != null)
            {
                SetStatus(() => Loc.Format("Status_ConvertingFile", p.Completed, p.Total, p.CurrentFile));
            }
        });

        try
        {
            var summary = await ConversionEngine.ConvertAsync(selected.Select(v => v.Item).ToList(), options, progress, _workCts.Token);
            foreach (var outcome in summary.Outcomes)
            {
                if (map.TryGetValue(outcome.Item, out var vm))
                {
                    vm.SetOutcome(outcome);
                }
            }

            _lastOutputFolder = options.DestinationMode == DestinationMode.OutputFolder
                ? options.OutputFolder
                : summary.Outcomes.FirstOrDefault(o => o.OutputPath != null)?.OutputPath is { } p ? Path.GetDirectoryName(p) : null;

            ShowBanner(() => BuildSummaryBanner(summary),
                summary.Failed > 0 ? BannerKind.Error : summary.Cancelled ? BannerKind.Warning : BannerKind.Success);
            CanOpenOutput = _lastOutputFolder != null;
            SetStatus(() => Loc.Get(summary.Cancelled ? "Status_ConversionCancelled" : "Status_ConversionDone"));
            if (summary.Failed > 0)
            {
                Filter = ListFilter.Failed;
            }
            ProgressValue = ProgressMaximum;
        }
        catch (Exception ex)
        {
            ShowBanner(() => Loc.Format("Banner_ConversionError", ex.Message), BannerKind.Error);
            SetStatus(() => Loc.Get("Status_ConversionError"));
        }
        finally
        {
            _workCts?.Dispose();
            _workCts = null;
            IsBusy = false;
            ReevaluateAll();
            if (SelectedItem != null)
            {
                DetailsText = BuildDetails(SelectedItem);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel()
    {
        if (_workCts is { IsCancellationRequested: false })
        {
            _workCts.Cancel();
            SetStatus(() => Loc.Get("Status_Cancelling"));
        }
    }

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (_lastOutputFolder != null)
        {
            _dialogs.ShowInExplorer(_lastOutputFolder);
        }
    }

    [RelayCommand]
    private void ExportReport()
    {
        if (Items.Count == 0)
        {
            _dialogs.ShowInfo(Loc.Get("Report_NoData"), Loc.Get("Report_NoData_Title"));
            return;
        }
        string? path = _dialogs.PickSaveFile(Loc.Get("Report_FileName") + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv", Loc.Get("Report_Filter"));
        if (path == null)
        {
            return;
        }
        try
        {
            var outcomes = new Dictionary<ImageItem, ConversionOutcome>();
            foreach (var vm in Items.Where(v => v.Outcome != OutcomeKind.None))
            {
                outcomes[vm.Item] = new ConversionOutcome(vm.Item, vm.Outcome switch
                {
                    OutcomeKind.Converted => OutcomeStatus.Converted,
                    OutcomeKind.Skipped => OutcomeStatus.Skipped,
                    OutcomeKind.Failed => OutcomeStatus.Failed,
                    _ => OutcomeStatus.Cancelled,
                }, vm.OutputPath, vm.OutcomeText, vm.OutputPath != null && File.Exists(vm.OutputPath) ? new FileInfo(vm.OutputPath).Length : 0);
            }
            CsvReport.Write(path, Items.Select(v => v.Item), outcomes);
            ShowBanner(() => Loc.Format("Banner_ReportSaved", path), BannerKind.Info);
        }
        catch (Exception ex)
        {
            _dialogs.ShowError(Loc.Format("Error_Report", ex.Message), Loc.Get("Error_Report_Title"));
        }
    }

    private static string BuildSummaryBanner(ConversionSummary summary)
    {
        string text = Loc.Format(summary.Cancelled ? "Banner_Cancelled" : "Banner_Done",
            summary.Converted, summary.Skipped, summary.Failed, Formatting.Duration(summary.Elapsed));
        if (summary.Converted > 0)
        {
            text += Loc.Format("Banner_Size", Formatting.Bytes(summary.InputBytes), Formatting.Bytes(summary.OutputBytes));
        }
        if (summary.OriginalsRemoved > 0)
        {
            text += Loc.Format("Banner_OriginalsRemoved", summary.OriginalsRemoved);
        }
        return text;
    }

    public void CancelWork() => _workCts?.Cancel();

    /// <summary>
    /// Completes when no operation is running, or after <paramref name="timeout"/>.
    /// Lets the window wait for cancelled writes to clean up their temp files before the process exits.
    /// </summary>
    public async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (IsBusy && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }
    }
}
