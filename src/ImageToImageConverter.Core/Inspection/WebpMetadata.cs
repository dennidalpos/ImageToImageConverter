using System.Buffers.Binary;
using ImageMagick;

namespace ImageToImageConverter.Core.Inspection;

/// <summary>
/// <c>Ping</c> di Magick.NET non restituisce il profilo EXIF per i WebP: legge direttamente il chunk RIFF <c>"EXIF"</c>.
/// </summary>
internal static class WebpMetadata
{
    private const int MaxExifChunkBytes = 16 * 1024 * 1024;
    private const int RiffHeaderSize = 12;
    private const int ChunkHeaderSize = 8;
    private const int MinTiffHeaderSize = 8;

    private static ReadOnlySpan<byte> RiffMagic => "RIFF"u8;
    private static ReadOnlySpan<byte> WebpMagic => "WEBP"u8;
    private static ReadOnlySpan<byte> ExifFourCc => "EXIF"u8;
    private static ReadOnlySpan<byte> ExifPrefix => "Exif\0\0"u8;
    private static ReadOnlySpan<byte> TiffLittleEndian => "II*\0"u8;
    private static ReadOnlySpan<byte> TiffBigEndian => "MM\0*"u8;

    /// <summary>
    /// Estrae il profilo EXIF dal chunk RIFF <c>"EXIF"</c> di un file WebP (statico o animato).
    /// Restituisce <see langword="null"/> se il chunk è assente, non valido o il file non è leggibile.
    /// </summary>
    public static IExifProfile? ReadExifProfile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            long fileLength = fs.Length;
            if (fileLength < RiffHeaderSize)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[RiffHeaderSize];
            if (fs.ReadAtLeast(header, RiffHeaderSize, throwOnEndOfStream: false) < RiffHeaderSize)
            {
                return null;
            }
            if (!header[..4].SequenceEqual(RiffMagic) || !header.Slice(8, 4).SequenceEqual(WebpMagic))
            {
                return null;
            }

            uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(4, 4));
            if (riffSize < 4)
            {
                return null;
            }

            long containerEnd = Math.Min(fileLength, 8L + riffSize);
            long pos = RiffHeaderSize;
            Span<byte> chunkHeader = stackalloc byte[ChunkHeaderSize];

            while (pos + ChunkHeaderSize <= containerEnd)
            {
                if (fs.ReadAtLeast(chunkHeader, ChunkHeaderSize, throwOnEndOfStream: false) < ChunkHeaderSize)
                {
                    return null;
                }

                long payloadStart = pos + ChunkHeaderSize;
                long payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4, 4));
                long remaining = containerEnd - payloadStart;
                if (payloadSize > remaining)
                {
                    return null;
                }

                if (chunkHeader[..4].SequenceEqual(ExifFourCc))
                {
                    if (payloadSize == 0 || payloadSize > MaxExifChunkBytes)
                    {
                        return null;
                    }

                    byte[] raw = new byte[(int)payloadSize];
                    if (fs.ReadAtLeast(raw, raw.Length, throwOnEndOfStream: false) < raw.Length)
                    {
                        return null;
                    }
                    return CreateExifProfile(raw);
                }

                // Ogni chunk RIFF di lunghezza dispari è seguito da un byte di padding.
                long paddedSize = payloadSize + (payloadSize & 1L);
                if (paddedSize > remaining)
                {
                    return null;
                }

                pos = payloadStart + paddedSize;
                fs.Seek(pos, SeekOrigin.Begin);
            }
        }
        catch
        {
            // File assente, inaccessibile o corrotto: nessun blocco dell'analisi.
        }

        return null;
    }

    private static IExifProfile? CreateExifProfile(byte[] raw)
    {
        byte[] data;
        if (raw.AsSpan().StartsWith(ExifPrefix))
        {
            if (raw.Length < ExifPrefix.Length + MinTiffHeaderSize || !HasTiffHeader(raw.AsSpan(ExifPrefix.Length)))
            {
                return null;
            }
            data = raw;
        }
        else if (HasTiffHeader(raw))
        {
            // Magick.NET 15.1.2 richiede il prefisso "Exif\0\0" in ExifProfile(byte[]),
            // mentre lo standard WebP memorizza byte TIFF grezzi nel chunk "EXIF".
            data = new byte[ExifPrefix.Length + raw.Length];
            ExifPrefix.CopyTo(data);
            raw.CopyTo(data.AsSpan(ExifPrefix.Length));
        }
        else
        {
            return null;
        }

        var profile = new ExifProfile(data);
        return profile.Values.Count > 0 ? profile : null;
    }

    private static bool HasTiffHeader(ReadOnlySpan<byte> data)
    {
        return data.Length >= MinTiffHeaderSize
            && (data[..4].SequenceEqual(TiffLittleEndian) || data[..4].SequenceEqual(TiffBigEndian));
    }
}
