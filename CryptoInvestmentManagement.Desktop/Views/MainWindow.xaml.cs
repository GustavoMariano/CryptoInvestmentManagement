using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using CryptoInvestmentManagement.Desktop.ViewModels;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class MainWindow : Window
{
    private const int SizeFrameX = 32;
    private const int SizeFrameY = 33;
    private const int PaddedBorder = 92;
    private MainViewModel? _observedModel;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) => ObservePage(null);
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

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        ObservePage(e.NewValue as MainViewModel);

    private void ObservePage(MainViewModel? model)
    {
        if (_observedModel is not null)
            _observedModel.PropertyChanged -= OnPageChanged;
        _observedModel = model;
        if (_observedModel is not null)
            _observedModel.PropertyChanged += OnPageChanged;
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentPage))
            PageScroll.ScrollToTop();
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
