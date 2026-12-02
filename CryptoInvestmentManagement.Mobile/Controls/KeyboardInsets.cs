#if ANDROID
using AndroidX.Core.View;
using AndroidRect = Android.Graphics.Rect;
using AndroidView = Android.Views.View;
#endif

namespace CryptoInvestmentManagement.Mobile.Controls;

internal sealed class KeyboardInsets
{
#if ANDROID
    private readonly Grid _layout;
    private AndroidView? _view;
    private readonly int[] _origin = new int[2];
#endif

    public KeyboardInsets(Grid layout)
    {
#if ANDROID
        _layout = layout;
#endif
    }

    public void Attach()
    {
#if ANDROID
        _layout.HandlerChanged += OnHandlerChanged;
        OnHandlerChanged(null, EventArgs.Empty);
#endif
    }

    public void Detach()
    {
#if ANDROID
        _layout.HandlerChanged -= OnHandlerChanged;
        DetachNativeView();
#endif
    }

#if ANDROID
    private void OnHandlerChanged(object? sender, EventArgs args)
    {
        if (ReferenceEquals(_view, _layout.Handler?.PlatformView))
            return;

        DetachNativeView();
        if (_layout.Handler?.PlatformView is not AndroidView view)
            return;

        _view = view;
        if (view.ViewTreeObserver is { IsAlive: true } observer)
            observer.GlobalLayout += OnNativeLayout;
        OnNativeLayout(null, EventArgs.Empty);
    }

    private void DetachNativeView()
    {
        if (_view?.ViewTreeObserver is { IsAlive: true } observer)
            observer.GlobalLayout -= OnNativeLayout;
        _view = null;
        _layout.Padding = Thickness.Zero;
    }

    private void OnNativeLayout(object? sender, EventArgs args)
    {
        if (_view is not { } view)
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

        if (_layout.Padding.Bottom != inset)
            _layout.Padding = new Thickness(0, 0, 0, inset);
    }
#endif
}
