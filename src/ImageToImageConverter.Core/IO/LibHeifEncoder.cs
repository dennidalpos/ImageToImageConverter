using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ImageMagick;

namespace ImageToImageConverter.Core.IO;

/// <summary>
/// Scrive HEIC con libheif e il codificatore HEVC kvazaar, inclusi nell'app (native/win-x64, vedi
/// tools/build-libheif.ps1). Magick.NET legge HEIC ma non lo scrive: la sua libheif non ha un codificatore HEVC.
/// </summary>
public static partial class LibHeifEncoder
{
    private const string Lib = "heif";
    private static readonly Lazy<bool> _available = new(Probe);

    static LibHeifEncoder()
    {
        // Una heif.dll accanto all'eseguibile ha la precedenza su quella inclusa: chi vuole può sostituire
        // la libreria LGPL con una propria build compatibile.
        NativeLibrary.SetDllImportResolver(typeof(LibHeifEncoder).Assembly, Resolve);
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        if (name != Lib)
        {
            return IntPtr.Zero;
        }
        string local = Path.Combine(AppContext.BaseDirectory, "heif.dll");
        if (File.Exists(local) && NativeLibrary.TryLoad(local, out var handle))
        {
            return handle;
        }
        return NativeLibrary.TryLoad(name, assembly, path, out handle) ? handle : IntPtr.Zero;
    }

    /// <summary>True se libheif si carica e ha un codificatore HEVC.</summary>
    public static bool IsAvailable => _available.Value;

    /// <summary>
    /// Codifica un'immagine a 8 bit. Se ha un canale alfa, libheif lo salva come immagine ausiliaria.
    /// <paramref name="exif"/> e <paramref name="xmp"/> vengono copiati per intero, tranne l'orientamento
    /// (azzerato nell'EXIF se presente e rimosso nell'XMP) e i tag dimensionali EXIF presenti, allineati alle
    /// dimensioni finali perché l'immagine è già raddrizzata; <paramref name="iccProfile"/>, se presente,
    /// descrive i pixel.
    /// </summary>
    public static void Encode(IMagickImage<ushort> image, Stream output, int quality, IExifProfile? exif,
        byte[]? iccProfile = null, byte[]? xmp = null)
    {
        bool alpha = image.HasAlpha;
        byte[] pixels;
        using (var px = image.GetPixelsUnsafe())
        {
            pixels = px.ToByteArray(alpha ? PixelMapping.RGBA : PixelMapping.RGB)
                ?? throw new InvalidOperationException("No pixel data.");
        }
        byte[] encoded = EncodeRgb(pixels, (int)image.Width, (int)image.Height, quality,
            NormalizeExif(exif, image.Width, image.Height), iccProfile, xmp == null ? null : WithoutOrientation(xmp), alpha);
        output.Write(encoded, 0, encoded.Length);
    }

