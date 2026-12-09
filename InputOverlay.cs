using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Clics et raccourcis dans les vidéos et les GIF : un cercle qui s'élargit à chaque clic (un point plein
    /// tant que le bouton reste enfoncé) et les raccourcis en touches, en bas de la zone.
    /// Les lettres tapées seules ne sont jamais montrées (mots de passe) : seulement les raccourcis
    /// (avec Ctrl, Alt ou Win) et les touches spéciales (Entrée, Échap, Tab, Suppr, flèches, F1…).
    /// Tout est dessiné dans les images enregistrées, rien à l'écran.
    /// </summary>
    public sealed class InputOverlay : IDisposable
    {
        const double RippleMs = 450, BadgeMs = 1300, FadeMs = 250;
        public static readonly Color LeftColor = Color.FromRgb(0xFF, 0xB8, 0x00);
        public static readonly Color RightColor = Color.FromRgb(0xFF, 0x45, 0x3A);

        readonly Int32Rect _zone;
        readonly bool _showClicks, _showKeys;
        readonly double _k;
        readonly Dispatcher _ui;
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly object _lock = new object();
        readonly List<(Point P, long T, bool Right)> _clicks = new List<(Point, long, bool)>();
        readonly HashSet<int> _keysDown = new HashSet<int>();
        bool _leftHeld, _rightHeld;
        Point _cursor;
        Badge _badge;
        int _badgeSeq, _renderSeq;
        string _lastText;
        int _repeat;
        long _lastKeyT = long.MinValue / 2;

        sealed class Badge { public byte[] Px; public int W, H; public long T; }

        public InputOverlay(Int32Rect zone, bool clicks, bool keys, Dispatcher ui)
        {
            _zone = zone;
            _showClicks = clicks;
            _showKeys = keys;
            _ui = ui;
            double dpi = 96;
            try { dpi = GetDpiForSystem(); } catch { }
            _k = Math.Clamp(dpi / 96.0, 1, 3);
            _mouseProc = MouseProc;
            _keyProc = KeyProc;
        }

        public bool Active => _showClicks || _showKeys;

        // ------------------------------------------------------------------ événements

        /// <summary>Bouton de souris enfoncé ou relâché, en pixels de l'écran.</summary>
        internal void OnButton(Point screen, bool down, bool right)
        {
            if (!_showClicks) return;
            lock (_lock)
            {
                _cursor = screen;
                if (right) _rightHeld = down; else _leftHeld = down;
                if (down) _clicks.Add((screen, _clock.ElapsedMilliseconds, right));
            }
        }

        internal void OnMove(Point screen)
        {
            if (!_showClicks) return;
            lock (_lock) _cursor = screen;
        }

        /// <summary>Touche enfoncée (vk) avec l'état des modificateurs ; la répétition automatique est ignorée.</summary>
        internal void OnKeyDown(int vk, bool ctrl, bool alt, bool shift, bool win, bool altGr)
        {
            if (!_showKeys) return;
            var keys = Describe(vk, ctrl, alt, shift, win, altGr);
            if (keys != null) ShowKeys(keys);
        }

        /// <summary>
        /// Les touches à montrer, ou null pour une frappe ordinaire (lettre, chiffre, Maj + lettre, AltGr + touche) :
        /// celles-là ne s'affichent jamais, elles peuvent former un mot de passe.
        /// </summary>
        internal static string[] Describe(int vk, bool ctrl, bool alt, bool shift, bool win, bool altGr)
        {
            if (IsModifier(vk)) return null;
            if (altGr) return null;
            string key = KeyName(vk);
            if (key == null) return null;
            if (!(ctrl || alt || win) && !IsSpecial(vk)) return null;
            var parts = new List<string>();
            if (ctrl) parts.Add("Ctrl");
            if (alt) parts.Add("Alt");
            if (shift) parts.Add("Maj");
            if (win) parts.Add("Win");
            parts.Add(key);
            return parts.ToArray();
        }

        static bool IsModifier(int vk) => vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x14 or 0x90 or 0x91;

        /// <summary>Touches qui ne tapent pas de texte : montrées même seules.</summary>
        static bool IsSpecial(int vk) => vk is 0x0D or 0x1B or 0x09 or 0x2E or 0x2D or 0x2C or (>= 0x21 and <= 0x28) or (>= 0x70 and <= 0x87);

        static string KeyName(int vk)
        {
            switch (vk)
            {
                case 0x0D: return "Entrée";
                case 0x1B: return "Échap";
                case 0x09: return "Tab";
                case 0x2E: return "Suppr";
                case 0x08: return "Retour arrière";
                case 0x20: return "Espace";
                case 0x2D: return "Inser";
                case 0x2C: return "Impr. écran";
                case 0x21: return "Page préc.";
                case 0x22: return "Page suiv.";
                case 0x23: return "Fin";
                case 0x24: return "Début";
                case 0x25: return "←";
                case 0x26: return "↑";
                case 0x27: return "→";
                case 0x28: return "↓";
                case 0x6A: return "*";
                case 0x6B: return "+";
                case 0x6D: return "-";
                case 0x6E: return ".";
                case 0x6F: return "/";
            }
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F).ToString(CultureInfo.InvariantCulture);
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return ((char)('0' + vk - 0x60)).ToString();
            uint ch = 0;
            try { ch = MapVirtualKey((uint)vk, 2) & 0x7FFF; } catch { }
            if (ch > 32) return char.ToUpper((char)ch, CultureInfo.CurrentCulture).ToString();
            return null;
        }

        internal void ShowKeys(string[] keys)
        {
            long t = _clock.ElapsedMilliseconds;
            string text = string.Join("+", keys);
            int count;
            lock (_lock)
            {
                _repeat = text == _lastText && t - _lastKeyT < BadgeMs + FadeMs ? _repeat + 1 : 1;
                _lastText = text;
                _lastKeyT = t;
                count = _repeat;
            }
            int seq = Interlocked.Increment(ref _renderSeq);
            // Le texte se dessine avec WPF, sur le fil de l'interface (quelques millisecondes).
            _ui.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                try
                {
                    var b = RenderBadge(keys, count);
                    b.T = t;
                    lock (_lock) if (seq > _badgeSeq) { _badgeSeq = seq; _badge = b; }
                }
                catch (Exception ex) { Log.Write("Touches dans l'enregistrement : " + ex.Message); }
            }));
        }

        /// <summary>Pastille des touches : fond sombre arrondi, une touche claire par élément.</summary>
        Badge RenderBadge(string[] keys, int count)
        {
            double fs = Math.Clamp(_zone.Height * 0.042, 12, 28);
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            FormattedText Text(string s, Color c) => new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, fs, Theme.Frozen(c), 1.0);
            double padX = fs * 0.55, capH = fs * 1.75, gap = fs * 0.35, outer = fs * 0.4;

            var items = new List<(FormattedText Ft, bool Cap)>();
            for (int i = 0; i < keys.Length; i++)
            {
                if (i > 0) items.Add((Text("+", Color.FromArgb(220, 255, 255, 255)), false));
                items.Add((Text(keys[i], Color.FromRgb(0x1D, 0x1D, 0x1F)), true));
            }
            if (count > 1) items.Add((Text("×" + count.ToString(CultureInfo.InvariantCulture), Color.FromArgb(235, 255, 255, 255)), false));

            double width = 2 * outer + items.Sum(it => it.Ft.WidthIncludingTrailingWhitespace + (it.Cap ? 2 * padX : 0)) + gap * (items.Count - 1);
            double height = capH + 2 * outer;
            double scale = Math.Min(1, (_zone.Width - 8) / width);
            int w = Math.Max(1, (int)Math.Ceiling(width * scale)), h = Math.Max(1, (int)Math.Ceiling(height * scale));

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(scale, scale));
                dc.DrawRoundedRectangle(Theme.Frozen(Color.FromArgb(205, 20, 20, 22)), null, new Rect(0, 0, width, height), outer + fs * 0.35, outer + fs * 0.35);
                double x = outer;
                var capFill = Theme.Frozen(Color.FromRgb(0xF5, 0xF5, 0xF7));
                var capEdge = new Pen(Theme.Frozen(Color.FromArgb(60, 0, 0, 0)), 1);
                capEdge.Freeze();
                foreach (var (ft, cap) in items)
                {
                    double tw = ft.WidthIncludingTrailingWhitespace;
                    double iw = tw + (cap ? 2 * padX : 0);
                    if (cap) dc.DrawRoundedRectangle(capFill, capEdge, new Rect(x, outer, iw, capH), fs * 0.32, fs * 0.32);
                    dc.DrawText(ft, new Point(x + (iw - tw) / 2, outer + (capH - ft.Height) / 2));
                    x += iw + gap;
                }
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            return new Badge { Px = px, W = w, H = h };
        }

        // ------------------------------------------------------------------ dessin dans les images

        /// <summary>Dessine clics et touches dans une image BGRA opaque de la zone (appelé à chaque image).</summary>
        public void Draw(byte[] px, int w, int h)
        {
            if (!Active) return;
            long now = _clock.ElapsedMilliseconds;
            Badge badge;
            (Point P, long T, bool Right)[] clicks;
            bool left, right;
            Point cursor;
            lock (_lock)
            {
                _clicks.RemoveAll(c => now - c.T > RippleMs);
                clicks = _clicks.ToArray();
                badge = _badge;
                left = _leftHeld;
                right = _rightHeld;
                cursor = _cursor;
            }

            if (badge != null)
            {
                long age = now - badge.T;
                if (age < BadgeMs + FadeMs)
                {
                    double f = age < BadgeMs ? 1 : 1 - (age - BadgeMs) / FadeMs;
                    int margin = Math.Max(6, (int)(h * 0.05));
                    BlendBadge(px, w, h, badge, (w - badge.W) / 2, Math.Max(0, h - badge.H - margin), f);
                }
            }

            foreach (var c in clicks)
            {
                double t = Math.Clamp((now - c.T) / RippleMs, 0, 1);
                double ease = 1 - (1 - t) * (1 - t);
                double r = (8 + 18 * ease) * _k;
                Ring(px, w, h, c.P.X - _zone.X, c.P.Y - _zone.Y, r, 3 * _k, c.Right ? RightColor : LeftColor, 0.95 * (1 - t));
            }
            if (left || right)
            {
                var col = right ? RightColor : LeftColor;
                double cx = cursor.X - _zone.X, cy = cursor.Y - _zone.Y;
                Disk(px, w, h, cx, cy, 10 * _k, col, 0.4);
                Ring(px, w, h, cx, cy, 12 * _k, 2.5 * _k, col, 0.9);
            }
        }

        static void BlendBadge(byte[] px, int w, int h, Badge b, int bx, int by, double f)
        {
            for (int y = 0; y < b.H; y++)
            {
                int fy = by + y;
                if (fy < 0 || fy >= h) continue;
                for (int x = 0; x < b.W; x++)
                {
                    int fx = bx + x;
                    if (fx < 0 || fx >= w) continue;
                    int j = (y * b.W + x) * 4;
                    double sa = b.Px[j + 3] / 255.0 * f;
                    if (sa <= 0) continue;
                    int i = (fy * w + fx) * 4;
                    px[i] = (byte)Math.Min(255, b.Px[j] * f + px[i] * (1 - sa));
                    px[i + 1] = (byte)Math.Min(255, b.Px[j + 1] * f + px[i + 1] * (1 - sa));
                    px[i + 2] = (byte)Math.Min(255, b.Px[j + 2] * f + px[i + 2] * (1 - sa));
                }
            }
        }

        /// <summary>Anneau lissé, avec un liseré sombre pour rester visible sur fond clair.</summary>
        static void Ring(byte[] px, int w, int h, double cx, double cy, double r, double thick, Color c, double alpha)
        {
            if (alpha <= 0.01) return;
            Shape(px, w, h, cx, cy, r + thick / 2 + 2, d => Math.Clamp(thick / 2 + 1.5 - Math.Abs(d - r), 0, 1), Colors.Black, alpha * 0.3);
            Shape(px, w, h, cx, cy, r + thick / 2 + 1, d => Math.Clamp(thick / 2 + 0.5 - Math.Abs(d - r), 0, 1), c, alpha);
        }

        static void Disk(byte[] px, int w, int h, double cx, double cy, double r, Color c, double alpha) =>
            Shape(px, w, h, cx, cy, r + 1, d => Math.Clamp(r + 0.5 - d, 0, 1), c, alpha);

        static void Shape(byte[] px, int w, int h, double cx, double cy, double extent, Func<double, double> coverage, Color c, double alpha)
        {
            int x0 = Math.Max(0, (int)Math.Floor(cx - extent)), x1 = Math.Min(w - 1, (int)Math.Ceiling(cx + extent));
            int y0 = Math.Max(0, (int)Math.Floor(cy - extent)), y1 = Math.Min(h - 1, (int)Math.Ceiling(cy + extent));
            for (int y = y0; y <= y1; y++)
            {
                double dy = y + 0.5 - cy;
                for (int x = x0; x <= x1; x++)
                {
                    double dx = x + 0.5 - cx;
                    double a = coverage(Math.Sqrt(dx * dx + dy * dy)) * alpha;
                    if (a <= 0) continue;
                    int i = (y * w + x) * 4;
                    px[i] = (byte)(px[i] + (c.B - px[i]) * a);
                    px[i + 1] = (byte)(px[i + 1] + (c.G - px[i + 1]) * a);
                    px[i + 2] = (byte)(px[i + 2] + (c.R - px[i + 2]) * a);
                }
            }
        }

        // ------------------------------------------------------------------ crochets souris et clavier

        const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_QUIT = 0x12;
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public int vkCode, scanCode, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT { public int x, y, mouseData, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, x, y; }

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        readonly HookProc _mouseProc, _keyProc;
        Thread _thread;
        uint _threadId;
        IntPtr _mouseHook, _keyHook;

        /// <summary>Pose les crochets sur un fil à part (avec sa boucle de messages). Ils ne bloquent jamais rien.</summary>
        public bool Start()
        {
            if (!Active) return false;
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                var mod = GetModuleHandle(null);
                if (_showClicks) _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, mod, 0);
                if (_showKeys) _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyProc, mod, 0);
                ready.Set();
                while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
                if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
                if (_keyHook != IntPtr.Zero) UnhookWindowsHookEx(_keyHook);
                _mouseHook = _keyHook = IntPtr.Zero;
            }) { IsBackground = true, Name = "Kadr clics et touches", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            ready.Wait(2000);
            bool ok = (!_showClicks || _mouseHook != IntPtr.Zero) && (!_showKeys || _keyHook != IntPtr.Zero);
            if (!ok) Log.Write("Clics et touches : crochet refusé par Windows");
            return ok;
        }

        internal bool Hooked => (_showClicks && _mouseHook != IntPtr.Zero) || (_showKeys && _keyHook != IntPtr.Zero);

        int _mouseSeen, _keysSeen;
        /// <summary>Pour les essais : événements reçus par les crochets (souris, clavier).</summary>
        internal (int Mouse, int Keys) Seen => (_mouseSeen, _keysSeen);

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy, mouseData, dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public short wVk, wScan; public int dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct INPUT { [FieldOffset(0)] public int type; [FieldOffset(8)] public MOUSEINPUT mi; [FieldOffset(8)] public KEYBDINPUT ki; }
        [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

        /// <summary>
        /// Pour les essais : la souris bouge d'un pixel puis revient, et une touche non attribuée (0xE8) :
        /// sans effet sur les fenêtres, pour vérifier que Windows livre bien les événements aux crochets.
        /// </summary>
        internal static void PokeForTest()
        {
            bool known = GetCursorPos(out var at);
            var inputs = new[]
            {
                new INPUT { type = 0, mi = new MOUSEINPUT { dx = 1, dwFlags = 1 } },
                new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0xE8 } },
                new INPUT { type = 1, ki = new KEYBDINPUT { wVk = 0xE8, dwFlags = 2 } }
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (known) SetCursorPos(at.X, at.Y);
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                Interlocked.Increment(ref _mouseSeen);
                try
                {
                    var m = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var p = new Point(m.x, m.y);
                    switch (wParam.ToInt32())
                    {
                        case WM_MOUSEMOVE: OnMove(p); break;
                        case WM_LBUTTONDOWN: OnButton(p, true, false); break;
                        case WM_LBUTTONUP: OnButton(p, false, false); break;
                        case WM_RBUTTONDOWN: OnButton(p, true, true); break;
                        case WM_RBUTTONUP: OnButton(p, false, true); break;
                    }
                }
                catch { }
            }
            return CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                Interlocked.Increment(ref _keysSeen);
                try
                {
                    var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (_keysDown.Add(k.vkCode)) // pas la répétition automatique
                        {
                            bool altGr = Down(0xA5) && Down(0x11);
                            OnKeyDown(k.vkCode, Down(0x11) && !altGr, Down(0x12) && !altGr, Down(0x10), Down(0x5B) || Down(0x5C), altGr);
                        }
                    }
                    else if (msg == WM_KEYUP || msg == WM_SYSKEYUP) _keysDown.Remove(k.vkCode);
                }
                catch { }
            }
            return CallNextHookEx(_keyHook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(1000);
            _threadId = 0;
        }
    }
}
