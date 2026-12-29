using System.Collections.Concurrent;
using ImageMagick;
using ImageMagick.Formats;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Core.IO;
using ImageToImageConverter.Core.Localization;
using ImageToImageConverter.Core.Planning;

namespace ImageToImageConverter.Core.Conversion;

public enum OutcomeStatus
{
    Converted,
    Skipped,
    Failed,
    Cancelled,
}

/// <summary>Esito della conversione di un singolo file.</summary>
public sealed record ConversionOutcome(
    ImageItem Item,
    OutcomeStatus Status,
    string? OutputPath,
    LocalizedText Message,
    long OutputBytes = 0,
    bool OriginalRemoved = false);

public sealed record ConversionProgress(int Completed, int Total, ConversionOutcome? LastOutcome, string? CurrentFile);

public sealed class ConversionSummary
{
    public required IReadOnlyList<ConversionOutcome> Outcomes { get; init; }

    public bool Cancelled { get; init; }

    public TimeSpan Elapsed { get; init; }

    public int Converted => Outcomes.Count(o => o.Status == OutcomeStatus.Converted);

    public int Skipped => Outcomes.Count(o => o.Status == OutcomeStatus.Skipped);

    public int Failed => Outcomes.Count(o => o.Status == OutcomeStatus.Failed);

    public int OriginalsRemoved => Outcomes.Count(o => o.OriginalRemoved);

    public long InputBytes => Outcomes.Where(o => o.Status == OutcomeStatus.Converted).Sum(o => o.Item.SizeBytes);

    public long OutputBytes => Outcomes.Where(o => o.Status == OutcomeStatus.Converted).Sum(o => o.OutputBytes);
}

public static class ConversionEngine
{
    /// <summary>
    /// Converte un lotto di file. I percorsi di uscita sono pianificati prima, in sequenza,
    /// così i file elaborati in parallelo non possono collidere tra loro.
    /// </summary>
    public static async Task<ConversionSummary> ConvertAsync(
        IReadOnlyList<ImageItem> items,
        ConversionOptions options,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var started = DateTime.UtcNow;
        var format = FormatRegistry.GetById(options.TargetFormatId);
        if (format == null || !format.CanWrite)
        {
            throw new InvalidOperationException(CoreText.Get("Convert_FormatUnavailable"));
        }
        if (options.DestinationMode == DestinationMode.OutputFolder && string.IsNullOrWhiteSpace(options.OutputFolder))
        {
            throw new InvalidOperationException(CoreText.Get("Convert_ChooseFolder"));
        }

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.Now;
        var plans = new List<(ImageItem Item, PlannedOutput Plan)>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            plans.Add((items[i], OutputPlanner.Plan(items[i], options, i, reserved, now)));
        }

