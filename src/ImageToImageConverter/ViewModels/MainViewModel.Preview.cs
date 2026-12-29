using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ImageToImageConverter.Core.Inspection;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.ViewModels;

public sealed partial class MainViewModel
{
    // ------------------------------------------------------------------ Anteprima

    [ObservableProperty]
    private BitmapSource? _preview;

    [ObservableProperty]
    private bool _isPreviewLoading;

    [ObservableProperty]
    private string? _previewError;

    [ObservableProperty]
    private string _detailsText = string.Empty;

    private async Task LoadPreviewAsync(ItemViewModel? vm)
    {
        _previewCts?.Cancel();
        Preview = null;
        SetPreviewError(null);
        UpdateNamePreview();

        if (vm == null)
        {
            DetailsText = string.Empty;
            IsPreviewLoading = false;
            return;
        }

        DetailsText = BuildDetails(vm);

        if (!vm.Item.IsReadable)
        {
            SetPreviewError(() => Loc.Get("Preview_Unreadable"));
            return;
        }

        if (_previewCache.TryGetValue(vm.FullPath, out var cached))
        {
            Preview = cached;
            return;
        }

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        IsPreviewLoading = true;
        try
        {
            await Task.Delay(120, cts.Token); // evita lavoro inutile scorrendo velocemente l'elenco
            var item = vm.Item;
            byte[] png = await Task.Run(() => ImageLoader.CreateThumbnailPng(item, 720), cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(png);
            bmp.EndInit();
            bmp.Freeze();
            AddToCache(vm.FullPath, bmp);
            Preview = bmp;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested)
            {
                SetPreviewError(() => Loc.Format("Preview_Error", ex.Message));
            }
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts))
            {
                IsPreviewLoading = false;
            }
        }
    }

    private void AddToCache(string key, BitmapSource bmp)
    {
        if (_previewCache.ContainsKey(key))
        {
            return;
        }
        _previewCache[key] = bmp;
        _previewOrder.AddLast(key);
        while (_previewOrder.Count > 60)
        {
            _previewCache.Remove(_previewOrder.First!.Value);
            _previewOrder.RemoveFirst();
        }
    }

    private static string BuildDetails(ItemViewModel vm)
    {
        var i = vm.Item;
        var lines = new List<string>
        {
            i.FullPath,
            $"{i.DetectedFormat} · {vm.Resolution} · {Formatting.Bytes(i.SizeBytes)}" + (i.HasAlpha ? Loc.Get("Details_Alpha") : string.Empty),
        };
        if (i.DateTaken.HasValue)
        {
            lines.Add(Loc.Format("Details_Taken", i.DateTaken.Value));
        }
        if (!string.IsNullOrEmpty(i.CameraModel))
        {
            lines.Add(Loc.Format("Details_Camera", i.CameraModel));
        }
        if (i.HasGps)
        {
            lines.Add(Loc.Get("Details_Gps"));
        }
        if (!string.IsNullOrEmpty(vm.StateTooltip))
        {
            lines.Add(vm.StateTooltip);
        }
        if (!string.IsNullOrEmpty(vm.OutcomeText))
        {
            lines.Add(vm.OutcomeText);
        }
        return string.Join(Environment.NewLine, lines);
    }
}
