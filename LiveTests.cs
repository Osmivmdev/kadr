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
    /// Essai réel de la capture avec défilement (Kadr.exe --scroll-test dossier) : une fenêtre de test
    /// avec en-tête et pied fixes s'ouvre quelques secondes, Kadr la fait défiler et l'assemble.
    /// La souris est déplacée au centre de la fenêtre pendant l'essai, puis remise à sa place.
    /// </summary>
    static class LiveTests
    {
        /// <summary>
        /// Kadr.exe --window-test dossier : ouvre quelques secondes les Réglages et une notification sur le vrai écran
        /// (matière Mica, feux tricolores, ombres), les photographie puis se ferme. Ne prend pas le verrou d'instance unique.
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
        /// Kadr.exe --record-test dossier : une fenêtre de test animée s'ouvre quelques secondes ; Kadr l'enregistre
        /// en vrai (cadre, barre de contrôle, capture régulière) en MP4 puis en GIF, et relit les fichiers.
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
                    // Un clic et Ctrl+C, comme s'ils venaient de la souris et du clavier, au bout d'une seconde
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

                    // Montage : ne garder qu'une seconde de l'enregistrement réel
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
