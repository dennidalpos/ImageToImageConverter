using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using ImageToImageConverter.Core.Formats;
using ImageToImageConverter.Localization;

namespace ImageToImageConverter.Services;

public interface IDialogService
{
    string[] PickFiles(string? initialFolder);

    string[] PickFolders(string title, string? initialFolder, bool multiselect);

    string? PickSaveFile(string defaultName, string filter);

    bool Confirm(string message, string title, bool warning);

    void ShowError(string message, string title);

    void ShowInfo(string message, string title);

    void OpenWithShell(string path);

    void ShowInExplorer(string path);
}

public sealed class DialogService : IDialogService
{
    private static Window? Owner => Application.Current?.MainWindow;

    public string[] PickFiles(string? initialFolder)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.Get("Dialog_PickFiles"),
            Multiselect = true,
            Filter = FormatRegistry.BuildOpenFileFilter(),
        };
        if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
        {
            dlg.InitialDirectory = initialFolder;
        }
        return dlg.ShowDialog(Owner) == true ? dlg.FileNames : [];
    }

    public string[] PickFolders(string title, string? initialFolder, bool multiselect)
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = multiselect };
        if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
        {
            dlg.InitialDirectory = initialFolder;
        }
        return dlg.ShowDialog(Owner) == true ? dlg.FolderNames : [];
    }

    public string? PickSaveFile(string defaultName, string filter)
    {
        var dlg = new SaveFileDialog { FileName = defaultName, Filter = filter };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public bool Confirm(string message, string title, bool warning) =>
        Show(message, title, MessageBoxButton.YesNo, warning ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    public void ShowError(string message, string title) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK);

    public void ShowInfo(string message, string title) =>
        Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK);

    public void OpenWithShell(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowError(Loc.Format("Error_Open", path, ex.Message), Loc.Get("Menu_Open"));
        }
    }

    public void ShowInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            else if (Directory.Exists(path))
            {
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message, Loc.Get("Explorer_Title"));
        }
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult def) =>
        Owner != null
            ? MessageBox.Show(Owner, message, title, buttons, image, def)
            : MessageBox.Show(message, title, buttons, image, def);
}
