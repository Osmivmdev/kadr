using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>
    /// Real scrolling-capture test (Kadr.exe --scroll-test folder): a test window
    /// with a fixed header and footer opens for a few seconds, Kadr scrolls it and stitches it.
    /// The mouse is moved to the center of the window during the test, then put back.
    /// </summary>
    static class LiveTests
    {
        /// <summary>
        /// Kadr.exe --window-test folder: opens the Settings and a notification on the real screen for a few seconds
        /// (Mica material, traffic lights, shadows), photographs them, then quits. Does not take the single-instance lock.
        /// </summary>
        public static async void RunWindows(string dir)
        {
            var report = new StringBuilder();
            int code = 0;
            try
            {
                Directory.CreateDirectory(dir);
                var s = new AppSettings();
                (Application.Current as App)?.TestSetSettings(s);
                foreach (var mode in new[] { "dark", "light" })
                {
                    s.ThemeMode = mode;
                    Theme.Apply(s);
                    var w = new SettingsWindow(Application.Current as App, "apparence") { WindowStartupLocation = WindowStartupLocation.Manual, Left = 120, Top = 90 };
                    w.Show();
                    await Task.Delay(1400);
                    var hwnd = new WindowInteropHelper(w).Handle;
                    Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT rc, 16);
                    var zone = new Int32Rect(rc.Left - 20, rc.Top - 20, rc.Right - rc.Left + 40, rc.Bottom - rc.Top + 40);
                    using (var g = new RegionGrabber(zone)) SavePng(g.Grab(), zone.Width, zone.Height, Path.Combine(dir, $"reglages-ecran-{mode}.png"));
                    report.AppendLine($"Réglages ({mode}) : {zone.Width}×{zone.Height}, Mica {(Theme.BackdropSupported ? "disponible" : "absent")}");
                    w.Close();
                }
                Toast.Show("Image copiée", "1100 × 640 px · 2 infos masquées avant la copie", 4000, "Afficher", () => { });
                await Task.Delay(900);
                var area = SystemParameters.WorkArea;
                double k = VisualTreeHelper.GetDpi(Application.Current.MainWindow ?? new Window()).DpiScaleX;
                var tz = new Int32Rect((int)((area.Right - 520) * k), (int)(area.Top * k), (int)(520 * k), (int)(150 * k));
                using (var g = new RegionGrabber(tz)) SavePng(g.Grab(), tz.Width, tz.Height, Path.Combine(dir, "notification-ecran.png"));
                Toast.HideNow();
                report.AppendLine("Notification photographiée");
            }
            catch (Exception ex) { report.AppendLine("ERREUR : " + ex); code = 1; }
            File.WriteAllText(Path.Combine(dir, "rapport-fenetres.txt"), report.ToString(), new UTF8Encoding(true));
            Application.Current.Shutdown(code);
        }

        /// <summary>
        /// Kadr.exe --record-test folder: an animated test window opens for a few seconds; Kadr records it
        /// for real (frame, control bar, regular capture) as MP4 then GIF, and reads the files back.
        /// </summary>
        public static async void RunRecord(string dir)
        {
            var report = new StringBuilder();
            int code = 0;
            Window w = null;
            try
            {
                Directory.CreateDirectory(dir);
                Paths.Override = dir;
                var s = new AppSettings();
                (Application.Current as App)?.TestSetSettings(s);
                Theme.Apply(s);
                var box = new Border { Width = 80, Height = 80, CornerRadius = new CornerRadius(16), Background = new SolidColorBrush(Color.FromRgb(0x3D, 0x7B, 0xFF)), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
                var move = new TranslateTransform();
                box.RenderTransform = move;
                var stage = new Grid { Background = Brushes.White };
                stage.Children.Add(new TextBlock { Text = "Kadr · essai d'enregistrement", FontSize = 22, Margin = new Thickness(20), Foreground = Brushes.Black });
                stage.Children.Add(box);
                w = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Topmost = true, ShowActivated = false, ShowInTaskbar = false, Content = stage, Width = 640, Height = 400, Left = 160, Top = 140, Title = "Kadr test enregistrement" };
                w.Show();
                var anim = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                double t = 0;
                anim.Tick += (o, e) => { t += 0.05; move.X = 280 + 240 * Math.Sin(t); move.Y = 160 + 100 * Math.Cos(t * 1.3); };
                anim.Start();
                await Task.Delay(600);

                var hwnd = new WindowInteropHelper(w).Handle;
                Native.GetWindowRect(hwnd, out var rc);
                var zone = new Int32Rect(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
                Recorder.ShowResult = false;
                foreach (var kind in new[] { RecordKind.Video, RecordKind.Gif })
                {
                    var done = new TaskCompletionSource<(string, int, long)>();
                    Action<string, int, long> h = (p, n, ms) => done.TrySetResult((p, n, ms));
                    Recorder.Finished += h;
                    Recorder.Start(zone, kind, s);
                    bool started = Recorder.Current != null;
                    // A click and Ctrl+C, as if they came from the mouse and keyboard, after one second
                    double clickMs = -1;
                    var clickPt = new Point(zone.X + (int)(zone.Width * 0.94), zone.Y + (int)(zone.Height * 0.1));
                    if (kind == RecordKind.Video && Recorder.Current?.Input is InputOverlay input)
                    {
                        await Task.Delay(1000);
                        clickMs = Recorder.Current.Elapsed.TotalMilliseconds;
                        input.OnButton(clickPt, true, false);
                        input.OnButton(clickPt, false, false);
                        input.ShowKeys(new[] { "Ctrl", "C" });
                        await Task.Delay(2000);
                    }
                    else await Task.Delay(3000);
                    Recorder.Current?.Stop();
                    var finished = await Task.WhenAny(done.Task, Task.Delay(30000));
                    Recorder.Finished -= h;
                    if (finished != done.Task) { report.AppendLine($"ÉCHEC {kind} : l'enregistrement ne se termine pas (démarré : {started})"); code = 1; continue; }
                    var (path, frames, length) = done.Task.Result;
                    long size = path != null && File.Exists(path) ? new FileInfo(path).Length : 0;
                    report.AppendLine($"{kind} : {frames} images en {length / 1000.0:0.0} s → {Path.GetFileName(path)} ({size / 1024} Ko)");
                    bool ok = path != null && size > 1000 && frames >= (kind == RecordKind.Video ? 60 : 30);
                    if (ok && kind == RecordKind.Video)
                    {
                        var (duration, vw, vh, _, _, _) = await SelfTest.ProbeMp4(path);
                        report.AppendLine($"      relu : {vw}×{vh}, {duration.TotalSeconds:0.0} s");
                        ok = vw == (zone.Width & ~1) && duration.TotalSeconds > 2;
                    }
                    if (ok && kind == RecordKind.Gif)
                    {
                        using var fs = File.OpenRead(path);
                        int n = new GifBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Count;
                        report.AppendLine($"      relu : {n} images");
                        ok = n > 10;
                    }
                    string expectName = kind == RecordKind.Video ? "Vidéo_" : "GIF_";
                    bool named = path != null && Path.GetFileName(path).StartsWith(expectName + DateTime.Now.ToString("dd-MM-yyyy"));
                    report.AppendLine((named ? "OK    " : "ÉCHEC ") + $"nom de l'enregistrement : {Path.GetFileName(path)}");
                    ok &= named;
                    report.AppendLine((ok ? "OK    " : "ÉCHEC ") + $"enregistrement {kind} réel");
                    if (!ok) { code = 1; continue; }

                    if (kind == RecordKind.Video)
                    {
                        bool inputOk = clickMs >= 0;
                        int ring = 0, keys = 0;
                        if (inputOk)
                        {
                            using var rd = new VideoReader(path);
                            int vw = rd.Width, vh = rd.Height;
                            int Count(byte[] f, int x0, int y0, int x1, int y1, Func<byte, byte, byte, bool> test)
                            {
                                int n = 0;
                                for (int y = Math.Max(0, y0); y < Math.Min(vh, y1); y++)
                                    for (int x = Math.Max(0, x0); x < Math.Min(vw, x1); x++)
                                    {
                                        int i = (y * vw + x) * 4;
                                        if (test(f[i + 2], f[i + 1], f[i])) n++;
                                    }
                                return n;
                            }
                            static bool Yellow(byte r, byte g, byte b) => r > 190 && g > 130 && b < 120;
                            static bool Dark(byte r, byte g, byte b) => r < 90 && g < 90 && b < 90;
                            int cx = (int)(clickPt.X - zone.X), cy = (int)(clickPt.Y - zone.Y);
                            var before = rd.FrameAt(TimeSpan.FromMilliseconds(Math.Max(0, clickMs - 300)));
                            var atClick = rd.FrameAt(TimeSpan.FromMilliseconds(clickMs + 130));
                            var later = rd.FrameAt(TimeSpan.FromMilliseconds(clickMs + 500));
                            ring = Count(atClick, cx - 45, cy - 45, cx + 45, cy + 45, Yellow) - Count(before, cx - 45, cy - 45, cx + 45, cy + 45, Yellow);
                            keys = Count(later, vw / 4, vh * 3 / 4, vw * 3 / 4, vh, Dark) - Count(before, vw / 4, vh * 3 / 4, vw * 3 / 4, vh, Dark);
                            inputOk = ring > 30 && keys > 400;
                        }
                        report.AppendLine((inputOk ? "OK    " : "ÉCHEC ") + $"clic et Ctrl+C visibles dans la vidéo relue (cercle : {ring} px, touches : {keys} px)");
                        if (!inputOk) code = 1;
                    }

                    // Editor: keep only one second of the real recording
                    var clip = RecordedClip.FromFile(path, kind == RecordKind.Video ? s.VideoFps : s.GifFps);
                    string cut = Path.Combine(dir, "extrait" + clip.Extension);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    await ClipActions.ExportAsync(clip, 1000, 2000, cut, move: false);
                    double kept;
                    if (kind == RecordKind.Video) { using var v = new VideoReader(cut); kept = v.Duration.TotalSeconds; }
                    else { using var g = new GifReader(cut); g.Frames().Count(); kept = g.DurationMs / 1000.0; }
                    bool cutOk = Math.Abs(kept - 1.0) < 0.1;
                    report.AppendLine($"      extrait d'une seconde : {kept:0.00} s en {clock.ElapsedMilliseconds} ms ({new FileInfo(cut).Length / 1024} Ko)");
                    report.AppendLine((cutOk ? "OK    " : "ÉCHEC ") + $"découpe {kind} réelle");
                    if (!cutOk) code = 1;
                }
                anim.Stop();
            }
            catch (Exception ex) { report.AppendLine("ERREUR : " + ex); code = 1; }
            finally { w?.Close(); }
            File.WriteAllText(Path.Combine(dir, "rapport-enregistrement.txt"), report.ToString(), new UTF8Encoding(true));
            Application.Current.Shutdown(code);
        }

        // ------------------------------------------------------------------ shortcuts, pressed for real

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct KEYBDINPUT { public short wVk, wScan; public int dwFlags, time; public IntPtr extra; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Explicit, Size = 40)]
        struct INPUT { [System.Runtime.InteropServices.FieldOffset(0)] public int type; [System.Runtime.InteropServices.FieldOffset(8)] public KEYBDINPUT ki; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);

        const int KEYUP = 2, EXTENDED = 1;
        const short LCTRL = 0xA2, LALT = 0xA4, LSHIFT = 0xA0, LWIN = 0x5B, SNAP = 0x2C;

        /// <summary>A simulated key, marked so that Kadr's hook handles it like a real one.</summary>
        static INPUT K(short vk, bool up, bool extended = false, short scan = 0) =>
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = (up ? KEYUP : 0) | (extended ? EXTENDED : 0), extra = KeyboardHook.TestMarker } };

        static INPUT[] Combo(params short[] keys) =>
            keys.Select(k => K(k, false, k == SNAP || k == LWIN)).Concat(keys.Reverse().Select(k => K(k, true, k == SNAP || k == LWIN))).ToArray();

        static void Press(INPUT[] seq) => SendInput((uint)seq.Length, seq, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());

        /// <summary>
        /// Presses each global shortcut (simulated keys) and checks that the right action arrives,
        /// including with the "fake Shift" events many keyboards send around Print Screen.
        /// In test mode: nothing is run. The installed Kadr must be closed during the test.
        /// </summary>
        public static async void RunHotkeys(string dir)
        {
            var report = new StringBuilder();
            int code = 0;
            try
            {
                Directory.CreateDirectory(dir);
                Paths.Override = dir;
                var s = new AppSettings();
                var app = (App)Application.Current;
                app.TestSetSettings(s);
                Theme.Apply(s);
                var hk = app.TestStartHotkeys();
                foreach (var b in hk.Bindings)
                {
                    bool active = hk.IsActive(b);
                    report.AppendLine((active ? "OK    " : "ÉCHEC ") + $"{b.Key.Display} obtenu ({b.Label})");
                    if (!active) code = 1;
                }
                if (code != 0) report.AppendLine("      Un raccourci est déjà pris : fermez le Kadr installé (ou l'autre appli) avant l'essai.");

                var got = new System.Collections.Generic.List<(string Id, Hotkey Key)>();
                hk.TestSink = (id, key) => got.Add((id, key));

                var cases = new (string What, INPUT[] Keys, string Expected)[]
                {
                    ("Impr. écran", Combo(SNAP), HotkeyIds.Region),
                    ("Ctrl+Impr. écran", Combo(LCTRL, SNAP), HotkeyIds.LastRegion),
                    ("Maj+Impr. écran", Combo(LSHIFT, SNAP), HotkeyIds.FullScreen),
                    ("Maj+Impr. écran, clavier qui envoie un faux relâchement de Maj", new[]
                    {
                        K(LSHIFT, false, scan: 0x2A), K(LSHIFT, true, true, 0x2A), K(SNAP, false, true), K(SNAP, true, true),
                        K(LSHIFT, false, true, 0x2A), K(LSHIFT, true, scan: 0x2A)
                    }, HotkeyIds.FullScreen),
                    ("Impr. écran, clavier qui envoie un faux appui sur Maj", new[]
                    {
                        K(LSHIFT, false, true, 0x2A), K(SNAP, false, true), K(SNAP, true, true), K(LSHIFT, true, true, 0x2A)
                    }, HotkeyIds.Region),
                    ("Alt+Impr. écran (sans raccourci propre)", Combo(LALT, SNAP), HotkeyManager.FallbackRegion),
                    ("Win+Impr. écran", Combo(LWIN, SNAP), HotkeyManager.FallbackFullScreen),
                    ("Win+Maj+S", Combo(LWIN, LSHIFT, 0x53), HotkeyManager.WinShiftSId),
                    ("Ctrl+Alt+K", Combo(LCTRL, LALT, 0x4B), HotkeyIds.Backup),
                    ("Ctrl+Alt+S", Combo(LCTRL, LALT, 0x53), HotkeyIds.Scroll),
                    ("Ctrl+Alt+R", Combo(LCTRL, LALT, 0x52), HotkeyIds.Video),
                    ("Ctrl+Alt+G", Combo(LCTRL, LALT, 0x47), HotkeyIds.Gif),
                    ("Ctrl+Alt+P", Combo(LCTRL, LALT, 0x50), HotkeyIds.Settings),
                };
                int n = 0;
                foreach (var (what, keys, expected) in cases)
                {
                    got.Clear();
                    // Every other case, the hook has just been reinstalled (Kadr reinstalls it every 5 s)
                    if (n++ % 2 == 1) hk.RefreshHook();
                    Press(keys);
                    for (int i = 0; i < 60 && got.Count == 0; i++) await Task.Delay(25);
                    await Task.Delay(150); // a single action per press
                    bool ok = got.Count == 1 && got[0].Id == expected;
                    string seen = got.Count == 0 ? "rien reçu" : string.Join(", ", got.Select(g => $"{g.Key.Display} → {g.Id}"));
                    report.AppendLine((ok ? "OK    " : "ÉCHEC ") + $"{what} → {expected} ({seen})");
                    if (!ok) code = 1;
                }
                hk.TestSink = null;
                hk.Dispose();
            }
            catch (Exception ex) { report.AppendLine("ERREUR : " + ex); code = 1; }
            finally
            {
                // No key may stay down after the test
                Press(new[] { K(LCTRL, true), K(LALT, true), K(LSHIFT, true), K(LWIN, true, true) });
            }
            report.AppendLine(code == 0 ? "Résultat : tout est OK" : "Résultat : échec");
            File.WriteAllText(Path.Combine(dir, "rapport-raccourcis.txt"), report.ToString(), new UTF8Encoding(true));
            Application.Current.Shutdown(code);
        }

        // ------------------------------------------------------------------ capture screen keyboard

        /// <summary>
        /// Another app in the foreground, then a capture started as if by a shortcut: the capture screen
        /// must take the keyboard right away (Ctrl+A selects the full screen, Esc closes), without a click.
        /// </summary>
        public static async void RunFocus(string dir)
        {
            var report = new StringBuilder();
            int code = 0;
            System.Diagnostics.Process dummy = null;
            OverlayWindow overlay = null;
            void Line(bool ok, string what) { report.AppendLine((ok ? "OK    " : "ÉCHEC ") + what); if (!ok) code = 1; }
            try
            {
                Directory.CreateDirectory(dir);
                Paths.Override = dir;
                var s = new AppSettings();
                var app = (App)Application.Current;
                app.TestSetSettings(s);
                Theme.Apply(s);
                overlay = app.TestPrepareOverlay();
                Native.LegacyForeground = Environment.GetCommandLineArgs().Contains("--legacy");
                if (Native.LegacyForeground) report.AppendLine("      (ancienne méthode de la 0.4.0, pour comparaison)");

                // 1. Another app takes the foreground
                dummy = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath, "--focus-dummy") { UseShellExecute = false });
                bool other = false;
                for (int i = 0; i < 100 && !other; i++)
                {
                    await Task.Delay(50);
                    var fg = Native.GetForegroundWindow();
                    other = fg != IntPtr.Zero && Native.GetWindowThreadProcessId(fg, out uint pid) != 0 && pid == (uint)dummy.Id;
                }
                Line(other, "une autre appli est au premier plan avant la capture");
                await Task.Delay(300);

                // 2. Capture started as if by a shortcut, without a click
                app.StartCapture(CaptureMode.Region);
                await Task.Delay(500);
                var hwnd = new WindowInteropHelper(overlay).Handle;
                bool front = Native.GetForegroundWindow() == hwnd;
                Line(front && overlay.Foreground != null, $"l'écran de capture prend le clavier dès son ouverture ({overlay.Foreground ?? "refusé"})");

                // 3. Ctrl+A right away: the full screen under the mouse
                Press(Combo(LCTRL, 0x41));
                await Task.Delay(400);
                var view = overlay.View;
                var mon = view == null ? Int32Rect.Empty : view.Cap.MonitorAt(view.CursorPx);
                bool all = view?.Selection is Rect r && (int)r.Width == mon.Width && (int)r.Height == mon.Height;
                Line(all, $"Ctrl+A juste après l'ouverture : l'écran entier est choisi ({(view?.Selection is Rect rr ? $"{rr.Width}×{rr.Height}" : "rien")})");

                // 4. Esc closes
                Press(Combo(0x1B));
                await Task.Delay(400);
                Line(!overlay.IsOpen, "Échap ferme l'écran de capture");
            }
            catch (Exception ex) { report.AppendLine("ERREUR : " + ex); code = 1; }
            finally
            {
                Press(new[] { K(LCTRL, true), K(LALT, true), K(LSHIFT, true) });
                try { if (overlay != null && overlay.IsOpen) overlay.Dismiss(); } catch { }
                try { dummy?.Kill(); } catch { }
            }
            report.AppendLine(code == 0 ? "Résultat : tout est OK" : "Résultat : échec");
            File.WriteAllText(Path.Combine(dir, "rapport-clavier.txt"), report.ToString(), new UTF8Encoding(true));
            Application.Current.Shutdown(code);
        }

        /// <summary>The "other app" window of the test: it takes the foreground, then waits.</summary>
        public static void RunFocusDummy()
        {
            var box = new TextBox { Text = "Autre appli : Ctrl+A ne doit pas arriver ici.", Margin = new Thickness(12), FontSize = 14 };
            var w = new Window { Title = "Kadr essai (autre appli)", Width = 420, Height = 120, Left = 40, Top = 40, Content = box, ShowActivated = true };
            w.Loaded += (s, e) => { Native.BringToFront(w); box.Focus(); };
            w.Show();
            var quit = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            quit.Tick += (s, e) => Application.Current.Shutdown(0);
            quit.Start();
        }

        static void SavePng(byte[] bgra, int w, int h, string path)
        {
            var img = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var fs = File.Create(path);
            enc.Save(fs);
        }

        public static async void RunScroll(string dir)
        {
            var report = new StringBuilder();
            int code = 1;
            Window w = null;
            try
            {
                Directory.CreateDirectory(dir);
                Theme.Apply(new AppSettings());
                const int rows = 70, rowH = 30, headerH = 46, footerH = 34;
                var content = new StackPanel();
                for (int i = 0; i < rows; i++)
                {
                    var row = new DockPanel { Height = rowH, Background = i % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF9)) };
                    var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Margin = new Thickness(12, 0, 10, 0), Background = new SolidColorBrush(Color.FromRgb((byte)(40 + i * 3), (byte)(200 - i * 2), (byte)(120 + i))) };
                    DockPanel.SetDock(dot, Dock.Left);
                    row.Children.Add(dot);
                    row.Children.Add(new TextBlock { Text = $"Ligne {i + 1} · message de test numéro {i * 7 % 13} — {new string('•', 1 + i % 9)}", VerticalAlignment = VerticalAlignment.Center, FontSize = 14, Foreground = Brushes.Black });
                    content.Children.Add(row);
                }
                var sv = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Background = Brushes.White };
                var header = new Border { Height = headerH, Background = new SolidColorBrush(Color.FromRgb(0x24, 0x29, 0x33)), Child = new TextBlock { Text = "En-tête fixe — Kadr test", Foreground = Brushes.White, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) } };
                var footer = new Border { Height = footerH, Background = new SolidColorBrush(Color.FromRgb(0x3D, 0x7B, 0xFF)), Child = new TextBlock { Text = "Pied fixe", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) } };
                var dock = new DockPanel();
                DockPanel.SetDock(header, Dock.Top);
                DockPanel.SetDock(footer, Dock.Bottom);
                dock.Children.Add(header);
                dock.Children.Add(footer);
                dock.Children.Add(sv);
                w = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    Topmost = true,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Content = dock,
                    Width = 640,
                    Height = 460,
                    Left = 120,
                    Top = 120,
                    Title = "Kadr test défilement"
                };
                w.Show();
                await Task.Delay(700);

                var hwnd = new WindowInteropHelper(w).Handle;
                Native.GetWindowRect(hwnd, out var rc);
                var zone = new Int32Rect(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
                report.AppendLine($"Fenêtre de test : {zone.Width}×{zone.Height} px à {zone.X},{zone.Y}");
                double k = VisualTreeHelper.GetDpi(w).DpiScaleY;
                int expected = (int)Math.Round((headerH + footerH + rows * rowH) * k);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var (img, frames) = await Task.Run(() => ScrollCapture.LoopForTest(zone, 2));
                report.AppendLine($"Assemblage : {frames} images en {sw.ElapsedMilliseconds} ms → {img.PixelWidth}×{img.PixelHeight} px (attendu ≈ {expected} px de haut)");
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(img));
                using (var fs = File.Create(Path.Combine(dir, "defilement-reel.png"))) enc.Save(fs);
                bool ok = Math.Abs(img.PixelHeight - expected) <= Math.Max(4, expected / 100) && frames > 3;
                report.AppendLine(ok ? "OK    la page entière est assemblée, en-tête et pied une seule fois" : "ÉCHEC la hauteur assemblée ne correspond pas");
                code = ok ? 0 : 1;
            }
            catch (Exception ex) { report.AppendLine("ERREUR : " + ex); }
            finally { w?.Close(); }
            File.WriteAllText(Path.Combine(dir, "rapport-defilement.txt"), report.ToString(), new UTF8Encoding(true));
            Application.Current.Shutdown(code);
        }
    }
}
