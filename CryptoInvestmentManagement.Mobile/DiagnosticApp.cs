namespace CryptoInvestmentManagement.Mobile;

public sealed class DiagnosticApp(DiagnosticPage page) : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(page) { Title = "CIM Mobile POC" };
        window.Created += (_, _) => page.CheckPreviousRun();
        window.Activated += (_, _) => page.SetForeground(true);
        window.Resumed += (_, _) => page.SetForeground(true);
        window.Deactivated += (_, _) => page.SetForeground(false);
        window.Stopped += (_, _) => page.SetForeground(false);
        window.Destroying += (_, _) => page.SetForeground(false);
        return window;
    }
}
