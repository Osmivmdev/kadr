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

        /// <summary>For the self-test: demo settings (never saved on the user's machine).</summary>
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
            if (args.Length > 0 && args[0] == "--focus-test")
            {
                LiveTests.RunFocus(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-clavier"));
                return;
            }
            if (args.Length > 0 && args[0] == "--focus-dummy")
            {
                LiveTests.RunFocusDummy();
                return;
            }
            if (args.Length > 0 && args[0] == "--hotkey-test")
            {
                LiveTests.RunHotkeys(args.Length > 1 ? args[1] : Path.Combine(Path.GetTempPath(), "kadr-raccourcis"));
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
            // Quit signal: the installer and "Kadr.exe --quit" use it to close Kadr cleanly.
            _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.QuitSignal." + user);
            // Launching Kadr again (Start menu, Desktop) opens its Settings: no capture needed to reach them.
            _settingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Kadr.SettingsSignal." + user);
            if (args.Contains("--quit"))
            {
                if (!firstInstance) _quitSignal.Set();
                Shutdown();
                return;
            }
            if (!firstInstance)
            {
                // Kadr is already running: --capture asks it for a capture, otherwise it opens its Settings.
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
                    + $" ; crochet clavier : {(_hotkeys.HookActive ? "oui" : "non")}");
            StartHotkeyRetry();
            AnnounceUpdateDone();
            StartUpdateChecks();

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
                if (args.Contains("--smoke-test")) Quit(); // checks the full startup, then quits cleanly
            }), DispatcherPriority.ApplicationIdle);
            Dispatcher.BeginInvoke(new Action(() => Welcome(prt)), DispatcherPriority.ApplicationIdle);
            if (args.Contains("--capture")) Dispatcher.BeginInvoke(new Action(() => StartCapture(CaptureMode.Region)), DispatcherPriority.ApplicationIdle);
            // Launched by hand (Start menu, Desktop): the Settings open. At Windows startup (--background): nothing.
            bool manual = args.Length == 0;
            if (args.Contains("--settings") || manual) Dispatcher.BeginInvoke(new Action(() => ShowSettings()), DispatcherPriority.ApplicationIdle);
        }

        // ------------------------------------------------------------------ settings

        /// <summary>
        /// Choices made in the installer (appearance, accent, Print Screen priority): applied once per
        /// installer run, so they never overwrite what the user changes later in the Settings.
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

        /// <summary>Called by the Settings window after each change.</summary>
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
            Native.BringToFront(_settingsWindow);
        }

        /// <summary>Opens the settings once the capture screen is closed.</summary>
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
            Add(HotkeyIds.Delayed, "Capture avec retardateur", ToggleDelayedCapture);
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
            // Two actions on the same key: the first one wins.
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

        /// <summary>Does Kadr really own the shortcut (granted by Windows, or held by the Print Screen hook)?</summary>
        public bool HotkeyActive(string id) => TestHotkeyActive?.Invoke(id) ?? (_hotkeys != null && _hotkeys.IsActive(id));

        /// <summary>Shortcut also reserved by another app (Kadr goes first).</summary>
        public bool HotkeyShared(string id) => TestHotkeyShared?.Invoke(id) ?? (_hotkeys != null && _hotkeys.IsShared(id));
        internal Func<string, bool> TestHotkeyShared;

        /// <summary>For the self-test screens (no real shortcuts).</summary>
        internal Func<string, bool> TestHotkeyActive;

        /// <summary>For the keyboard test: the capture screen, as on a normal startup.</summary>
        internal OverlayWindow TestPrepareOverlay() => _overlay ??= new OverlayWindow(Settings);

        /// <summary>For the shortcut test: Kadr's real shortcuts, with the current settings.</summary>
        internal HotkeyManager TestStartHotkeys()
        {
            _hotkeys = new HotkeyManager();
            ApplyHotkeys();
            return _hotkeys;
        }

        /// <summary>Settings test mode: received shortcuts are reported instead of run (null: end of the test).</summary>
        public void SetHotkeyTest(Action<string, Hotkey> sink) { if (_hotkeys != null) _hotkeys.TestSink = sink; }

        public void SuspendHotkeys(bool on) { if (_hotkeys != null) _hotkeys.Suspended = on; }

        /// <summary>
        /// Every 5 s: takes back the shortcuts released by another app, and reinstalls the Print Screen hook
        /// when a capture app has just started (it may have installed its own hook in front of ours).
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
                    Log.Write($"{conflict} vient de démarrer : crochet de Kadr reposé devant le sien.");
                _lastConflict = conflict;
                // Every 5 s the hook is reinstalled: an app started after Kadr (Discord, mouse software…)
                // can no longer swallow its shortcuts before it.
                if (_hotkeys.HookActive) _hotkeys.RefreshHook();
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

        /// <summary>Windows 11 setting "Use the Print screen key to open screen capture" (1 = on).</summary>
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

        // ------------------------------------------------------------------ updates

        DispatcherTimer _updateTimer;
        Version _updateShown;

        /// <summary>First startup after an update: a notification says so.</summary>
        void AnnounceUpdateDone()
        {
            string before = Settings.LastRunVersion;
            if (before == Version) return;
            Settings.LastRunVersion = Version;
            Settings.Save();
            if (string.IsNullOrEmpty(before)) return;
            Log.Write($"Mise à jour faite : {before} → {Version}");
            Dispatcher.BeginInvoke(new Action(() => Toast.Show($"Kadr est à jour : {Version}", "Les nouveautés sont sur la page des versions.", 6000, "Nouveautés",
                                                               () => Updater.OpenPage())), DispatcherPriority.ApplicationIdle);
        }

        /// <summary>
        /// A single check, when Kadr starts (with the PC). At startup the network sometimes comes up after
        /// Kadr: without a connection, two more tries (2 then 7 minutes later), then nothing until the next startup.
        /// </summary>
        void StartUpdateChecks()
        {
            var delays = new[] { TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(7) };
            int attempt = 0;
            _updateTimer = new DispatcherTimer { Interval = delays[0] };
            _updateTimer.Tick += async (s, e) =>
            {
                _updateTimer.Stop();
                if (!Settings.CheckUpdates) return;
                var r = await Updater.CheckAsync();
                if (Updater.LastFailedNetwork && ++attempt < delays.Length)
                {
                    _updateTimer.Interval = delays[attempt];
                    _updateTimer.Start();
                    return;
                }
                OfferUpdate(r);
            };
            _updateTimer.Start();
        }

        /// <summary>Opens the update window (once per version and per session, never during a capture).</summary>
        void OfferUpdate(ReleaseInfo r)
        {
            if (r == null || r.Version.ToString(3) == Settings.SkippedVersion || r.Version.Equals(_updateShown)) return;
            bool busy = (_overlay?.IsOpen ?? false) || _starting || Recorder.Current != null || ScrollCapture.Running || ClipWindow.Current != null;
            if (busy)
            {
                // During a capture or a recording: offered again one minute later
                var later = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                later.Tick += (s, e) => { later.Stop(); OfferUpdate(r); };
                later.Start();
                return;
            }
            _updateShown = r.Version;
            UpdateWindow.ShowFor(r, Settings, activate: false);
        }

        /// <summary>From the menu or the Settings: check right away (and open the window if there is something newer).</summary>
        public async System.Threading.Tasks.Task<ReleaseInfo> CheckUpdatesNow()
        {
            var r = await Updater.CheckAsync();
            if (r != null) UpdateWindow.ShowFor(r, Settings, activate: true);
            return r;
        }

        // ------------------------------------------------------------------ timer

        Countdown _countdown;

        /// <summary>Countdown running (timer before a capture).</summary>
        public bool CountdownRunning => _countdown?.Running == true;

        /// <summary>
        /// Timer: a countdown, then the capture screen opens in this mode, freezing what was opened meanwhile
        /// (a menu, a tooltip). The countdown never takes the keyboard.
        /// </summary>
        public void StartDelayedCapture(int seconds, CaptureMode mode = CaptureMode.Region)
        {
            if (_overlay == null || _overlay.IsOpen || _starting || Recorder.Current != null || ScrollCapture.Running) return;
            CancelDelayedCapture();
            Log.Write($"Retardateur : capture dans {seconds} s");
            Toast.HideNow();
            Countdown c = null;
            c = new Countdown(seconds, () => { if (_countdown == c) _countdown = null; StartCapture(mode); });
            _countdown = c;
        }

        public void CancelDelayedCapture()
        {
            var c = _countdown;
            _countdown = null;
            c?.Cancel();
        }

        /// <summary>"Capture avec retardateur" shortcut: starts the countdown, or cancels it when pressed again.</summary>
        void ToggleDelayedCapture()
        {
            if (CountdownRunning) { CancelDelayedCapture(); return; }
            StartDelayedCapture(Settings.CaptureDelay);
        }

        public void StartCapture(CaptureMode mode, int delayMs = 0, Recipe recipe = null)
        {
            if (_overlay == null) return;
            if (delayMs == 0) CancelDelayedCapture(); // another capture asked for meanwhile goes first
            if (Recorder.Current != null || ScrollCapture.Running) return;
            if (_overlay.IsOpen || _starting)
            {
                if (_overlay.IsOpen) Native.BringToFront(_overlay); else _overlay.Activate();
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
        /// A capture of the history opened again in the capture screen, to annotate it: everything works as after a
        /// capture (copy, save, pin, recipes), and the result joins the history next to the original, which stays.
        /// </summary>
        public void Annotate(string path)
        {
            if (_overlay == null || _overlay.IsOpen || _starting || Recorder.Current != null || ScrollCapture.Running) return;
            CancelDelayedCapture();
            _starting = true;
            try
            {
                Toast.HideNow();
                var img = ImageActions.LoadFile(path);
                var sw = Stopwatch.StartNew();
                var cap = ScreenCapture.Capture();
                Native.GetCursorPos(out var p);
                if (!ScreenCapture.Embed(cap, img, new Point(p.X - cap.OriginX, p.Y - cap.OriginY)))
                {
                    Toast.Show("Capture trop grande", $"{img.PixelWidth} × {img.PixelHeight} px : elle ne tient sur aucun écran à sa taille réelle.");
                    return;
                }
                Log.Write($"Capture rouverte pour l'annoter : {Path.GetFileName(path)}");
                _overlay.Open(cap, CaptureMode.Reopen, sw, sw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                Log.Write("Capture rouverte : " + ex);
                Toast.Show("Impossible de rouvrir la capture", ex.Message);
                if (_overlay.IsOpen) _overlay.Dismiss();
            }
            finally
            {
                _starting = false;
            }
        }

        /// <summary>
        /// Warms up the overlay off screen at startup (JIT compilation, fonts, styles),
        /// so the very first capture opens as fast as the next ones.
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
                ScreenCapture.Capture(); // initializes GDI; the image is dropped right away
                Log.Write($"Préchauffage : {sw.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) { Log.Write("Préchauffage : " + ex.Message); }
        }

        /// <summary>Real measurement: opens and closes the overlay several times, without saving anything.</summary>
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
                Native.BringToFront(_history);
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
