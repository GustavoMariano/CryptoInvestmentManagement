using System.Diagnostics;
using System.Text.Json;

namespace CryptoInvestmentManagement.Infra.Diagnostics;

public enum DiagnosticEvent
{
    WalletStartup, WalletRead, PositionWrite, Backup, Restore, MarketRefresh, Export, SettingsRead, SettingsWrite, HistoryWrite
}

public sealed class LocalDiagnosticLog
{
    private const string FileName = "cim.log";
    private readonly string _directory;
    private readonly TimeProvider _clock;
    private readonly int _maximumBytes;
    private readonly object _gate = new();

    public LocalDiagnosticLog(string directory, TimeProvider? clock = null, int maximumBytes = 256 * 1024)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Path.IsPathFullyQualified(directory))
            throw new ArgumentException("Choose an absolute log directory.", nameof(directory));
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 512);
        _directory = Path.GetFullPath(directory);
        _clock = clock ?? TimeProvider.System;
        _maximumBytes = maximumBytes;
    }

    public bool TryWrite(DiagnosticEvent operation, Exception? error = null, int? reason = null, int? httpStatus = null)
    {
        lock (_gate)
            return Write(operation, error, reason, httpStatus);
    }

    private bool Write(DiagnosticEvent operation, Exception? error, int? reason, int? httpStatus)
    {
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(new
            {
                atUtc = _clock.GetUtcNow(),
                operation = operation.ToString(),
                reason,
                httpStatus,
                causes = ReadCauses(error)
            });

            if (data.Length + 1 > _maximumBytes)
                return false;

            Directory.CreateDirectory(_directory);
            using var gate = File.Open(Path.Combine(_directory, "cim.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var active = Path.Combine(_directory, FileName);
            if (File.Exists(active) && new FileInfo(active).Length + data.Length + 1 > _maximumBytes)
            {
                var previous = Path.Combine(_directory, "cim.1.log");
                if (File.Exists(previous))
                    File.Move(previous, Path.Combine(_directory, "cim.2.log"), overwrite: true);
                File.Move(active, previous, overwrite: true);
            }

            using var file = File.Open(active, FileMode.Append, FileAccess.Write, FileShare.Read);
            file.Write(data);
            file.WriteByte((byte)'\n');
            return true;
        }
        catch (Exception logError) when (logError is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("The CIM diagnostic log is unavailable ({0}).", logError.GetType().Name);
            return false;
        }
    }

    private static IReadOnlyList<ExceptionCode> ReadCauses(Exception? error)
    {
        // Keep structured, bounded error metadata. Messages can contain values, paths or request details.
        var causes = new List<ExceptionCode>(4);
        for (var current = error; current is not null && causes.Count < 4; current = current.InnerException)
        {
            var type = current.GetType().Name;
            causes.Add(new ExceptionCode(type[..Math.Min(type.Length, 40)], current.HResult));
        }
        return causes;
    }

    private sealed record ExceptionCode(string Type, int Code);
}
