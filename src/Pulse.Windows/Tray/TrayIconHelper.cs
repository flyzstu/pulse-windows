using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Pulse.Core.Realtime;

namespace Pulse.Windows.Tray;

/// <summary>
/// Renders crisp programmatic 32x32 tray icons reflecting Pulse connection state,
/// eliminating external .ico asset dependencies.
/// </summary>
public static class TrayIconHelper
{
    public static Icon CreateStatusIcon(ConnectionState state, bool paused)
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Background rounded circle (Pulse indigo)
        using var bgBrush = new SolidBrush(Color.FromArgb(255, 59, 130, 246));
        g.FillEllipse(bgBrush, 2, 2, 28, 28);

        // Stylized pulse wave inside
        using var wavePen = new Pen(Color.White, 2.6f)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
        };
        g.DrawLines(wavePen, new[]
        {
            new PointF(6f, 16.5f),
            new PointF(11f, 16.5f),
            new PointF(14f, 9.5f),
            new PointF(18f, 22.5f),
            new PointF(21f, 16.5f),
            new PointF(26f, 16.5f),
        });

        // Status dot at bottom-right
        var dotColor = paused
            ? Color.FromArgb(255, 148, 163, 184)
            : state switch
            {
                ConnectionState.Connected => Color.FromArgb(255, 34, 197, 94),
                ConnectionState.Connecting or ConnectionState.Reconnecting => Color.FromArgb(255, 245, 158, 11),
                ConnectionState.AuthFailed => Color.FromArgb(255, 239, 68, 68),
                _ => Color.FromArgb(255, 148, 163, 184),
            };

        using var borderBrush = new SolidBrush(Color.White);
        using var dotBrush = new SolidBrush(dotColor);
        g.FillEllipse(borderBrush, 20, 20, 11, 11);
        g.FillEllipse(dotBrush, 21.5f, 21.5f, 8f, 8f);

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
