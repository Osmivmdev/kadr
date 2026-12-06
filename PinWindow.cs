using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Capture épinglée : toujours au premier plan, déplaçable, zoomable.</summary>
    public sealed class PinWindow : Window
    {
        readonly BitmapSource _img;
        int _x, _y;
        double _zoom = 1.0;

        public PinWindow(BitmapSource img, int screenX, int screenY)
        {
            _img = img;
            _x = screenX;
            _y = screenY;
            Title = "Kadr · capture épinglée";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Theme.Accent;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = screenX;
            Top = screenY;
            Width = img.PixelWidth + 2;
            Height = img.PixelHeight + 2;
            ToolTip = "Glisser : déplacer · Molette : zoom · Ctrl+molette : opacité · Double-clic ou Échap : fermer";

            var image = new Image { Source = img, Stretch = Stretch.Fill, Margin = new Thickness(1) };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            Content = image;

            var menu = new ContextMenu();
            menu.Items.Add(MenuItem("Copier", () => ImageActions.CopyImage(_img)));
            menu.Items.Add(MenuItem("Enregistrer sous…", () => ImageActions.SaveAs(_img, DateTime.Now)));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Taille réelle", () => { _zoom = 1; Apply(); }));
            menu.Items.Add(MenuItem("Opacité 100 %", () => Opacity = 1));
            menu.Items.Add(MenuItem("Opacité 60 %", () => Opacity = 0.6));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Fermer", Close));
            ContextMenu = menu;
            AllowsTransparency = true; // nécessaire pour l'opacité

            SourceInitialized += (s, e) => Apply();
            MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount == 2) { Close(); return; }
                try { DragMove(); } catch (InvalidOperationException) { }
                var hwnd = new WindowInteropHelper(this).Handle;
                if (Native.GetCursorPos(out _) && hwnd != IntPtr.Zero)
                {
                    // mémorise la nouvelle position en pixels physiques
                    var source = PresentationSource.FromVisual(this);
                    double k = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    _x = (int)Math.Round(Left * k);
                    _y = (int)Math.Round(Top * k);
                }
            };
            MouseWheel += (s, e) =>
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                    Opacity = Math.Clamp(Opacity + (e.Delta > 0 ? 0.1 : -0.1), 0.2, 1.0);
                else
                {
                    _zoom = Math.Clamp(_zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.2, 5.0);
                    Apply();
                }
            };
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) Close();
                else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0) ImageActions.CopyImage(_img);
            };
        }

        static MenuItem MenuItem(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => action();
            return item;
        }

        void Apply()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int w = (int)Math.Round(_img.PixelWidth * _zoom) + 2, h = (int)Math.Round(_img.PixelHeight * _zoom) + 2;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _x, _y, w, h, Native.SWP_NOACTIVATE);
        }
    }
}
