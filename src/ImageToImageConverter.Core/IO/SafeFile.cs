using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.IO;

public static partial class SafeFile
{
    /// <summary>Età oltre la quale un temporaneo dell'app è considerato abbandonato (crash o chiusura forzata).</summary>
    public static readonly TimeSpan StaleTempAge = TimeSpan.FromDays(1);

    // Stesso schema di GetTempPath: ".<nome>.<8 cifre esadecimali>.tmp".
    [GeneratedRegex(@"^\..+\.[0-9a-f]{8}\.tmp$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex OwnTempNameRegex();

    /// <summary>True se il nome del file corrisponde ai temporanei creati da <see cref="GetTempPath"/>.</summary>
    public static bool IsOwnTempFile(string path) => OwnTempNameRegex().IsMatch(Path.GetFileName(path));

    /// <summary>
    /// Elimina un temporaneo dell'app rimasto da una sessione interrotta, solo se più vecchio di
    /// <see cref="StaleTempAge"/>: quelli recenti potrebbero appartenere a una conversione in corso.
    /// </summary>
    public static bool TryDeleteStaleTemp(string path, DateTime utcNow)
    {
        try
        {
            if (!IsOwnTempFile(path) || !File.Exists(path))
            {
                return false;
            }
            if (utcNow - File.GetLastWriteTimeUtc(path) < StaleTempAge)
            {
                return false;
            }
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Elimina i temporanei abbandonati dall'app in una cartella (non nelle sottocartelle).
    /// Restituisce quanti ne ha eliminati; una cartella mancante o illeggibile non è un errore.
    /// </summary>
    public static int DeleteStaleTemps(string directory, DateTime utcNow)
    {
        int deleted = 0;
        try
        {
            if (!Directory.Exists(directory))
            {
                return 0;
            }
            foreach (string file in Directory.EnumerateFiles(directory, ".*.tmp"))
            {
                if (TryDeleteStaleTemp(file, utcNow))
                {
                    deleted++;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Best effort.
        }
        return deleted;
    }

    /// <summary>Percorso temporaneo nascosto nella stessa cartella del file di destinazione.</summary>
    public static string GetTempPath(string outputPath)
    {
        string dir = Path.GetDirectoryName(outputPath) ?? ".";
        return Path.Combine(dir, "." + Path.GetFileName(outputPath) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
    }

    /// <summary>
    /// Scrive tramite <paramref name="write"/> su un file temporaneo e lo sposta sulla destinazione
    /// solo se la scrittura è riuscita: un errore non lascia mai file parziali.
    /// </summary>
    public static void WriteAtomically(string outputPath, Action<Stream> write)
    {
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = GetTempPath(outputPath);
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(fs);
                fs.Flush(true);
            }

            if (new FileInfo(tempPath).Length == 0)
            {
                throw new IOException(CoreText.Get("Safe_EmptyOutput"));
            }

            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    /// <summary>Sposta un file nel Cestino di Windows (recuperabile).</summary>
    public static void MoveToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        int hr = SHFileOperation(ref op);
        if (hr != 0)
        {
            throw new IOException(CoreText.Format("Safe_RecycleFailed", hr));
        }
        if (op.fAnyOperationsAborted)
        {
            throw new IOException(CoreText.Get("Safe_RecycleAborted"));
        }
        if (File.Exists(path))
        {
            throw new IOException(CoreText.Get("Safe_StillPresent"));
        }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