        // Le cartelle di destinazione (es. la cartella di output) non vengono analizzate dallo scanner:
        // qui si eliminano i temporanei lasciati da un crash o da una chiusura forzata precedente.
        var utcNow = DateTime.UtcNow;
        var outputDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, plan) in plans)
        {
            string? dir = string.IsNullOrEmpty(plan.OutputPath) ? null : Path.GetDirectoryName(plan.OutputPath);
            if (!string.IsNullOrEmpty(dir) && outputDirs.Add(dir))
            {
                SafeFile.DeleteStaleTemps(dir, utcNow);
            }
        }

        var outcomes = new ConcurrentDictionary<int, ConversionOutcome>();
        int completed = 0;
        bool cancelled = false;

        try
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, plans.Count),
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, options.MaxParallelism),
                    CancellationToken = cancellationToken,
                },
                (index, ct) =>
                {
                    var (item, plan) = plans[index];
                    progress?.Report(new ConversionProgress(Volatile.Read(ref completed), plans.Count, null, item.FileName));
                    var outcome = ConvertOne(item, plan, options, format, ct);
                    outcomes[index] = outcome;
                    int done = Interlocked.Increment(ref completed);
                    progress?.Report(new ConversionProgress(done, plans.Count, outcome, null));
                    return ValueTask.CompletedTask;
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        var ordered = new List<ConversionOutcome>(plans.Count);
        for (int i = 0; i < plans.Count; i++)
        {
            ordered.Add(outcomes.TryGetValue(i, out var o)
                ? o
                : new ConversionOutcome(plans[i].Item, OutcomeStatus.Cancelled, null, LocalizedText.Of("Convert_Cancelled")));
        }

        return new ConversionSummary
        {
            Outcomes = ordered,
            Cancelled = cancelled || cancellationToken.IsCancellationRequested,
            Elapsed = DateTime.UtcNow - started,
        };
    }

    /// <summary>Converte un singolo file secondo un percorso già pianificato.</summary>
    public static ConversionOutcome ConvertOne(ImageItem item, PlannedOutput plan, ConversionOptions options, ImageFormat format, CancellationToken cancellationToken)
    {
        if (!item.IsReadable)
        {
            return new ConversionOutcome(item, OutcomeStatus.Failed, null, LocalizedText.Of("Convert_Unreadable", item.DetailsText));
        }
        if (plan.IsSkipped)
        {
            return new ConversionOutcome(item, OutcomeStatus.Skipped, null, plan.SkipReason ?? LocalizedText.Of("Convert_Skipped"));
        }

        string outputPath = plan.OutputPath!;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var created = File.GetCreationTime(item.FullPath);
            var modified = File.GetLastWriteTime(item.FullPath);

            SafeFile.WriteAtomically(outputPath, stream => Encode(item, options, format, stream, cancellationToken));

            if (options.PreserveFileDates)
            {
                try
                {
                    File.SetCreationTime(outputPath, created);
                    File.SetLastWriteTime(outputPath, modified);
                }
                catch
                {
                    // Le date non bloccano la conversione.
                }
            }

            long outBytes = new FileInfo(outputPath).Length;
            string outputName = Path.GetFileName(outputPath);
            var message = LocalizedText.Of(plan.WillOverwrite ? "Convert_Overwritten" : "Convert_Created", outputName);

            bool removed = false;
            if (options.OriginalsMode != OriginalsMode.Keep && outBytes > 0 && !OutputPlanner.PathsEqual(outputPath, item.FullPath))
            {
                try
                {
                    if (options.OriginalsMode == OriginalsMode.RecycleBin)
                    {
                        SafeFile.MoveToRecycleBin(item.FullPath);
                        message = LocalizedText.Of("Convert_WithOriginalRecycled", message);
                    }
                    else
                    {
                        File.Delete(item.FullPath);
                        message = LocalizedText.Of("Convert_WithOriginalDeleted", message);
                    }
                    removed = true;
                }
                catch (Exception ex)
                {
                    message = LocalizedText.Of("Convert_WithOriginalNotRemoved", message, ex.Message);
                }
            }

            return new ConversionOutcome(item, OutcomeStatus.Converted, outputPath, message, outBytes, removed);
        }
        catch (OperationCanceledException)
        {
            return new ConversionOutcome(item, OutcomeStatus.Cancelled, null, LocalizedText.Of("Convert_Cancelled"));
        }
        catch (Exception ex)
        {
            return new ConversionOutcome(item, OutcomeStatus.Failed, null, ImageInspector.Simplify(ex));
        }
    }

    private static void Encode(ImageItem item, ConversionOptions options, ImageFormat format, Stream output, CancellationToken cancellationToken)
    {
        var readSettings = ImageLoader.CreateReadSettings(item);
        using var frames = new MagickImageCollection(item.FullPath, readSettings);
        cancellationToken.ThrowIfCancellationRequested();
        if (frames.Count == 0)
        {
            throw new InvalidDataException(CoreText.Get("Convert_NoImage"));
        }

        bool sourceAnimated = frames.Count > 1 && item.DetectedFormatId is "gif" or "webp" or "png";
        if (sourceAnimated && format.SupportsAnimation)
        {
            frames.Coalesce();
            foreach (var frame in frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Process(frame, options, format);
            }
            if (format.Id == "gif")
            {
                frames.Optimize();
            }
            foreach (var frame in frames)
            {
                frame.Format = format.MagickFormat;
            }
            var defines = CreateDefines(options, format);
            if (defines != null)
            {
                frames.Write(output, defines);
            }
            else
            {
                frames.Write(output, format.MagickFormat);
            }
            return;
        }

        using var image = PickMainFrame(frames, item).Clone();
        if (item.DetectedFormatId == "raw")
        {
            RawMetadata.AddExif(image, item.FullPath);
        }
        Process(image, options, format);
        cancellationToken.ThrowIfCancellationRequested();

        if (format.UsesHeifEncoder)
        {
            // Un profilo RGB non sRGB (per esempio Display P3) rimasto dopo Process viene incorporato
            // e i pixel restano nel suo spazio; altrimenti i pixel vanno in sRGB, che è il default senza profilo.
            byte[]? icc = null;
            if (image.GetColorProfile() is { } profile && !IsSrgb(profile)
                && image.ColorSpace != ColorSpace.CMYK && profile.ColorSpace == ColorSpace.sRGB)
            {
                icc = profile.ToByteArray();
            }
            else
            {
                ToSrgb(image);
            }
            int quality = Math.Clamp(options.Quality, 1, 100);
            LibHeifEncoder.Encode(image, output, quality,
                options.MetadataMode == MetadataMode.RemoveAll ? null : image.GetExifProfile(),
                icc,
                options.MetadataMode == MetadataMode.KeepAll ? image.GetXmpProfile()?.ToByteArray() : null);
            return;
        }

        image.Format = format.MagickFormat;
        var imageDefines = CreateDefines(options, format);
        if (format.Id == "tiff" && options.MetadataMode != MetadataMode.RemoveAll && image.GetExifProfile() is { } tiffExif)
        {
            using var buffer = new MemoryStream();
            if (imageDefines != null)
            {
                image.Write(buffer, imageDefines);
            }
            else
            {
                image.Write(buffer, format.MagickFormat);
            }
            byte[] withExif = TiffExifWriter.InjectExif(buffer.ToArray(), tiffExif, image.Width, image.Height);
            output.Write(withExif, 0, withExif.Length);
            return;
        }
        if (imageDefines != null)
        {
            image.Write(output, imageDefines);
        }
        else
        {
            image.Write(output, format.MagickFormat);
        }
    }

    /// <summary>Per le icone sceglie la dimensione più grande; per gli altri la prima immagine (in PSD è il composito).</summary>
    private static IMagickImage<ushort> PickMainFrame(MagickImageCollection frames, ImageItem item)
    {
        if (item.DetectedFormatId == "ico" && frames.Count > 1)
        {
            return frames.OrderByDescending(f => (long)f.Width * f.Height).First();
        }
        return frames[0];
    }

    private static void Process(IMagickImage<ushort> image, ConversionOptions options, ImageFormat format)
    {
        image.AutoOrient();

        if (options.ConvertToSrgb)
        {
            ToSrgb(image);
        }

        Resize(image, options);

        if (format.Id == "ico" && (image.Width > 256 || image.Height > 256))
        {
            image.Resize(new MagickGeometry(256, 256) { Greater = true });
        }

        if (!format.SupportsAlpha && image.HasAlpha)
        {
            image.BackgroundColor = MagickColors.White;
            image.Alpha(AlphaAction.Remove);
            image.Alpha(AlphaAction.Off);
        }

        ApplyMetadata(image, options);

        if (format.SupportsQuality)
        {
            int q = options.Lossless && format.SupportsLossless ? 100 : Math.Clamp(options.Quality, 1, 100);
            image.Quality = (uint)q;
        }
    }

    private static void ToSrgb(IMagickImage<ushort> image)
    {
        try
        {
            if (image.ColorSpace == ColorSpace.CMYK)
            {
                image.TransformColorSpace(image.GetColorProfile() ?? ColorProfiles.USWebCoatedSWOP, ColorProfiles.SRGB);
            }
            else if (image.GetColorProfile() is { } profile && !IsSrgb(profile))
            {
                image.TransformColorSpace(ColorProfiles.SRGB);
            }
        }
        catch
        {
            // Profilo non valido: si prosegue con i colori originali.
        }
    }

    internal static (uint Width, uint Height)? ComputeResize(uint width, uint height, ConversionOptions options)
    {
        if (width == 0 || height == 0)
        {
            return null;
        }

        double scale = options.ResizeMode switch
        {
            ResizeMode.LongestSide when options.ResizeLongestSide > 0 =>
                (double)options.ResizeLongestSide / Math.Max(width, height),
            ResizeMode.Percentage when options.ResizePercentage > 0 =>
                options.ResizePercentage / 100.0,
            ResizeMode.FitBox when options.ResizeBoxWidth > 0 && options.ResizeBoxHeight > 0 =>
                Math.Min((double)options.ResizeBoxWidth / width, (double)options.ResizeBoxHeight / height),
            _ => 1.0,
        };

        // Mai ingrandire.
        if (scale >= 1.0)
        {
            return null;
        }

        uint w = (uint)Math.Max(1, Math.Round(width * scale));
        uint h = (uint)Math.Max(1, Math.Round(height * scale));
        return (w, h);
    }

    private static void Resize(IMagickImage<ushort> image, ConversionOptions options)
    {
        var size = ComputeResize(image.Width, image.Height, options);
        if (size is { } s)
        {
            image.Resize(new MagickGeometry(s.Width, s.Height) { IgnoreAspectRatio = true });
        }
    }

    private static void ApplyMetadata(IMagickImage<ushort> image, ConversionOptions options)
    {
        switch (options.MetadataMode)
        {
            case MetadataMode.RemoveAll:
                // Strip rimuove anche il profilo colore: i pixel sono già in sRGB se l'opzione è attiva.
                image.Strip();
                break;

            case MetadataMode.RemoveGps:
                var exif = image.GetExifProfile();
                if (exif != null)
                {
                    var gpsTags = exif.Values
                        .Where(v => v.Tag.ToString().StartsWith("GPS", StringComparison.Ordinal))
                        .Select(v => v.Tag)
                        .ToList();
                    foreach (var tag in gpsTags)
                    {
                        exif.RemoveValue(tag);
                    }
                    exif.RemoveThumbnail();
                    image.SetProfile(exif);
                }
                image.RemoveProfile("xmp");
                break;

            default:
                var keepExif = image.GetExifProfile();
                if (keepExif != null)
                {
                    // La miniatura EXIF incorporata mostrerebbe l'immagine originale non ridimensionata.
                    keepExif.RemoveThumbnail();
                    image.SetProfile(keepExif);
                }
                break;
        }
    }

    private static bool IsSrgb(IColorProfile profile)
    {
        string? desc = profile.Description;
        return desc != null && desc.Contains("sRGB", StringComparison.OrdinalIgnoreCase);
    }

    private static IWriteDefines? CreateDefines(ConversionOptions options, ImageFormat format)
    {
        if (format.Id == "webp" && options.Lossless)
        {
            return new WebPWriteDefines { Lossless = true };
        }
        if (format.Id == "jpeg")
        {
            // Sottocampionamento 4:2:0 standard tranne ad alta qualità.
            return new JpegWriteDefines
            {
                SamplingFactor = options.Quality >= 95 ? JpegSamplingFactor.Ratio444 : JpegSamplingFactor.Ratio420,
            };
        }
        return null;
    }
}
