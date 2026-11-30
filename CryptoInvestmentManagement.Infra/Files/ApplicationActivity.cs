namespace CryptoInvestmentManagement.Infra.Files;

public static class ApplicationActivity
{
    // Keep the marker alive until process exit, including shutdown of background work.
    private static readonly Mutex Running = new(false, @"Global\CIM.Application.6712D77F");

    public static bool IsMaintenanceInProgress()
    {
        GC.KeepAlive(Running);
        if (!Mutex.TryOpenExisting(@"Global\CIM.Maintenance.6712D77F", out var maintenance))
            return false;

        maintenance.Dispose();
        return true;
    }
}
