using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Clauntrol.Core;

namespace Clauntrol;

/// <summary>
/// Draws the tray icon: a ring filled clockwise from the top by the 5-hour percentage, white
/// or black to match the taskbar, orange from 80 % and red from 95 %, with a Claude-orange dot
/// when a session needs you.
/// </summary>
public static class IconRenderer
{
    public static Bitmap Draw(int size, double? percent, bool needsYou, bool lightTaskbar)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        var normal = lightTaskbar ? Color.FromArgb(0x1A, 0x1A, 0x1A) : Color.FromArgb(0xF3, 0xF3, 0xF3);
        var fill = percent is null ? normal : UsageParser.LevelFor(percent.Value) switch
        {
            Level.Critical => Color.FromArgb(0xFF, 0x45, 0x3A),
            Level.Warn => Color.FromArgb(0xFF, 0x9F, 0x0A),
            _ => normal,
        };
        var width = Math.Max(1.5f, size * 0.14f);
        var inset = size * 0.06f + width / 2;
        var box = new RectangleF(inset, inset, size - 2 * inset, size - 2 * inset);
        using (var track = new Pen(Color.FromArgb(0x70, normal), width)) g.DrawEllipse(track, box);
        var sweep = (float)(Math.Clamp((percent ?? 0) / 100, 0, 1) * 360);
        if (sweep > 0)
        {
            using var arc = new Pen(fill, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(arc, box, -90, sweep);
        }
        if (needsYou)
        {
            var r = size * 0.2f;
            using var dot = new SolidBrush(Color.FromArgb(0xD9, 0x77, 0x57));
            g.FillEllipse(dot, size - 2 * r - 0.5f, 0.5f, 2 * r, 2 * r);
        }
        return bmp;
    }

    /// <summary>An icon handle the tray can show. The caller must destroy the previous one.</summary>
    public static Icon ToIcon(Bitmap bmp, out IntPtr handle)
    {
        handle = bmp.GetHicon();
        return Icon.FromHandle(handle);
    }

    [DllImport("user32.dll")]
    public static extern bool DestroyIcon(IntPtr handle);
}
