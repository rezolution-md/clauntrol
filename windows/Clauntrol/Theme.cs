using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Microsoft.Win32;

namespace Clauntrol;

/// <summary>Colours for the flyout, following Windows' light or dark app mode.</summary>
public sealed record Theme(
    bool Dark, Color Background, Color Text, Color Secondary, Color Tertiary, Color Hover,
    Color Track, Color Divider, Color Accent)
{
    public static readonly Color ClaudeOrange = Color.FromRgb(0xD9, 0x77, 0x57);
    public static readonly Color Orange = Color.FromRgb(0xFF, 0x9F, 0x0A);
    public static readonly Color Red = Color.FromRgb(0xFF, 0x45, 0x3A);

    public static Theme Current => FromDark(!ReadLight("AppsUseLightTheme"));

    /// <summary>The taskbar has its own light/dark setting, separate from apps.</summary>
    public static bool TaskbarIsLight => ReadLight("SystemUsesLightTheme");

    public static Theme FromDark(bool dark) => dark
        ? new Theme(true, Color.FromRgb(0x20, 0x20, 0x20), Color.FromRgb(0xF3, 0xF3, 0xF3), Color.FromRgb(0xB8, 0xB8, 0xB8),
                    Color.FromRgb(0x85, 0x85, 0x85), Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF),
                    Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), SystemAccent(Color.FromRgb(0x4C, 0xC2, 0xFF)))
        : new Theme(false, Color.FromRgb(0xF3, 0xF3, 0xF3), Color.FromRgb(0x1A, 0x1A, 0x1A), Color.FromRgb(0x5C, 0x5C, 0x5C),
                    Color.FromRgb(0x8A, 0x8A, 0x8A), Color.FromArgb(0x14, 0x00, 0x00, 0x00), Color.FromArgb(0x1F, 0x00, 0x00, 0x00),
                    Color.FromArgb(0x1A, 0x00, 0x00, 0x00), SystemAccent(Color.FromRgb(0x00, 0x5F, 0xB8)));

    private static bool ReadLight(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue(name) is not int v || v != 0;
        }
        catch { return true; }
    }

    private static Color SystemAccent(Color fallback)
    {
        try
        {
            if (DwmGetColorizationColor(out var argb, out _) == 0)
                return Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }
        catch { }
        return fallback;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint color, out bool opaque);
}
