using System.Buffers.Binary;
using ImageMagick;

namespace ImageToImageConverter.Core.IO;

/// <summary>
/// Magick.NET 15.1.2 ignora il profilo EXIF quando scrive un file TIFF: aggiunge i tag metadati
/// di IFD0, ExifIFD e GPSIFD in coda al TIFF generato, lasciando intatti pixel e offset originali.
/// </summary>
internal static class TiffExifWriter
{
    private const int MaxIfdEntries = 512;
    private const int MaxTagBytes = 64 * 1024;
    private const ushort TagExifIfd = 0x8769;
    private const ushort TagGpsIfd = 0x8825;
    private const ushort TagMakerNote = 0x927C;
    private const ushort TagInteropIfd = 0xA005;

    private static ReadOnlySpan<byte> ExifPrefix => "Exif\0\0"u8;

    private readonly record struct OrigEntry(ushort Tag, ushort Type, uint Count, uint RawValueField);

    private readonly record struct MetaEntry(ushort Tag, ushort Type, uint Count, byte[] Data);

    /// <summary>
    /// Incorpora <paramref name="exif"/> (normalizzato su orientamento e dimensioni finali) nel buffer TIFF.
    /// Restituisce <paramref name="tiffBytes"/> invariato se il profilo è assente o il contenitore non è TIFF classico.
    /// </summary>
    public static byte[] InjectExif(byte[] tiffBytes, IExifProfile? exif, uint width, uint height)
    {
        byte[]? normalized = LibHeifEncoder.NormalizeExif(exif, width, height);
        if (normalized is not { Length: > 0 })
        {
            return tiffBytes;
        }

        ReadOnlySpan<byte> exifSpan = normalized;
        if (exifSpan.StartsWith(ExifPrefix))
        {
            exifSpan = exifSpan[ExifPrefix.Length..];
        }

        if (!TryGetEndianness(exifSpan, out bool exifLE))
        {
            return tiffBytes;
        }

        if (!TryGetEndianness(tiffBytes, out bool tiffLE))
        {
            return tiffBytes;
        }

        if (!TryReadOriginalIfd0(tiffBytes, tiffLE, out List<OrigEntry> origIfd0, out uint origNextIfdOffset))
        {
            return tiffBytes;
        }

        ParseExifSource(exifSpan, exifLE, tiffLE, out var ifd0Meta, out var exifEntries, out var gpsEntries);
        if (ifd0Meta.Count == 0 && exifEntries.Count == 0 && gpsEntries.Count == 0)
        {
            return tiffBytes;
        }

        using var ms = new MemoryStream(tiffBytes.Length + 1024);
        ms.Write(tiffBytes, 0, tiffBytes.Length);

        uint exifIfdOffset = exifEntries.Count > 0 ? WriteNewIfd(ms, exifEntries, nextIfd: 0, tiffLE) : 0;
        uint gpsIfdOffset = gpsEntries.Count > 0 ? WriteNewIfd(ms, gpsEntries, nextIfd: 0, tiffLE) : 0;

        var replacedTags = new HashSet<ushort> { TagExifIfd, TagGpsIfd };
        foreach (var tag in ifd0Meta.Keys)
        {
            replacedTags.Add(tag);
        }

        var mergedEntries = new List<(ushort Tag, ushort Type, uint Count, uint? ExistingRaw, byte[]? NewData)>(
            origIfd0.Count + ifd0Meta.Count + 2);

        foreach (var entry in origIfd0)
        {
            if (!replacedTags.Contains(entry.Tag))
            {
                mergedEntries.Add((entry.Tag, entry.Type, entry.Count, entry.RawValueField, null));
            }
        }

        foreach (var meta in ifd0Meta.Values)
        {
            mergedEntries.Add((meta.Tag, meta.Type, meta.Count, null, meta.Data));
        }

        if (exifIfdOffset != 0)
        {
            mergedEntries.Add((TagExifIfd, 4, 1, exifIfdOffset, null));
        }
        if (gpsIfdOffset != 0)
        {
            mergedEntries.Add((TagGpsIfd, 4, 1, gpsIfdOffset, null));
        }

        mergedEntries.Sort((a, b) => a.Tag.CompareTo(b.Tag));

        AlignEven(ms);
        long newIfd0Pos = ms.Position;
        long outOfLineBase = newIfd0Pos + 2L + mergedEntries.Count * 12L + 4L;
        if (outOfLineBase > uint.MaxValue)
        {
            return tiffBytes;
        }

        using var outOfLine = new MemoryStream();
        WriteU16(ms, (ushort)mergedEntries.Count, tiffLE);
        foreach (var entry in mergedEntries)
        {
            WriteU16(ms, entry.Tag, tiffLE);
            WriteU16(ms, entry.Type, tiffLE);
            WriteU32(ms, entry.Count, tiffLE);

            if (entry.NewData == null)
            {
                WriteU32(ms, entry.ExistingRaw!.Value, tiffLE);
            }
            else if (entry.NewData.Length <= 4)
            {
                ms.Write(entry.NewData, 0, entry.NewData.Length);
                for (int p = entry.NewData.Length; p < 4; p++)
                {
                    ms.WriteByte(0);
                }
            }
            else
            {
                AlignEven(outOfLine);
                long absOffset = outOfLineBase + outOfLine.Position;
                if (absOffset + entry.NewData.Length > uint.MaxValue)
                {
                    return tiffBytes;
                }
                WriteU32(ms, (uint)absOffset, tiffLE);
                outOfLine.Write(entry.NewData, 0, entry.NewData.Length);
            }
        }

        WriteU32(ms, origNextIfdOffset, tiffLE);
        if (outOfLine.Length > 0)
        {
            outOfLine.Position = 0;
            outOfLine.CopyTo(ms);
        }

        if (ms.Length > int.MaxValue || newIfd0Pos > uint.MaxValue)
        {
            return tiffBytes;
        }

        byte[] result = ms.ToArray();
        WriteU32(result.AsSpan(4, 4), (uint)newIfd0Pos, tiffLE);
        return result;
    }

