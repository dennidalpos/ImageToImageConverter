using System.Buffers.Binary;

namespace ImageToImageConverter.Core.IO;

/// <summary>Costanti e letture/scritture endian condivise per contenitori TIFF ed EXIF.</summary>
internal static class TiffBinary
{
    public const ushort TagExifIfd = 0x8769;
    public const ushort TagGpsIfd = 0x8825;

    public static ReadOnlySpan<byte> ExifPrefix => "Exif\0\0"u8;
    public static ReadOnlySpan<byte> LittleEndianHeader => "II*\0"u8;
    public static ReadOnlySpan<byte> BigEndianHeader => "MM\0*"u8;

    public static bool TryGetClassicEndianness(ReadOnlySpan<byte> header, out bool littleEndian)
    {
        if (header.Length >= 8)
        {
            if (header[..4].SequenceEqual(LittleEndianHeader))
            {
                littleEndian = true;
                return true;
            }
            if (header[..4].SequenceEqual(BigEndianHeader))
            {
                littleEndian = false;
                return true;
            }
        }
        littleEndian = true;
        return false;
    }

    public static int GetTypeSize(ushort type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    public static ushort ReadUInt16(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(span) : BinaryPrimitives.ReadUInt16BigEndian(span);

    public static uint ReadUInt32(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(span) : BinaryPrimitives.ReadUInt32BigEndian(span);

    public static int ReadInt32(ReadOnlySpan<byte> span, bool littleEndian) =>
        littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(span) : BinaryPrimitives.ReadInt32BigEndian(span);

    public static void WriteUInt16(Stream stream, ushort value, bool littleEndian)
    {
        Span<byte> b = stackalloc byte[2];
        if (littleEndian) BinaryPrimitives.WriteUInt16LittleEndian(b, value);
        else BinaryPrimitives.WriteUInt16BigEndian(b, value);
        stream.Write(b);
    }

    public static void WriteUInt32(Stream stream, uint value, bool littleEndian)
    {
        Span<byte> b = stackalloc byte[4];
        if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        else BinaryPrimitives.WriteUInt32BigEndian(b, value);
        stream.Write(b);
    }

    public static void WriteUInt32(Span<byte> span, uint value, bool littleEndian)
    {
        if (littleEndian) BinaryPrimitives.WriteUInt32LittleEndian(span, value);
        else BinaryPrimitives.WriteUInt32BigEndian(span, value);
    }
}
