using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using ImageToImageConverter.Localization;
using ImageToImageConverter.ViewModels;

namespace ImageToImageConverter;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        FocusSearchCommand = new RelayCommand(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        });
        ToggleSelectedCommand = new RelayCommand(ToggleSelected);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.WorkCompleted += (_, _) => FlashIfInactive();
        // Le scritte cambiano larghezza con la lingua: si ricalcola dopo che i testi sono stati aggiornati.
        Loc.Instance.LanguageChanged += (_, _) =>
            Dispatcher.BeginInvoke(FitTopBar, System.Windows.Threading.DispatcherPriority.Loaded);

        var s = viewModel.Settings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (s.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    public ICommand FocusSearchCommand { get; }

    public ICommand ToggleSelectedCommand { get; }

    private void ToggleSelected()
    {
        var rows = FilesGrid.SelectedItems.OfType<ItemViewModel>().Where(v => v.CanConvert).ToList();
        if (rows.Count == 0)
        {
            return;
        }
        bool target = !rows.All(r => r.IsChecked);
        foreach (var r in rows)
        {
            r.IsChecked = target;
        }
    }

    private bool _closingAfterCancel;
    private bool _closeConfirmed;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsBusy && !_closeConfirmed)
        {
            e.Cancel = true;
            if (_closingAfterCancel)
            {
                return;
            }
            var answer = MessageBox.Show(this, Loc.Get("Confirm_CloseBusy"), "ImageToImageConverter",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
            _closingAfterCancel = true;
            _viewModel.CancelWork();
            _ = CloseWhenIdleAsync();
            return;
        }

        var s = _viewModel.Settings;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            s.WindowWidth = Width;
            s.WindowHeight = Height;
        }
        _viewModel.SaveSettings();
        base.OnClosing(e);
    }

    /// <summary>
    /// Waits for the cancelled work to stop before closing: files being written finish or are
    /// removed instead of leaving hidden temp files behind when the process exits.
    /// </summary>
    private async Task CloseWhenIdleAsync()
    {
        IsEnabled = false;
        await _viewModel.WaitForIdleAsync(TimeSpan.FromSeconds(30));
        _closeConfirmed = true;
        Close();
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        bool accept = _viewModel.IsIdle && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        // With an empty list the empty state already invites the drop; the overlay is for a full list.
        DropOverlay.Visibility = accept && _viewModel.HasItems ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    // Leaving the window or cancelling the drag with Esc hides the overlay. Moving between elements
    // of the window also raises DragLeave, but the DragEnter/DragOver that follow at once show it again.
    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (_viewModel.IsIdle && e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            await _viewModel.AddPathsAsync(paths);
        }
    }

    private void OnSettingsOpened(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => LanguageCombo.Focus(), System.Windows.Threading.DispatcherPriority.Input);

    /// <summary>When an analysis or a conversion ends while the user is elsewhere, the taskbar button flashes until the window is activated.</summary>
    private void FlashIfInactive()
    {
        if (IsActive || !IsLoaded)
        {
            return;
        }
        var info = new NativeMethods.FLASHWINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.FLASHWINFO>(),
            hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle,
            dwFlags = NativeMethods.FLASHW_TRAY | NativeMethods.FLASHW_TIMERNOFG,
        };
        NativeMethods.FlashWindowEx(ref info);
    }

    private static class NativeMethods
    {
        public const uint FLASHW_TRAY = 0x2;
        public const uint FLASHW_TIMERNOFG = 0xC;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        public struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
    }

    /// <summary>
    /// Se la barra superiore non ci sta, nasconde prima il sottotitolo e poi le scritte di Aggiungi file,
    /// Aggiungi cartella e Svuota elenco, che restano icone con tooltip e nome per l'automazione.
    /// </summary>
    private void OnTopBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            FitTopBar();
        }
    }

    private void FitTopBar()
    {
        TextBlock[] labels = [AddFilesText, AddFoldersText, ClearText];
        SetTopBarMode(subtitle: true, labels, text: true);
        if (TopBarWidth() > TopBar.ActualWidth)
        {
            SetTopBarMode(subtitle: false, labels, text: true);
            if (TopBarWidth() > TopBar.ActualWidth)
            {
                SetTopBarMode(subtitle: false, labels, text: false);
            }
        }
    }

    private void SetTopBarMode(bool subtitle, TextBlock[] labels, bool text)
    {
        AppSubtitle.Visibility = subtitle ? Visibility.Visible : Visibility.Collapsed;
        foreach (var label in labels)
        {
            label.Visibility = text ? Visibility.Visible : Visibility.Collapsed;
            // L'icona accanto alla scritta ha un margine destro che senza scritta non serve.
            if (VisualTreeHelper.GetParent(label) is Panel { Children: [FrameworkElement icon, ..] })
            {
                icon.Margin = text ? new Thickness(0, 0, 8, 0) : new Thickness(0);
            }
        }
    }

    /// <summary>Larghezza che i controlli della barra chiederebbero senza limiti.</summary>
    private double TopBarWidth()
    {
        double width = 0;
        foreach (UIElement child in TopBar.Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            width += child.DesiredSize.Width;
        }
        return width;
    }

    private ScrollViewer? _gridScroller;

    /// <summary>
    /// Quando la griglia è troppo stretta per le larghezze minime delle colonne, nasconde prima Dimensione,
    /// poi Risoluzione, poi Cartella, così non serve lo scorrimento orizzontale. Le informazioni restano
    /// nel pannello di anteprima e nel report CSV.
    /// </summary>
    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            FitGridColumns();
        }
    }

    private void FitGridColumns()
    {
        if (_gridScroller == null && FindChild<ScrollViewer>(FilesGrid) is { } scroller)
        {
            // La barra verticale che compare o sparisce cambia lo spazio per le colonne.
            _gridScroller = scroller;
            scroller.ScrollChanged += (_, e) =>
            {
                if (e.ViewportWidthChange != 0)
                {
                    FitGridColumns();
                }
            };
        }
        // Larghezza utile per le colonne, senza bordi e barra verticale.
        double available = _gridScroller is { ViewportWidth: > 0 } sv ? sv.ViewportWidth : FilesGrid.ActualWidth - 20;
        DataGridColumn[] optional = [SizeColumn, ResolutionColumn, FolderColumn];
        double required = FilesGrid.Columns.Except(optional).Sum(c => c.MinWidth);
        // Si mostrano a partire dall'ultima da nascondere (Cartella) finché c'è posto.
        for (int i = optional.Length - 1; i >= 0; i--)
        {
            var column = optional[i];
            bool fits = required + column.MinWidth <= available;
            column.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
            if (fits)
            {
                required += column.MinWidth;
            }
            else
            {
                for (int j = i - 1; j >= 0; j--)
                {
                    optional[j].Visibility = Visibility.Collapsed;
                }
                break;
            }
        }
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }
            if (FindChild<T>(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(FilesGrid, source) is DataGridRow row &&
            row.Item is ItemViewModel vm)
        {
            _viewModel.OpenItemCommand.Execute(vm);
        }
    }
}
