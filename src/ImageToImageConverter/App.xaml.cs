using System.Windows;
using System.Windows.Threading;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Services;
using ImageToImageConverter.ViewModels;

namespace ImageToImageConverter;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        if (!FormatRegistry.Readable.Any())
        {
            MessageBox.Show(
                "Impossibile caricare i codec immagine inclusi (Magick.NET). Reinstalla o ricompila l'applicazione.",
                "ImageToImageConverter", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var viewModel = new MainViewModel(new DialogService());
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
            "Si è verificato un errore imprevisto:\n\n" + e.Exception.Message,
            "ImageToImageConverter", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
