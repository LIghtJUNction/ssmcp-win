using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr CaptionSubclass(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        UIntPtr id, UIntPtr reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(IntPtr hwnd, CaptionSubclass callback, UIntPtr id, UIntPtr reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, CaptionSubclass callback, UIntPtr id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private CaptionSubclass? captionSubclass;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // WPF WindowChrome handles all ordinary chrome hit tests. A native subclass
        // intercepts only our custom maximize rectangle before the WindowChrome hook.
        captionSubclass = HitTestMaximize;
        SetWindowSubclass(hwnd, captionSubclass, new UIntPtr(1), UIntPtr.Zero);
        StateChanged += (_, _) => UpdateCaptionState();
        UpdateCaptionState();
    }

    private IntPtr HitTestMaximize(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam,
        UIntPtr id, UIntPtr reference)
    {
        const uint WmNcDestroy = 0x0082;
        const uint WmNcHitTest = 0x0084;
        const int HtMaxButton = 9;
        if (message == WmNcDestroy && captionSubclass is not null)
            RemoveWindowSubclass(hwnd, captionSubclass, id);

        if (message == WmNcHitTest && MaximizeCaptionButton.IsVisible && MaximizeCaptionButton.IsEnabled)
        {
            long packed = lParam.ToInt64();
            // WM_NCHITTEST coordinates are signed physical pixels (secondary monitors may be negative).
            var screen = new Point(unchecked((short)(packed & 0xffff)), unchecked((short)((packed >> 16) & 0xffff)));
            var point = MaximizeCaptionButton.PointFromScreen(screen);
            if (point.X >= 0 && point.Y >= 0 && point.X < MaximizeCaptionButton.ActualWidth &&
                point.Y < MaximizeCaptionButton.ActualHeight)
                // Windows 11 owns the native Snap Layout flyout for this non-client hit.
                return new IntPtr(HtMaxButton);
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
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
