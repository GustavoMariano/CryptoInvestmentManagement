#if ANDROID
using AndroidX.Core.View;
using AndroidRect = Android.Graphics.Rect;
using AndroidView = Android.Views.View;
using Android.Text.Method;
using Android.Widget;
#endif

namespace CryptoInvestmentManagement.Mobile.Views;

public partial class PositionEditorPage : ContentPage
{
    internal PositionEditorPage() => InitializeComponent();

    private void ConfigureNumericInput(object? sender, FocusEventArgs args)
    {
#if ANDROID
        if (args.IsFocused && sender is Entry { IsReadOnly: false, Handler.PlatformView: EditText input })
        {
            // The Android keyboard locale can differ from the app's financial input culture.
            var keyboardType = input.InputType;
            input.KeyListener = DigitsKeyListener.GetInstance("0123456789+-.,");
            input.SetRawInputType(keyboardType);
        }
#endif
    }

#if ANDROID
    private AndroidView? _editorView;
    private readonly int[] _origin = new int[2];

    protected override void OnAppearing()
    {
        base.OnAppearing();
        EditorLayout.HandlerChanged += OnEditorHandlerChanged;
        AttachEditorView();
    }

    protected override void OnDisappearing()
    {
        EditorLayout.HandlerChanged -= OnEditorHandlerChanged;
        DetachEditorView();
        base.OnDisappearing();
    }

    private void OnEditorHandlerChanged(object? sender, EventArgs e) => AttachEditorView();

    private void AttachEditorView()
    {
        if (ReferenceEquals(_editorView, EditorLayout.Handler?.PlatformView))
            return;

        DetachEditorView();
        if (EditorLayout.Handler?.PlatformView is not AndroidView view)
            return;

        _editorView = view;
        if (view.ViewTreeObserver is { IsAlive: true } observer)
            observer.GlobalLayout += OnNativeLayout;
        OnNativeLayout(null, EventArgs.Empty);
    }

    private void DetachEditorView()
    {
        if (_editorView?.ViewTreeObserver is { IsAlive: true } observer)
            observer.GlobalLayout -= OnNativeLayout;
        _editorView = null;
        EditorLayout.Padding = Thickness.Zero;
    }

    private void OnNativeLayout(object? sender, EventArgs args)
    {
        if (_editorView is not { } view)
            return;

        var inset = 0d;
        if (ViewCompat.GetRootWindowInsets(view)?.IsVisible(WindowInsetsCompat.Type.Ime()) == true)
        {
            using var frame = new AndroidRect();
            view.GetWindowVisibleDisplayFrame(frame);
            view.GetLocationOnScreen(_origin);
            var overlap = Math.Max(0, _origin[1] + view.Height - frame.Bottom);
            inset = overlap / (double)view.Resources!.DisplayMetrics!.Density;
        }

        if (EditorLayout.Padding.Bottom != inset)
            EditorLayout.Padding = new Thickness(0, 0, 0, inset);
    }
#endif
}
