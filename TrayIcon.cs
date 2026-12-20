using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace Kadr
{
    /// <summary>Notification area icon: left click for the menu, right click to capture.</summary>
    public sealed class TrayIcon : IDisposable
    {
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly WF.NotifyIcon _icon;
        readonly App _app;
        TrayMenu _menu;
        SD.Icon _current;

        public static SD.Icon AppIcon { get; private set; } = CreateIcon(Theme.KadrBlue);

        public TrayIcon(App app)
        {
            _app = app;
            _icon = new WF.NotifyIcon { Icon = AppIcon, Text = "Kadr · Impr. écran pour capturer", Visible = true };
            // Click: the menu (settings, history…); right click: an area capture right away.
            _icon.MouseUp += (s, e) =>
            {
                if (e.Button == WF.MouseButtons.Left) ShowMenu();
                else if (e.Button == WF.MouseButtons.Right) app.StartCapture(CaptureMode.Region, 150);
            };
            Theme.Changed += RefreshIcon;
            RefreshIcon();
        }

        void RefreshIcon()
        {
            var old = _current;
            _current = CreateIcon(Theme.AccentColor);
            AppIcon = _current;
            _icon.Icon = _current;
            old?.Dispose();
        }

        public void SetHint(string hint) => _icon.Text = ("Kadr · " + hint).Length > 63 ? ("Kadr · " + hint).Substring(0, 63) : "Kadr · " + hint;

        public void ShowMenu()
        {
            _menu?.Close();
            _menu = new TrayMenu(_app);
            _menu.Closed += (s, e) => _menu = null;
            _menu.ShowAtCursor();
        }

        public static void OpenFolder()
        {
            Directory.CreateDirectory(Paths.HistoryDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.HistoryDir}\"") { UseShellExecute = true });
        }

        public static bool IsStartupEnabled()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Kadr") != null;
        }

        public static void SetStartup(bool on)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue("Kadr", $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue("Kadr", false);
        }

        /// <summary>Kadr's viewfinder in the accent colors.</summary>
        static SD.Icon CreateIcon(Color accent)
        {
            using var bmp = new SD.Bitmap(32, 32);
            using (var g = SD.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(SD.Color.Transparent);
                using var pen = new SD.Pen(SD.Color.FromArgb(accent.R, accent.G, accent.B), 4.5f)
                {
                    StartCap = SD.Drawing2D.LineCap.Round,
                    EndCap = SD.Drawing2D.LineCap.Round,
                    LineJoin = SD.Drawing2D.LineJoin.Round
                };
                g.DrawLines(pen, new[] { new SD.PointF(4, 13), new SD.PointF(4, 4), new SD.PointF(13, 4) });
                g.DrawLines(pen, new[] { new SD.PointF(19, 4), new SD.PointF(28, 4), new SD.PointF(28, 13) });
                g.DrawLines(pen, new[] { new SD.PointF(28, 19), new SD.PointF(28, 28), new SD.PointF(19, 28) });
                g.DrawLines(pen, new[] { new SD.PointF(13, 28), new SD.PointF(4, 28), new SD.PointF(4, 19) });
                using var dot = new SD.SolidBrush(SD.Color.White);
                g.FillEllipse(dot, 12.5f, 12.5f, 7f, 7f);
            }
            return SD.Icon.FromHandle(bmp.GetHicon());
        }

        public void Dispose()
        {
            Theme.Changed -= RefreshIcon;
            _menu?.Close();
            _icon.Visible = false;
            _icon.Dispose();
        }
    }

    /// <summary>Notification area menu, macOS style: rounded, translucent, shortcuts right-aligned.</summary>
    public sealed class TrayMenu : Window
    {
        readonly App _app;
        internal readonly Border Card;

        public TrayMenu(App app)
        {
            _app = app;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Title = "Kadr";
            SetResourceReference(FontFamilyProperty, "KadrFont");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

            var s = app.Settings ?? new AppSettings();
            string Key(string id) => Hotkey.Parse(s.HotkeyFor(id)).Display;
            var items = new StackPanel { Margin = new Thickness(0, 5, 0, 5) };

            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 6, 14, 8) };
            header.Children.Add(Toast.AppMark(22));
            var name = Ui.Text("Kadr", 13, FontWeights.SemiBold);
            name.Margin = new Thickness(9, 0, 0, 0);
            name.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(name);
            var version = Ui.Text(App.Version, 12, null, "KadrMuted");
            version.Margin = new Thickness(6, 0, 0, 0);
            version.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(version);
            items.Children.Add(header);
            var hint = Ui.Text("Clic droit sur l'icône : capture d'une zone", 11.5, null, "KadrMuted");
            hint.Margin = new Thickness(14, -2, 14, 8);
            items.Children.Add(hint);
            items.Children.Add(Sep());

            if (Updater.Available is ReleaseInfo update)
            {
                items.Children.Add(Item(Icons.Download, $"Mettre à jour Kadr ({update.Version.ToString(3)})", "", () => UpdateWindow.ShowFor(update, s, true)));
                items.Children.Add(Sep());
            }
            if (Recorder.Current != null)
            {
                items.Children.Add(Item(Icons.Record, "Arrêter l'enregistrement", "", () => Recorder.Current?.Stop(), danger: true));
                items.Children.Add(Sep());
            }
            items.Children.Add(Item(Icons.Viewfinder, "Capturer une zone", Key(HotkeyIds.Region), () => app.StartCapture(CaptureMode.Region, 200)));
            items.Children.Add(Item(Icons.Window, "Recapturer la dernière zone", Key(HotkeyIds.LastRegion), () => app.StartCapture(CaptureMode.LastRegion, 200)));
            items.Children.Add(Item(Icons.Screen, "Capturer l'écran entier", Key(HotkeyIds.FullScreen), () => app.StartCapture(CaptureMode.FullScreen, 200)));
            items.Children.Add(Item(Icons.Scroll, "Capture avec défilement", Key(HotkeyIds.Scroll), () => app.StartCapture(CaptureMode.Scroll, 200)));
            items.Children.Add(Item(Icons.Video, "Enregistrer une vidéo", Key(HotkeyIds.Video), () => app.StartCapture(CaptureMode.Video, 200)));
            items.Children.Add(Item(Icons.Film, "Enregistrer un GIF", Key(HotkeyIds.Gif), () => app.StartCapture(CaptureMode.Gif, 200)));
            var delayed = Hotkey.Parse(s.HotkeyFor(HotkeyIds.Delayed));
            items.Children.Add(Item(Icons.Timer, $"Capturer dans {s.CaptureDelay} secondes", delayed.IsEmpty ? "" : delayed.Display, () => app.StartDelayedCapture(s.CaptureDelay)));
            items.Children.Add(Sep());
            items.Children.Add(Item(Icons.Clock, "Historique…", "", app.ShowHistory));
            items.Children.Add(Item(Icons.Folder, "Ouvrir le dossier des captures", "", TrayIcon.OpenFolder));
            items.Children.Add(Sep());
            items.Children.Add(Item(Icons.Gear, "Réglages…", Key(HotkeyIds.Settings), () => app.ShowSettings()));
            items.Children.Add(Item(Icons.Power, "Quitter Kadr", "", app.Quit));

            Card = new Border
            {
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(16, 10, 16, 24),
                MinWidth = 320,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = items,
                Effect = Ui.Shadow(26, 8, Theme.IsDark ? 0.5 : 0.25)
            };
            Card.SetResourceReference(Border.BackgroundProperty, "KadrMenu");
            Card.SetResourceReference(Border.BorderBrushProperty, "KadrPanelBorder");
            Content = Card;

            Deactivated += (s2, e) => Close();
            PreviewKeyDown += (s2, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
        }

        static UIElement Sep()
        {
            var b = new Border { Height = 1, Margin = new Thickness(14, 5, 14, 5) };
            b.SetResourceReference(Border.BackgroundProperty, "KadrSeparator");
            return b;
        }

        UIElement Item(string icon, string label, string shortcut, Action action, bool danger = false)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ic = Icons.Make(icon, 16, 1.5);
            ic.Margin = new Thickness(0, 0, 10, 0);
            g.Children.Add(ic);
            var t = new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            if (!string.IsNullOrEmpty(shortcut))
            {
                var k = new TextBlock { Text = shortcut, FontSize = 12.5, Opacity = 0.55, Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(k, 2);
                g.Children.Add(k);
            }
            var b = new Button { Content = g, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            b.Template = MenuItemTemplate();
            b.SetResourceReference(ForegroundProperty, danger ? "KadrDanger" : "KadrText");
            b.Click += (s, e) =>
            {
                Close();
                Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);
            };
            return b;
        }

        static ControlTemplate _itemTemplate;

        static ControlTemplate MenuItemTemplate() => _itemTemplate ??= (ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"
<ControlTemplate TargetType='Button' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Border x:Name='Bd' CornerRadius='6' Margin='5,0' Padding='9,4.5,10,4.5' Background='Transparent'>
    <ContentPresenter HorizontalAlignment='Stretch'/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'>
      <Setter TargetName='Bd' Property='Background' Value='{DynamicResource KadrAccent}'/>
      <Setter Property='Foreground' Value='{DynamicResource KadrOnAccent}'/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");

        public void ShowAtCursor()
        {
            Left = -10000;
            Top = -10000;
            Loaded += (s, e) =>
            {
                Native.GetCursorPos(out var p);
                double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
                var area = SystemParameters.WorkArea;
                double x = p.X / k - ActualWidth + 16, y = p.Y / k - ActualHeight + 24;
                Left = Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
                Top = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
            };
            Show();
            Activate();
            Native.SetForegroundWindow(new WindowInteropHelper(this).Handle);
        }
    }
}
