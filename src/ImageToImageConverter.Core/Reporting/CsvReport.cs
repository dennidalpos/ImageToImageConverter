using System.Globalization;
using System.Text;
using ImageToImageConverter.Core.Conversion;
using ImageToImageConverter.Core.Inspection;

namespace ImageToImageConverter.Core.Reporting;

/// <summary>Report CSV (separatore ";" per l'apertura diretta in Excel con impostazioni italiane).</summary>
public static class CsvReport
{
    public static void Write(string path, IEnumerable<ImageItem> items, IReadOnlyDictionary<ImageItem, ConversionOutcome>? outcomes = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";",
            "Percorso", "NomeFile", "CartellaRelativa", "DimensioneBytes", "Larghezza", "Altezza",
            "FormatoReale", "Analisi", "DataScatto", "Dettagli", "Esito", "FileCreato", "BytesCreati", "Messaggio"));

        foreach (var x in items)
        {
            ConversionOutcome? o = null;
            outcomes?.TryGetValue(x, out o);
            sb.AppendLine(string.Join(";",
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
                Escape(o?.Message ?? string.Empty)));
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string Escape(string? s) => "\"" + (s ?? string.Empty).Replace("\"", "\"\"") + "\"";
}
