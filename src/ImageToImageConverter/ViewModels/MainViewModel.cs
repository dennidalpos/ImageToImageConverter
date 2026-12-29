using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Planning;
using ImageToImageConverter.Core.Settings;
using ImageToImageConverter.Localization;
using ImageToImageConverter.Services;

namespace ImageToImageConverter.ViewModels;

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

    // ------------------------------------------------------------------ Stato, riepilogo e banner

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
}
