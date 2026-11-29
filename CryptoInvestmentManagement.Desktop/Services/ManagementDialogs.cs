using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Views;
using Microsoft.Win32;

namespace CryptoInvestmentManagement.Desktop.Services;

public interface IManagementDialogs
{
    string? ChooseBackupDestination();
    string? ChooseBackupSource();
    bool Confirm(string titleKey, string detail, string noticeKey, string actionKey, string automationId);
    void OpenFolder(string path);
    void OpenExternalLink(Uri address);
}

public sealed class ManagementDialogs(Func<Window?> owner, LocalizationSource texts, string? initialDirectory = null)
    : IManagementDialogs
{
    public string? ChooseBackupDestination()
    {
        var picker = new SaveFileDialog
        {
            Title = texts["BackupCreate"], Filter = texts["WalletFileFilter"], FileName = "CIM-backup.db",
            InitialDirectory = initialDirectory ?? "", CheckPathExists = true, AddExtension = true, DefaultExt = ".db",
            OverwritePrompt = false
        };
        return (owner() is { } window ? picker.ShowDialog(window) : picker.ShowDialog()) == true ? picker.FileName : null;
    }

    public string? ChooseBackupSource()
    {
        var picker = new OpenFileDialog
        {
            Title = texts["BackupRestore"], Filter = texts["WalletFileFilter"], InitialDirectory = initialDirectory ?? "",
            CheckFileExists = true
        };
        return (owner() is { } window ? picker.ShowDialog(window) : picker.ShowDialog()) == true ? picker.FileName : null;
    }

    public bool Confirm(string titleKey, string detail, string noticeKey, string actionKey, string automationId)
    {
        var dialog = new PositionConfirmationWindow(texts[titleKey], detail, texts[noticeKey], texts[actionKey], automationId)
        {
            Language = XmlLanguage.GetLanguage(texts.Culture.IetfLanguageTag)
        };
        if (owner() is { IsVisible: true } window)
            dialog.Owner = window;
        return dialog.ShowDialog() == true;
    }

    public void OpenFolder(string path)
    {
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException();
        using var explorer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public void OpenExternalLink(Uri address)
    {
        using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
    }
}
