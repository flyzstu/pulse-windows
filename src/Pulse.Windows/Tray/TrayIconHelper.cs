using System.Runtime.InteropServices;
using Pulse.Core.Realtime;

namespace Pulse.Windows.Tray;

/// <summary>
/// Generates a 32x32 Win32 HICON directly from raw BGRA pixel memory without System.Drawing or WinForms.
/// </summary>
public static class TrayIconHelper
{
    public static IntPtr CreateStatusIconHandle(ConnectionState state, bool paused)
    {
        const int size = 32;
        var pixels = new byte[size * size * 4];

        var (dotR, dotG, dotB) = paused
            ? ((byte)148, (byte)163, (byte)184)
            : state switch
            {
                ConnectionState.Connected => ((byte)34, (byte)197, (byte)94),
                ConnectionState.Connecting or ConnectionState.Reconnecting => ((byte)245, (byte)158, (byte)11),
                ConnectionState.AuthFailed => ((byte)239, (byte)68, (byte)68),
                _ => ((byte)148, (byte)163, (byte)184),
            };

        // 1. Blue circular badge (#3B82F6)
        const float cx = 15.5f;
        const float cy = 15.5f;
        const float r = 14.0f;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = x - cx;
                var dy = y - cy;
                var dist = MathF.Sqrt(dx * dx + dy * dy);
                if (dist <= r + 0.5f)
                {
                    var alpha = dist <= r - 0.5f ? 1f : Math.Clamp(r + 0.5f - dist, 0f, 1f);
                    BlendPixel(pixels, size, x, y, 59, 130, 246, (byte)(alpha * 255));
                }
            }
        }

        // 2. White pulse wave polyline
        var pts = new (float X, float Y)[]
        {
            (6f, 16f),
            (11f, 16f),
            (14f, 9f),
            (18f, 22f),
            (21f, 16f),
            (26f, 16f),
        };
        for (var i = 0; i < pts.Length - 1; i++)
        {
            DrawLine(pixels, size, pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, 1.35f, 255, 255, 255);
        }

        // 3. Status dot at bottom-right with white ring
        const float dotX = 25.0f;
        const float dotY = 25.0f;
        for (var y = 18; y < size; y++)
        {
            for (var x = 18; x < size; x++)
            {
                var dx = x - dotX;
                var dy = y - dotY;
                var dist = MathF.Sqrt(dx * dx + dy * dy);
                if (dist <= 5.6f)
                {
                    var alpha = dist <= 4.6f ? 1f : Math.Clamp(5.6f - dist, 0f, 1f);
                    BlendPixel(pixels, size, x, y, 255, 255, 255, (byte)(alpha * 255));
                }

                if (dist <= 4.1f)
                {
                    var alpha = dist <= 3.1f ? 1f : Math.Clamp(4.1f - dist, 0f, 1f);
                    BlendPixel(pixels, size, x, y, dotR, dotG, dotB, (byte)(alpha * 255));
                }
            }
        }

        return CreateHIconFromBgra(pixels, size, size);
    }

    public static void DestroyIconHandle(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero)
        {
            DestroyIcon(hIcon);
        }
    }

    private static void DrawLine(byte[] pixels, int size, float x0, float y0, float x1, float y1, float halfWidth, byte r, byte g, byte b)
    {
        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, x1) - halfWidth - 1));
        var maxX = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(x0, x1) + halfWidth + 1));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, y1) - halfWidth - 1));
        var maxY = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(y0, y1) + halfWidth + 1));

        var dx = x1 - x0;
        var dy = y1 - y0;
        var lenSq = dx * dx + dy * dy;

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var t = lenSq > 0 ? Math.Clamp(((x - x0) * dx + (y - y0) * dy) / lenSq, 0f, 1f) : 0f;
                var px = x0 + t * dx;
                var py = y0 + t * dy;
                var dist = MathF.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                if (dist <= halfWidth + 0.6f)
                {
                    var alpha = dist <= halfWidth - 0.4f ? 1f : Math.Clamp(halfWidth + 0.6f - dist, 0f, 1f);
                    BlendPixel(pixels, size, x, y, r, g, b, (byte)(alpha * 255));
                }
            }
        }
    }

    private static void BlendPixel(byte[] pixels, int size, int x, int y, byte r, byte g, byte b, byte a)
    {
        if (a == 0) return;
        var idx = (y * size + x) * 4;
        var srcA = a / 255f;
        var dstA = pixels[idx + 3] / 255f;
        var outA = srcA + dstA * (1f - srcA);
        if (outA <= 0f) return;

        pixels[idx + 0] = (byte)Math.Clamp((b * srcA + pixels[idx + 0] * dstA * (1f - srcA)) / outA, 0f, 255f);
        pixels[idx + 1] = (byte)Math.Clamp((g * srcA + pixels[idx + 1] * dstA * (1f - srcA)) / outA, 0f, 255f);
        pixels[idx + 2] = (byte)Math.Clamp((r * srcA + pixels[idx + 2] * dstA * (1f - srcA)) / outA, 0f, 255f);
        pixels[idx + 3] = (byte)Math.Clamp(outA * 255f, 0f, 255f);
    }

    private static IntPtr CreateHIconFromBgra(byte[] bgraTopDown, int width, int height)
    {
        var header = new BitmapV5Header
        {
            bV5Size = (uint)Marshal.SizeOf<BitmapV5Header>(),
            bV5Width = width,
            bV5Height = -height, // top-down DIB
            bV5Planes = 1,
            bV5BitCount = 32,
            bV5Compression = 3, // BI_BITFIELDS
            bV5RedMask = 0x00FF0000,
            bV5GreenMask = 0x0000FF00,
            bV5BlueMask = 0x000000FF,
            bV5AlphaMask = 0xFF000000,
        };

        var hdc = GetDC(IntPtr.Zero);
        var hBitmap = IntPtr.Zero;
        var hMono = IntPtr.Zero;
        try
        {
            hBitmap = CreateDIBSection(hdc, ref header, 0, out var bitsPtr, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            Marshal.Copy(bgraTopDown, 0, bitsPtr, bgraTopDown.Length);
            hMono = CreateBitmap(width, height, 1, 1, IntPtr.Zero);

            var iconInfo = new IconInfo
            {
                fIcon = true,
                xHotspot = 0,
                yHotspot = 0,
                hbmMask = hMono,
                hbmColor = hBitmap,
            };
            return CreateIconIndirect(ref iconInfo);
        }
        finally
        {
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (hMono != IntPtr.Zero) DeleteObject(hMono);
            if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapV5Header
    {
        public uint bV5Size;
        public int bV5Width;
        public int bV5Height;
        public ushort bV5Planes;
        public ushort bV5BitCount;
        public uint bV5Compression;
        public uint bV5SizeImage;
        public int bV5XPelsPerMeter;
        public int bV5YPelsPerMeter;
        public uint bV5ClrUsed;
        public uint bV5ClrImportant;
        public uint bV5RedMask;
        public uint bV5GreenMask;
        public uint bV5BlueMask;
        public uint bV5AlphaMask;
        public uint bV5CSType;
        public int bV5Endpoints_RedX, bV5Endpoints_RedY, bV5Endpoints_RedZ;
        public int bV5Endpoints_GreenX, bV5Endpoints_GreenY, bV5Endpoints_GreenZ;
        public int bV5Endpoints_BlueX, bV5Endpoints_BlueY, bV5Endpoints_BlueZ;
        public uint bV5GammaRed;
        public uint bV5GammaGreen;
        public uint bV5GammaBlue;
        public uint bV5Intent;
        public uint bV5ProfileData;
        public uint bV5ProfileSize;
        public uint bV5Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapV5Header pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref IconInfo piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
