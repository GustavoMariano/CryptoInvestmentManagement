using System.Globalization;
using System.IO;
using System.Windows;
using CryptoInvestmentManagement.Desktop.Localization;
using CryptoInvestmentManagement.Desktop.Views;
using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Infra.Storage;
using CryptoInvestmentManagement.Services.Diagnostics;
using Microsoft.Win32;

namespace CryptoInvestmentManagement.Desktop.Services;

internal static class WalletStartup
{
    public static async Task<bool> PrepareAsync(Window owner, WalletDatabase wallet, LocalDiagnosticLog diagnostics,
        LocalizationSource localization, CancellationToken cancellationToken)
    {
        OperationError? setupFailure = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recovery = false;
            try
            {
                var exists = await Task.Run(() =>
                {
                    if (!wallet.Exists)
                        return false;
                    wallet.ValidateOrUpgrade();
                    return true;
                }, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (exists)
                    return true;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                setupFailure = LogFailure(error, diagnostics);
                recovery = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var prompt = new WalletSetupWindow(owner, localization, recovery, setupFailure);
            if (prompt.ShowDialog() != true)
                return false;

            try
            {
                switch (prompt.Choice)
                {
                    case WalletSetupChoice.Create:
                        await Task.Run(wallet.InitializeNew, cancellationToken);
                        break;
                    case WalletSetupChoice.Import:
                        if (SelectSource(owner, localization, "WalletImport") is { } legacy)
                            await Task.Run(() => wallet.ImportLegacy(legacy), cancellationToken);
                        break;
                    case WalletSetupChoice.Restore:
                        if (SelectSource(owner, localization, "WalletRestore") is { } backup)
                            await Task.Run(() => wallet.RestoreBackupToNewWallet(backup), cancellationToken);
                        break;
                    case WalletSetupChoice.Recover:
                        await RecoverCopyAsync(owner, wallet, diagnostics, localization, cancellationToken);
                        break;
                }
                setupFailure = null;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                setupFailure = LogFailure(error, diagnostics);
                if (recovery)
                    MessageBox.Show(owner, localization.Describe(setupFailure.Value), localization["WalletSetupTitle"],
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private static async Task RecoverCopyAsync(Window owner, WalletDatabase wallet, LocalDiagnosticLog diagnostics,
        LocalizationSource localization, CancellationToken cancellationToken)
    {
        if (SelectSource(owner, localization, "WalletRestore") is not { } backup)
            return;
        var save = new SaveFileDialog
        {
            Title = localization["WalletRecoverCopy"],
            Filter = localization["WalletFileFilter"],
            DefaultExt = ".db",
            AddExtension = true,
            OverwritePrompt = false,
            FileName = "CIM-recovered.db"
        };
        if (save.ShowDialog(owner) != true)
            return;
        if (string.Equals(Path.GetFullPath(save.FileName), wallet.DatabasePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a separate destination for the recovered copy.");

        var destination = new WalletDatabase(save.FileName, diagnostics);
        await Task.Run(() => destination.RestoreBackupToNewWallet(backup), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        MessageBox.Show(owner, string.Format(CultureInfo.CurrentCulture, localization["WalletRecoverySaved"], save.FileName),
            localization["WalletSetupTitle"], MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string? SelectSource(Window owner, LocalizationSource localization, string titleKey)
    {
        var dialog = new OpenFileDialog
        {
            Title = localization[titleKey],
            Filter = localization["WalletFileFilter"],
            CheckFileExists = true,
            Multiselect = false
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private static OperationError LogFailure(Exception error, LocalDiagnosticLog diagnostics)
    {
        var failure = OperationFailure.FromException(error);
        diagnostics.TryWrite(DiagnosticEvent.WalletStartup, error, reason: (int)failure.Kind);
        return failure.Kind;
    }
}
