using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Copie rapide d'une zone de l'écran (GDI), avec ou sans le curseur.</summary>
    public sealed class RegionGrabber : IDisposable
    {
        readonly Int32Rect _r;
        readonly IntPtr _screenDc, _memDc, _bmp, _old;
        Native.BITMAPINFOHEADER _bi;

        public int Width => _r.Width;
        public int Height => _r.Height;

        public RegionGrabber(Int32Rect screenRect)
        {
            _r = screenRect;
            _screenDc = Native.GetDC(IntPtr.Zero);
            _memDc = Native.CreateCompatibleDC(_screenDc);
            _bmp = Native.CreateCompatibleBitmap(_screenDc, _r.Width, _r.Height);
            _old = Native.SelectObject(_memDc, _bmp);
            _bi = new Native.BITMAPINFOHEADER { biSize = 40, biWidth = _r.Width, biHeight = -_r.Height, biPlanes = 1, biBitCount = 32 };
        }

        /// <summary>Pixels BGRA de haut en bas (alpha à 255).</summary>
        public byte[] Grab(bool cursor = false)
        {
            Native.BitBlt(_memDc, 0, 0, _r.Width, _r.Height, _screenDc, _r.X, _r.Y, Native.SRCCOPY);
            if (cursor) DrawCursor();
            var px = new byte[_r.Width * _r.Height * 4];
            Native.SelectObject(_memDc, _old);
            Native.GetDIBits(_memDc, _bmp, 0, (uint)_r.Height, px, ref _bi, 0);
            Native.SelectObject(_memDc, _bmp);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return px;
        }

        void DrawCursor()
        {
            var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
            if (!Native.GetCursorInfo(ref ci) || (ci.flags & 1) == 0 || ci.hCursor == IntPtr.Zero) return;
            int hx = 0, hy = 0;
            if (Native.GetIconInfo(ci.hCursor, out var ii))
            {
                hx = ii.xHotspot;
                hy = ii.yHotspot;
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
            }
            Native.DrawIconEx(_memDc, ci.pt.X - hx - _r.X, ci.pt.Y - hy - _r.Y, ci.hCursor, 0, 0, 0, IntPtr.Zero, 3);
        }

        public void Dispose()
        {
            Native.SelectObject(_memDc, _old);
            Native.DeleteObject(_bmp);
            Native.DeleteDC(_memDc);
            Native.ReleaseDC(IntPtr.Zero, _screenDc);
        }
    }

    /// <summary>
    /// Assemble les images successives d'une zone qui défile vers le bas en une seule grande image.
    /// Repère l'en-tête et le pied fixes (barres collantes), ignore la barre de défilement à droite,
    /// puis cherche de combien de lignes le contenu a bougé entre deux images.
    /// </summary>
    public sealed class Stitcher
    {
        public readonly int W, H;
        readonly int _cmpBytes;
        readonly List<byte[]> _chunks = new List<byte[]>();
        byte[] _prev;
        ulong[] _prevHash;
        int _header = -1, _footer;
        int _lastShift;
        int _rows;

        public int Frames { get; private set; }
        public int Height => _rows + Math.Max(0, _footer);
        public int Header => Math.Max(0, _header);
        public int Footer => _footer;
        public int LastShift => _lastShift;

        public Stitcher(int width, int height)
        {
            W = width;
            H = height;
            int ignore = Math.Min(24, width / 8); // barre de défilement
            _cmpBytes = Math.Max(1, width - ignore) * 4;
        }

        (ulong[] Hash, bool[] Uniform) HashRows(byte[] f)
        {
            var hash = new ulong[H];
            var uni = new bool[H];
            int stride = W * 4;
            for (int y = 0; y < H; y++)
            {
                var row = new ReadOnlySpan<byte>(f, y * stride, _cmpBytes);
                ulong h = 14695981039346656037UL;
                var words = MemoryMarshal.Cast<byte, ulong>(row);
                foreach (ulong w in words) { h ^= w; h *= 1099511628211UL; h ^= h >> 29; }
                for (int i = words.Length * 8; i < row.Length; i++) { h ^= row[i]; h *= 1099511628211UL; }
                hash[y] = h;
                var px = MemoryMarshal.Cast<byte, uint>(row);
                uint first = px[0] | 0xFF000000;
                bool u = true;
                for (int i = 1; i < px.Length && u; i++) u = (px[i] | 0xFF000000) == first;
                uni[y] = u;
            }
            return (hash, uni);
        }

        /// <summary>Ajoute une image. Faux si le contenu n'a pas bougé (fin de page) ou n'a pas pu être aligné.</summary>
        public bool Add(byte[] frame)
        {
            int stride = W * 4;
            if (_prev == null)
            {
                _prev = frame;
                _prevHash = HashRows(frame).Hash;
                _chunks.Add((byte[])frame.Clone());
                _rows = H;
                Frames = 1;
                return true;
            }
            var (hash, uni) = HashRows(frame);
            bool same = true;
            for (int y = 0; y < H && same; y++) same = hash[y] == _prevHash[y];
            if (same) return false;

            if (_header < 0)
            {
                int top = 0, bottom = 0, cap = H / 3;
                while (top < cap && hash[top] == _prevHash[top]) top++;
                while (bottom < cap && hash[H - 1 - bottom] == _prevHash[H - 1 - bottom]) bottom++;
                _header = top;
                _footer = bottom;
                if (_footer > 0)
                {
                    // la première image a été gardée entière : on lui retire son pied (remis à la fin)
                    var first = _chunks[0];
                    Array.Resize(ref first, (H - _footer) * stride);
                    _chunks[0] = first;
                    _rows -= _footer;
                }
            }

            int bodyTop = _header, bodyH = H - _header - _footer;
            if (bodyH < 8) return false;
            var candidates = new List<int>();
            for (int d = 1; d < bodyH; d++)
            {
                int n = bodyH - d, mismatches = 0, informative = 0, tolerance = n / 50 + 1;
                if (n < 12) break; // recouvrement trop court pour être fiable
                bool ok = true;
                for (int i = 0; i < n; i++)
                {
                    if (_prevHash[bodyTop + d + i] != hash[bodyTop + i])
                    {
                        if (++mismatches > tolerance) { ok = false; break; }
                    }
                    else if (!uni[bodyTop + i]) informative++;
                }
                if (ok && informative >= Math.Min(6, Math.Max(1, n / 4))) candidates.Add(d);
            }
            if (candidates.Count == 0) return false;
            int shift = candidates[0];
            if (_lastShift > 0)
                foreach (int d in candidates)
                    if (Math.Abs(d - _lastShift) < Math.Abs(shift - _lastShift)) shift = d;

            var chunk = new byte[shift * stride];
            Buffer.BlockCopy(frame, (bodyTop + bodyH - shift) * stride, chunk, 0, chunk.Length);
            _chunks.Add(chunk);
            _rows += shift;
            _lastShift = shift;
            _prev = frame;
            _prevHash = hash;
            Frames++;
            return true;
        }

        /// <summary>L'image assemblée (avec le pied fixe de la dernière image).</summary>
        public BitmapSource Finish(int maxHeight = 40000)
        {
            int stride = W * 4;
            int total = Math.Min(maxHeight, Height);
            var px = new byte[total * stride];
            int offset = 0;
            foreach (var c in _chunks)
            {
                int len = Math.Min(c.Length, px.Length - offset);
                if (len <= 0) break;
                Buffer.BlockCopy(c, 0, px, offset, len);
                offset += len;
            }
            if (_footer > 0 && offset < px.Length)
                Buffer.BlockCopy(_prev, (H - _footer) * stride, px, offset, Math.Min(_footer * stride, px.Length - offset));
            var img = BitmapSource.Create(W, total, 96, 96, PixelFormats.Bgr32, null, px, stride);
            img.Freeze();
            return img;
        }
    }

    /// <summary>Capture avec défilement : Kadr fait défiler la zone sous la souris et assemble les images.</summary>
    public static class ScrollCapture
    {
        public static bool Running { get; private set; }

        public static async Task RunAsync(Int32Rect screenRect, AppSettings s)
        {
            if (Running) return;
            Running = true;
            var pill = new FloatingPill(screenRect, "Défilement en cours…", "Bougez la souris ou appuyez sur Échap pour arrêter.", Icons.Scroll);
            pill.Show();
            int notches = s.ScrollSpeed == "lent" ? 1 : s.ScrollSpeed == "rapide" ? 4 : 2;
            var sw = Stopwatch.StartNew();
            BitmapSource result = null;
            int frames = 0;
            try
            {
                (result, frames) = await Task.Run(() => Loop(screenRect, notches, n => pill.Dispatcher.BeginInvoke(new Action(() => pill.SetDetail($"{n} image{(n > 1 ? "s" : "")} assemblée{(n > 1 ? "s" : "")}…")))));
            }
            catch (Exception ex)
            {
                Log.Write("Défilement : " + ex);
                Toast.Show("Capture avec défilement impossible", ex.Message);
            }
            finally
            {
                pill.Close();
                Running = false;
            }
            if (result == null) return;
            Log.Write($"Défilement : {frames} images, {result.PixelWidth}×{result.PixelHeight} px en {sw.ElapsedMilliseconds} ms");
            if (s.KeepHistory) _ = ImageActions.SaveToHistoryAsync(result, DateTime.Now);
            ResultWindow.ShowImage(result, "Capture avec défilement", $"{result.PixelWidth} × {result.PixelHeight} px · {frames} images assemblées");
        }

        internal static (BitmapSource, int) LoopForTest(Int32Rect r, int notches) => Loop(r, notches, _ => { });

        static (BitmapSource, int) Loop(Int32Rect r, int notches, Action<int> progress)
        {
            using var grab = new RegionGrabber(r);
            var stitch = new Stitcher(r.Width, r.Height);
            Native.GetCursorPos(out var saved);
            int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            bool moved = Native.SetCursorPos(cx, cy);
            Thread.Sleep(120);
            Native.GetCursorPos(out var placed);
            // La fenêtre visée passe au premier plan : la molette lui arrive même si Windows ne fait pas
            // défiler les fenêtres inactives sous la souris.
            var target = GetAncestor(Native.WindowFromPoint(new Native.POINT { X = cx, Y = cy }), 2);
            if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
            Thread.Sleep(80);
            Log.Write($"Défilement : zone {r.X},{r.Y} {r.Width}×{r.Height}, souris placée={moved} en {placed.X},{placed.Y} (visé {cx},{cy})");
            var last = grab.Grab();
            stitch.Add(last);
            int idle = 0;
            for (int i = 0; i < 250 && stitch.Height < 38000; i++)
            {
                if ((GetAsyncKeyState(0x1B) & 0x8000) != 0) { Log.Write("Défilement arrêté : Échap"); break; }
                Native.GetCursorPos(out var p);
                if (Math.Abs(p.X - placed.X) > 6 || Math.Abs(p.Y - placed.Y) > 6) { Log.Write($"Défilement arrêté : souris déplacée en {p.X},{p.Y}"); break; }
                Native.Wheel(-120 * notches);
                // 1. attendre que la page commence à bouger (certaines applis réagissent après 100 à 300 ms)
                byte[] f = null;
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 900)
                {
                    Thread.Sleep(35);
                    var g = grab.Grab();
                    if (!g.AsSpan().SequenceEqual(last)) { f = g; break; }
                }
                if (f == null)
                {
                    if (++idle >= 3) { Log.Write($"Défilement terminé : la page ne bouge plus ({stitch.Frames} images, décalage {stitch.LastShift} px)"); break; }
                    continue;
                }
                // 2. attendre la fin du défilement doux : deux images identiques de suite
                clock.Restart();
                while (clock.ElapsedMilliseconds < 1500)
                {
                    Thread.Sleep(50);
                    var g = grab.Grab();
                    if (g.AsSpan().SequenceEqual(f)) break;
                    f = g;
                }
                last = f;
                if (stitch.Add(f)) { idle = 0; progress(stitch.Frames); }
                else if (++idle >= 3) { Log.Write($"Défilement terminé : alignement impossible ou fin de page ({stitch.Frames} images)"); break; }
            }
            Native.SetCursorPos(saved.X, saved.Y);
            return (stitch.Finish(), stitch.Frames);
        }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    }

    /// <summary>Petite pilule flottante sous la zone (absente des captures), pour suivre une opération.</summary>
    public sealed class FloatingPill : Window
    {
        readonly TextBlock _title, _detail;
        readonly Int32Rect _zone;
        public readonly StackPanel Buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        public FloatingPill(Int32Rect zone, string title, string detail, string icon)
        {
            _zone = zone;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "Kadr";
            SetResourceReference(FontFamilyProperty, "KadrFont");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = Icons.Themed(icon, "KadrAccentText", 20);
            ic.Margin = new Thickness(2, 0, 12, 0);
            ic.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(ic);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _title = Ui.Text(title, 13, FontWeights.SemiBold);
            _detail = Ui.Text(detail, 12, null, "KadrMuted");
            texts.Children.Add(_title);
            texts.Children.Add(_detail);
            row.Children.Add(texts);
            Buttons.Margin = new Thickness(14, 0, 0, 0);
            row.Children.Add(Buttons);
            var card = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 9, 10, 9),
                Margin = new Thickness(16, 10, 16, 22),
                Child = row,
                Effect = Ui.Shadow(22, 6, 0.4)
            };
            card.SetResourceReference(Border.BackgroundProperty, "KadrMenu");
            card.SetResourceReference(Border.BorderBrushProperty, "KadrPanelBorder");
            Content = card;
            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                Native.ExcludeFromCapture(hwnd);
                Native.MakeNoActivate(hwnd);
            };
            Left = -10000;
            Top = -10000;
            Loaded += (s, e) => Place();
        }

        public void SetTitle(string t) => _title.Text = t;
        public void SetDetail(string t) => _detail.Text = t;

        /// <summary>Sous la zone, centrée ; au-dessus s'il n'y a pas la place ; dans la zone en dernier recours.</summary>
        void Place()
        {
            double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var screen = System.Windows.Forms.Screen.FromRectangle(new System.Drawing.Rectangle(_zone.X, _zone.Y, _zone.Width, _zone.Height)).WorkingArea;
            double w = ActualWidth * k, h = ActualHeight * k;
            double x = _zone.X + (_zone.Width - w) / 2;
            double y = _zone.Y + _zone.Height + 4;
            if (y + h > screen.Bottom) y = _zone.Y - h - 4;
            if (y < screen.Top) y = _zone.Y + _zone.Height - h - 8;
            x = Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - w));
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, (int)x, (int)y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }
}
