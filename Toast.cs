using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>Notification « style Mac » en haut à droite : glisse, puis disparaît seule.</summary>
    public static class Toast
    {
        static Window _current;
        static DispatcherTimer _timer;

        /// <summary>Pour l'autotest : dernière notification construite (rendue hors écran).</summary>
        internal static FrameworkElement LastCard;
        internal static bool Silent;

        public static void Show(string title, string message, int milliseconds = 2800, string actionLabel = null, Action action = null)
        {
            HideNow();
            var card = BuildCard(title, message, actionLabel, action);
            LastCard = card;
            if (Silent) return;

            var w = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = card,
                Title = "Kadr",
                Opacity = 0
            };
            w.SourceInitialized += (s, e) => Native.MakeNoActivate(new System.Windows.Interop.WindowInteropHelper(w).Handle);
            w.MouseLeftButtonUp += (s, e) => { if (!(e.OriginalSource is FrameworkElement fe && fe.TemplatedParent is Button)) HideNow(); };
            w.Loaded += (s, e) =>
            {
                var area = SystemParameters.WorkArea;
                w.Left = area.Right - w.ActualWidth - 4;
                w.Top = area.Top + 4;
                var slide = new TranslateTransform(40, 0);
                card.RenderTransform = slide;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
                w.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            };
            w.Left = -10000;
            w.Top = -10000;
            _current = w;
            w.Show();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            _timer.Tick += (s, e) => FadeOut();
            _timer.Start();
            w.MouseEnter += (s, e) => _timer?.Stop();
            w.MouseLeave += (s, e) => _timer?.Start();
        }

        internal static FrameworkElement BuildCard(string title, string message, string actionLabel, Action action)
        {
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var t = Ui.Text(title, 13.5, FontWeights.SemiBold);
            texts.Children.Add(t);
            if (!string.IsNullOrEmpty(message))
            {
                var m = Ui.Text(message, 12.5, null, "KadrMuted", wrap: true);
                m.MaxWidth = 290;
                m.Margin = new Thickness(0, 2, 0, 0);
                m.LineHeight = 17;
                texts.Children.Add(m);
            }

            var row = new DockPanel { LastChildFill = true };
            var mark = AppMark(34);
            mark.Margin = new Thickness(0, 0, 12, 0);
            mark.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            if (actionLabel != null && action != null)
            {
                var b = Ui.Button(actionLabel, () => { HideNow(); action(); });
                b.MinWidth = 0;
                b.Height = 28;
                b.Margin = new Thickness(14, 0, 0, 0);
                b.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(b, Dock.Right);
                row.Children.Add(b);
            }
            row.Children.Add(texts);

            var card = new Border
            {
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 11, 14, 12),
                Margin = new Thickness(18, 14, 18, 26),
                MinWidth = 300,
                MaxWidth = 440,
                Child = row,
                Effect = Ui.Shadow(26, 7, Theme.IsDark ? 0.5 : 0.22)
            };
            card.SetResourceReference(Border.BackgroundProperty, "KadrMenu");
            card.SetResourceReference(Border.BorderBrushProperty, "KadrPanelBorder");
            TextOptions.SetTextFormattingMode(card, TextFormattingMode.Ideal);
            card.SetResourceReference(TextElement.FontFamilyProperty, "KadrFont");
            return card;
        }

        /// <summary>L'icône de Kadr : viseur blanc sur une tuile arrondie aux couleurs de l'accent.</summary>
        public static FrameworkElement AppMark(double size)
        {
            var accent = Theme.AccentColor;
            var tile = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size * 0.26),
                Background = new LinearGradientBrush(Theme.Mix(accent, Colors.White, 0.18), Theme.Mix(accent, Colors.Black, 0.12), 90)
            };
            var canvas = new Canvas { Width = 40, Height = 40 };
            var on = new SolidColorBrush(Theme.OnAccentColor);
            canvas.Children.Add(new Path
            {
                Data = Geometry.Parse("M10,17 V10 H17 M23,10 H30 V17 M30,23 V30 H23 M17,30 H10 V23"),
                Stroke = on,
                StrokeThickness = 3.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
            var dot = new Ellipse { Width = 6.6, Height = 6.6, Fill = on };
            Canvas.SetLeft(dot, 16.7);
            Canvas.SetTop(dot, 16.7);
            canvas.Children.Add(dot);
            tile.Child = new Viewbox { Child = canvas };
            return tile;
        }

        static void FadeOut()
        {
            _timer?.Stop();
            var w = _current;
            if (w == null) return;
            var anim = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180));
            anim.Completed += (s, e) => { if (_current == w) HideNow(); else w.Close(); };
            w.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        public static void HideNow()
        {
            _timer?.Stop();
            _timer = null;
            if (_current != null)
            {
                var w = _current;
                _current = null;
                w.Close();
            }
        }
    }
}
