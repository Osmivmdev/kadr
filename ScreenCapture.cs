using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>A frozen picture of every monitor, in physical pixels.</summary>
    public sealed class CaptureResult
    {
        public BitmapSource Image;
        public byte[] Pixels;
        public int Stride;
        public int OriginX, OriginY;   // top-left corner of the virtual desktop
        public int Width, Height;
        /// <summary>Visible windows, from topmost to bottommost, in coordinates relative to the image.</summary>
        public readonly List<Int32Rect> Windows = new List<Int32Rect>();
        /// <summary>Monitors, in coordinates relative to the image.</summary>
        public readonly List<Int32Rect> Monitors = new List<Int32Rect>();
        public DateTime Time;
        /// <summary>Measured durations (ms): inventory of monitors and windows, pixel copy.</summary>
        public long EnumMs, BlitMs;
        /// <summary>A capture of the history opened again to annotate it: its place on the frozen screen (null: a real capture).</summary>
        public Int32Rect? Reopened;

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
            // Point off screen (dead zone of the virtual desktop): nearest monitor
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
        /// <summary>Captures the whole virtual desktop (every monitor) in a single GDI copy.</summary>
        /// <param name="captureBlt">CAPTUREBLT: useless since the desktop is composed by DWM, and much slower.</param>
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

        /// <summary>
        /// Lays an image of the history on the frozen screen, centered on the monitor under the mouse (or else on a
        /// monitor large enough), to annotate it again. Transparent parts are laid on white. False if no monitor can
        /// hold it at its real size.
        /// </summary>
        public static bool Embed(CaptureResult cap, BitmapSource img, Point cursorPx)
        {
            int w = img.PixelWidth, h = img.PixelHeight;
            bool Fits(Int32Rect m) => m.Width >= w && m.Height >= h;
            var under = cap.MonitorAt(cursorPx);
            Int32Rect? target = Fits(under) ? under : cap.Monitors.Where(Fits).OrderByDescending(m => (long)m.Width * m.Height).Cast<Int32Rect?>().FirstOrDefault();
            if (target is not Int32Rect mon) return false;
            var place = new Int32Rect(mon.X + (mon.Width - w) / 2, mon.Y + (mon.Height - h) / 2, w, h);

            var src = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            var px = new byte[w * h * 4];
            src.CopyPixels(px, w * 4, 0);
            for (int y = 0; y < h; y++)
            {
                int d = (place.Y + y) * cap.Stride + place.X * 4, s = y * w * 4;
                for (int x = 0; x < w; x++, d += 4, s += 4)
                {
                    int a = px[s + 3];
                    cap.Pixels[d] = (byte)((px[s] * a + 255 * (255 - a)) / 255);
                    cap.Pixels[d + 1] = (byte)((px[s + 1] * a + 255 * (255 - a)) / 255);
                    cap.Pixels[d + 2] = (byte)((px[s + 2] * a + 255 * (255 - a)) / 255);
                }
            }
            var image = BitmapSource.Create(cap.Width, cap.Height, 96, 96, PixelFormats.Bgr32, null, cap.Pixels, cap.Stride);
            image.Freeze();
            cap.Image = image;
            cap.Reopened = place;
            cap.Time = DateTime.Now;
            return true;
        }

        /// <summary>Can an image of this size be annotated again on one of the monitors (at its real size)?</summary>
        public static bool FitsOnAMonitor(int width, int height) =>
            System.Windows.Forms.Screen.AllScreens.Any(s => s.Bounds.Width >= width && s.Bounds.Height >= height);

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
