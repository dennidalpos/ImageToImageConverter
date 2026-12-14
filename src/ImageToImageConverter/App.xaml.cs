using System.Windows;
using System.Windows.Threading;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Core.Settings;
using ImageToImageConverter.Localization;
using ImageToImageConverter.Services;
using ImageToImageConverter.ViewModels;

namespace ImageToImageConverter;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var settings = SettingsStore.Load();
        Loc.Instance.Apply(settings.Language);

        if (!FormatRegistry.Readable.Any())
        {
            MessageBox.Show(
                Loc.Get("Error_Codecs"),
                "ImageToImageConverter", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var viewModel = new MainViewModel(new DialogService(), settings);
        var window = new MainWindow(viewModel);
        MainWindow = window;
        window.Show();

        if (e.Args.Length > 0)
        {
            _ = viewModel.AddPathsAsync(e.Args);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(
            Loc.Format("Error_Unexpected", e.Exception.Message),
            "ImageToImageConverter", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
