using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class MainWindow : Window
{
    private const int SizeFrameX = 32;
    private const int SizeFrameY = 33;
    private const int PaddedBorder = 92;

    public MainWindow()
    {
        InitializeComponent();
        PreviewKeyDown += OnPreviewKeyDown;
        StateChanged += (_, _) => UpdateFrameInsets();
        DpiChanged += (_, _) => UpdateFrameInsets();
    }

    private void UpdateFrameInsets()
    {
        if (WindowState != WindowState.Maximized)
        {
            WindowLayout.Margin = new Thickness();
            return;
        }

        var dpi = GetDpiForWindow(new WindowInteropHelper(this).Handle);
        if (dpi == 0)
            return;

        // The padded resize frame sits outside the usable area of a maximized window.
        var padding = GetSystemMetricsForDpi(PaddedBorder, dpi);
        var horizontal = (GetSystemMetricsForDpi(SizeFrameX, dpi) + padding) * 96d / dpi;
        var vertical = (GetSystemMetricsForDpi(SizeFrameY, dpi) + padding) * 96d / dpi;
        WindowLayout.Margin = new Thickness(horizontal, vertical, horizontal, vertical);
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeOrRestoreClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void ShowSystemMenuClick(object sender, RoutedEventArgs e) => OpenSystemMenu();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && e.SystemKey == Key.Space && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            OpenSystemMenu();
            e.Handled = true;
        }
    }

    private void OpenSystemMenu() =>
        SystemCommands.ShowSystemMenu(this, SystemMenuButton.PointToScreen(new Point(0, SystemMenuButton.ActualHeight)));

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int metric, uint dpi);
}
