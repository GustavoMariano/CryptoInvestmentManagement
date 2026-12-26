using Google.Android.Material.BottomNavigation;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;

namespace CryptoInvestmentManagement.Mobile;

internal sealed class MobileShellRenderer : ShellRenderer
{
    protected override IShellBottomNavViewAppearanceTracker CreateBottomNavViewAppearanceTracker(ShellItem item) =>
        new TabLabels(this, item);

    private sealed class TabLabels(IShellContext context, ShellItem item)
        : ShellBottomNavViewAppearanceTracker(context, item)
    {
        public override void SetAppearance(BottomNavigationView bottomView, IShellAppearanceElement appearance)
        {
            bottomView.ItemTextAppearanceActive = Resource.Style.CimTabLabel;
            bottomView.ItemTextAppearanceInactive = Resource.Style.CimTabLabel;
            bottomView.SetLabelFontScalingEnabled(true);
            bottomView.SetLabelMaxLines(2);
            base.SetAppearance(bottomView, appearance);
        }
    }
}
