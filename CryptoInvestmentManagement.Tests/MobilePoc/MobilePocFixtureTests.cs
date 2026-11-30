using CryptoInvestmentManagement.Mobile.Diagnostics;
using Xunit;

namespace CryptoInvestmentManagement.Tests.MobilePoc;

public sealed class MobilePocFixtureTests
{
    [Fact]
    public async Task SharedDiagnosticFixtureMatchesWindowsReference()
    {
        var root = Directory.CreateTempSubdirectory("CIM-M002-host-");
        try
        {
            var run = await new PocRunner(root.FullName).ExecuteAsync(_ => { }, TestContext.Current.CancellationToken);
            Assert.All(run.Checks, check => Assert.True(check.Status == PocStatus.Pass, $"{check.Name}: {check.Detail}"));
            Assert.Equal(new decimal?[] { 192.5m, null, 192.5m, 192.5m }, run.Charts!.History);
            Assert.Equal(2, run.Charts.Allocation.Count);
            var fixture = Environment.GetEnvironmentVariable("CIM_M002_IMPORT_FIXTURE");
            if (!string.IsNullOrWhiteSpace(fixture))
                PocScenario.RestoreFixture(fixture, Path.Combine(root.FullName, "received.db"));

            var output = Environment.GetEnvironmentVariable("CIM_M002_EXPORT_FIXTURES");
            if (!string.IsNullOrWhiteSpace(output))
            {
                var target = Path.GetFullPath(output);
                var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
                Assert.StartsWith(temp, target, StringComparison.OrdinalIgnoreCase);
                Directory.CreateDirectory(target);
                File.Copy(run.Paths.Backup, Path.Combine(target, "CIM-M002-Desktop.db"), overwrite: true);
                File.Copy(run.Paths.Csv, Path.Combine(target, "CIM-M002-Desktop.csv"), overwrite: true);
                File.Copy(run.Paths.Xlsx, Path.Combine(target, "CIM-M002-Desktop.xlsx"), overwrite: true);
                File.WriteAllLines(Path.Combine(target, "host-results.txt"),
                    run.Checks.Select(check => $"{check.Status} | {check.Name} | {check.Elapsed.TotalMilliseconds:F0} ms | {check.Detail}"));
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PreCanceledFixtureDoesNotCreateAWallet()
    {
        var root = Directory.CreateTempSubdirectory("CIM-M002-canceled-");
        try
        {
            var run = await new PocRunner(root.FullName).ExecuteAsync(_ => { }, new CancellationToken(canceled: true));
            Assert.All(run.Checks, check => Assert.Equal(PocStatus.NotRun, check.Status));
            Assert.False(File.Exists(run.Paths.Wallet));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
