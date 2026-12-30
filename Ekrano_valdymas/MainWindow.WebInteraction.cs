using System.Windows;
using System.Windows.Media;

namespace Ekrano_valdymas;
public partial class MainWindow
{
    private bool webPageIdle;

    private void UpdateWebPageLayout() => UpdateWebPageLayout(false);

    private Action<double>? UpdateWebPageLayout(bool prepareTransition)
    {
#if PRODUCT_DIAGNOSTICS
        if(freezeWebLayoutForProbe)return null;
#endif
        // In compact Web mode the 104-DIP rail meets the exterior edge of the
        // 124-DIP canvas. Keep the unused 20 DIP on its page-facing side.
        bool joined = activeBrowser != null && isCompact;
        bool atTop = compactDockEdge == DockEdge.Top;
#if PRODUCT_DIAGNOSTICS
        if(!Environment.GetCommandLineArgs().Contains("--freeze-web-decoration"))
#endif
        {
        dashboardCanvas.SetValue(CommonMetal.FullWidthFrameProperty, joined);
        dashboardBackdrop.Visibility = joined ? Visibility.Collapsed : Visibility.Visible;
        var margin = joined ? new Thickness(0, atTop ? 0 : 20, 0, atTop ? 20 : 0) : new Thickness(10);
        if (dashboardContentFrame.Margin != margin) dashboardContentFrame.Margin = margin;
        // The rail fills the compact Web width, but the hidden modules keep
        // their expanded inset and material origin ready for the first reveal.
        widgetsGrid.Margin=joined?new Thickness(10,atTop?10:-10,10,0):new Thickness(0);
        quickLaunchBar.SetWebOuterCorners(joined,atTop);
        }
        if (activeBrowser is not { } browser || browser.InteractionInProgress) return null;
        if(compactTransitionTarget.HasValue && !prepareTransition)return null;
        if(!GetWindowRect(browser.GetNativeHandle(),out NativeRect web))return null;
        browser.SetOuterCorners(web.Right-web.Left,web.Bottom-web.Top,Math.Max(1,(int)Math.Round((web.Right-web.Left)*15d/1920)));
        // The reveal clock interpolates toward these resting bounds. Do not
        // resize the player before the panel moves or after it has stopped.
        bool targetCompact=compactTransitionTarget??isCompact;
        double reservedHeight=(web.Right-web.Left)*(targetCompact?104d:ExpandedDashboardCanvasHeight)/1920d;
        Rect? tabs = new Rect(web.Left,atTop?web.Top:web.Bottom-reservedHeight,
            Math.Max(1,web.Right-web.Left),reservedHeight);
        if(prepareTransition)return browser.PrepareDashboardPageTransition(!webPageIdle,tabs,atTop);
        browser.SetPageInteractionState(!webPageIdle, tabs, atTop);
        return null;
    }

    private void SetWebBarsAutoHide(bool enabled)
    {
        autoDashHideEnabled = enabled;
        autoDashHideMenuItem.IsChecked = enabled;
        if (activeBrowser is { } browser) browser.AutoHideBarsEnabled = enabled;
        MarkLocalActivity();
        SaveWindowSettings();
    }
}
