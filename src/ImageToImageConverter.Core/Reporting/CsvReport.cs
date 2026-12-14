using System.Globalization;
using System.Text;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Reporting;

/// <summary>
/// Report CSV. Il separatore è quello di elenco delle impostazioni internazionali di Windows
/// (";" in italiano, "," in inglese), così il file si apre direttamente in Excel.
/// </summary>
public static class CsvReport
{
    public static void Write(string path, IEnumerable<ImageItem> items, IReadOnlyDictionary<ImageItem, ConversionOutcome>? outcomes = null)
    {
        string sep = ListSeparator();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(sep, CoreText.Get("Csv_Header").Split('|')));

        foreach (var x in items)
        {
            ConversionOutcome? o = null;
            outcomes?.TryGetValue(x, out o);
            sb.AppendLine(string.Join(sep,
                Escape(x.FullPath),
                Escape(x.FileName),
                Escape(x.RelativeFolder),
                x.SizeBytes.ToString(CultureInfo.InvariantCulture),
                x.Width.ToString(CultureInfo.InvariantCulture),
                x.Height.ToString(CultureInfo.InvariantCulture),
                Escape(x.DetectedFormat),
                Escape(x.Result.ToString()),
                Escape(x.DateTaken?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty),
                Escape(x.Details),
                Escape(o?.Status.ToString() ?? string.Empty),
                Escape(o?.OutputPath ?? string.Empty),
                (o?.OutputBytes ?? 0).ToString(CultureInfo.InvariantCulture),
                Escape(o?.Message.ToString() ?? string.Empty)));
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string ListSeparator()
    {
        string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        return string.IsNullOrWhiteSpace(sep) || sep.Contains('"') ? ";" : sep;
    }

    public static string Escape(string? s) => "\"" + (s ?? string.Empty).Replace("\"", "\"\"") + "\"";
}
