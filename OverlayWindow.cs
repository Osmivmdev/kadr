using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>
    /// Full-screen window covering every monitor with the frozen image.
    /// It is created once and reused: opening it only costs the display.
    /// </summary>
    public sealed class OverlayWindow : Window
    {
        readonly AppSettings _settings;
        CaptureResult _cap;
        OverlayView _view;
        Stopwatch _sw;
        long _captureMs;
        bool _busy, _waitingFirstFrame;

        public bool IsOpen { get; private set; }

        /// <summary>First display: (total time since the shortcut, of which capture) in ms.</summary>
        public event Action<long, long> Rendered;
        /// <summary>The overlay was closed (action finished or cancelled).</summary>
        public event Action Finished;

        public OverlayWindow(AppSettings settings)
        {
            _settings = settings;
            Title = "Kadr";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = true;
            Background = Brushes.Black;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            Left = -32000;
            Top = -32000;
            Width = 100;
            Height = 100;

            PreviewKeyDown += (s, e) => _view?.HandleKey(e);
            Closing += (s, e) =>
            {
                // Alt+F4: closes the overlay without destroying the reusable window.
                if (App.Current is App app && !app.IsQuitting) { e.Cancel = true; Finish(); }
            };
        }

        /// <summary>Creates the system window without showing it (at startup).</summary>
        public void Prepare() => new WindowInteropHelper(this).EnsureHandle();

        public void Open(CaptureResult cap, CaptureMode mode, Stopwatch sw, long captureMs, Recipe recipe = null)
        {
            _cap = cap;
            _sw = sw;
            _captureMs = captureMs;
            _busy = false;
            IsOpen = true;

            _view = new OverlayView(cap, _settings, mode, recipe);
            _view.ActionRequested += OnAction;
            Content = _view;

            Prepare();
            PlaceOnVirtualScreen();
            _view.SetScale(VisualTreeHelper.GetDpi(this).DpiScaleX);

            _waitingFirstFrame = true;
            CompositionTarget.Rendering += OnFirstFrame;
            Show();
            Activate();
            _foreground = Native.ForceForeground(new WindowInteropHelper(this).Handle);
            Activate();
            _view.Focus();
            Keyboard.Focus(_view);
        }

        /// <summary>How the capture screen got the keyboard (null: Windows refused).</summary>
        string _foreground;
        internal string Foreground => _foreground;
        internal OverlayView View => _view;

        void OnFirstFrame(object sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnFirstFrame;
            if (!_waitingFirstFrame) return;
            _waitingFirstFrame = false;
            long total = _sw.ElapsedMilliseconds;
            Log.Write($"Overlay affiché en {total} ms (dont capture {_captureMs} ms), {_cap.Width}×{_cap.Height}, mode {_view?.Mode}, clavier : {_foreground ?? "refusé par Windows"}");
            Rendered?.Invoke(total, _captureMs);
        }

        void PlaceOnVirtualScreen()
        {
            if (_cap == null) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _cap.OriginX, _cap.OriginY, _cap.Width, _cap.Height, 0);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            _view?.SetScale(newDpi.DpiScaleX);
            if (IsOpen) Dispatcher.BeginInvoke(new Action(PlaceOnVirtualScreen));
        }

        /// <summary>Closes the overlay without any action (used by the latency test).</summary>
        public void Dismiss() => Finish();

        /// <summary>Hides the window and releases the capture (the window stays ready for the next one).</summary>
        void Finish()
        {
            if (!IsOpen) return;
            IsOpen = false;
            _waitingFirstFrame = false;
            CompositionTarget.Rendering -= OnFirstFrame;
            Hide();
            if (_view != null) _view.ActionRequested -= OnAction;
            Content = null;
            _view = null;
            _cap = null;
            Finished?.Invoke();
        }

        async void OnAction(OverlayAction action)
        {
            if (_busy || _view == null) return;
            var app = Application.Current as App;
            if (action == OverlayAction.Delay)
            {
                // Timer: the screen unfreezes during the countdown, then the capture screen opens again in the same mode
                int seconds = _view.PendingDelay;
                var mode = _view.Mode is CaptureMode.Scroll or CaptureMode.Video or CaptureMode.Gif ? _view.Mode : CaptureMode.Region;
                _busy = true;
                _settings.Save();
                Finish();
                app?.StartDelayedCapture(seconds, mode);
                return;
            }
            if (action == OverlayAction.Cancel || action == OverlayAction.Settings)
            {
                _busy = true;
                Finish();
                if (action == OverlayAction.Settings) app?.ShowSettings();
                return;
            }
            if (_view.Selection is not Rect sel || sel.Width < 1 || sel.Height < 1) return;
            _busy = true;
            var cap = _cap;
            var recipe = _view.PendingRecipe;
            var screen = new Int32Rect((int)Math.Round(sel.X) + cap.OriginX, (int)Math.Round(sel.Y) + cap.OriginY,
                                       Math.Max(1, (int)Math.Round(sel.Width)), Math.Max(1, (int)Math.Round(sel.Height)));
            if (cap.Reopened == null) // an image opened again is not an area of the screen to capture again
            {
                _settings.LastX = screen.X;
                _settings.LastY = screen.Y;
                _settings.LastW = screen.Width;
                _settings.LastH = screen.Height;
            }

            // Actions on the real screen: close the overlay first.
            if (action == OverlayAction.Scroll || action == OverlayAction.Video || action == OverlayAction.Gif)
            {
                _settings.Save();
                Finish();
                await System.Threading.Tasks.Task.Delay(150); // the overlay must have left the screen
                if (action == OverlayAction.Scroll) await ScrollCapture.RunAsync(screen, _settings);
                else Recorder.Start(screen, action == OverlayAction.Video ? RecordKind.Video : RecordKind.Gif, _settings);
                return;
            }

            BitmapSource img;
            try { img = _view.Compose(); }
            catch (Exception ex)
            {
                Log.Write("Composition : " + ex);
                Toast.Show("Erreur", ex.Message);
                Finish();
                return;
            }
            _settings.Save();
            Finish();

            var ctx = new CaptureContext { Time = cap.Time, ScreenX = screen.X, ScreenY = screen.Y };
            try
            {
                if (action == OverlayAction.Enter)
                {
                    recipe = _settings.FindRecipe(_settings.EnterRecipe);
                    action = recipe == null || (recipe.Steps.Count == 1 && recipe.Steps[0] == RecipeSteps.Copy) ? OverlayAction.Copy : OverlayAction.Recipe;
                }
                string text = null;
                bool keep = true;
                switch (action)
                {
                    case OverlayAction.Copy:
                        await CaptureActions.CopyAsync(img, ctx, _settings);
                        return; // the history is handled by CopyAsync
                    case OverlayAction.Recipe:
                        if (recipe != null) await CaptureActions.RunRecipeAsync(recipe, img, ctx, _settings);
                        return;
                    case OverlayAction.Save:
                        var path = ImageActions.SaveAs(img, cap.Time);
                        if (path != null) Toast.Show("Capture enregistrée", Path.GetFileName(path), 4000, "Afficher", () => ImageActions.ShowInFolder(path));
                        else keep = false;
                        break;
                    case OverlayAction.Pin:
                        new PinWindow(img, screen.X, screen.Y).Show();
                        break;
                    case OverlayAction.Ocr:
                        text = await Ocr.RecognizeAsync(img);
                        if (text == null)
                            Toast.Show("OCR indisponible", "Aucune langue de reconnaissance n'est installée dans Windows.");
                        else if (text.Trim().Length == 0)
                            Toast.Show("Aucun texte détecté", "Essayez une zone plus grande ou plus nette.");
                        else
                        {
                            ImageActions.CopyText(text);
                            int lines = text.Split('\n').Length;
                            Toast.Show("Texte copié", $"{lines} ligne{(lines > 1 ? "s" : "")} · collez avec Ctrl+V");
                        }
                        break;
                }
                if (keep && _settings.KeepHistory) _ = ImageActions.SaveToHistoryAsync(img, cap.Time, text);
            }
            catch (Exception ex)
            {
                Log.Write($"Action {action} : {ex}");
                Toast.Show("Erreur", ex.Message);
            }
        }
    }
}
