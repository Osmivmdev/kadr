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
    /// Fenêtre plein écran qui recouvre tous les écrans avec l'image figée.
    /// Elle est créée une seule fois puis réutilisée : l'ouvrir ne coûte que l'affichage.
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

        /// <summary>Premier affichage : (durée totale depuis le raccourci, dont capture) en ms.</summary>
        public event Action<long, long> Rendered;
        /// <summary>L'overlay a été refermé (action terminée ou annulée).</summary>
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
                // Alt+F4 : on referme l'overlay sans détruire la fenêtre réutilisable.
                if (App.Current is App app && !app.IsQuitting) { e.Cancel = true; Finish(); }
            };
        }

        /// <summary>Crée la fenêtre système sans l'afficher (au démarrage).</summary>
        public void Prepare() => new WindowInteropHelper(this).EnsureHandle();

        public void Open(CaptureResult cap, CaptureMode mode, Stopwatch sw, long captureMs)
        {
            _cap = cap;
            _sw = sw;
            _captureMs = captureMs;
            _busy = false;
            IsOpen = true;

            _view = new OverlayView(cap, _settings, mode);
            _view.ActionRequested += OnAction;
            Content = _view;

            Prepare();
            PlaceOnVirtualScreen();
            _view.SetScale(VisualTreeHelper.GetDpi(this).DpiScaleX);

            _waitingFirstFrame = true;
            CompositionTarget.Rendering += OnFirstFrame;
            Show();
            Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
            _view.Focus();
            Keyboard.Focus(_view);
        }

        void OnFirstFrame(object sender, EventArgs e)
        {
            CompositionTarget.Rendering -= OnFirstFrame;
            if (!_waitingFirstFrame) return;
            _waitingFirstFrame = false;
            long total = _sw.ElapsedMilliseconds;
            Log.Write($"Overlay affiché en {total} ms (dont capture {_captureMs} ms), {_cap.Width}×{_cap.Height}");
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

        /// <summary>Referme l'overlay sans action (utilisé par le test de latence).</summary>
        public void Dismiss() => Finish();

        /// <summary>Cache la fenêtre et libère la capture (la fenêtre reste prête pour la suivante).</summary>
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
            if (action == OverlayAction.Cancel)
            {
                _busy = true;
                Finish();
                return;
            }
            if (_view.Selection is not Rect sel || sel.Width < 1 || sel.Height < 1) return;
            _busy = true;
            var cap = _cap;

            BitmapSource img;
            try { img = _view.Compose(); }
            catch (Exception ex)
            {
                Log.Write("Composition : " + ex);
                Toast.Show("Erreur", ex.Message);
                Finish();
                return;
            }

            _settings.LastX = (int)sel.X + cap.OriginX;
            _settings.LastY = (int)sel.Y + cap.OriginY;
            _settings.LastW = (int)sel.Width;
            _settings.LastH = (int)sel.Height;
            _settings.Save();
            Finish();

            try
            {
                string text = null;
                bool keep = true;
                switch (action)
                {
                    case OverlayAction.Copy:
                        ImageActions.CopyImage(img);
                        Toast.Show("Copié dans le presse-papiers", $"{img.PixelWidth} × {img.PixelHeight} px · collez avec Ctrl+V");
                        break;
                    case OverlayAction.Save:
                        var path = ImageActions.SaveAs(img, cap.Time);
                        if (path != null) Toast.Show("Capture enregistrée", Path.GetFileName(path));
                        else keep = false;
                        break;
                    case OverlayAction.Pin:
                        new PinWindow(img, (int)sel.X + cap.OriginX, (int)sel.Y + cap.OriginY).Show();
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
