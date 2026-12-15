using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using ImageMagick;

namespace ImageToImageConverter.Core.IO;

/// <summary>
/// Scrive HEIC con il codificatore HEIF di Windows (WIC). Magick.NET legge HEIC ma non lo scrive
/// (manca un codificatore HEVC); Windows lo scrive solo se è installata l'estensione HEVC Video.
/// </summary>
public static class WicHeifEncoder
{
    private static readonly Lazy<bool> _available = new(Probe);

    /// <summary>True se il codificatore HEIF di Windows riesce davvero a scrivere un'immagine.</summary>
    public static bool IsAvailable => _available.Value;

    /// <summary>
    /// Codifica un'immagine a 8 bit senza trasparenza: il codificatore HEIF di Windows accetta solo
    /// 8 bit BGR (ogni altro formato pixel viene ridotto a questo). <paramref name="exif"/> viene scritto
    /// in parte (marca, modello, date, esposizione, GPS); <paramref name="iccProfile"/>, se presente,
    /// viene incorporato e descrive i pixel; <paramref name="xmp"/> viene copiato nelle proprietà semplici e negli elenchi.
    /// </summary>
    public static void Encode(IMagickImage<ushort> image, Stream output, int quality, IExifProfile? exif,
        byte[]? iccProfile = null, byte[]? xmp = null)
    {
        uint width = image.Width;
        uint height = image.Height;
        byte[] pixels;
        using (var px = image.GetPixelsUnsafe())
        {
            pixels = px.ToByteArray(PixelMapping.BGR) ?? throw new InvalidOperationException("No pixel data.");
        }
        byte[] encoded = EncodeBgr(pixels, width, height, quality, exif, iccProfile, xmp);
        output.Write(encoded, 0, encoded.Length);
    }

    internal static byte[] EncodeBgr(byte[] bgr, uint width, uint height, int quality, IExifProfile? exif,
        byte[]? iccProfile = null, byte[]? xmp = null)
    {
        var factory = (IWICImagingFactory)new WICImagingFactory();
        IStream? stream = null;
        IWICBitmapEncoder? encoder = null;
        IWICBitmapFrameEncode? frame = null;
        IPropertyBag2? bag = null;
        IWICBitmap? bitmap = null;
        IWICColorContext? colorContext = null;
        try
        {
            Marshal.ThrowExceptionForHR(CreateStreamOnHGlobal(IntPtr.Zero, true, out stream));
            var container = ContainerFormatHeif;
            factory.CreateEncoder(ref container, IntPtr.Zero, out encoder);
            encoder.Initialize(stream, 2 /* WICBitmapEncoderNoCache */);
            encoder.CreateNewFrame(out frame, out bag);
            SetQuality(bag, quality);
            frame.Initialize(bag);
            frame.SetSize(width, height);
            var format = PixelFormat24bppBgr;
            frame.SetPixelFormat(ref format);

            var sourceFormat = PixelFormat24bppBgr;
            factory.CreateBitmapFromMemory(width, height, ref sourceFormat, width * 3, (uint)bgr.Length, bgr, out bitmap);

            if (iccProfile is { Length: > 0 })
            {
                // Senza profilo i pixel restano validi solo se sono già sRGB: l'errore va propagato.
                factory.CreateColorContext(out colorContext);
                colorContext.InitializeFromMemory(iccProfile, (uint)iccProfile.Length);
                frame.SetColorContexts(1, [colorContext]);
            }

            if (exif != null || xmp != null)
            {
                TryWriteMetadata(factory, frame, exif, xmp);
            }

            frame.WriteSource(bitmap, IntPtr.Zero);
            frame.Commit();
            encoder.Commit();

            stream.Stat(out var stat, 1 /* STATFLAG_NONAME */);
            var result = new byte[stat.cbSize];
            stream.Seek(0, 0 /* STREAM_SEEK_SET */, IntPtr.Zero);
            stream.Read(result, result.Length, IntPtr.Zero);
            return result;
        }
        finally
        {
            Release(colorContext);
            Release(bitmap);
            Release(bag);
            Release(frame);
            Release(encoder);
            Release(stream);
            Release(factory);
        }
    }

