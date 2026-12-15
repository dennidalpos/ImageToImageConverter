using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Planning;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.ViewModels;

/// <summary>Stato di un file rispetto alle opzioni correnti (usato per il colore del "chip").</summary>
public enum ItemState
{
    Ready,
    Mismatch,
    AlreadyExists,
    SameFormat,
    Unreadable,
    Removed,
}

public enum OutcomeKind
{
    None,
    Converted,
    Skipped,
    Failed,
    Cancelled,
}

public sealed partial class ItemViewModel : ObservableObject
{
    private readonly Action _onCheckedChanged;
    private bool _automaticChange;
    private ConversionOutcome? _lastOutcome;

    public ItemViewModel(ImageItem item, Action onCheckedChanged)
    {
        Item = item;
        _onCheckedChanged = onCheckedChanged;
    }

    public ImageItem Item { get; }

    public string FileName => Item.FileName;

    public string FullPath => Item.FullPath;

    /// <summary>Sottocartella rispetto alla cartella aggiunta; vuota per i file che stanno direttamente lì.</summary>
    public string RelativeFolder => Item.RelativeFolder == "." ? string.Empty : Item.RelativeFolder;

    public string Format => Item.DetectedFormat;

    public string Resolution => Item.Width > 0 && Item.Height > 0 ? Item.ResolutionText : Missing;

    /// <summary>Segno unico per i valori non disponibili nella griglia.</summary>
    public const string Missing = "—";

    public long SizeBytes => Item.SizeBytes;

    public string SizeText => Formatting.Bytes(Item.SizeBytes);

    /// <summary>L'utente ha cambiato a mano la spunta: le rivalutazioni automatiche non la toccano più.</summary>
    public bool UserTouched { get; private set; }

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private bool _canConvert = true;

    [ObservableProperty]
    private ItemState _state;

    [ObservableProperty]
    private string _stateText = string.Empty;

    [ObservableProperty]
    private string _stateTooltip = string.Empty;

    [ObservableProperty]
    private string _plannedOutput = string.Empty;

    [ObservableProperty]
    private OutcomeKind _outcome;

    /// <summary>Messaggio completo dell'esito: tooltip, dettagli e report CSV.</summary>
    [ObservableProperty]
    private string _outcomeText = string.Empty;

    /// <summary>Parola breve mostrata nella colonna Esito.</summary>
    [ObservableProperty]
    private string _outcomeLabel = string.Empty;

    [ObservableProperty]
    private string? _outputPath;

    public bool OriginalRemoved { get; private set; }

    partial void OnIsCheckedChanged(bool value)
    {
        if (!_automaticChange)
        {
            UserTouched = true;
        }
        _onCheckedChanged();
    }

    private void SetCheckedAutomatically(bool value)
    {
        _automaticChange = true;
        try
        {
            IsChecked = value;
        }
        finally
        {
            _automaticChange = false;
        }
    }

    /// <summary>Ricalcola stato e uscita prevista in base alle opzioni correnti.</summary>
    public void Evaluate(ConversionOptions options, ImageFormat? target, int index)
    {
        EvaluatePlan(options, target, index);
        // Un file appena convertito non ha più un'uscita prevista (verrebbe saltato):
        // la colonna mostra il file creato.
        if (PlannedOutput == Missing && Outcome == OutcomeKind.Converted && OutputPath != null)
        {
            PlannedOutput = Path.GetFileName(OutputPath);
        }
    }

