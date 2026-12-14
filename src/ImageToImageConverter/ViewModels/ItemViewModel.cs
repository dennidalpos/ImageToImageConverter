using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Planning;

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

    public ItemViewModel(ImageItem item, Action onCheckedChanged)
    {
        Item = item;
        _onCheckedChanged = onCheckedChanged;
    }

    public ImageItem Item { get; }

    public string FileName => Item.FileName;

    public string FullPath => Item.FullPath;

    public string RelativeFolder => Item.RelativeFolder;

    public string Format => Item.DetectedFormat;

    public string Resolution => Item.ResolutionText;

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

    [ObservableProperty]
    private string _outcomeText = string.Empty;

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
        if (OriginalRemoved)
        {
            Apply(ItemState.Removed, "Originale rimosso", "Il file originale è stato spostato o eliminato dopo la conversione.", false, false);
            PlannedOutput = OutputPath != null ? Path.GetFileName(OutputPath) : "—";
            return;
        }

        if (!Item.IsReadable)
        {
            Apply(ItemState.Unreadable, "Non leggibile", Item.Details, false, false);
            PlannedOutput = "—";
            return;
        }

        if (target == null)
        {
            Apply(ItemState.Ready, "Pronto", Item.Details, true, true);
            PlannedOutput = "—";
            return;
        }

        PlannedOutput plan;
        try
        {
            plan = OutputPlanner.Plan(Item, options, index);
        }
        catch (Exception ex)
        {
            Apply(ItemState.Unreadable, "Errore percorso", ex.Message, false, false);
            PlannedOutput = "—";
            return;
        }

        PlannedOutput = plan.OutputPath != null
            ? Path.GetFileName(plan.OutputPath) + (plan.WillOverwrite ? "  (sovrascrive)" : string.Empty)
            : "—";

        // Un file con estensione errata va convertito anche se il contenuto è già nel formato scelto:
        // il risultato avrà l'estensione corretta.
        bool sameFormat = Item.DetectedFormatId == target.Id
            && Item.Result != InspectionResult.ExtensionMismatch
            && options.ResizeMode == ResizeMode.None
            && options.MetadataMode == MetadataMode.KeepAll;

        if (plan.IsSkipped)
        {
            Apply(ItemState.AlreadyExists, "Già convertito", (plan.SkipReason ?? string.Empty) + " — verrà saltato (vedi \"Se il file esiste\").", true, false);
        }
        else if (sameFormat)
        {
            Apply(ItemState.SameFormat, "Stesso formato", "Il file è già " + target.DisplayName + ": verrebbe solo ricompresso.", true, false);
        }
        else if (Item.Result == InspectionResult.ExtensionMismatch)
        {
            Apply(ItemState.Mismatch, "Estensione errata", Item.Details, true, true);
        }
        else
        {
            Apply(ItemState.Ready, "Da convertire", Item.Details, true, true);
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
        OutcomeText = outcome.Status switch
        {
            OutcomeStatus.Converted => "✓ " + outcome.Message + "  (" + Formatting.Bytes(outcome.OutputBytes) + ")",
            OutcomeStatus.Skipped => "Saltato: " + outcome.Message,
            OutcomeStatus.Failed => "Errore: " + outcome.Message,
            _ => "Annullato",
        };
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
