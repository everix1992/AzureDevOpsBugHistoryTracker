using System.Drawing;
using System.Drawing.Drawing2D;

namespace BugTracker.App.Tray;

/// <summary>Tray icons drawn at runtime; they live as long as the process.</summary>
public static class TrayIcons
{
    private static readonly Lazy<Icon> NormalIcon = new(() => Draw(Color.FromArgb(0x1F, 0x7A, 0x4D)));
    private static readonly Lazy<Icon> FailedIcon = new(() => Draw(Color.FromArgb(0xC0, 0x39, 0x2B)));

    public static Icon Normal => NormalIcon.Value;
    public static Icon Failed => FailedIcon.Value;

    private static Icon Draw(Color fill)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(fill);
            g.FillEllipse(brush, 1, 1, 30, 30);
            using var font = new Font(FontFamily.GenericSansSerif, 15, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("B", font, Brushes.White, new RectangleF(0, 0, 32, 32), format);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }
}
