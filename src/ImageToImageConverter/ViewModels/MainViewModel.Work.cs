using System.Diagnostics;
using System.IO;
using System.Windows.Shell;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Reporting;
using ImageToImageConverter.Core.Scanning;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.ViewModels;

public sealed partial class MainViewModel
{
    // ------------------------------------------------------------------ Avanzamento e barra delle applicazioni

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
