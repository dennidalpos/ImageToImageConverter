using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using ImageMagick;

namespace ImageToImageConverter.Core.Inspection;

/// <summary>
/// Il decoder RAW non restituisce un profilo EXIF: legge i tag metadata direttamente dai
/// contenitori TIFF-based (DNG, NEF, ARW, CR2, ORF, RW2, PEF, SRW...), Canon CR3 (CMT1/CMT2/CMT4)
/// o dal JPEG APP1 incorporato in Fujifilm RAF e Panasonic RW2,
/// usando gli attributi "dng:*" del decoder come fallback per marca, modello e data.
/// </summary>
internal static class RawMetadata
{
    private const string ExifDateFormat = "yyyy:MM:dd HH:mm:ss";
    private const int MaxIfdEntries = 512;
    private const int MaxTagBytes = 64 * 1024;
    private const int MaxIsoBoxes = 256;
    private const int MaxFtypInspectBytes = 256;
    private const int MaxJpegSegments = 64;

    private static ReadOnlySpan<byte> RafMagic => "FUJIFILMCCD-RAW"u8;
    private static ReadOnlySpan<byte> ExifPrefix => "Exif\0\0"u8;

    // UUID del contenitore metadati Canon nei file CR3 (85c0b687-820f-11e0-8111-f4ce462b6a48).
    private static ReadOnlySpan<byte> CanonMetaUuid =>
    [
        0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0,
        0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48,
    ];

    private enum IfdKind
    {
        Ifd0,
        Exif,
        Gps,
    }