    private void EvaluatePlan(ConversionOptions options, ImageFormat? target, int index)
    {
        if (OriginalRemoved)
        {
            Apply(ItemState.Removed, Loc.Get("State_Removed"), Loc.Get("State_Removed_Tip"), false, false);
            PlannedOutput = OutputPath != null ? Path.GetFileName(OutputPath) : Missing;
            return;
        }

        if (!Item.IsReadable)
        {
            Apply(ItemState.Unreadable, Loc.Get("State_Unreadable"), Item.Details, false, false);
            PlannedOutput = Missing;
            return;
        }

        if (target == null)
        {
            Apply(ItemState.Ready, Loc.Get("State_Ready"), Item.Details, true, true);
            PlannedOutput = Missing;
            return;
        }

        PlannedOutput plan;
        try
        {
            plan = OutputPlanner.Plan(Item, options, index);
        }
        catch (Exception ex)
        {
            Apply(ItemState.Unreadable, Loc.Get("State_PathError"), ex.Message, false, false);
            PlannedOutput = Missing;
            return;
        }

        PlannedOutput = plan.OutputPath != null
            ? Path.GetFileName(plan.OutputPath) + (plan.WillOverwrite ? Loc.Get("Output_Overwrites") : string.Empty)
            : Missing;

        // Un file con estensione errata va convertito anche se il contenuto è già nel formato scelto:
        // il risultato avrà l'estensione corretta.
        bool sameFormat = Item.DetectedFormatId == target.Id
            && Item.Result != InspectionResult.ExtensionMismatch
            && options.ResizeMode == ResizeMode.None
            && options.MetadataMode == MetadataMode.KeepAll;

        if (plan.IsSkipped)
        {
            Apply(ItemState.AlreadyExists, Loc.Get("State_Exists"), Loc.Format("State_Exists_Tip", plan.SkipReason), true, false);
        }
        else if (sameFormat)
        {
            Apply(ItemState.SameFormat, Loc.Get("State_SameFormat"), Loc.Format("State_SameFormat_Tip", target.DisplayName), true, false);
        }
        else if (Item.Result == InspectionResult.ExtensionMismatch)
        {
            Apply(ItemState.Mismatch, Loc.Get("State_Mismatch"), Item.Details, true, true);
        }
        else
        {
            Apply(ItemState.Ready, Loc.Get("State_ToConvert"), Item.Details, true, true);
        }
    }

    private void Apply(ItemState state, string text, string tooltip, bool canConvert, bool defaultChecked)
    {
        State = state;
        StateText = text;
        StateTooltip = tooltip;
        CanConvert = canConvert;
        if (!canConvert)
        {
            SetCheckedAutomatically(false);
        }
        else if (!UserTouched)
        {
            SetCheckedAutomatically(defaultChecked);
        }
    }

    public void SetOutcome(ConversionOutcome outcome)
    {
        Outcome = outcome.Status switch
        {
            OutcomeStatus.Converted => OutcomeKind.Converted,
            OutcomeStatus.Skipped => OutcomeKind.Skipped,
            OutcomeStatus.Failed => OutcomeKind.Failed,
            _ => OutcomeKind.Cancelled,
        };
        _lastOutcome = outcome;
        OutcomeText = BuildOutcomeText(outcome);
        OutcomeLabel = BuildOutcomeLabel(Outcome);
        OutputPath = outcome.OutputPath;
        if (outcome.OriginalRemoved)
        {
            OriginalRemoved = true;
        }
        if (outcome.Status == OutcomeStatus.Converted)
        {
            // Dopo la conversione la spunta torna automatica (il file risulterà "Già convertito").
            UserTouched = false;
        }
    }

    /// <summary>Rebuilds the outcome text in the current language.</summary>
    public void RefreshLanguage()
    {
        if (_lastOutcome != null)
        {
            OutcomeText = BuildOutcomeText(_lastOutcome);
            OutcomeLabel = BuildOutcomeLabel(Outcome);
        }
    }

    private static string BuildOutcomeLabel(OutcomeKind kind) => kind switch
    {
        OutcomeKind.Converted => Loc.Get("OutcomeLabel_Converted"),
        OutcomeKind.Skipped => Loc.Get("OutcomeLabel_Skipped"),
        OutcomeKind.Failed => Loc.Get("OutcomeLabel_Failed"),
        OutcomeKind.Cancelled => Loc.Get("OutcomeLabel_Cancelled"),
        _ => string.Empty,
    };

    private static string BuildOutcomeText(ConversionOutcome outcome) => outcome.Status switch
    {
        OutcomeStatus.Converted => Loc.Format("Outcome_Converted", outcome.Message, Formatting.Bytes(outcome.OutputBytes)),
        OutcomeStatus.Skipped => Loc.Format("Outcome_Skipped", outcome.Message),
        OutcomeStatus.Failed => Loc.Format("Outcome_Failed", outcome.Message),
        _ => Loc.Get("Outcome_Cancelled"),
    };

    public bool MatchesSearch(string? search) =>
        string.IsNullOrWhiteSpace(search)
        || FullPath.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Format.Contains(search, StringComparison.OrdinalIgnoreCase);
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
