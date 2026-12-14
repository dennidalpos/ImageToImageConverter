using System.Text;
using ImageToImageConverter.Core.Localization;

namespace ImageToImageConverter.Core.Inspection;

/// <summary>
/// Riconosce il formato reale di un file dai primi byte, indipendentemente dall'estensione.
/// </summary>
public static class MagicDetector
{
    public sealed record Detection(string? FormatId, LocalizedText Description);

    private static readonly HashSet<string> HeifBrands = new(StringComparer.OrdinalIgnoreCase)
    {
        "heic", "heix", "hevc", "hevx", "mif1", "msf1", "heim", "heis", "hevm", "hevs",
    };

    public static Detection Detect(string filePath)
    {
        byte[] header = new byte[32];
        int read;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        }
        return Detect(header.AsSpan(0, read));
    }

    public static Detection Detect(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 12 && h[4] == 'f' && h[5] == 't' && h[6] == 'y' && h[7] == 'p')
        {
            string brand = Encoding.ASCII.GetString(h.Slice(8, 4));
            if (HeifBrands.Contains(brand))
            {
                return new("heic", "HEIF (" + brand.Trim() + ")");
            }
            if (brand is "avif" or "avis")
            {
                return new("avif", "AVIF (" + brand + ")");
            }
            if (brand == "crx ")
            {
                return new("raw", "RAW Canon CR3");
            }
            return new(null, "ISO BMFF (" + brand.Trim() + ")");
        }

        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF)
        {
            return new("jpeg", "JPEG");
        }

        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 'P' && h[2] == 'N' && h[3] == 'G')
        {
            return new("png", "PNG");
        }

        if (h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F' &&
            h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P')
        {
            return new("webp", "WebP");
        }

        if (h.Length >= 6 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F' && h[3] == '8')
        {
            return new("gif", "GIF");
        }

        if (h.Length >= 2 && h[0] == 'B' && h[1] == 'M')
        {
            return new("bmp", "BMP");
        }

        if (h.Length >= 4 && h[0] == 'I' && h[1] == 'I' && h[2] == 'R' && (h[3] == 'O' || h[3] == 'S'))
        {
            return new("raw", "RAW Olympus");
        }

        if (h.Length >= 4 && h[0] == 'I' && h[1] == 'I' && h[2] == 'U' && h[3] == 0)
        {
            return new("raw", "RAW Panasonic");
        }

        if (h.Length >= 4 && ((h[0] == 'I' && h[1] == 'I' && h[2] == 42 && h[3] == 0) ||
                              (h[0] == 'M' && h[1] == 'M' && h[2] == 0 && h[3] == 42)))
        {
            // Molti RAW (DNG, NEF, CR2, ARW...) sono contenitori TIFF.
            return new("tiff", "TIFF");
        }

        if (h.Length >= 15 && Encoding.ASCII.GetString(h.Slice(0, 15)) == "FUJIFILMCCD-RAW")
        {
            return new("raw", "RAW Fujifilm");
        }

        if (h.Length >= 2 && h[0] == 0xFF && h[1] == 0x0A)
        {
            return new("jxl", "JPEG XL");
        }

        if (h.Length >= 12 && h[0] == 0 && h[1] == 0 && h[2] == 0 && h[3] == 0x0C)
        {
            string tag = Encoding.ASCII.GetString(h.Slice(4, 4));
            if (tag == "JXL ")
            {
                return new("jxl", "JPEG XL");
            }
            if (tag == "jP  ")
            {
                return new("jp2", "JPEG 2000");
            }
        }

        if (h.Length >= 4 && h[0] == 0xFF && h[1] == 0x4F && h[2] == 0xFF && h[3] == 0x51)
        {
            return new("jp2", "JPEG 2000 (codestream)");
        }

        if (h.Length >= 4 && h[0] == '8' && h[1] == 'B' && h[2] == 'P' && h[3] == 'S')
        {
            return new("psd", "Photoshop");
        }

        if (h.Length >= 4 && h[0] == 'q' && h[1] == 'o' && h[2] == 'i' && h[3] == 'f')
        {
            return new("qoi", "QOI");
        }

        if (h.Length >= 4 && h[0] == 0 && h[1] == 0 && h[2] == 1 && h[3] == 0)
        {
            return new("ico", LocalizedText.Of("Detect_Icon"));
        }

        if (h.Length >= 4)
        {
            string text = Encoding.ASCII.GetString(h).TrimStart('﻿', ' ', '\r', '\n', '\t');
            if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase))
            {
                return new("svg", "SVG / XML");
            }
        }

        return new(null, LocalizedText.Of("Detect_Unknown"));
    }

    /// <summary>
    /// Indica se il contenuto reale è incompatibile con quello atteso dall'estensione.
    /// I RAW basati su TIFF e i formati senza firma (es. TGA) non sono considerati incoerenti.
    /// </summary>
    public static bool IsMismatch(string? extensionFormatId, string? detectedFormatId)
    {
        if (extensionFormatId == null || detectedFormatId == null)
        {
            return false;
        }
        if (string.Equals(extensionFormatId, detectedFormatId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (extensionFormatId == "raw" && detectedFormatId is "tiff" or "raw")
        {
            return false;
        }
        return true;
    }
}
