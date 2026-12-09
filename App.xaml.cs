using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Kadr
{
    public partial class App : Application
    {
        public static string Version => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.2.0";

        public AppSettings Settings { get; private set; }

        TrayIcon _tray;
        HotkeyManager _hotkeys;
        Mutex _mutex;
        EventWaitHandle _signal, _quitSignal, _settingsSignal;
        OverlayWindow _overlay;
        HistoryWindow _history;
        SettingsWindow _settingsWindow;
        bool _starting;
        DispatcherTimer _retryTimer;
        string _lastConflict;

        public bool IsQuitting { get; private set; }

        /// <summary>Pour l'autotest : réglages de démonstration (jamais enregistrés chez l'utilisateur).</summary>
        internal void TestSetSettings(AppSettings s) => Settings = s;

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
            if (args.Length > 0 && args[0] == "--record-test")
            {
                LiveTests.RunRecord(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-enregistrement"));
                return;
            }
            if (args.Length > 0 && args[0] == "--window-test")
            {
                LiveTests.RunWindows(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-fenetres"));
                return;
            }
            if (args.Length > 0 && args[0] == "--scroll-test")
            {
                LiveTests.RunScroll(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-defilement"));
                return;
            }

            string user = Environment.UserName;
            _mutex = new Mutex(true, "Kadr.SingleInstance." + user, out bool firstInstance);
            _signal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.CaptureSignal." + user);
            // Signal de fermeture : l'installateur et « Kadr.exe --quit » s'en servent pour fermer Kadr proprement.
            _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.QuitSignal." + user);
            // Relancer Kadr (menu Démarrer, Bureau) ouvre ses Réglages : pas besoin de faire une capture pour y accéder.
            _settingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.SettingsSignal." + user);
            if (args.Contains("--quit"))
            {
                if (!firstInstance) _quitSignal.Set();
                Shutdown();
                return;
            }
            if (!firstInstance)
            {
                // Kadr tourne déjà : --capture lui demande une capture, sinon il ouvre ses Réglages.
                if (args.Contains("--capture")) _signal.Set();
                else if (!args.Contains("--background")) _settingsSignal.Set();
                Shutdown();
                return;
            }
            ClipActions.CleanTemp();

            Settings = AppSettings.Load();
            ApplySetupChoices();
            Theme.Apply(Settings);
            SystemEvents.UserPreferenceChanged += OnSystemPreference;
            _overlay = new OverlayWindow(Settings);
            _tray = new TrayIcon(this);
            _hotkeys = new HotkeyManager();
            ApplyHotkeys();
            bool prt = _hotkeys.IsActive(HotkeyIds.Region);
            Log.Write($"Démarrage v{Version}. Raccourcis actifs : {string.Join(", ", _hotkeys.Bindings.Where(_hotkeys.IsActive).Select(b => b.Key.Display))}"
                    + $" ; crochet Impr. écran : {(_hotkeys.HookActive ? "oui" : "non")}");
            StartHotkeyRetry();

            var listener = new Thread(() =>
            {
                var handles = new WaitHandle[] { _signal, _quitSignal, _settingsSignal };
                while (true)
                {
                    int which = WaitHandle.WaitAny(handles);
                    if (which == 1)
                    {
                        Log.Write("Fermeture demandée (installation ou --quit)");
                        Dispatcher.BeginInvoke(new Action(Quit));
                        return;
                    }
                    if (which == 2) { Dispatcher.BeginInvoke(new Action(() => ShowSettings())); continue; }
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
            Dispatcher.BeginInvoke(new Action(() => Welcome(prt)), DispatcherPriority.ApplicationIdle);
            if (args.Contains("--capture")) Dispatcher.BeginInvoke(new Action(() => StartCapture(CaptureMode.Region)), DispatcherPriority.ApplicationIdle);
            // Lancé à la main (menu Démarrer, Bureau) : les Réglages s'ouvrent. Au démarrage de Windows (--background) : rien.
            bool manual = args.Length == 0;
            if (args.Contains("--settings") || manual) Dispatcher.BeginInvoke(new Action(() => ShowSettings()), DispatcherPriority.ApplicationIdle);
        }

        // ------------------------------------------------------------------ réglages

        /// <summary>
        /// Choix faits dans l'installateur (apparence, accent, Impr. écran prioritaire) : repris une seule fois
        /// par passage de l'installateur, pour ne pas écraser ce que l'utilisateur change ensuite dans les Réglages.
        /// </summary>
        void ApplySetupChoices()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Kadr\Setup");
                if (k?.GetValue("ChoicesStamp") is not string stamp || stamp == Settings.SetupStamp) return;
                if (k.GetValue("Theme") is string theme) Settings.ThemeMode = theme;
                if (k.GetValue("Accent") is string accent && accent.Length > 0) Settings.Accent = accent;
                if (k.GetValue("ForcePrintScreen") is int force) Settings.ForcePrintScreen = Settings.ReplaceWinShiftS = force != 0;
                Settings.SetupStamp = stamp;
                Settings.Save();
                Log.Write($"Choix de l'installateur repris : thème {Settings.ThemeMode}, accent {Settings.Accent}, Impr. écran prioritaire {Settings.ForcePrintScreen}");
            }
            catch (Exception ex) { Log.Write("Choix de l'installateur illisibles : " + ex.Message); }
        }

        void OnSystemPreference(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Color || e.Category == UserPreferenceCategory.VisualStyle)
                Dispatcher.BeginInvoke(new Action(() => Theme.Apply(Settings)));
        }

        /// <summary>Appelé par la fenêtre Réglages après chaque changement.</summary>
        public void OnSettingsChanged(bool hotkeys = false, bool theme = false)
        {
            if (theme) Theme.Apply(Settings);
            if (hotkeys) ApplyHotkeys();
        }

        public void ShowSettings(string section = null)
        {
            if (_settingsWindow == null)
            {
                _settingsWindow = new SettingsWindow(this, section);
                _settingsWindow.Closed += (s, e) => _settingsWindow = null;
                _settingsWindow.Show();
            }
            else
            {
                if (section != null) _settingsWindow.ShowSection(section);
                if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
        }

        /// <summary>Ouvre les réglages une fois l'écran de capture refermé.</summary>
        public void ShowSettingsLater(string section) => Dispatcher.BeginInvoke(new Action(() => ShowSettings(section)), DispatcherPriority.Background);

        // ------------------------------------------------------------------ raccourcis

        void ApplyHotkeys()
        {
            var list = new List<HotkeyManager.Binding>();
            void Add(string id, string label, Action action) =>
                list.Add(new HotkeyManager.Binding { Id = id, Label = label, Key = Hotkey.Parse(Settings.HotkeyFor(id)), Action = action });
            Add(HotkeyIds.Region, "Capturer une zone", () => StartCapture(CaptureMode.Region));
            Add(HotkeyIds.LastRegion, "Recapturer la dernière zone", () => StartCapture(CaptureMode.LastRegion));
            Add(HotkeyIds.FullScreen, "Écran entier", () => StartCapture(CaptureMode.FullScreen));
            Add(HotkeyIds.Backup, "Capture (secours)", () => StartCapture(CaptureMode.Region));
            Add(HotkeyIds.Scroll, "Défilement", () => StartCapture(CaptureMode.Scroll));
            Add(HotkeyIds.Video, "Vidéo", () => ToggleRecording(CaptureMode.Video));
            Add(HotkeyIds.Gif, "GIF", () => ToggleRecording(CaptureMode.Gif));
            Add(HotkeyIds.Settings, "Réglages", () => ShowSettings());
            foreach (var r in Settings.Recipes.Where(x => !string.IsNullOrWhiteSpace(x.Hotkey)))
            {
                var recipe = r;
                list.Add(new HotkeyManager.Binding
                {
                    Id = HotkeyIds.RecipePrefix + r.Id,
                    Label = "Recette « " + r.Name + " »",
                    Key = Hotkey.Parse(r.Hotkey),
                    Action = () => StartCapture(recipe.Instant ? CaptureMode.Recipe : CaptureMode.Region, 0, recipe)
                });
            }
            // Deux actions sur la même touche : la première l'emporte.
            var unique = list.Where(b => !b.Key.IsEmpty).GroupBy(b => b.Key).Select(g => g.First()).ToList();
            _hotkeys.RegionFallback = () => StartCapture(CaptureMode.Region);
            _hotkeys.FullScreenFallback = () => StartCapture(CaptureMode.FullScreen);
            _hotkeys.WinShiftSAction = () => StartCapture(CaptureMode.Region);
            _hotkeys.SetBindings(unique, Settings.ForcePrintScreen, Settings.ReplaceWinShiftS);
            _tray?.SetHint(_hotkeys.IsActive(HotkeyIds.Region) ? Hotkey.Parse(Settings.HotkeyFor(HotkeyIds.Region)).Display + " pour capturer"
                                                               : Hotkey.Parse(Settings.HotkeyFor(HotkeyIds.Backup)).Display + " pour capturer");
            if (_hotkeys.Failed.Any()) Log.Write("Raccourcis refusés : " + string.Join(", ", _hotkeys.Failed.Select(b => b.Key.Display)));
            StartHotkeyRetry();
        }

        public IEnumerable<string> FailedHotkeys() => _hotkeys?.Failed.Select(b => b.Id) ?? Enumerable.Empty<string>();

        public void SuspendHotkeys(bool on) { if (_hotkeys != null) _hotkeys.Suspended = on; }

        /// <summary>
        /// Toutes les 5 s : reprend les raccourcis libérés par une autre appli, et repose le crochet Impr. écran
        /// quand une appli de capture vient de démarrer (elle a pu poser son propre crochet devant le nôtre).
        /// </summary>
        void StartHotkeyRetry()
        {
            if (_retryTimer != null) return;
            _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _retryTimer.Tick += (s, e) =>
            {
                if (_hotkeys.Suspended) return;
                var obtained = _hotkeys.RetryFailed();
                if (obtained.Count > 0) Log.Write("Raccourcis obtenus : " + string.Join(", ", obtained.Select(b => b.Key.Display)));
                if (obtained.Any(b => b.Id == HotkeyIds.Region) && !_hotkeys.HookActive)
                {
                    _tray.SetHint(obtained.First(b => b.Id == HotkeyIds.Region).Key.Display + " pour capturer");
                    Toast.Show("Impr. écran ouvre maintenant Kadr", "La touche vient d'être libérée par l'autre appli.");
                }
                string conflict = HotkeyManager.FindConflictingApp();
                if (conflict != null && conflict != _lastConflict && _hotkeys.HookActive)
                {
                    _hotkeys.RefreshHook();
                    Log.Write($"{conflict} vient de démarrer : crochet Impr. écran reposé devant le sien.");
                }
                _lastConflict = conflict;
            };
            _retryTimer.Start();
        }

        void Welcome(bool printScreenOk)
        {
            var key = Hotkey.Parse(Settings.HotkeyFor(HotkeyIds.Region)).Display;
            var backup = Hotkey.Parse(Settings.HotkeyFor(HotkeyIds.Backup)).Display;
            if (!printScreenOk)
            {
                string other = HotkeyManager.FindConflictingApp();
                string message;
                if (other != null)
                    message = $"{other} la réserve. Activez « Impr. écran ouvre toujours Kadr » dans les Réglages, ou fermez {other}.";
                else if (WindowsSnippingOwnsPrintScreen())
                    message = "L'Outil Capture de Windows la réserve. Désactivez « Utiliser Impr. écran pour ouvrir la capture d'écran » "
                            + "dans Paramètres > Accessibilité > Clavier : Kadr reprendra la touche tout seul.";
                else
                    message = "Une autre appli la réserve. Dès qu'elle la libère, Kadr la reprend tout seul.";
                if (_hotkeys.IsActive(HotkeyIds.Backup)) message += $" En attendant : {backup}.";
                Toast.Show(key + " est déjà prise", message, 9000, "Réglages", () => ShowSettings("general"));
                return;
            }
            if (!Settings.FirstRunDone)
            {
                Toast.Show("Kadr est prêt", $"{key} pour capturer une zone. Pour les Réglages, rouvrez Kadr depuis le menu Démarrer.", 6000, "Réglages", () => ShowSettings());
                Settings.FirstRunDone = true;
                Settings.Save();
            }
        }

        /// <summary>Réglage Windows 11 « Utiliser Impr. écran pour ouvrir la capture d'écran » (1 = activé).</summary>
        static bool WindowsSnippingOwnsPrintScreen()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
                return key?.GetValue("PrintScreenKeyForSnippingEnabled") is int v && v != 0;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ capture

        void ToggleRecording(CaptureMode mode)
        {
            if (Recorder.Current != null) { Recorder.Current.Stop(); return; }
            StartCapture(mode);
        }

        public void StartCapture(CaptureMode mode, int delayMs = 0, Recipe recipe = null)
        {
            if (_overlay == null) return;
            if (Recorder.Current != null || ScrollCapture.Running) return;
            if (_overlay.IsOpen || _starting)
            {
                _overlay.Activate();
                return;
            }
            if (delayMs > 0)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(delayMs) };
                timer.Tick += (s, e) => { timer.Stop(); StartCapture(mode, 0, recipe); };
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
                _overlay.Open(cap, mode, sw, captureMs, recipe);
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
                var view = new OverlayView(cap, (Current as App)?.Settings ?? new AppSettings(), CaptureMode.Region);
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
                Settings = new AppSettings { LastX = 240, LastY = 160, LastW = 1100, LastH = 620 };
                Theme.Apply(Settings);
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
                    w.Open(cap, CaptureMode.LastRegion, sw, captureMs);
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
            try { Recorder.Current?.Stop(); } catch { }
            Settings?.Save();
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= OnSystemPreference;
            _tray?.Dispose();
            _hotkeys?.Dispose();
            _mutex?.Dispose();
            _signal?.Dispose();
            _quitSignal?.Dispose();
            base.OnExit(e);
        }
    }
}