    private static void SetQuality(IPropertyBag2 bag, int quality)
    {
        IntPtr name = Marshal.StringToCoTaskMemUni("ImageQuality");
        try
        {
            var prop = new PROPBAG2 { dwType = 1 /* PROPBAG2_TYPE_DATA */, vt = VT_R4, pstrName = name };
            float q = Math.Clamp(quality, 1, 100) / 100f;
            var value = new PROPVARIANT { vt = VT_R4, p = (nint)(uint)BitConverter.SingleToInt32Bits(q) };
            bag.Write(1, ref prop, ref value);
        }
        catch (COMException)
        {
            // Opzione non supportata: resta la qualità predefinita del codificatore.
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    // Percorsi delle query WIC per i blocchi EXIF in un contenitore HEIF.
    private const string Ifd = "/ifd/";
    private const string ExifIfd = "/ifd/exif/";
    private const string GpsIfd = "/ifd/gps/";

    private static void TryWriteMetadata(IWICImagingFactory factory, IWICBitmapFrameEncode frame, IExifProfile? exif, byte[]? xmp)
    {
        IWICMetadataQueryWriter? writer = null;
        try
        {
            frame.GetMetadataQueryWriter(out writer);
        }
        catch (COMException)
        {
            return;
        }

        try
        {
            if (exif != null)
            {
                WriteExif(writer, exif);
            }
            if (xmp != null)
            {
                WriteXmp(factory, writer, xmp);
            }
        }
        finally
        {
            Release(writer);
        }
    }

    private static void WriteExif(IWICMetadataQueryWriter writer, IExifProfile exif)
    {
        WriteAscii(writer, Ifd + "{ushort=271}", exif.GetValue(ExifTag.Make)?.Value);
        WriteAscii(writer, Ifd + "{ushort=272}", exif.GetValue(ExifTag.Model)?.Value);
        WriteAscii(writer, Ifd + "{ushort=305}", exif.GetValue(ExifTag.Software)?.Value);
        WriteAscii(writer, Ifd + "{ushort=306}", exif.GetValue(ExifTag.DateTime)?.Value);
        WriteAscii(writer, Ifd + "{ushort=315}", exif.GetValue(ExifTag.Artist)?.Value);
        WriteAscii(writer, Ifd + "{ushort=33432}", exif.GetValue(ExifTag.Copyright)?.Value);
        WriteAscii(writer, ExifIfd + "{ushort=36867}", exif.GetValue(ExifTag.DateTimeOriginal)?.Value);
        WriteAscii(writer, ExifIfd + "{ushort=36868}", exif.GetValue(ExifTag.DateTimeDigitized)?.Value);
        WriteAscii(writer, ExifIfd + "{ushort=42036}", exif.GetValue(ExifTag.LensModel)?.Value);
        WriteRational(writer, ExifIfd + "{ushort=33434}", exif.GetValue(ExifTag.ExposureTime)?.Value);
        WriteRational(writer, ExifIfd + "{ushort=33437}", exif.GetValue(ExifTag.FNumber)?.Value);
        WriteRational(writer, ExifIfd + "{ushort=37386}", exif.GetValue(ExifTag.FocalLength)?.Value);
        if (exif.GetValue(ExifTag.ISOSpeedRatings)?.Value is { Length: > 0 } iso)
        {
            WriteUInt16(writer, ExifIfd + "{ushort=34855}", iso[0]);
        }

        if (exif.GetValue(ExifTag.GPSLatitude)?.Value is { Length: 3 } lat
            && exif.GetValue(ExifTag.GPSLongitude)?.Value is { Length: 3 } lon)
        {
            WriteAscii(writer, GpsIfd + "{ushort=1}", exif.GetValue(ExifTag.GPSLatitudeRef)?.Value);
            WriteRationals(writer, GpsIfd + "{ushort=2}", lat);
            WriteAscii(writer, GpsIfd + "{ushort=3}", exif.GetValue(ExifTag.GPSLongitudeRef)?.Value);
            WriteRationals(writer, GpsIfd + "{ushort=4}", lon);
            if (exif.GetValue(ExifTag.GPSAltitude)?.Value is { } alt)
            {
                WriteByte(writer, GpsIfd + "{ushort=5}", exif.GetValue(ExifTag.GPSAltitudeRef)?.Value ?? 0);
                WriteRational(writer, GpsIfd + "{ushort=6}", alt);
            }
        }
    }

    private const string RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private const string TiffNs = "http://ns.adobe.com/tiff/1.0/";

    /// <summary>
    /// Il codificatore scarta un pacchetto XMP aggiunto per intero: si copiano le proprietà una per una.
    /// Passano i valori di testo e gli elenchi di testo (Bag, Seq, Alt; le lingue di Alt si perdono);
    /// strutture e qualificatori vengono saltati, come l'orientamento (l'immagine è già raddrizzata).
    /// </summary>
    private static void WriteXmp(IWICImagingFactory factory, IWICMetadataQueryWriter writer, byte[] xmp)
    {
        foreach (var property in XmpProperties.Read(xmp))
        {
            if (property.Namespace == TiffNs && property.Name == "Orientation")
            {
                continue;
            }
            string path = "/xmp/{wstr=" + property.Namespace + "}:" + property.Name;
            if (property.ArrayKind is not { } kind)
            {
                WriteUnicode(writer, path, property.Values[0]);
                continue;
            }

            IWICMetadataQueryWriter? array = null;
            try
            {
                var format = kind switch
                {
                    XmpArrayKind.Seq => MetadataFormatXmpSeq,
                    XmpArrayKind.Alt => MetadataFormatXmpAlt,
                    _ => MetadataFormatXmpBag,
                };
                factory.CreateQueryWriter(ref format, IntPtr.Zero, out array);
                for (int i = 0; i < property.Values.Count; i++)
                {
                    WriteUnicode(array, "/{ulong=" + i + "}", property.Values[i]);
                }
                var pv = new PROPVARIANT { vt = VT_UNKNOWN, p = Marshal.GetIUnknownForObject(array) };
                try
                {
                    Set(writer, path, ref pv);
                }
                finally
                {
                    Marshal.Release(pv.p);
                }
            }
            catch (COMException)
            {
                // Elenco non accettato: le altre proprietà proseguono.
            }
            finally
            {
                Release(array);
            }
        }
    }

    private static void WriteUnicode(IWICMetadataQueryWriter writer, string path, string text)
    {
        var pv = new PROPVARIANT { vt = VT_LPWSTR, p = Marshal.StringToCoTaskMemUni(text) };
        try
        {
            Set(writer, path, ref pv);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pv.p);
        }
    }

    private static void WriteAscii(IWICMetadataQueryWriter writer, string path, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        var pv = new PROPVARIANT { vt = VT_LPSTR, p = Marshal.StringToCoTaskMemAnsi(text.Trim()) };
        try
        {
            Set(writer, path, ref pv);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pv.p);
        }
    }

