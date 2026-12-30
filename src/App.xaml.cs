using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Ssmcp.Windows;

public partial class App : Application
{
    internal static bool AutoStartMode { get; private set; }

    // Android v0.2.9 AppTheme.fixed(Classic Blue), with Windows text/focus and status roles.
    private static readonly (string Key, uint Dark, uint Light)[] AndroidPalette =
    [
        ("Canvas", 0xFF0D0D11, 0xFFF6F7F9), ("Rail", 0xFF242428, 0xFFF3F3F4),
        ("Surface", 0xFF17171B, 0xFFFFFFFF), ("Stroke", 0xFF323235, 0xFFE5E5E6),
        ("Text", 0xFFF5F5F6, 0xFF14171B), ("Muted", 0xFFB7B7B9, 0xFF5D5F62),
        ("Accent", 0xFFA3BFFF, 0xFF1952CD), ("Tint", 0xFF323746, 0xFFE8EEFA),
        ("Danger", 0xFFFF9C95, 0xFFAB302C), ("Waiting", 0xFFFFB469, 0xFF974718),
        ("OnAccent", 0xFF0D0D11, 0xFFFFFFFF), ("HoverWash", 0x16FFFFFF, 0x10002673),
        ("PressedWash", 0x28FFFFFF, 0x18002673),
        ("SurfaceElevated", 0xFF1E1E24, 0xFFFFFFFF),
        ("AccentSoft", 0x22A3BFFF, 0x1C1952CD),
        ("DangerSoft", 0x22FF9C95, 0x1AAB302C),
        ("WaitingSoft", 0x22FFB469, 0x1E974718),
        ("Success", 0xFF6EE7B7, 0xFF0F7B4C),
        ("SuccessSoft", 0x226EE7B7, 0x1C0F7B4C),
    ];

    private (bool Light, bool Contrast)? appearance;

    protected override void OnStartup(StartupEventArgs e)
    {
        AutoStartMode = e.Args.Any(arg =>
            string.Equals(arg, AutoStartManager.AutoStartFlag, StringComparison.OrdinalIgnoreCase));
        RefreshAppearance();
        SystemEvents.UserPreferenceChanged += AppearanceChanged;
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= AppearanceChanged;
        base.OnExit(e);
    }

    private void AppearanceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            _ = Dispatcher.InvokeAsync(RefreshAppearance, DispatcherPriority.Background);
    }

    private static bool AppsUseLightTheme()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int value && value != 0;
        }
        catch (Exception error) when (error is SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void RefreshAppearance()
    {
        var current = (Light: AppsUseLightTheme(), Contrast: SystemParameters.HighContrast);
        if (appearance == current && !current.Contrast)
            return;
        appearance = current;
        ApplyAndroidAppearance(Resources, current.Light, current.Contrast);
    }

    internal static void ApplyAndroidAppearance(ResourceDictionary resources, bool light, bool highContrast)
    {
        foreach (var (key, darkRgb, lightRgb) in AndroidPalette)
        {
            if (highContrast)
            {
                resources[key] = key switch
                {
                    "Canvas" or "Rail" or "Surface" or "SurfaceElevated" or "Tint" or "AccentSoft" or "DangerSoft" or "WaitingSoft" or "SuccessSoft" => SystemColors.WindowBrush,
                    "HoverWash" or "PressedWash" => Brushes.Transparent,
                    "Accent" => SystemColors.HighlightBrush,
                    "OnAccent" => SystemColors.HighlightTextBrush,
                    _ => SystemColors.WindowTextBrush,
                };
                continue;
            }

            var argb = light ? lightRgb : darkRgb;
            var brush = new SolidColorBrush(Color.FromArgb(
                (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
