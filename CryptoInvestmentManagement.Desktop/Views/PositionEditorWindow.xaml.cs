using System.Windows;
using CryptoInvestmentManagement.Desktop.ViewModels;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class PositionEditorWindow : Window
{
    public PositionEditorWindow(PositionEditorViewModel editor)
    {
        InitializeComponent();
        DataContext = editor;
        editor.Saved += OnSaved;
        Closed += (_, _) => editor.Saved -= OnSaved;
    }

    private void OnSaved(object? sender, EventArgs e) => DialogResult = true;

    private void CloseClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