    internal static unsafe byte[] EncodeRgb(byte[] rgb, int width, int height, int quality,
        byte[]? exif = null, byte[]? iccProfile = null, byte[]? xmp = null, bool alpha = false)
    {
        EnsureInit();
        int channels = alpha ? 4 : 3;
        if (rgb.Length < (long)width * height * channels)
        {
            throw new ArgumentException("Pixel buffer is too small.", nameof(rgb));
        }
        IntPtr ctx = heif_context_alloc();
        IntPtr img = IntPtr.Zero, encoder = IntPtr.Zero, handle = IntPtr.Zero;
        try
        {
            Check(heif_image_create(width, height, ColorspaceRgb, alpha ? ChromaInterleavedRgba : ChromaInterleavedRgb, out img));
            Check(heif_image_add_plane(img, ChannelInterleaved, width, height, 8));
            byte* plane = heif_image_get_plane(img, ChannelInterleaved, out int stride);
            if (plane == null)
            {
                throw new InvalidOperationException("libheif returned no image plane.");
            }
            fixed (byte* src = rgb)
            {
                for (int y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(src + (long)y * width * channels, plane + (long)y * stride, stride, width * channels);
                }
            }
            if (iccProfile is { Length: > 0 })
            {
                fixed (byte* p = iccProfile)
                {
                    Check(heif_image_set_raw_color_profile(img, "prof", p, (nuint)iccProfile.Length));
                }
            }

            Check(heif_context_get_encoder_for_format(ctx, CompressionHevc, out encoder));
            Check(heif_encoder_set_lossy_quality(encoder, Math.Clamp(quality, 1, 100)));
            Check(heif_context_encode_image(ctx, img, encoder, IntPtr.Zero, out handle));

            if (exif is { Length: > 0 })
            {
                fixed (byte* p = exif)
                {
                    Check(heif_context_add_exif_metadata(ctx, handle, p, exif.Length));
                }
            }
            if (xmp is { Length: > 0 })
            {
                fixed (byte* p = xmp)
                {
                    Check(heif_context_add_XMP_metadata(ctx, handle, p, xmp.Length));
                }
            }

            using var buffer = new MemoryStream();
            var gc = GCHandle.Alloc(buffer);
            try
            {
                var writer = new HeifWriter { Version = 1, Write = &Write };
                Check(heif_context_write(ctx, &writer, GCHandle.ToIntPtr(gc)));
            }
            finally
            {
                gc.Free();
            }
            return buffer.ToArray();
        }
        finally
        {
            if (handle != IntPtr.Zero) heif_image_handle_release(handle);
            if (encoder != IntPtr.Zero) heif_encoder_release(encoder);
            if (img != IntPtr.Zero) heif_image_release(img);
            heif_context_free(ctx);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe HeifError Write(IntPtr ctx, byte* data, nuint size, IntPtr userData)
    {
        try
        {
            var stream = (MemoryStream)GCHandle.FromIntPtr(userData).Target!;
            stream.Write(new ReadOnlySpan<byte>(data, checked((int)size)));
            return new HeifError { Message = SuccessText };
        }
        catch
        {
            return new HeifError { Code = 5 /* heif_error_Encoding_error */, Message = WriteErrorText };
        }
    }

    // libheif legge sempre il messaggio dell'errore restituito: servono stringhe che vivono quanto il processo.
    private static readonly IntPtr SuccessText = Marshal.StringToCoTaskMemUTF8("Success");
    private static readonly IntPtr WriteErrorText = Marshal.StringToCoTaskMemUTF8("Cannot write the output");

    // tiff:Orientation come attributo o come elemento: l'immagine scritta è già raddrizzata.
    [GeneratedRegex(@"\s+tiff:Orientation\s*=\s*(""[^""]*""|'[^']*')|<tiff:Orientation>[^<]*</tiff:Orientation>|<tiff:Orientation\s*/>")]
    private static partial Regex OrientationRegex();

    internal static byte[] WithoutOrientation(byte[] xmp)
    {
        string text = System.Text.Encoding.UTF8.GetString(xmp);
        string cleaned = OrientationRegex().Replace(text, "");
        return ReferenceEquals(text, cleaned) || text == cleaned ? xmp : System.Text.Encoding.UTF8.GetBytes(cleaned);
    }

    internal static byte[]? NormalizeExif(IExifProfile? exif, uint width, uint height)
    {
        byte[]? bytes = exif?.ToByteArray();
        if (bytes is not { Length: > 0 })
        {
            return bytes;
        }

        // Lavora su una copia dai byte serializzati per non mutare il profilo del chiamante.
        var copy = new ExifProfile(bytes);
        bool changed = false;

        if (copy.GetValue(ExifTag.Orientation) is { } orientation && orientation.Value != 1)
        {
            copy.SetValue(ExifTag.Orientation, (ushort)1);
            changed = true;
        }

        var w = new Number(width);
        var h = new Number(height);
        changed |= UpdateDimension(copy, ExifTag.PixelXDimension, w);
        changed |= UpdateDimension(copy, ExifTag.PixelYDimension, h);
        changed |= UpdateDimension(copy, ExifTag.ImageWidth, w);
        changed |= UpdateDimension(copy, ExifTag.ImageLength, h);

        return changed ? copy.ToByteArray() : bytes;
    }

    private static bool UpdateDimension(ExifProfile profile, ExifTag<Number> tag, Number value)
    {
        if (profile.GetValue(tag) is { } current && current.Value != value)
        {
            profile.SetValue(tag, value);
            return true;
        }
        return false;
    }

    private static bool Probe()
    {
        try
        {
            EncodeRgb(new byte[16 * 16 * 3], 16, 16, 50);
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
            or InvalidOperationException)
        {
            return false;
        }
    }

    private static readonly object _initLock = new();
    private static bool _initialized;

    private static void EnsureInit()
    {
        lock (_initLock)
        {
            if (!_initialized)
            {
                Check(heif_init(IntPtr.Zero));
                _initialized = true;
            }
        }
    }

    private static void Check(HeifError error)
    {
        if (error.Code != 0)
        {
            string message = Marshal.PtrToStringUTF8(error.Message) ?? "";
            throw new InvalidOperationException($"libheif error {error.Code}.{error.Subcode}: {message}");
        }
    }

    private const int ColorspaceRgb = 1;
    private const int ChromaInterleavedRgb = 10;
    private const int ChromaInterleavedRgba = 11;
    private const int ChannelInterleaved = 10;
    private const int CompressionHevc = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct HeifError
    {
        public int Code;
        public int Subcode;
        public IntPtr Message;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct HeifWriter
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<IntPtr, byte*, nuint, IntPtr, HeifError> Write;
    }

    [LibraryImport(Lib)] private static partial HeifError heif_init(IntPtr parameters);
    [LibraryImport(Lib)] private static partial IntPtr heif_context_alloc();
    [LibraryImport(Lib)] private static partial void heif_context_free(IntPtr ctx);
    [LibraryImport(Lib)] private static partial HeifError heif_image_create(int width, int height, int colorspace, int chroma, out IntPtr image);
    [LibraryImport(Lib)] private static partial HeifError heif_image_add_plane(IntPtr image, int channel, int width, int height, int bitDepth);
    [LibraryImport(Lib)] private static unsafe partial byte* heif_image_get_plane(IntPtr image, int channel, out int stride);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static unsafe partial HeifError heif_image_set_raw_color_profile(IntPtr image, string type, byte* data, nuint size);
    [LibraryImport(Lib)] private static partial void heif_image_release(IntPtr image);
    [LibraryImport(Lib)] private static partial HeifError heif_context_get_encoder_for_format(IntPtr ctx, int format, out IntPtr encoder);
    [LibraryImport(Lib)] private static partial HeifError heif_encoder_set_lossy_quality(IntPtr encoder, int quality);
    [LibraryImport(Lib)] private static partial void heif_encoder_release(IntPtr encoder);
    [LibraryImport(Lib)] private static partial HeifError heif_context_encode_image(IntPtr ctx, IntPtr image, IntPtr encoder, IntPtr options, out IntPtr handle);
    [LibraryImport(Lib)] private static partial void heif_image_handle_release(IntPtr handle);
    [LibraryImport(Lib)] private static unsafe partial HeifError heif_context_add_exif_metadata(IntPtr ctx, IntPtr handle, byte* data, int size);
    [LibraryImport(Lib)] private static unsafe partial HeifError heif_context_add_XMP_metadata(IntPtr ctx, IntPtr handle, byte* data, int size);
    [LibraryImport(Lib)] private static unsafe partial HeifError heif_context_write(IntPtr ctx, HeifWriter* writer, IntPtr userData);
}
