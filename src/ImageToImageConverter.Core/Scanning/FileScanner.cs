using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.IO;

namespace ImageToImageConverter.Core.Scanning;

/// <summary>Un file trovato, con la cartella radice da cui è stato raggiunto.</summary>
public sealed record SourceFile(string FullPath, string RootFolder);

public static class FileScanner
{
    /// <summary>
    /// Raccoglie i file immagine leggibili a partire da file e/o cartelle.
    /// Le cartelle non accessibili vengono saltate senza interrompere la scansione.
    /// I temporanei abbandonati dall'app (più vecchi di <see cref="SafeFile.StaleTempAge"/>) trovati
    /// nelle cartelle scansionate vengono eliminati.
    /// </summary>
    public static List<SourceFile> Scan(IEnumerable<string> paths, bool includeSubfolders, CancellationToken cancellationToken = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<SourceFile>();

        foreach (string raw in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string path;
            try
            {
                path = Path.GetFullPath(raw.Trim().Trim('"'));
            }
            catch
            {
                continue;
            }

            if (File.Exists(path))
            {
                if (IsCandidate(path) && seen.Add(path))
                {
                    results.Add(new SourceFile(path, Path.GetDirectoryName(path) ?? path));
                }
                continue;
            }

            if (!Directory.Exists(path))
            {
                continue;
            }

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = includeSubfolders,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.System,
                ReturnSpecialDirectories = false,
            };

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(path, "*", options);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            var batch = new List<SourceFile>();
            var staleTemps = new List<string>();
            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (SafeFile.IsOwnTempFile(file))
                {
                    staleTemps.Add(file);
                }
                else if (IsCandidate(file) && seen.Add(file))
                {
                    batch.Add(new SourceFile(file, path));
                }
            }
            var now = DateTime.UtcNow;
            foreach (string temp in staleTemps)
            {
                SafeFile.TryDeleteStaleTemp(temp, now);
            }
            batch.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.FullPath, b.FullPath));
            results.AddRange(batch);
        }

        return results;
    }

    /// <summary>File con estensione di un formato leggibile, esclusi i temporanei creati dall'app.</summary>
    public static bool IsCandidate(string path)
    {
        string name = Path.GetFileName(path);
        if (name.StartsWith('.') && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return FormatRegistry.IsReadablePath(path);
    }
}