    /// <summary>Ricostruisce un profilo EXIF completo con fotocamera, data, parametri di scatto e GPS, se l'immagine non ne ha uno.</summary>
    public static void AddExif(IMagickImage<ushort> image, string path)
    {
        if (image.GetExifProfile() != null)
        {
            return;
        }

        var exif = ReadExifFromFile(path) ?? new ExifProfile();

        string? make = image.GetAttribute("dng:make");
        string? model = image.GetAttribute("dng:camera.model.name");
        string? taken = null;
        // L'ora della fotocamera (senza fuso) viene letta come locale ed esposta in UTC: va riportata in locale.
        if (DateTimeOffset.TryParse(image.GetAttribute("dng:create.date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
            && created.ToUnixTimeSeconds() > 0)
        {
            taken = created.LocalDateTime.ToString(ExifDateFormat, CultureInfo.InvariantCulture);
        }

        if (exif.GetValue(ExifTag.Make) == null && !string.IsNullOrWhiteSpace(make))
        {
            exif.SetValue(ExifTag.Make, make);
        }
        if (exif.GetValue(ExifTag.Model) == null && !string.IsNullOrWhiteSpace(model))
        {
            exif.SetValue(ExifTag.Model, model);
        }

        string? existingOriginal = exif.GetValue(ExifTag.DateTimeOriginal)?.Value;
        string? existingDateTime = exif.GetValue(ExifTag.DateTime)?.Value;
        string? resolvedOriginal = !string.IsNullOrWhiteSpace(existingOriginal)
            ? existingOriginal
            : !string.IsNullOrWhiteSpace(existingDateTime) ? existingDateTime : taken;
        string? resolvedDateTime = !string.IsNullOrWhiteSpace(existingDateTime)
            ? existingDateTime
            : !string.IsNullOrWhiteSpace(existingOriginal) ? existingOriginal : taken;

        if (exif.GetValue(ExifTag.DateTimeOriginal) == null && !string.IsNullOrWhiteSpace(resolvedOriginal))
        {
            exif.SetValue(ExifTag.DateTimeOriginal, resolvedOriginal);
        }
        if (exif.GetValue(ExifTag.DateTime) == null && !string.IsNullOrWhiteSpace(resolvedDateTime))
        {
            exif.SetValue(ExifTag.DateTime, resolvedDateTime);
        }

        if (exif.Values.Count > 0)
        {
            image.SetProfile(exif);
        }
    }

    /// <summary>Estrae i tag EXIF (IFD0, ExifIFD, GPSIFD) da file RAW basati su TIFF o da contenitori Canon CR3.</summary>
    internal static ExifProfile? ReadExifFromFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long fileLength = fs.Length;
            if (fileLength < 8)
            {
                return null;
            }

            Span<byte> header = stackalloc byte[16];
            int read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read < 8)
            {
                return null;
            }

            var exif = new ExifProfile();
            var visited = new HashSet<long>();

            if (TryDetectTiffHeader(header[..8], out _))
            {
                ParseTiff(fs, 0, fileLength, exif, IfdKind.Ifd0, followSubIfds: true, visited);
            }
            else if (read >= 15 && header[..15].SequenceEqual(RafMagic))
            {
                ParseRaf(fs, fileLength, exif, visited);
            }
            else if (read >= 12 && IsCr3Container(fs, fileLength, header[..12]))
            {
                ParseCr3(fs, fileLength, exif, visited);
            }
            else
            {
                return null;
            }

            return exif.Values.Count > 0 ? exif : null;
        }
        catch
        {
            // File assente, inaccessibile o malformato: nessun blocco dell'analisi o della conversione.
            return null;
        }
    }

    private static bool TryDetectTiffHeader(ReadOnlySpan<byte> header, out bool littleEndian)
    {
        if (header.Length >= 4)
        {
            if ((header[0] == 'I' && header[1] == 'I' && header[2] == 42 && header[3] == 0) ||
                (header[0] == 'I' && header[1] == 'I' && header[2] == 'R' && (header[3] == 'O' || header[3] == 'S')) ||
                (header[0] == 'I' && header[1] == 'I' && header[2] == 'U' && header[3] == 0))
            {
                littleEndian = true;
                return true;
            }
            if (header[0] == 'M' && header[1] == 'M' && header[2] == 0 && header[3] == 42)
            {
                littleEndian = false;
                return true;
            }
        }
        littleEndian = true;
        return false;
    }

    private static bool IsCr3Container(FileStream fs, long fileLength, ReadOnlySpan<byte> header)
    {
        if (!header.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            return false;
        }
        if (header.Slice(8, 4).SequenceEqual("crx "u8))
        {
            return true;
        }

        uint ftypSize = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
        if (ftypSize < 16)
        {
            return false;
        }

        long ftypEnd = Math.Min(fileLength, ftypSize);
        long compatLen = Math.Min(ftypEnd - 16, MaxFtypInspectBytes);
        if (compatLen < 4)
        {
            return false;
        }

        fs.Seek(16, SeekOrigin.Begin);
        Span<byte> compat = stackalloc byte[(int)compatLen];
        int read = fs.ReadAtLeast(compat, compat.Length, throwOnEndOfStream: false);
        for (int i = 0; i + 4 <= read; i += 4)
        {
            if (compat.Slice(i, 4).SequenceEqual("crx "u8))
            {
                return true;
            }
        }
        return false;
    }

    private static void ParseCr3(FileStream fs, long fileLength, ExifProfile exif, HashSet<long> visited)
    {
        Span<byte> boxType = stackalloc byte[4];
        long pos = 0;
        for (int i = 0; i < MaxIsoBoxes && pos < fileLength; i++)
        {
            if (!TryReadIsoBox(fs, pos, fileLength, boxType, out long payloadStart, out long boxEnd))
            {
                return;
            }

            if (boxType.SequenceEqual("moov"u8))
            {
                ParseCr3Moov(fs, payloadStart, boxEnd, exif, visited);
                return;
            }

            pos = boxEnd;
        }
    }

    private static void ParseCr3Moov(FileStream fs, long start, long end, ExifProfile exif, HashSet<long> visited)
    {
        Span<byte> boxType = stackalloc byte[4];
        Span<byte> uuid = stackalloc byte[16];
        long pos = start;
        for (int i = 0; i < MaxIsoBoxes && pos < end; i++)
        {
            if (!TryReadIsoBox(fs, pos, end, boxType, out long payloadStart, out long boxEnd))
            {
                return;
            }

            if (boxType.SequenceEqual("uuid"u8) && boxEnd - payloadStart >= 16)
            {
                fs.Seek(payloadStart, SeekOrigin.Begin);
                if (fs.ReadAtLeast(uuid, uuid.Length, throwOnEndOfStream: false) == uuid.Length
                    && uuid.SequenceEqual(CanonMetaUuid))
                {
                    ParseCr3CanonMeta(fs, payloadStart + 16, boxEnd, exif, visited);
                }
            }

            pos = boxEnd;
        }
    }

    private static void ParseCr3CanonMeta(FileStream fs, long start, long end, ExifProfile exif, HashSet<long> visited)
    {
        Span<byte> boxType = stackalloc byte[4];
        long pos = start;
        for (int i = 0; i < MaxIsoBoxes && pos < end; i++)
        {
            if (!TryReadIsoBox(fs, pos, end, boxType, out long payloadStart, out long boxEnd))
            {
                return;
            }

            if (boxType.SequenceEqual("CMT1"u8))
            {
                ParseTiff(fs, payloadStart, boxEnd, exif, IfdKind.Ifd0, followSubIfds: true, visited);
            }
            else if (boxType.SequenceEqual("CMT2"u8))
            {
                ParseTiff(fs, payloadStart, boxEnd, exif, IfdKind.Exif, followSubIfds: false, visited);
            }
            else if (boxType.SequenceEqual("CMT4"u8))
            {
                ParseTiff(fs, payloadStart, boxEnd, exif, IfdKind.Gps, followSubIfds: false, visited);
            }

            pos = boxEnd;
        }
    }

    private static bool TryReadIsoBox(
        FileStream fs, long pos, long containerEnd, Span<byte> boxType, out long payloadStart, out long boxEnd)
    {
        payloadStart = 0;
        boxEnd = 0;
        if (pos < 0 || pos + 8 > containerEnd)
        {
            return false;
        }

        fs.Seek(pos, SeekOrigin.Begin);
        Span<byte> hdr = stackalloc byte[8];
        if (fs.ReadAtLeast(hdr, hdr.Length, throwOnEndOfStream: false) < hdr.Length)
        {
            return false;
        }

        uint size32 = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
        hdr.Slice(4, 4).CopyTo(boxType);

        if (size32 == 0)
        {
            payloadStart = pos + 8;
            boxEnd = containerEnd;
        }
        else if (size32 == 1)
        {
            if (pos + 16 > containerEnd)
            {
                return false;
            }
            Span<byte> ext = stackalloc byte[8];
            if (fs.ReadAtLeast(ext, ext.Length, throwOnEndOfStream: false) < ext.Length)
            {
                return false;
            }
            ulong size64 = BinaryPrimitives.ReadUInt64BigEndian(ext);
            if (size64 < 16 || size64 > (ulong)(containerEnd - pos))
            {
                return false;
            }
            payloadStart = pos + 16;
            boxEnd = pos + (long)size64;
        }
        else
        {
            if (size32 < 8 || size32 > containerEnd - pos)
            {
                return false;
            }
            payloadStart = pos + 8;
            boxEnd = pos + size32;
        }

        return boxEnd > pos && boxEnd <= containerEnd && payloadStart <= boxEnd;
    }

    private static void ParseTiff(
        FileStream fs, long baseOffset, long containerEnd, ExifProfile exif,
        IfdKind rootKind, bool followSubIfds, HashSet<long> visited)
    {
        if (baseOffset < 0 || baseOffset + 8 > containerEnd)
        {
            return;
        }

        fs.Seek(baseOffset, SeekOrigin.Begin);
        Span<byte> header = stackalloc byte[8];
        if (fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
        {
            return;
        }
        if (!TryDetectTiffHeader(header, out bool littleEndian))
        {
            return;
        }

        uint ifd0RelOffset = ReadUInt32(header.Slice(4, 4), littleEndian);
        long ifd0Offset = baseOffset + ifd0RelOffset;
        bool isPanasonicRaw = header[0] == 'I' && header[1] == 'I' && header[2] == 'U' && header[3] == 0;
        ParseIfd(fs, baseOffset, containerEnd, ifd0Offset, littleEndian, rootKind, followSubIfds, isPanasonicRaw, exif, visited);
    }

    private static void ParseRaf(FileStream fs, long fileLength, ExifProfile exif, HashSet<long> visited)
    {
        if (fileLength < 92)
        {
            return;
        }
        fs.Seek(84, SeekOrigin.Begin);
        Span<byte> ptr = stackalloc byte[8];
        if (fs.ReadAtLeast(ptr, ptr.Length, throwOnEndOfStream: false) < ptr.Length)
        {
            return;
        }
        uint jpgOffset = BinaryPrimitives.ReadUInt32BigEndian(ptr[..4]);
        uint jpgLength = BinaryPrimitives.ReadUInt32BigEndian(ptr.Slice(4, 4));
        long jpgEnd = (long)jpgOffset + jpgLength;
        if (jpgOffset >= 92 && jpgLength >= 4 && jpgEnd <= fileLength)
        {
            ParseJpegApp1Exif(fs, jpgOffset, jpgEnd, exif, visited);
        }
    }

    private static void ParseJpegApp1Exif(
        FileStream fs, long jpegStart, long jpegEnd, ExifProfile exif, HashSet<long> visited)
    {
        if (jpegStart < 0 || jpegStart + 4 > jpegEnd)
        {
            return;
        }

        fs.Seek(jpegStart, SeekOrigin.Begin);
        Span<byte> soi = stackalloc byte[2];
        if (fs.ReadAtLeast(soi, 2, throwOnEndOfStream: false) < 2 || soi[0] != 0xFF || soi[1] != 0xD8)
        {
            return;
        }

        long pos = jpegStart + 2;
        Span<byte> b = stackalloc byte[2];
        Span<byte> prefix = stackalloc byte[6];
        for (int i = 0; i < MaxJpegSegments && pos + 2 <= jpegEnd; i++)
        {
            fs.Seek(pos, SeekOrigin.Begin);
            if (fs.ReadAtLeast(b[..1], 1, throwOnEndOfStream: false) < 1 || b[0] != 0xFF)
            {
                return;
            }
            // Salta eventuali byte di riempimento 0xFF.
            byte marker;
            do
            {
                pos++;
                if (pos >= jpegEnd)
                {
                    return;
                }
                if (fs.ReadAtLeast(b[..1], 1, throwOnEndOfStream: false) < 1)
                {
                    return;
                }
                marker = b[0];
            } while (marker == 0xFF);
            pos++;

            // Fine degli header prima dello stream immagine (SOS o EOI).
            if (marker is 0xDA or 0xD9 or 0x00)
            {
                return;
            }
            // Marker standalone senza campo lunghezza (RST0..RST7, TEM).
            if (marker is >= 0xD0 and <= 0xD7 or 0x01)
            {
                continue;
            }

            if (pos + 2 > jpegEnd || fs.ReadAtLeast(b, 2, throwOnEndOfStream: false) < 2)
            {
                return;
            }
            ushort segLen = BinaryPrimitives.ReadUInt16BigEndian(b);
            if (segLen < 2)
            {
                return;
            }
            long segDataStart = pos + 2;
            long segEnd = pos + segLen;
            if (segEnd > jpegEnd)
            {
                return;
            }

            if (marker == 0xE1 && segEnd - segDataStart >= ExifPrefix.Length + 8)
            {
                if (fs.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false) == prefix.Length
                    && prefix.SequenceEqual(ExifPrefix))
                {
                    ParseTiff(fs, segDataStart + ExifPrefix.Length, segEnd, exif, IfdKind.Ifd0, followSubIfds: true, visited);
                    return;
                }
            }

            pos = segEnd;
        }
    }

    private static void ParseIfd(
        FileStream fs, long baseOffset, long containerEnd, long ifdOffset, bool littleEndian,
        IfdKind kind, bool followSubIfds, bool isPanasonicRaw, ExifProfile exif, HashSet<long> visited)
    {
        if (ifdOffset < baseOffset || ifdOffset + 2 > containerEnd || !visited.Add(ifdOffset))
        {
            return;
        }

        fs.Seek(ifdOffset, SeekOrigin.Begin);
        Span<byte> countBuf = stackalloc byte[2];
        if (fs.ReadAtLeast(countBuf, 2, throwOnEndOfStream: false) < 2)
        {
            return;
        }

        int entryCount = ReadUInt16(countBuf, littleEndian);
        if (entryCount <= 0 || entryCount > MaxIfdEntries)
        {
            return;
        }

        long tableBytes = (long)entryCount * 12;
        long entriesStart = ifdOffset + 2;
        if (entriesStart + tableBytes > containerEnd)
        {
            return;
        }

        byte[] entries = new byte[(int)tableBytes];
        if (fs.ReadAtLeast(entries, entries.Length, throwOnEndOfStream: false) < entries.Length)
        {
            return;
        }

        long? exifSubOffset = null;
        long? gpsSubOffset = null;
        long? jpgFromRawOffset = null;
        uint jpgFromRawLen = 0;

        for (int i = 0; i < entryCount; i++)
        {
            ReadOnlySpan<byte> entry = entries.AsSpan(i * 12, 12);
            ushort tag = ReadUInt16(entry[..2], littleEndian);
            ushort type = ReadUInt16(entry.Slice(2, 2), littleEndian);
            uint count = ReadUInt32(entry.Slice(4, 4), littleEndian);

            if (kind == IfdKind.Ifd0 && followSubIfds && isPanasonicRaw && tag == 0x002E)
            {
                if (type is 1 or 7 && count >= 4)
                {
                    long subOffset = baseOffset + ReadUInt32(entry.Slice(8, 4), littleEndian);
                    if (subOffset >= baseOffset && subOffset + count <= containerEnd)
                    {
                        jpgFromRawOffset = subOffset;
                        jpgFromRawLen = count;
                    }
                }
                continue;
            }

            if (kind == IfdKind.Ifd0 && followSubIfds && (tag == 0x8769 || tag == 0x8825))
            {
                if (count == 1 && type is 4 or 13)
                {
                    long subOffset = baseOffset + ReadUInt32(entry.Slice(8, 4), littleEndian);
                    if (subOffset >= baseOffset && subOffset < containerEnd)
                    {
                        if (tag == 0x8769)
                        {
                            exifSubOffset = subOffset;
                        }
                        else
                        {
                            gpsSubOffset = subOffset;
                        }
                    }
                }
                continue;
            }

            if (!IsAllowlisted(kind, tag))
            {
                continue;
            }

            int elemSize = GetTypeSize(type);
            long totalBytes = (long)count * elemSize;
            if (count == 0 || elemSize == 0 || totalBytes <= 0 || totalBytes > MaxTagBytes)
            {
                continue;
            }

            if (totalBytes <= 4)
            {
                // I valori inline fino a 4 byte in TIFF sono allineati a sinistra nei byte 8..11
                // indipendentemente dall'endianness (cruciale per SHORT in file big-endian).
                ApplyTag(exif, kind, tag, type, count, entry.Slice(8, (int)totalBytes), littleEndian);
            }
            else
            {
                uint relOffset = ReadUInt32(entry.Slice(8, 4), littleEndian);
                long absOffset = baseOffset + relOffset;
                if (absOffset < baseOffset || absOffset + totalBytes > containerEnd)
                {
                    continue;
                }

                byte[] data = new byte[(int)totalBytes];
                fs.Seek(absOffset, SeekOrigin.Begin);
                if (fs.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) < data.Length)
                {
                    continue;
                }

                ApplyTag(exif, kind, tag, type, count, data, littleEndian);
            }
        }

        if (exifSubOffset is { } exifOff)
        {
            ParseIfd(fs, baseOffset, containerEnd, exifOff, littleEndian, IfdKind.Exif, followSubIfds: false, isPanasonicRaw: false, exif, visited);
        }
        if (gpsSubOffset is { } gpsOff)
        {
            ParseIfd(fs, baseOffset, containerEnd, gpsOff, littleEndian, IfdKind.Gps, followSubIfds: false, isPanasonicRaw: false, exif, visited);
        }
        // Nei RAW Panasonic (RW2) alcuni tag come ISOSpeedRatings compaiono solo nel JPEG incorporato (tag 0x002E).
        if (jpgFromRawOffset is { } jfrOff && jpgFromRawLen >= 4)
        {
            var embedded = new ExifProfile();
            ParseJpegApp1Exif(fs, jfrOff, jfrOff + jpgFromRawLen, embedded, visited);
            foreach (var value in embedded.Values)
            {
                if (exif.Values.All(existing => !Equals(existing.Tag, value.Tag)))
                {
                    CopyExifValue(exif, value);
                }
            }
        }
    }

    private static void CopyExifValue(ExifProfile target, IExifValue value)
    {
        switch (value.Tag)
        {
            case ExifTag<string> t when value.GetValue() is string s: target.SetValue(t, s); break;
            case ExifTag<byte> t when value.GetValue() is byte b: target.SetValue(t, b); break;
            case ExifTag<byte[]> t when value.GetValue() is byte[] bs: target.SetValue(t, bs); break;
            case ExifTag<ushort> t when value.GetValue() is ushort u: target.SetValue(t, u); break;
            case ExifTag<ushort[]> t when value.GetValue() is ushort[] us: target.SetValue(t, us); break;
            case ExifTag<uint> t when value.GetValue() is uint ui: target.SetValue(t, ui); break;
            case ExifTag<Rational> t when value.GetValue() is Rational r: target.SetValue(t, r); break;
            case ExifTag<Rational[]> t when value.GetValue() is Rational[] rs: target.SetValue(t, rs); break;
            case ExifTag<SignedRational> t when value.GetValue() is SignedRational sr: target.SetValue(t, sr); break;
        }
    }

    private static bool IsAllowlisted(IfdKind kind, ushort tag) => kind switch
    {
        IfdKind.Ifd0 => tag is 0x010E or 0x010F or 0x0110 or 0x0131 or 0x0132 or 0x013B or 0x8298,
        IfdKind.Exif => tag is
            0x829A or 0x829D or 0x8822 or 0x8827 or 0x8830 or 0x8831 or 0x8832 or 0x8833 or
            0x9003 or 0x9004 or 0x9010 or 0x9011 or 0x9012 or
            0x9201 or 0x9202 or 0x9203 or 0x9204 or 0x9205 or 0x9207 or 0x9208 or 0x9209 or 0x920A or
            0x9290 or 0x9291 or 0x9292 or
            0xA402 or 0xA403 or 0xA404 or 0xA405 or 0xA406 or 0xA407 or 0xA408 or 0xA409 or 0xA40A or
            0xA432 or 0xA433 or 0xA434 or 0xA435,
        IfdKind.Gps => tag is
            0x0000 or 0x0001 or 0x0002 or 0x0003 or 0x0004 or 0x0005 or 0x0006 or 0x0007 or
            0x0008 or 0x0009 or 0x000A or 0x000B or 0x000C or 0x000D or 0x000E or 0x000F or
            0x0010 or 0x0011 or 0x0012 or 0x0013 or 0x0014 or 0x0015 or 0x0016 or 0x0017 or
            0x0018 or 0x0019 or 0x001A or 0x001D or 0x001E,
        _ => false,
    };

    private static void ApplyTag(
        ExifProfile exif, IfdKind kind, ushort tag, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        switch (kind)
        {
            case IfdKind.Ifd0:
                switch (tag)
                {
                    case 0x010E: SetString(exif, ExifTag.ImageDescription, type, data); break;
                    case 0x010F: SetString(exif, ExifTag.Make, type, data); break;
                    case 0x0110: SetString(exif, ExifTag.Model, type, data); break;
                    case 0x0131: SetString(exif, ExifTag.Software, type, data); break;
                    case 0x0132: SetString(exif, ExifTag.DateTime, type, data); break;
                    case 0x013B: SetString(exif, ExifTag.Artist, type, data); break;
                    case 0x8298: SetString(exif, ExifTag.Copyright, type, data); break;
                }
                break;

            case IfdKind.Exif:
                switch (tag)
                {
                    case 0x829A: SetRational(exif, ExifTag.ExposureTime, type, count, data, littleEndian); break;
                    case 0x829D: SetRational(exif, ExifTag.FNumber, type, count, data, littleEndian); break;
                    case 0x8822: SetUInt16(exif, ExifTag.ExposureProgram, type, count, data, littleEndian); break;
                    case 0x8827: SetIsoSpeedRatings(exif, type, count, data, littleEndian); break;
                    case 0x8830: SetUInt16(exif, ExifTag.SensitivityType, type, count, data, littleEndian); break;
                    case 0x8831: SetUInt32(exif, ExifTag.StandardOutputSensitivity, type, count, data, littleEndian); break;
                    case 0x8832: SetUInt32(exif, ExifTag.RecommendedExposureIndex, type, count, data, littleEndian); break;
                    case 0x8833: SetUInt32(exif, ExifTag.ISOSpeed, type, count, data, littleEndian); break;
                    case 0x9003: SetString(exif, ExifTag.DateTimeOriginal, type, data); break;
                    case 0x9004: SetString(exif, ExifTag.DateTimeDigitized, type, data); break;
                    case 0x9010: SetString(exif, ExifTag.OffsetTime, type, data); break;
                    case 0x9011: SetString(exif, ExifTag.OffsetTimeOriginal, type, data); break;
                    case 0x9012: SetString(exif, ExifTag.OffsetTimeDigitized, type, data); break;
                    case 0x9201: SetSignedRational(exif, ExifTag.ShutterSpeedValue, type, count, data, littleEndian); break;
                    case 0x9202: SetRational(exif, ExifTag.ApertureValue, type, count, data, littleEndian); break;
                    case 0x9203: SetSignedRational(exif, ExifTag.BrightnessValue, type, count, data, littleEndian); break;
                    case 0x9204: SetSignedRational(exif, ExifTag.ExposureBiasValue, type, count, data, littleEndian); break;
                    case 0x9205: SetRational(exif, ExifTag.MaxApertureValue, type, count, data, littleEndian); break;
                    case 0x9207: SetUInt16(exif, ExifTag.MeteringMode, type, count, data, littleEndian); break;
                    case 0x9208: SetUInt16(exif, ExifTag.LightSource, type, count, data, littleEndian); break;
                    case 0x9209: SetUInt16(exif, ExifTag.Flash, type, count, data, littleEndian); break;
                    case 0x920A: SetRational(exif, ExifTag.FocalLength, type, count, data, littleEndian); break;
                    case 0x9290: SetString(exif, ExifTag.SubsecTime, type, data); break;
                    case 0x9291: SetString(exif, ExifTag.SubsecTimeOriginal, type, data); break;
                    case 0x9292: SetString(exif, ExifTag.SubsecTimeDigitized, type, data); break;
                    case 0xA402: SetUInt16(exif, ExifTag.ExposureMode, type, count, data, littleEndian); break;
                    case 0xA403: SetUInt16(exif, ExifTag.WhiteBalance, type, count, data, littleEndian); break;
                    case 0xA404: SetRational(exif, ExifTag.DigitalZoomRatio, type, count, data, littleEndian); break;
                    case 0xA405: SetUInt16(exif, ExifTag.FocalLengthIn35mmFilm, type, count, data, littleEndian); break;
                    case 0xA406: SetUInt16(exif, ExifTag.SceneCaptureType, type, count, data, littleEndian); break;
                    case 0xA407: SetUInt16(exif, ExifTag.GainControl, type, count, data, littleEndian); break;
                    case 0xA408: SetUInt16(exif, ExifTag.Contrast, type, count, data, littleEndian); break;
                    case 0xA409: SetUInt16(exif, ExifTag.Saturation, type, count, data, littleEndian); break;
                    case 0xA40A: SetUInt16(exif, ExifTag.Sharpness, type, count, data, littleEndian); break;
                    case 0xA432: SetRationalArray(exif, ExifTag.LensInfo, type, count, data, littleEndian); break;
                    case 0xA433: SetString(exif, ExifTag.LensMake, type, data); break;
                    case 0xA434: SetString(exif, ExifTag.LensModel, type, data); break;
                    case 0xA435: SetString(exif, ExifTag.LensSerialNumber, type, data); break;
                }
                break;

            case IfdKind.Gps:
                switch (tag)
                {
                    case 0x0000: SetBytes(exif, ExifTag.GPSVersionID, type, count, data); break;
                    case 0x0001: SetString(exif, ExifTag.GPSLatitudeRef, type, data); break;
                    case 0x0002: SetRationalArray(exif, ExifTag.GPSLatitude, type, count, data, littleEndian); break;
                    case 0x0003: SetString(exif, ExifTag.GPSLongitudeRef, type, data); break;
                    case 0x0004: SetRationalArray(exif, ExifTag.GPSLongitude, type, count, data, littleEndian); break;
                    case 0x0005: SetByte(exif, ExifTag.GPSAltitudeRef, type, count, data); break;
                    case 0x0006: SetRational(exif, ExifTag.GPSAltitude, type, count, data, littleEndian); break;
                    case 0x0007: SetRationalArray(exif, ExifTag.GPSTimestamp, type, count, data, littleEndian); break;
                    case 0x0008: SetString(exif, ExifTag.GPSSatellites, type, data); break;
                    case 0x0009: SetString(exif, ExifTag.GPSStatus, type, data); break;
                    case 0x000A: SetString(exif, ExifTag.GPSMeasureMode, type, data); break;
                    case 0x000B: SetRational(exif, ExifTag.GPSDOP, type, count, data, littleEndian); break;
                    case 0x000C: SetString(exif, ExifTag.GPSSpeedRef, type, data); break;
                    case 0x000D: SetRational(exif, ExifTag.GPSSpeed, type, count, data, littleEndian); break;
                    case 0x000E: SetString(exif, ExifTag.GPSTrackRef, type, data); break;
                    case 0x000F: SetRational(exif, ExifTag.GPSTrack, type, count, data, littleEndian); break;
                    case 0x0010: SetString(exif, ExifTag.GPSImgDirectionRef, type, data); break;
                    case 0x0011: SetRational(exif, ExifTag.GPSImgDirection, type, count, data, littleEndian); break;
                    case 0x0012: SetString(exif, ExifTag.GPSMapDatum, type, data); break;
                    case 0x0013: SetString(exif, ExifTag.GPSDestLatitudeRef, type, data); break;
                    case 0x0014: SetRationalArray(exif, ExifTag.GPSDestLatitude, type, count, data, littleEndian); break;
                    case 0x0015: SetString(exif, ExifTag.GPSDestLongitudeRef, type, data); break;
                    case 0x0016: SetRationalArray(exif, ExifTag.GPSDestLongitude, type, count, data, littleEndian); break;
                    case 0x0017: SetString(exif, ExifTag.GPSDestBearingRef, type, data); break;
                    case 0x0018: SetRational(exif, ExifTag.GPSDestBearing, type, count, data, littleEndian); break;
                    case 0x0019: SetString(exif, ExifTag.GPSDestDistanceRef, type, data); break;
                    case 0x001A: SetRational(exif, ExifTag.GPSDestDistance, type, count, data, littleEndian); break;
                    case 0x001D: SetString(exif, ExifTag.GPSDateStamp, type, data); break;
                    case 0x001E: SetUInt16(exif, ExifTag.GPSDifferential, type, count, data, littleEndian); break;
                }
                break;
        }
    }

    private static void SetString(ExifProfile exif, ExifTag<string> tag, ushort type, ReadOnlySpan<byte> data)
    {
        if (type != 2)
        {
            return;
        }
        int nul = data.IndexOf((byte)0);
        if (nul >= 0)
        {
            data = data[..nul];
        }
        string text = Encoding.UTF8.GetString(data).Trim();
        if (!string.IsNullOrEmpty(text))
        {
            exif.SetValue(tag, text);
        }
    }

    private static void SetByte(ExifProfile exif, ExifTag<byte> tag, ushort type, uint count, ReadOnlySpan<byte> data)
    {
        if (type == 1 && count >= 1 && data.Length >= 1)
        {
            exif.SetValue(tag, data[0]);
        }
    }

    private static void SetBytes(ExifProfile exif, ExifTag<byte[]> tag, ushort type, uint count, ReadOnlySpan<byte> data)
    {
        if (type == 1 && count >= 1 && data.Length >= count)
        {
            exif.SetValue(tag, data[..(int)count].ToArray());
        }
    }

    private static void SetUInt16(
        ExifProfile exif, ExifTag<ushort> tag, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        if (type == 3 && count >= 1 && data.Length >= 2)
        {
            exif.SetValue(tag, ReadUInt16(data[..2], littleEndian));
        }
    }

    private static void SetUInt32(
        ExifProfile exif, ExifTag<uint> tag, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        if (count < 1)
        {
            return;
        }
        if (type == 4 && data.Length >= 4)
        {
            exif.SetValue(tag, ReadUInt32(data[..4], littleEndian));
        }
        else if (type == 3 && data.Length >= 2)
        {
            exif.SetValue(tag, ReadUInt16(data[..2], littleEndian));
        }
    }

    private static void SetIsoSpeedRatings(
        ExifProfile exif, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        if (count < 1)
        {
            return;
        }
        if (type == 3 && data.Length >= count * 2)
        {
            ushort[] values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = ReadUInt16(data.Slice(i * 2, 2), littleEndian);
            }
            exif.SetValue(ExifTag.ISOSpeedRatings, values);
        }
        else if (type == 4 && data.Length >= count * 4)
        {
            ushort[] values = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                uint v = ReadUInt32(data.Slice(i * 4, 4), littleEndian);
                if (v > ushort.MaxValue)
                {
                    return;
                }
                values[i] = (ushort)v;
            }
            exif.SetValue(ExifTag.ISOSpeedRatings, values);
        }
    }

    private static void SetRational(
        ExifProfile exif, ExifTag<Rational> tag, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        if (type != 5 || count < 1 || data.Length < 8)
        {
            return;
        }
        uint num = ReadUInt32(data[..4], littleEndian);
        uint den = ReadUInt32(data.Slice(4, 4), littleEndian);
        if (den == 0)
        {
            return;
        }
        exif.SetValue(tag, new Rational(num, den, simplify: false));
    }

    private static void SetRationalArray(
        ExifProfile exif, ExifTag<Rational[]> tag, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        if (type != 5 || count < 1 || data.Length < count * 8)
        {
            return;
        }
        var values = new Rational[count];
        for (int i = 0; i < count; i++)
        {
            uint num = ReadUInt32(data.Slice(i * 8, 4), littleEndian);
            uint den = ReadUInt32(data.Slice(i * 8 + 4, 4), littleEndian);
            if (den == 0)
            {
                return;
            }
            values[i] = new Rational(num, den, simplify: false);
        }
        exif.SetValue(tag, values);
    }

    private static void SetSignedRational(
        ExifProfile exif, ExifTag<SignedRational> tag, ushort type, uint count, ReadOnlySpan<byte> data, bool littleEndian)
    {
        if (type != 10 || count < 1 || data.Length < 8)
        {
            return;
        }
        int num = ReadInt32(data[..4], littleEndian);
        int den = ReadInt32(data.Slice(4, 4), littleEndian);
        if (den == 0)
        {
            return;
        }
        exif.SetValue(tag, new SignedRational(num, den, simplify: false));
    }

    private static int GetTypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    private static ushort ReadUInt16(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);

    private static uint ReadUInt32(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);

    private static int ReadInt32(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(span) : BinaryPrimitives.ReadInt32BigEndian(span);
}
