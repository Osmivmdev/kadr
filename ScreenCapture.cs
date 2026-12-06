using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Une photo figée de tous les écrans, en pixels physiques.</summary>
    public sealed class CaptureResult
    {
        public BitmapSource Image;
        public byte[] Pixels;
        public int Stride;
        public int OriginX, OriginY;   // coin haut-gauche du bureau virtuel
        public int Width, Height;
        /// <summary>Fenêtres visibles, de la plus haute à la plus basse, en coordonnées relatives à l'image.</summary>
        public readonly List<Int32Rect> Windows = new List<Int32Rect>();
        /// <summary>Écrans, en coordonnées relatives à l'image.</summary>
        public readonly List<Int32Rect> Monitors = new List<Int32Rect>();
        public DateTime Time;
        /// <summary>Durées mesurées (ms) : inventaire des écrans et fenêtres, copie des pixels.</summary>
        public long EnumMs, BlitMs;

        public Rect Bounds => new Rect(0, 0, Width, Height);

        public Color GetPixel(int x, int y)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return Colors.Black;
            int i = y * Stride + x * 4;
            return Color.FromRgb(Pixels[i + 2], Pixels[i + 1], Pixels[i]);
        }

        public Int32Rect MonitorAt(Point px)
        {
            foreach (var m in Monitors)
                if (px.X >= m.X && px.X < m.X + m.Width && px.Y >= m.Y && px.Y < m.Y + m.Height) return m;
            // Point hors écran (zone morte du bureau virtuel) : écran le plus proche
            Int32Rect best = Monitors.Count > 0 ? Monitors[0] : new Int32Rect(0, 0, Width, Height);
            double bestDist = double.MaxValue;
            foreach (var m in Monitors)
            {
                double cx = Math.Clamp(px.X, m.X, m.X + m.Width), cy = Math.Clamp(px.Y, m.Y, m.Y + m.Height);
                double d = (cx - px.X) * (cx - px.X) + (cy - px.Y) * (cy - px.Y);
                if (d < bestDist) { bestDist = d; best = m; }
            }
            return best;
        }
    }

    public static class ScreenCapture
    {
        /// <summary>Capture tout le bureau virtuel (tous les écrans) en une seule copie GDI.</summary>
        /// <param name="captureBlt">CAPTUREBLT : inutile depuis que le bureau est composé par DWM, et nettement plus lent.</param>
        public static CaptureResult Capture(bool captureBlt = false)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int x = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
            int y = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int w = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
            int h = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);

            var result = new CaptureResult { OriginX = x, OriginY = y, Width = w, Height = h, Time = DateTime.Now };
            CollectMonitors(result);
            CollectWindows(result);
            result.EnumMs = sw.ElapsedMilliseconds;
            sw.Restart();

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hbmp = Native.CreateCompatibleBitmap(screenDc, w, h);
            try
            {
                IntPtr old = Native.SelectObject(memDc, hbmp);
                Native.BitBlt(memDc, 0, 0, w, h, screenDc, x, y, Native.SRCCOPY | (captureBlt ? Native.CAPTUREBLT : 0));
                Native.SelectObject(memDc, old);

                var bi = new Native.BITMAPINFOHEADER
                {
                    biSize = 40,
                    biWidth = w,
                    biHeight = -h, // de haut en bas
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                };
                int stride = w * 4;
                var pixels = new byte[stride * h];
                Native.GetDIBits(memDc, hbmp, 0, (uint)h, pixels, ref bi, 0);

                var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                image.Freeze();
                result.Image = image;
                result.Pixels = pixels;
                result.Stride = stride;
                result.BlitMs = sw.ElapsedMilliseconds;
            }
            finally
            {
                Native.DeleteObject(hbmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
            return result;
        }

        static void CollectMonitors(CaptureResult r)
        {
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Native.RECT rc, IntPtr data) =>
            {
                r.Monitors.Add(new Int32Rect(rc.Left - r.OriginX, rc.Top - r.OriginY, rc.Right - rc.Left, rc.Bottom - rc.Top));
                return true;
            }, IntPtr.Zero);
            if (r.Monitors.Count == 0) r.Monitors.Add(new Int32Rect(0, 0, r.Width, r.Height));
        }

        static void CollectWindows(CaptureResult r)
        {
            uint myPid = (uint)Environment.ProcessId;
            Native.EnumWindows((hwnd, l) =>
            {
                if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return true;
                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == myPid) return true;
                if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;

                if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT rc, 16) != 0)
                    Native.GetWindowRect(hwnd, out rc);

                int left = Math.Max(rc.Left - r.OriginX, 0), top = Math.Max(rc.Top - r.OriginY, 0);
                int right = Math.Min(rc.Right - r.OriginX, r.Width), bottom = Math.Min(rc.Bottom - r.OriginY, r.Height);
                if (right - left < 40 || bottom - top < 40) return true;
                r.Windows.Add(new Int32Rect(left, top, right - left, bottom - top));
                return true;
            }, IntPtr.Zero);
        }
    }
}
