using System.Globalization;
using System.Text;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;

namespace ImageToImageConverter.Core.Planning;

/// <summary>Percorso di uscita calcolato per un file.</summary>
public sealed record PlannedOutput(string? OutputPath, bool WillOverwrite, string? SkipReason)
{
    public bool IsSkipped => OutputPath == null;
}

/// <summary>
/// Calcola cartella e nome dei file convertiti.
/// Segnaposto dello schema nome:
/// {name} nome originale, {ext} estensione originale, {fmt} estensione di destinazione,
/// {date} data odierna, {taken} data di scatto (o di modifica), {w} {h} dimensioni originali,
/// {n} contatore progressivo a 4 cifre.
/// </summary>
public static class OutputPlanner
{
    public const string DefaultPattern = "{name}";

    public static readonly IReadOnlyList<(string Token, string Description)> Tokens =
    [
        ("{name}", "nome originale"),
        ("{ext}", "estensione originale"),
        ("{fmt}", "formato di destinazione"),
        ("{taken}", "data di scatto (aaaaMMgg_hhmmss)"),
        ("{date}", "data odierna (aaaaMMgg)"),
        ("{w}", "larghezza originale"),
        ("{h}", "altezza originale"),
        ("{n}", "contatore 0001, 0002…"),
    ];

    /// <summary>Cartella di destinazione per il file.</summary>
    public static string GetTargetDirectory(ImageItem item, ConversionOptions options)
    {
        if (options.DestinationMode == DestinationMode.OutputFolder && !string.IsNullOrWhiteSpace(options.OutputFolder))
        {
            string rel = Path.GetRelativePath(item.RootFolder, item.Directory);
            if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
            {
                return options.OutputFolder;
            }
            return Path.Combine(options.OutputFolder, rel);
        }
        return item.Directory;
    }

    /// <summary>Nome file (senza cartella) secondo lo schema, già ripulito dai caratteri non validi.</summary>
    public static string BuildFileName(ImageItem item, ConversionOptions options, int index, DateTime? now = null)
    {
        var format = FormatRegistry.GetById(options.TargetFormatId)
            ?? throw new InvalidOperationException("Formato di destinazione sconosciuto: " + options.TargetFormatId);
        string baseName = ExpandPattern(options.NamePattern, item, format, index, now ?? DateTime.Now);
        return baseName + format.PrimaryExtension;
    }

    public static string ExpandPattern(string? pattern, ImageItem item, ImageFormat target, int index, DateTime now)
    {
        string original = Path.GetFileNameWithoutExtension(item.FullPath);
        if (string.IsNullOrWhiteSpace(pattern))
        {
            pattern = DefaultPattern;
        }

        DateTime taken = item.DateTaken ?? item.LastWriteTime;
        var sb = new StringBuilder(pattern);
        sb.Replace("{name}", original);
        sb.Replace("{ext}", Path.GetExtension(item.FullPath).TrimStart('.').ToLowerInvariant());
        sb.Replace("{fmt}", target.PrimaryExtension.TrimStart('.'));
        sb.Replace("{taken}", taken == DateTime.MinValue ? "senza-data" : taken.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        sb.Replace("{date}", now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        sb.Replace("{w}", item.Width.ToString(CultureInfo.InvariantCulture));
        sb.Replace("{h}", item.Height.ToString(CultureInfo.InvariantCulture));
        sb.Replace("{n}", (index + 1).ToString("0000", CultureInfo.InvariantCulture));

        string result = Sanitize(sb.ToString());
        return string.IsNullOrWhiteSpace(result) ? Sanitize(original) : result;
    }

    public static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        // Windows non accetta nomi che terminano con punto o spazio.
        return sb.ToString().Trim().TrimEnd('.', ' ');
    }

    /// <summary>
    /// Calcola il percorso di uscita applicando la politica sui conflitti.
    /// <paramref name="reserved"/> contiene i percorsi già assegnati ad altri file dello stesso lotto:
    /// in caso di collisione all'interno del lotto il nome viene sempre rinominato.
    /// Il file originale non viene mai sovrascritto.
    /// </summary>
    public static PlannedOutput Plan(ImageItem item, ConversionOptions options, int index, ISet<string>? reserved = null, DateTime? now = null)
    {
        string dir = GetTargetDirectory(item, options);
        string fileName = BuildFileName(item, options, index, now);
        string candidate = Path.Combine(dir, fileName);

        bool isSource = PathsEqual(candidate, item.FullPath);
        bool isReserved = reserved != null && reserved.Contains(candidate);
        bool exists = !isSource && !isReserved && File.Exists(candidate);

        PlannedOutput result;
        if (!isSource && !isReserved && !exists)
        {
            result = new PlannedOutput(candidate, false, null);
        }
        else if (exists && options.ConflictPolicy == ConflictPolicy.Skip)
        {
            return new PlannedOutput(null, false, "Esiste già " + fileName);
        }
        else if (exists && options.ConflictPolicy == ConflictPolicy.Overwrite)
        {
            result = new PlannedOutput(candidate, true, null);
        }
        else
        {
            result = new PlannedOutput(FindFreeName(dir, fileName, item.FullPath, reserved), false, null);
        }

        reserved?.Add(result.OutputPath!);
        return result;
    }

    private static string FindFreeName(string dir, string fileName, string sourcePath, ISet<string>? reserved)
    {
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; ; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!PathsEqual(candidate, sourcePath) && !File.Exists(candidate) && (reserved == null || !reserved.Contains(candidate)))
            {
                return candidate;
            }
        }
    }

    public static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
