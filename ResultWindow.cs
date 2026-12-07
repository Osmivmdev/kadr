using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Résultat d'une capture avec défilement ou d'un enregistrement : aperçu et actions.</summary>
    public sealed class ResultWindow : MacWindow
    {
        readonly BitmapSource _image;
        readonly string _file;
        MediaElement _media;

        ResultWindow(BitmapSource image, string file, string title, string detail)
        {
            _image = image;
            _file = file;
            Title = "Kadr · " + title;
            Width = 860;
            Height = 640;
            MinWidth = 560;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel { Margin = new Thickness(96, 12, 24, 12) };
            head.Children.Add(Ui.Title(title, 16));
            head.Children.Add(Ui.Text(detail, 12, null, "KadrMuted"));
            root.Children.Add(head);

            var stage = new Border { Margin = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(10), ClipToBounds = true };
            stage.SetResourceReference(Border.BackgroundProperty, "KadrField");
            Grid.SetRow(stage, 1);
            root.Children.Add(stage);
            if (image != null)
            {
                var img = new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(16) };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                // Image très haute : on l'affiche à la largeur de la fenêtre et on fait défiler.
                if (image.PixelHeight > image.PixelWidth * 2.2)
                {
                    // à la largeur de la fenêtre, sans jamais agrandir (l'image resterait floue)
                    img.Stretch = Stretch.Uniform;
                    img.VerticalAlignment = VerticalAlignment.Top;
                    img.HorizontalAlignment = HorizontalAlignment.Center;
                    img.MaxWidth = image.PixelWidth;
                    var sv = new ScrollViewer { Content = img, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                    stage.Child = sv;
                }
                else img.MaxWidth = image.PixelWidth;
                if (stage.Child == null) { img.MaxHeight = image.PixelHeight; stage.Child = img; }
            }
            else if (file != null && file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                _media = new MediaElement { Source = new Uri(file), LoadedBehavior = MediaState.Manual, IsMuted = true, Stretch = Stretch.Uniform, Margin = new Thickness(16) };
                _media.MediaEnded += (s, e) => { _media.Position = TimeSpan.Zero; _media.Play(); };
                Loaded += (s, e) => _media.Play();
                Closed += (s, e) => _media.Close();
                stage.Child = _media;
            }
            else if (file != null)
            {
                var first = FirstFrame(file);
                var grid = new Grid();
                grid.Children.Add(new Image { Source = first, Stretch = Stretch.Uniform, Margin = new Thickness(16) });
                var badge = Ui.Keycap("GIF animé");
                badge.HorizontalAlignment = HorizontalAlignment.Left;
                badge.VerticalAlignment = VerticalAlignment.Top;
                badge.Margin = new Thickness(26);
                grid.Children.Add(badge);
                stage.Child = grid;
            }

            var bar = new DockPanel { Margin = new Thickness(20, 14, 20, 18), LastChildFill = false };
            void AddRight(Button b, bool first = false)
            {
                b.Margin = new Thickness(first ? 0 : 8, 0, 0, 0);
                DockPanel.SetDock(b, Dock.Right);
                bar.Children.Insert(0, b);
            }
            var copy = Ui.Button(image != null ? "Copier" : "Copier le fichier", Copy, "MacPrimaryButton", Icons.Copy);
            copy.IsDefault = true;
            AddRight(copy, true);
            if (image != null)
            {
                AddRight(Ui.Button("Épingler", () => { Native.GetCursorPos(out var p); new PinWindow(_image, p.X - 200, p.Y - 150).Show(); }, "MacButton", Icons.Pin));
                AddRight(Ui.Button("Enregistrer…", () => ImageActions.SaveAs(_image, DateTime.Now), "MacButton", Icons.Save));
            }
            else
            {
                var show = Ui.Button("Afficher dans le dossier", () => ImageActions.ShowInFolder(_file), "MacButton", Icons.Folder);
                show.Margin = new Thickness(0);
                DockPanel.SetDock(show, Dock.Left);
                bar.Children.Add(show);
            }
            Grid.SetRow(bar, 2);
            root.Children.Add(bar);
            Content = root;
            PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        void Copy()
        {
            try
            {
                if (_image != null) { ImageActions.CopyImage(_image); Toast.Show("Image copiée", $"{_image.PixelWidth} × {_image.PixelHeight} px"); }
                else { ImageActions.CopyFile(_file); Toast.Show("Fichier copié", "Collez-le dans une conversation, un e-mail ou un dossier."); }
            }
            catch (Exception ex) { Toast.Show("Copie impossible", ex.Message); }
        }

        static BitmapSource FirstFrame(string gif)
        {
            try
            {
                using var fs = File.OpenRead(gif);
                var dec = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var f = dec.Frames[0];
                f.Freeze();
                return f;
            }
            catch { return null; }
        }

        public static void ShowImage(BitmapSource img, string title, string detail) => Open(new ResultWindow(img, null, title, detail));

        public static void ShowFile(string path, string title, string detail) => Open(new ResultWindow(null, path, title, detail));

        static void Open(ResultWindow w)
        {
            w.Show();
            w.Activate();
        }

        /// <summary>Pour l'autotest : la fenêtre sans l'afficher.</summary>
        internal static FrameworkElement Preview(BitmapSource img, string title, string detail, out MacWindow window)
        {
            var w = new ResultWindow(img, null, title, detail);
            window = w;
            return (FrameworkElement)w.Content;
        }
    }
}
