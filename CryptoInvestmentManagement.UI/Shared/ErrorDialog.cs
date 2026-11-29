using CryptoInvestmentManagement.Infra.Diagnostics;
using CryptoInvestmentManagement.Services.Diagnostics;

namespace CryptoInvestmentManagement.UI.Shared;

internal static class ErrorDialog
{
    internal static void Show(IWin32Window? owner, string title, Exception error, LocalDiagnosticLog? diagnostics,
        DiagnosticEvent operation)
    {
        var failure = OperationFailure.FromException(error);
        diagnostics?.TryWrite(operation, failure.Cause, reason: (int)failure.Kind);
        var detail = failure.Kind switch
        {
            OperationError.DestinationExists => "Choose a new file name. The existing file was preserved.",
            OperationError.MissingFile => "The file or its folder could not be found.",
            OperationError.AccessDenied => "Check the file and folder permissions.",
            OperationError.Busy => "The file is in use. Close the other application and try again.",
            OperationError.StaleSnapshot => "The wallet changed. Reload it before trying again.",
            OperationError.InvalidData when operation == DiagnosticEvent.Export
                => "The data cannot be represented in this format. Try CSV.",
            OperationError.InvalidData => "The file may be damaged or use an unsupported format.",
            OperationError.Validation => "Check the values or file name and try again.",
            OperationError.Storage => "The local database could not complete the operation.",
            OperationError.Io => "The file operation failed. Check the folder and available disk space.",
            OperationError.Cancelled => "The operation was interrupted.",
            _ => "An unexpected error occurred. Check the local diagnostic log."
        };

        MessageBox.Show(owner, detail, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