    private static void WriteUInt16(IWICMetadataQueryWriter writer, string path, ushort value)
    {
        var pv = new PROPVARIANT { vt = VT_UI2, p = value };
        Set(writer, path, ref pv);
    }

    private static void WriteByte(IWICMetadataQueryWriter writer, string path, byte value)
    {
        var pv = new PROPVARIANT { vt = VT_UI1, p = value };
        Set(writer, path, ref pv);
    }

    private static void WriteRational(IWICMetadataQueryWriter writer, string path, Rational? value)
    {
        if (value is not { } r || r.Denominator == 0)
        {
            return;
        }
        var pv = new PROPVARIANT { vt = VT_UI8, p = (nint)PackRational(r) };
        Set(writer, path, ref pv);
    }

    private static void WriteRationals(IWICMetadataQueryWriter writer, string path, Rational[] values)
    {
        IntPtr buffer = Marshal.AllocCoTaskMem(values.Length * sizeof(ulong));
        try
        {
            for (int i = 0; i < values.Length; i++)
            {
                Marshal.WriteInt64(buffer, i * sizeof(ulong), (long)PackRational(values[i]));
            }
            var pv = new PROPVARIANT { vt = VT_VECTOR | VT_UI8, p = values.Length, p2 = buffer };
            Set(writer, path, ref pv);
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }

    /// <summary>Un tag rifiutato dal codificatore non blocca gli altri né la scrittura dell'immagine.</summary>
    private static void Set(IWICMetadataQueryWriter writer, string path, ref PROPVARIANT value)
    {
        try
        {
            writer.SetMetadataByName(path, ref value);
        }
        catch (COMException)
        {
        }
        catch (ArgumentException)
        {
        }
    }

    // WIC rappresenta un RATIONAL EXIF come UI8: numeratore nei 32 bit bassi, denominatore in quelli alti.
    private static ulong PackRational(Rational r) => ((ulong)r.Denominator << 32) | r.Numerator;

    private static bool Probe()
    {
        try
        {
            var bgr = new byte[16 * 16 * 3];
            Array.Fill(bgr, (byte)128);
            byte[] data = EncodeBgr(bgr, 16, 16, 80, null);
            // Un file HEIF inizia con un box "ftyp" a offset 4.
            return data.Length > 12 && data[4] == (byte)'f' && data[5] == (byte)'t' && data[6] == (byte)'y' && data[7] == (byte)'p';
        }
        catch
        {
            return false;
        }
    }

    private static void Release(object? com)
    {
        if (com != null && Marshal.IsComObject(com))
        {
            Marshal.ReleaseComObject(com);
        }
    }

    private static readonly Guid ContainerFormatHeif = new("E1E62521-6787-405B-A339-500715B5763F");
    private static readonly Guid PixelFormat24bppBgr = new("6FDDC324-4E03-4BFE-B185-3D77768DC90C");

    private static readonly Guid MetadataFormatXmpBag = new("833CCA5F-DCB7-4516-806F-6596AB26DCE4");
    private static readonly Guid MetadataFormatXmpSeq = new("63E8DF02-EB6C-456C-A224-B25E794FD648");
    private static readonly Guid MetadataFormatXmpAlt = new("7B08A675-91AA-481B-A798-4DA94908613B");

    private const ushort VT_R4 = 4;
    private const ushort VT_UNKNOWN = 13;
    private const ushort VT_LPWSTR = 31;
    private const ushort VT_UI1 = 17;
    private const ushort VT_UI2 = 18;
    private const ushort VT_UI8 = 21;
    private const ushort VT_LPSTR = 30;
    private const ushort VT_VECTOR = 0x1000;

    [DllImport("ole32.dll")]
    private static extern int CreateStreamOnHGlobal(IntPtr hGlobal, bool deleteOnRelease, out IStream stream);

    // PROPVARIANT a 24 byte (x64): tipo, riservati, poi l'unione (valore o conteggio + puntatore per i vettori).
    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT
    {
        public ushort vt;
        public ushort r1;
        public ushort r2;
        public ushort r3;
        public nint p;
        public nint p2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPBAG2
    {
        public uint dwType;
        public ushort vt;
        public ushort cfType;
        public uint dwHint;
        public IntPtr pstrName;
        public Guid clsid;
    }

    [ComImport, Guid("CACAF262-9370-4615-A13B-9F5539DA4C0A")]
    private class WICImagingFactory
    {
    }

    [ComImport, Guid("EC5EC8A9-C395-4314-9C77-54D7A935FF70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICImagingFactory
    {
        void CreateDecoderFromFilename();
        void CreateDecoderFromStream();
        void CreateDecoderFromFileHandle();
        void CreateComponentInfo();
        void CreateDecoder();
        void CreateEncoder(ref Guid containerFormat, IntPtr vendor, out IWICBitmapEncoder encoder);
        void CreatePalette();
        void CreateFormatConverter();
        void CreateBitmapScaler();
        void CreateBitmapClipper();
        void CreateBitmapFlipRotator();
        void CreateStream();
        void CreateColorContext(out IWICColorContext context);
        void CreateColorTransformer();
        void CreateBitmap();
        void CreateBitmapFromSource();
        void CreateBitmapFromSourceRect();
        void CreateBitmapFromMemory(uint width, uint height, ref Guid pixelFormat, uint stride, uint bufferSize,
            [In, MarshalAs(UnmanagedType.LPArray)] byte[] buffer, out IWICBitmap bitmap);
        void CreateBitmapFromHBITMAP();
        void CreateBitmapFromHICON();
        void CreateComponentEnumerator();
        void CreateFastMetadataEncoderFromDecoder();
        void CreateFastMetadataEncoderFromFrameDecode();
        void CreateQueryWriter(ref Guid metadataFormat, IntPtr vendor, out IWICMetadataQueryWriter writer);
    }

    [ComImport, Guid("3C613A02-34B2-44EA-9A7C-45AEA9C6FD6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICColorContext
    {
        void InitializeFromFilename([MarshalAs(UnmanagedType.LPWStr)] string fileName);
        void InitializeFromMemory([In, MarshalAs(UnmanagedType.LPArray)] byte[] buffer, uint bufferSize);
    }

    [ComImport, Guid("00000103-A8F2-4877-BA0A-FD2B6645FB94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapEncoder
    {
        void Initialize(IStream stream, int cacheOption);
        void GetContainerFormat(out Guid format);
        void GetEncoderInfo(out IntPtr info);
        void SetColorContexts(uint count, IntPtr contexts);
        void SetPalette(IntPtr palette);
        void SetThumbnail(IntPtr thumbnail);
        void SetPreview(IntPtr preview);
        void CreateNewFrame(out IWICBitmapFrameEncode frame, out IPropertyBag2 options);
        void Commit();
    }

    [ComImport, Guid("00000105-A8F2-4877-BA0A-FD2B6645FB94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmapFrameEncode
    {
        void Initialize(IPropertyBag2 options);
        void SetSize(uint width, uint height);
        void SetResolution(double dpiX, double dpiY);
        void SetPixelFormat(ref Guid pixelFormat);
        void SetColorContexts(uint count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IWICColorContext[] contexts);
        void SetPalette(IntPtr palette);
        void SetThumbnail(IntPtr thumbnail);
        void WritePixels(uint lineCount, uint stride, uint bufferSize, IntPtr pixels);
        void WriteSource(IWICBitmap source, IntPtr rect);
        void Commit();
        void GetMetadataQueryWriter(out IWICMetadataQueryWriter writer);
    }

    [ComImport, Guid("00000121-A8F2-4877-BA0A-FD2B6645FB94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICBitmap
    {
    }

    [ComImport, Guid("A721791A-0DEF-4D06-BD91-2118BF1DB10B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IWICMetadataQueryWriter
    {
        // IWICMetadataQueryReader
        void GetContainerFormat(out Guid format);
        void GetLocation(uint maxLength, IntPtr namespaceBuffer, out uint actualLength);
        void GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr value);
        void GetEnumerator(out IntPtr enumerator);

        // IWICMetadataQueryWriter
        void SetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, ref PROPVARIANT value);
        void RemoveMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name);
    }

    [ComImport, Guid("22F55882-280B-11D0-A8A9-00A0C90C2004"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag2
    {
        void Read(uint count, IntPtr bag, IntPtr errorLog, IntPtr values, IntPtr results);

        // Con count = 1 basta passare il singolo elemento: la VARIANT ha lo stesso layout di PROPVARIANT.
        void Write(uint count, ref PROPBAG2 bag, ref PROPVARIANT value);
    }
}