    private static bool TryReadOriginalIfd0(
        ReadOnlySpan<byte> tiff, bool littleEndian, out List<OrigEntry> entries, out uint nextIfdOffset)
    {
        entries = [];
        nextIfdOffset = 0;
        if (tiff.Length < 8)
        {
            return false;
        }

        uint ifd0Offset = ReadU32(tiff.Slice(4, 4), littleEndian);
        if (ifd0Offset < 8 || ifd0Offset + 2L > tiff.Length)
        {
            return false;
        }

        ushort count = ReadU16(tiff.Slice((int)ifd0Offset, 2), littleEndian);
        long tableEnd = ifd0Offset + 2L + count * 12L;
        if (count > MaxIfdEntries || tableEnd + 4L > tiff.Length)
        {
            return false;
        }

        entries = new List<OrigEntry>(count);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> e = tiff.Slice((int)ifd0Offset + 2 + i * 12, 12);
            entries.Add(new OrigEntry(
                ReadU16(e[..2], littleEndian),
                ReadU16(e.Slice(2, 2), littleEndian),
                ReadU32(e.Slice(4, 4), littleEndian),
                ReadU32(e.Slice(8, 4), littleEndian)));
        }

        nextIfdOffset = ReadU32(tiff.Slice((int)tableEnd, 4), littleEndian);
        return true;
    }

    private static void ParseExifSource(
        ReadOnlySpan<byte> exifTiff,
        bool exifLE,
        bool tiffLE,
        out Dictionary<ushort, MetaEntry> ifd0Meta,
        out Dictionary<ushort, MetaEntry> exifEntries,
        out Dictionary<ushort, MetaEntry> gpsEntries)
    {
        ifd0Meta = [];
        exifEntries = [];
        gpsEntries = [];

        if (exifTiff.Length < 8)
        {
            return;
        }

        uint ifd0Offset = ReadU32(exifTiff.Slice(4, 4), exifLE);
        uint exifSubOffset = 0;
        uint gpsSubOffset = 0;

        ReadMetaIfd(exifTiff, ifd0Offset, exifLE, tiffLE, isIfd0: true, ifd0Meta, ref exifSubOffset, ref gpsSubOffset);

        if (exifSubOffset != 0)
        {
            uint unused1 = 0, unused2 = 0;
            ReadMetaIfd(exifTiff, exifSubOffset, exifLE, tiffLE, isIfd0: false, exifEntries, ref unused1, ref unused2);
            exifEntries.Remove(TagMakerNote);
            exifEntries.Remove(TagInteropIfd);
        }

        if (gpsSubOffset != 0)
        {
            uint unused1 = 0, unused2 = 0;
            ReadMetaIfd(exifTiff, gpsSubOffset, exifLE, tiffLE, isIfd0: false, gpsEntries, ref unused1, ref unused2);
        }
    }

    private static void ReadMetaIfd(
        ReadOnlySpan<byte> tiff,
        uint ifdOffset,
        bool srcLE,
        bool dstLE,
        bool isIfd0,
        Dictionary<ushort, MetaEntry> target,
        ref uint exifSubOffset,
        ref uint gpsSubOffset)
    {
        if (ifdOffset < 8 || ifdOffset + 2L > tiff.Length)
        {
            return;
        }

        ushort count = ReadU16(tiff.Slice((int)ifdOffset, 2), srcLE);
        long tableEnd = ifdOffset + 2L + count * 12L;
        if (count == 0 || count > MaxIfdEntries || tableEnd > tiff.Length)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = tiff.Slice((int)ifdOffset + 2 + i * 12, 12);
            ushort tag = ReadU16(entry[..2], srcLE);
            ushort type = ReadU16(entry.Slice(2, 2), srcLE);
            uint elemCount = ReadU32(entry.Slice(4, 4), srcLE);

            if (isIfd0 && (tag == TagExifIfd || tag == TagGpsIfd))
            {
                if (elemCount == 1 && type is 4 or 13)
                {
                    uint ptr = ReadU32(entry.Slice(8, 4), srcLE);
                    if (tag == TagExifIfd)
                    {
                        exifSubOffset = ptr;
                    }
                    else
                    {
                        gpsSubOffset = ptr;
                    }
                }
                continue;
            }

            if (isIfd0 && !IsSafeIfd0MetadataTag(tag))
            {
                continue;
            }

            int elemSize = GetTypeSize(type);
            long totalBytes = (long)elemCount * elemSize;
            if (elemCount == 0 || elemSize == 0 || totalBytes <= 0 || totalBytes > MaxTagBytes)
            {
                continue;
            }

            byte[] data;
            if (totalBytes <= 4)
            {
                data = entry.Slice(8, (int)totalBytes).ToArray();
            }
            else
            {
                uint relOffset = ReadU32(entry.Slice(8, 4), srcLE);
                if (relOffset + totalBytes > tiff.Length)
                {
                    continue;
                }
                data = tiff.Slice((int)relOffset, (int)totalBytes).ToArray();
            }

            if (srcLE != dstLE)
            {
                SwapEndianness(data, type);
            }

            target[tag] = new MetaEntry(tag, type, elemCount, data);
        }
    }

    private static uint WriteNewIfd(MemoryStream ms, Dictionary<ushort, MetaEntry> entries, uint nextIfd, bool littleEndian)
    {
        var sorted = new List<MetaEntry>(entries.Values);
        sorted.Sort((a, b) => a.Tag.CompareTo(b.Tag));

        AlignEven(ms);
        long ifdPos = ms.Position;
        long outOfLineBase = ifdPos + 2L + sorted.Count * 12L + 4L;
        if (outOfLineBase > uint.MaxValue)
        {
            return 0;
        }

        using var outOfLine = new MemoryStream();
        WriteU16(ms, (ushort)sorted.Count, littleEndian);
        foreach (var entry in sorted)
        {
            WriteU16(ms, entry.Tag, littleEndian);
            WriteU16(ms, entry.Type, littleEndian);
            WriteU32(ms, entry.Count, littleEndian);

            if (entry.Data.Length <= 4)
            {
                ms.Write(entry.Data, 0, entry.Data.Length);
                for (int p = entry.Data.Length; p < 4; p++)
                {
                    ms.WriteByte(0);
                }
            }
            else
            {
                AlignEven(outOfLine);
                long absOffset = outOfLineBase + outOfLine.Position;
                if (absOffset + entry.Data.Length > uint.MaxValue)
                {
                    return 0;
                }
                WriteU32(ms, (uint)absOffset, littleEndian);
                outOfLine.Write(entry.Data, 0, entry.Data.Length);
            }
        }

        WriteU32(ms, nextIfd, littleEndian);
        if (outOfLine.Length > 0)
        {
            outOfLine.Position = 0;
            outOfLine.CopyTo(ms);
        }

        return (uint)ifdPos;
    }

    // Copia solo i tag descrittivi in IFD0, mai tag strutturali o di orientamento/dimensione.
    private static bool IsSafeIfd0MetadataTag(ushort tag) =>
        tag is 0x010E or 0x010F or 0x0110 or 0x0131 or 0x0132 or 0x013B or 0x013C or 0x8298;

    private static bool TryGetEndianness(ReadOnlySpan<byte> header, out bool littleEndian)
    {
        if (header.Length >= 8)
        {
            if (header[..4].SequenceEqual("II*\0"u8))
            {
                littleEndian = true;
                return true;
            }
            if (header[..4].SequenceEqual("MM\0*"u8))
            {
                littleEndian = false;
                return true;
            }
        }
        littleEndian = true;
        return false;
    }

    private static int GetTypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    private static void SwapEndianness(byte[] data, ushort type)
    {
        switch (type)
        {
            case 3 or 8: // SHORT, SSHORT
                for (int i = 0; i + 2 <= data.Length; i += 2)
                {
                    (data[i], data[i + 1]) = (data[i + 1], data[i]);
                }
                break;

            case 4 or 9 or 11 or 13 or 5 or 10: // LONG/SLONG/FLOAT/IFD, RATIONAL/SRATIONAL (due word da 4 byte)
                for (int i = 0; i + 4 <= data.Length; i += 4)
                {
                    Array.Reverse(data, i, 4);
                }
                break;

            case 12: // DOUBLE
                for (int i = 0; i + 8 <= data.Length; i += 8)
                {
                    Array.Reverse(data, i, 8);
                }
                break;
        }
    }

    private static void AlignEven(MemoryStream ms)
    {
        if ((ms.Position & 1L) != 0)
        {
            ms.WriteByte(0);
        }
    }

    private static ushort ReadU16(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);

    private static uint ReadU32(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);

    private static void WriteU16(Stream stream, ushort value, bool littleEndian)
    {
        Span<byte> b = stackalloc byte[2];
        if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(b, value);
        else BinaryPrimitives.WriteUInt16BigEndian(b, value);
        stream.Write(b);
    }

    private static void WriteU32(Stream stream, uint value, bool littleEndian)
    {
        Span<byte> b = stackalloc byte[4];
        if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        else BinaryPrimitives.WriteUInt32BigEndian(b, value);
        stream.Write(b);
    }

    private static void WriteU32(Span<byte> span, uint value, bool littleEndian)
    {
        if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        else BinaryPrimitives.WriteUInt32BigEndian(span, value);
    }
}
