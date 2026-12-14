using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;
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
using ImageToImageConverter.Services;

namespace ImageToImageConverter.ViewModels;

public sealed record Choice<T>(T Value, string Label);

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

    public MainViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs;
        _settings = SettingsStore.Load();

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
        UpdateSummary();
    }

    // ------------------------------------------------------------------ Liste di scelta

    public IReadOnlyList<ImageFormat> WritableFormats { get; }

    public IReadOnlyList<Choice<ResizeMode>> ResizeModes { get; } =
    [
        new(ResizeMode.None, "Dimensioni originali"),
        new(ResizeMode.LongestSide, "Lato lungo massimo"),
        new(ResizeMode.Percentage, "Percentuale"),
        new(ResizeMode.FitBox, "Adatta a riquadro"),
    ];

    public IReadOnlyList<Choice<MetadataMode>> MetadataModes { get; } =
    [
        new(MetadataMode.KeepAll, "Conserva tutti i metadati"),
        new(MetadataMode.RemoveGps, "Rimuovi solo la posizione GPS"),
        new(MetadataMode.RemoveAll, "Rimuovi tutti i metadati"),
    ];

    public IReadOnlyList<Choice<ConflictPolicy>> ConflictPolicies { get; } =
    [
        new(ConflictPolicy.Skip, "Salta (sicuro)"),
        new(ConflictPolicy.Rename, "Rinomina, es. foto (1).jpg"),
        new(ConflictPolicy.Overwrite, "Sovrascrivi"),
    ];

    public IReadOnlyList<Choice<OriginalsMode>> OriginalsModes { get; } =
    [
        new(OriginalsMode.Keep, "Mantieni gli originali"),
        new(OriginalsMode.RecycleBin, "Sposta nel Cestino dopo la conversione"),
        new(OriginalsMode.DeletePermanently, "Elimina definitivamente dopo la conversione"),
    ];

    public IReadOnlyList<Choice<ListFilter>> Filters { get; } =
    [
        new(ListFilter.All, "Tutti i file"),
        new(ListFilter.Checked, "Selezionati"),
        new(ListFilter.ToConvert, "Da convertire"),
        new(ListFilter.Problems, "Con problemi"),
        new(ListFilter.Converted, "Convertiti"),
        new(ListFilter.Failed, "Conversione fallita"),
    ];

    public int MaxParallelismLimit { get; } = Math.Max(1, Environment.ProcessorCount);

    public string NameTokensHelp { get; } = string.Join("  ", OutputPlanner.Tokens.Select(t => t.Token + " " + t.Description));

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
        OriginalsMode.RecycleBin => "Ogni originale convertito con successo verrà spostato nel Cestino (recuperabile). I file saltati o in errore non vengono toccati.",
        OriginalsMode.DeletePermanently => "ATTENZIONE: ogni originale convertito con successo verrà eliminato in modo definitivo. I file saltati o in errore non vengono toccati.",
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

    private void OptionsChanged(bool replan = true)
    {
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
        }
        finally
        {
            _loadingSettings = false;
        }
        UpdateNamePreview();
    }

    public AppSettings Settings => _settings;

    public void SaveSettings()
    {
        _settings.Conversion = BuildOptions();
        _settings.IncludeSubfolders = IncludeSubfolders;
        _settings.DeepCheck = DeepCheck;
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
            FullPath = @"C:\Foto\IMG_0001.HEIC",
            RootFolder = @"C:\Foto",
            Width = 4032,
            Height = 3024,
            DateTaken = new DateTime(2024, 7, 14, 18, 30, 5),
        };
        NamePreview = "Esempio: " + OutputPlanner.ExpandPattern(NamePattern, sample, format, 0, DateTime.Now) + format.PrimaryExtension;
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
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand), nameof(CancelCommand), nameof(AddFilesCommand), nameof(AddFoldersCommand), nameof(ClearCommand), nameof(RemoveItemsCommand))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private bool _isProgressIndeterminate;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private double _progressMaximum = 1;

    [ObservableProperty]
    private string _statusText = "Aggiungi file o cartelle per iniziare.";

    [ObservableProperty]
    private string _summaryText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand))]
    private int _checkedCount;

    [ObservableProperty]
    private string _convertButtonText = "Converti";

    [ObservableProperty]
    private string? _bannerText;

    [ObservableProperty]
    private BannerKind _bannerKind;

    [ObservableProperty]
    private bool _canOpenOutput;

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
        ConvertButtonText = checkedCount > 0 ? $"Converti {checkedCount} file" : "Converti";
        SummaryText = total == 0
            ? "Nessun file"
            : $"{total} file · {checkedCount} selezionati ({Formatting.Bytes(checkedBytes)})" + (problems > 0 ? $" · {problems} non leggibili" : string.Empty);
        OnPropertyChanged(nameof(HasItems));
    }

    private void ShowBanner(string text, BannerKind kind)
    {
        BannerText = text;
        BannerKind = kind;
    }

    [RelayCommand]
    private void CloseBanner() => BannerText = null;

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
        var folders = _dialogs.PickFolders("Scegli una o più cartelle con le immagini da convertire", _settings.LastSourceFolder, multiselect: true);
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
        IsBusy = true;
        BannerText = null;
        IsProgressIndeterminate = true;
        StatusText = "Ricerca delle immagini…";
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
                StatusText = found.Count == 0
                    ? "Nessuna immagine supportata trovata."
                    : "I file indicati sono già nell'elenco.";
                if (found.Count == 0)
                {
                    ShowBanner("Nessuna immagine supportata trovata nei percorsi indicati.", BannerKind.Warning);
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
                StatusText = $"Analisi {added}/{files.Count}: {item.FileName}";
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
            StatusText = $"Analisi completata: {files.Count} file in {Formatting.Duration(sw.Elapsed)}."
                + (skippedKnown > 0 ? $" {skippedKnown} già presenti nell'elenco." : string.Empty);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Analisi annullata.";
        }
        catch (Exception ex)
        {
            StatusText = "Errore durante l'analisi.";
            ShowBanner("Errore durante l'analisi: " + ex.Message, BannerKind.Error);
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
        BannerText = null;
        StatusText = "Elenco svuotato.";
        UpdateSummary();
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void RemoveItems(IList? selection)
    {
        var toRemove = (selection?.OfType<ItemViewModel>() ?? (SelectedItem != null ? [SelectedItem] : [])).ToList();
        foreach (var vm in toRemove)
        {
            Items.Remove(vm);
            _knownPaths.Remove(vm.FullPath);
        }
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
        var picked = _dialogs.PickFolders("Scegli la cartella di destinazione", OutputFolder ?? _settings.LastSourceFolder, multiselect: false);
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
        PreviewError = null;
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
            PreviewError = "Anteprima non disponibile: file non leggibile.";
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
                PreviewError = "Anteprima non disponibile: " + ex.Message;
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
            $"{i.DetectedFormat} · {i.ResolutionText} · {Formatting.Bytes(i.SizeBytes)}" + (i.HasAlpha ? " · trasparenza" : string.Empty),
        };
        if (i.DateTaken.HasValue)
        {
            lines.Add("Scattata il " + i.DateTaken.Value.ToString("dd/MM/yyyy HH:mm"));
        }
        if (!string.IsNullOrEmpty(i.CameraModel))
        {
            lines.Add("Fotocamera: " + i.CameraModel);
        }
        if (i.HasGps)
        {
            lines.Add("Contiene la posizione GPS");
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
            _dialogs.ShowError("Scegli un formato di destinazione.", "Formato mancante");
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
                _dialogs.ShowError("Impossibile usare la cartella di destinazione:\n" + ex.Message, "Cartella non valida");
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
            string how = options.OriginalsMode == OriginalsMode.RecycleBin ? "spostati nel Cestino" : "ELIMINATI DEFINITIVAMENTE";
            if (!_dialogs.Confirm(
                    $"Dopo ogni conversione riuscita i {selected.Count} file originali selezionati verranno {how}.\n\n" +
                    "I file saltati o in errore non vengono toccati.\n\nVuoi continuare?",
                    "Conferma rimozione originali", warning: true))
            {
                return;
            }
        }

        IsBusy = true;
        BannerText = null;
        IsProgressIndeterminate = false;
        ProgressMaximum = selected.Count;
        ProgressValue = 0;
        StatusText = "Conversione in corso…";
        _workCts = new CancellationTokenSource();
        var map = selected.ToDictionary(v => v.Item);
        var sw = Stopwatch.StartNew();

        var progress = new Progress<ConversionProgress>(p =>
        {
            if (p.LastOutcome is { } outcome && map.TryGetValue(outcome.Item, out var vm))
            {
                vm.SetOutcome(outcome);
            }
            ProgressValue = p.Completed;
            if (p.Completed > 0 && p.Completed < p.Total)
            {
                var remaining = TimeSpan.FromTicks(sw.Elapsed.Ticks / p.Completed * (p.Total - p.Completed));
                StatusText = $"Convertiti {p.Completed}/{p.Total} · circa {Formatting.Duration(remaining)} rimanenti" +
                             (p.CurrentFile != null ? " · " + p.CurrentFile : string.Empty);
            }
            else if (p.CurrentFile != null)
            {
                StatusText = $"Conversione {p.Completed}/{p.Total}: {p.CurrentFile}";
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
            CanOpenOutput = _lastOutputFolder != null;

            string text = (summary.Cancelled ? "Conversione annullata. " : "Conversione completata. ") +
                          $"{summary.Converted} convertiti, {summary.Skipped} saltati, {summary.Failed} errori in {Formatting.Duration(summary.Elapsed)}.";
            if (summary.Converted > 0)
            {
                text += $" Peso: {Formatting.Bytes(summary.InputBytes)} → {Formatting.Bytes(summary.OutputBytes)}.";
            }
            if (summary.OriginalsRemoved > 0)
            {
                text += $" Originali rimossi: {summary.OriginalsRemoved}.";
            }
            ShowBanner(text, summary.Failed > 0 ? BannerKind.Error : summary.Cancelled ? BannerKind.Warning : BannerKind.Success);
            StatusText = summary.Cancelled ? "Conversione annullata." : "Conversione completata.";
            if (summary.Failed > 0)
            {
                Filter = ListFilter.Failed;
            }
            ProgressValue = ProgressMaximum;
        }
        catch (Exception ex)
        {
            ShowBanner("Errore durante la conversione: " + ex.Message, BannerKind.Error);
            StatusText = "Errore durante la conversione.";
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
            StatusText = "Annullamento in corso…";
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
            _dialogs.ShowInfo("Aggiungi prima dei file da analizzare.", "Nessun dato");
            return;
        }
        string? path = _dialogs.PickSaveFile("report_immagini_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".csv", "File CSV (*.csv)|*.csv");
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
            ShowBanner("Report esportato: " + path, BannerKind.Info);
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("Impossibile salvare il report:\n" + ex.Message, "Esporta report");
        }
    }

    public void CancelWork() => _workCts?.Cancel();
}
