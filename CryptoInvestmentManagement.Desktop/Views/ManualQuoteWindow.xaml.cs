using System.ComponentModel;
using System.Windows;
using CryptoInvestmentManagement.Desktop.ViewModels;

namespace CryptoInvestmentManagement.Desktop.Views;

public partial class ManualQuoteWindow : Window
{
    private readonly ManualQuoteViewModel _editor;

    public ManualQuoteWindow(ManualQuoteViewModel editor)
    {
        _editor = editor;
        InitializeComponent();
        DataContext = editor;
        _editor.PropertyChanged += OnEditorChanged;
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ManualQuoteViewModel.IsIdle) && _editor.Saved && _editor.IsIdle)
            Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel |= _editor.IsBusy;
    }

    protected override void OnClosed(EventArgs e)
    {
        _editor.PropertyChanged -= OnEditorChanged;
        base.OnClosed(e);
    }
}
