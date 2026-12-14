using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var answer = MessageBox.Show(this, Loc.Get("Confirm_CloseBusy"), "ImageToImageConverter",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _viewModel.CancelWork();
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

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _viewModel.IsIdle && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (_viewModel.IsIdle && e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            await _viewModel.AddPathsAsync(paths);
        }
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
