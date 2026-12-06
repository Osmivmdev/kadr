using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Kadr
{
    public partial class App : Application
    {
        public AppSettings Settings { get; private set; }

        TrayIcon _tray;
        HotkeyManager _hotkeys;
        Mutex _mutex;
        EventWaitHandle _signal, _quitSignal;
        OverlayWindow _overlay;
        HistoryWindow _history;
        bool _starting;

        public bool IsQuitting { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (s, ex) =>
            {
                Log.Write("Erreur non gérée : " + ex.Exception);
                ex.Handled = true;
                try { Toast.Show("Kadr a rencontré une erreur", ex.Exception.Message); } catch { }
            };

            var args = e.Args;
            if (args.Length > 0 && args[0] == "--selftest")
            {
                string dir = args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-selftest");
                Shutdown(SelfTest.Run(dir));
                return;
            }
            if (args.Length > 0 && args[0] == "--latency-test")
            {
                RunLatencyTest(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-latence.txt"));
                return;
            }

            string user = Environment.UserName;
            _mutex = new Mutex(true, "Kadr.SingleInstance." + user, out bool firstInstance);
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.CaptureSignal." + user);
            // Signal de fermeture : l'installateur et « Kadr.exe --quit » s'en servent pour fermer Kadr proprement.
            _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.QuitSignal." + user);
            if (args.Contains("--quit"))
            {
                if (!firstInstance) _quitSignal.Set();
                Shutdown();
                return;
            }
            if (!firstInstance)
            {
                // Kadr tourne déjà : on lui demande une capture.
                _signal.Set();
                Shutdown();
                return;
            }

            Settings = AppSettings.Load();
            _overlay = new OverlayWindow(Settings);
            _tray = new TrayIcon(this);
            _hotkeys = new HotkeyManager();
            bool prt = _hotkeys.Register(PrintScreen, 0, Native.VK_SNAPSHOT, () => StartCapture(CaptureMode.Region));
            bool last = _hotkeys.Register("Ctrl+Impr. écran", Native.MOD_CONTROL, Native.VK_SNAPSHOT, () => StartCapture(CaptureMode.LastRegion));
            bool full = _hotkeys.Register("Maj+Impr. écran", Native.MOD_SHIFT, Native.VK_SNAPSHOT, () => StartCapture(CaptureMode.FullScreen));
            bool backup = _hotkeys.Register("Ctrl+Alt+K", Native.MOD_CONTROL | Native.MOD_ALT, 0x4B /* K */, () => StartCapture(CaptureMode.Region));
            Log.Write($"Démarrage v0.1. Raccourcis : Impr.={prt} Ctrl+Impr.={last} Maj+Impr.={full} Ctrl+Alt+K={backup}");
            _tray.SetHint(prt ? "Impr. écran pour capturer" : "Ctrl+Alt+K pour capturer");
            if (_hotkeys.Failed.Any()) StartHotkeyRetry();

            var listener = new Thread(() =>
            {
                var handles = new WaitHandle[] { _signal, _quitSignal };
                while (true)
                {
                    int which = WaitHandle.WaitAny(handles);
                    if (which == 1)
                    {
                        Log.Write("Fermeture demandée (installation ou --quit)");
                        Dispatcher.BeginInvoke(new Action(Quit));
                        return;
                    }
                    Dispatcher.BeginInvoke(new Action(() => StartCapture(CaptureMode.Region)));
                }
            }) { IsBackground = true, Name = "Kadr signal" };
            listener.Start();

            ImageActions.HistoryChanged += path => Dispatcher.BeginInvoke(new Action(() => _history?.Reload()));
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Warmup();
                _overlay.Prepare();
                if (args.Contains("--smoke-test")) Quit(); // vérifie le démarrage complet puis quitte proprement
            }), DispatcherPriority.ApplicationIdle);
            Dispatcher.BeginInvoke(new Action(() => Welcome(prt, backup)), DispatcherPriority.ApplicationIdle);
            if (args.Contains("--capture")) Dispatcher.BeginInvoke(new Action(() => StartCapture(CaptureMode.Region)), DispatcherPriority.ApplicationIdle);
        }

        const string PrintScreen = "Impr. écran";
        DispatcherTimer _retryTimer;

        /// <summary>Tant qu'une autre appli garde Impr. écran, Kadr retente toutes les 5 s et la reprend dès qu'elle est libre.</summary>
        void StartHotkeyRetry()
        {
            _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _retryTimer.Tick += (s, e) =>
            {
                var obtained = _hotkeys.RetryFailed();
                if (obtained.Count > 0) Log.Write("Raccourcis obtenus : " + string.Join(", ", obtained));
                if (obtained.Contains(PrintScreen))
                {
                    _tray.SetHint("Impr. écran pour capturer");
                    Toast.Show("Impr. écran ouvre maintenant Kadr", "La touche vient d'être libérée par l'autre appli.");
                }
                if (!_hotkeys.Failed.Any()) _retryTimer.Stop();
            };
            _retryTimer.Start();
        }

        void Welcome(bool printScreenOk, bool backupOk)
        {
            if (!printScreenOk)
            {
                string other = HotkeyManager.FindConflictingApp();
                string message;
                if (other != null)
                    message = $"{other} la réserve. Fermez {other} ou retirez ses raccourcis : Kadr reprendra la touche tout seul.";
                else if (WindowsSnippingOwnsPrintScreen())
                    message = "L'Outil Capture de Windows la réserve. Désactivez « Utiliser Impr. écran pour ouvrir la capture d'écran » "
                            + "dans Paramètres > Accessibilité > Clavier : Kadr reprendra la touche tout seul.";
                else
                    message = "Une autre appli la réserve. Dès qu'elle la libère, Kadr la reprend tout seul.";
                if (backupOk) message += " En attendant : Ctrl+Alt+K.";
                Toast.Show("Impr. écran est déjà prise", message, 9000);
                return;
            }
            if (!Settings.FirstRunDone)
            {
                Toast.Show("Kadr est prêt", "Impr. écran pour capturer une zone. Kadr reste dans la zone de notification.", 5000);
                Settings.FirstRunDone = true;
                Settings.Save();
            }
        }

        /// <summary>Réglage Windows 11 « Utiliser Impr. écran pour ouvrir la capture d'écran » (1 = activé).</summary>
        static bool WindowsSnippingOwnsPrintScreen()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
                return key?.GetValue("PrintScreenKeyForSnippingEnabled") is int v && v != 0;
            }
            catch { return false; }
        }

        public void StartCapture(CaptureMode mode, int delayMs = 0)
        {
            if (_overlay == null) return;
            if (_overlay.IsOpen || _starting)
            {
                _overlay.Activate();
                return;
            }
            if (delayMs > 0)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
                timer.Tick += (s, e) => { timer.Stop(); StartCapture(mode); };
                timer.Start();
                return;
            }

            _starting = true;
            try
            {
                Toast.HideNow();
                var sw = Stopwatch.StartNew();
                var cap = ScreenCapture.Capture();
                long captureMs = sw.ElapsedMilliseconds;
                _overlay.Open(cap, mode, sw, captureMs);
            }
            catch (Exception ex)
            {
                Log.Write("Capture impossible : " + ex);
                Toast.Show("Capture impossible", ex.Message);
                if (_overlay.IsOpen) _overlay.Dismiss();
            }
            finally
            {
                _starting = false;
            }
        }

        /// <summary>
        /// Préchauffe l'overlay hors écran au démarrage (compilation JIT, polices, styles),
        /// pour que la toute première capture s'ouvre aussi vite que les suivantes.
        /// </summary>
        static void Warmup()
        {
            try
            {
                var sw = Stopwatch.StartNew();
                const int W = 320, H = 200;
                var px = new byte[W * H * 4];
                var img = System.Windows.Media.Imaging.BitmapSource.Create(W, H, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, px, W * 4);
                img.Freeze();
                var cap = new CaptureResult { Image = img, Pixels = px, Stride = W * 4, Width = W, Height = H, Time = DateTime.Now };
                cap.Monitors.Add(new Int32Rect(0, 0, W, H));
                var view = new OverlayView(cap, new AppSettings(), CaptureMode.Region);
                void Draw()
                {
                    view.Measure(new Size(W, H));
                    view.Arrange(new Rect(0, 0, W, H));
                    view.UpdateLayout();
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W, H, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(view);
                }
                Draw();
                view.TestSetSelection(new Rect(20, 20, 200, 120));
                var arrow = new ShapeAnnotation(ToolKind.Arrow, System.Windows.Media.Colors.OrangeRed, 4, new Point(30, 30));
                arrow.Update(new Point(120, 90), false);
                view.AddAnnotation(arrow);
                view.AddAnnotation(new TextAnnotation(System.Windows.Media.Colors.OrangeRed, new Point(40, 40), "Kadr", 20));
                Draw();
                view.Compose();
                ScreenCapture.Capture(); // initialise GDI ; l'image est jetée aussitôt
                Log.Write($"Préchauffage : {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) { Log.Write("Préchauffage : " + ex.Message); }
        }

        /// <summary>Mesure réelle : ouvre et referme l'overlay plusieurs fois, sans rien enregistrer.</summary>
        async void RunLatencyTest(string reportPath)
        {
            var lines = new System.Text.StringBuilder();
            try
            {
                Settings = new AppSettings();
                var swWarm = Stopwatch.StartNew();
                Warmup();
                var w = new OverlayWindow(Settings);
                w.Prepare();
                lines.AppendLine($"Préchauffage : {swWarm.ElapsedMilliseconds} ms");
                System.Threading.Tasks.TaskCompletionSource<bool> done = null;
                int trial = 0;
                CaptureResult cap = null;
                w.Rendered += (total, c) =>
                {
                    lines.AppendLine($"Essai {trial} : overlay affiché en {total} ms (capture {c} ms dont pixels {cap.BlitMs} ms, fenêtre et rendu {total - c} ms)");
                    done?.TrySetResult(true);
                };
                for (trial = 1; trial <= 4; trial++)
                {
                    done = new System.Threading.Tasks.TaskCompletionSource<bool>();
                    var sw = Stopwatch.StartNew();
                    cap = ScreenCapture.Capture();
                    long captureMs = sw.ElapsedMilliseconds;
                    w.Open(cap, CaptureMode.Region, sw, captureMs);
                    await System.Threading.Tasks.Task.WhenAny(done.Task, System.Threading.Tasks.Task.Delay(5000));
                    await System.Threading.Tasks.Task.Delay(250);
                    w.Dismiss();
                    await System.Threading.Tasks.Task.Delay(400);
                }
                IsQuitting = true;
            }
            catch (Exception ex) { lines.AppendLine("ERREUR : " + ex); }
            File.WriteAllText(reportPath, lines.ToString());
            Shutdown();
        }

        public void ShowHistory()
        {
            if (_history == null)
            {
                _history = new HistoryWindow();
                _history.Closed += (s, e) => _history = null;
                _history.Show();
            }
            else
            {
                if (_history.WindowState == WindowState.Minimized) _history.WindowState = WindowState.Normal;
                _history.Activate();
            }
        }

        public void Quit()
        {
            IsQuitting = true;
            Settings?.Save();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _tray?.Dispose();
            _hotkeys?.Dispose();
            _mutex?.Dispose();
            _signal?.Dispose();
            _quitSignal?.Dispose();
            base.OnExit(e);
        }
    }
}
