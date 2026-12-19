using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    protected override void OnSourceInitialized(EventArgs e)
    {
        // Register before the WindowChrome worker takes over normal non-client hit testing.
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(HitTestMaximize);
        StateChanged += (_, _) => UpdateCaptionState();
        UpdateCaptionState();
        base.OnSourceInitialized(e);
    }

    private IntPtr HitTestMaximize(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmNcHitTest = 0x0084;
        const int HtMaxButton = 9;
        if (message != WmNcHitTest || !MaximizeCaptionButton.IsVisible || !MaximizeCaptionButton.IsEnabled)
            return IntPtr.Zero;
        long packed = lParam.ToInt64();
        // WM_NCHITTEST coordinates are signed physical pixels (secondary monitors may be negative).
        var screen = new Point(unchecked((short)(packed & 0xffff)), unchecked((short)((packed >> 16) & 0xffff)));
        var point = MaximizeCaptionButton.PointFromScreen(screen);
        if (point.X < 0 || point.Y < 0 || point.X >= MaximizeCaptionButton.ActualWidth ||
            point.Y >= MaximizeCaptionButton.ActualHeight)
            return IntPtr.Zero;
        handled = true;
        // Windows 11 owns the native Snap Layout flyout for this non-client hit.
        return new IntPtr(HtMaxButton);
    }

    private void UpdateCaptionState()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeCaptionGlyph.Data = Geometry.Parse(maximized
            ? "M7 5 H15 V13 M5 7 H13 V15 H5 Z"
            : "M5 5 H15 V15 H5 Z");
        string label = maximized ? "还原窗口" : "最大化";
        MaximizeCaptionButton.ToolTip = label;
        AutomationProperties.SetName(MaximizeCaptionButton, label);
    }

    private void MinimizeCaption(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void ToggleMaximizeCaption(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseCaption(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
}
