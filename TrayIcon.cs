using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace Kadr
{
    /// <summary>Icône dans la zone de notification, avec le menu de l'application.</summary>
    public sealed class TrayIcon : IDisposable
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly WF.NotifyIcon _icon;
        readonly WF.ToolStripMenuItem _startup;

        public static SD.Icon AppIcon { get; } = CreateIcon();

        public TrayIcon(App app)
        {
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("Capturer une zone\tImpr. écran", null, (s, e) => app.StartCapture(CaptureMode.Region, 250));
            menu.Items.Add("Recapturer la dernière zone\tCtrl+Impr. écran", null, (s, e) => app.StartCapture(CaptureMode.LastRegion, 250));
            menu.Items.Add("Capturer l'écran entier\tMaj+Impr. écran", null, (s, e) => app.StartCapture(CaptureMode.FullScreen, 250));
            menu.Items.Add("Capturer dans 3 secondes", null, (s, e) => app.StartCapture(CaptureMode.Region, 3000));
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("Historique", null, (s, e) => app.ShowHistory());
            menu.Items.Add("Ouvrir le dossier des captures", null, (s, e) => OpenFolder());
            menu.Items.Add(new WF.ToolStripSeparator());
            _startup = new WF.ToolStripMenuItem("Lancer Kadr au démarrage de Windows") { Checked = IsStartupEnabled() };
            _startup.Click += (s, e) => ToggleStartup();
            menu.Items.Add(_startup);
            menu.Items.Add("Quitter Kadr", null, (s, e) => app.Quit());

            _icon = new WF.NotifyIcon
            {
                Icon = AppIcon,
                Text = "Kadr · Impr. écran pour capturer",
                ContextMenuStrip = menu,
                Visible = true
            };
            _icon.MouseClick += (s, e) =>
            {
                if (e.Button == WF.MouseButtons.Left) app.StartCapture(CaptureMode.Region, 150);
            };
        }

        public void SetHint(string hint) => _icon.Text = "Kadr · " + hint;

        static void OpenFolder()
        {
            Directory.CreateDirectory(Paths.HistoryDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.HistoryDir}\"") { UseShellExecute = true });
        }

        static bool IsStartupEnabled()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Kadr") != null;
        }

        void ToggleStartup()
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (IsStartupEnabled()) key.DeleteValue("Kadr", false);
            else key.SetValue("Kadr", $"\"{Environment.ProcessPath}\"");
            _startup.Checked = IsStartupEnabled();
        }

        /// <summary>Un viseur bleu : quatre coins de cadre.</summary>
        static SD.Icon CreateIcon()
        {
            using var bmp = new SD.Bitmap(32, 32);
            using (var g = SD.Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SD.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(SD.Color.Transparent);
                using var pen = new SD.Pen(SD.Color.FromArgb(0x3D, 0x7B, 0xFF), 4.5f)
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
            _icon.Visible = false;
            _icon.Dispose();
        }
    }
}
