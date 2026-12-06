using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>Petite notification en bas à droite, qui disparaît seule.</summary>
    public static class Toast
    {
        static Window _current;
        static DispatcherTimer _timer;

        public static void Show(string title, string message, int milliseconds = 2800)
        {
            HideNow();
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
            if (!string.IsNullOrEmpty(message))
                panel.Children.Add(new TextBlock
                {
                    Text = message,
                    FontSize = 12,
                    Foreground = Theme.Muted,
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 340
                });

            var row = new DockPanel();
            var mark = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = Theme.Accent,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new Border { Width = 10, Height = 10, BorderBrush = Brushes.White, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(2) }
            };
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
            row.Children.Add(panel);

            var card = new Border
            {
                Background = Theme.Panel,
                BorderBrush = Theme.PanelBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 18, 12),
                Margin = new Thickness(16),
                Child = row,
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black }
            };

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
                FontFamily = new FontFamily("Segoe UI"),
                Title = "Kadr"
            };
            w.MouseLeftButtonDown += (s, e) => HideNow();
            w.Loaded += (s, e) =>
            {
                var area = SystemParameters.WorkArea;
                w.Left = area.Right - w.ActualWidth - 8;
                w.Top = area.Bottom - w.ActualHeight - 8;
            };
            w.Left = -10000;
            w.Top = -10000;
            _current = w;
            w.Show();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            _timer.Tick += (s, e) => HideNow();
            _timer.Start();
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
