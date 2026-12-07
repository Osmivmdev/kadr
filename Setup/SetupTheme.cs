using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace KadrSetup
{
    /// <summary>Couleurs de l'assistant (mêmes clés que Kadr) : clair ou sombre comme Windows, accent au choix.</summary>
    static class SetupTheme
    {
        public static readonly Color KadrBlue = Color.FromRgb(0x3D, 0x7B, 0xFF);

        public static readonly (string Value, string Name, Color Color)[] Accents =
        {
            ("kadr", "Bleu Kadr", KadrBlue),
            ("#8E5CF7", "Violet", Color.FromRgb(0x8E, 0x5C, 0xF7)),
            ("#F2568C", "Rose", Color.FromRgb(0xF2, 0x56, 0x8C)),
            ("#F2484B", "Rouge", Color.FromRgb(0xF2, 0x48, 0x4B)),
            ("#F7821B", "Orange", Color.FromRgb(0xF7, 0x82, 0x1B)),
            ("#F5BD02", "Jaune", Color.FromRgb(0xF5, 0xBD, 0x02)),
            ("#30B455", "Vert", Color.FromRgb(0x30, 0xB4, 0x55)),
            ("#8C8C91", "Graphite", Color.FromRgb(0x8C, 0x8C, 0x91)),
        };

        public static bool IsDark { get; private set; } = true;
        public static Color Accent { get; private set; } = KadrBlue;
        public static event Action Changed;

        public static bool SystemIsDark()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return !(k?.GetValue("AppsUseLightTheme") is int v && v != 0);
            }
            catch { return true; }
        }

        public static Color? WindowsAccent()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                    if (k?.GetValue("AccentColor") is int abgr)
                        return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
            }
            catch { }
            return null;
        }

        public static Color Resolve(string accent)
        {
            if (accent == "windows") return WindowsAccent() ?? KadrBlue;
            if (!string.IsNullOrEmpty(accent) && accent.StartsWith("#"))
                try { return (Color)ColorConverter.ConvertFromString(accent); } catch { }
            return KadrBlue;
        }

        public static void Apply(string themeMode, string accent)
        {
            IsDark = themeMode == "dark" || (themeMode != "light" && SystemIsDark());
            Accent = Resolve(accent);
            var res = Application.Current.Resources;
            bool d = IsDark;
            var a = Accent;
            double lum = Luminance(a);
            void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); res[key] = b; }
            Set("KadrAccent", a);
            Set("KadrAccentHover", Mix(a, d ? Colors.White : Colors.Black, 0.12));
            Set("KadrAccentSoft", Color.FromArgb(d ? (byte)56 : (byte)34, a.R, a.G, a.B));
            Set("KadrAccentText", d ? Mix(a, Colors.White, 0.28) : Mix(a, Colors.Black, 0.12));
            Set("KadrOnAccent", lum > 0.45 ? Color.FromRgb(0x1D, 0x1D, 0x1F) : Colors.White);
            Set("KadrWindowSolid", d ? Color.FromRgb(0x24, 0x24, 0x27) : Color.FromRgb(0xEC, 0xEC, 0xEF));
            Set("KadrWindowFill", d ? Color.FromArgb(150, 0x20, 0x20, 0x23) : Color.FromArgb(150, 0xF0, 0xF0, 0xF3));
            Set("KadrSidebar", d ? Color.FromArgb(70, 50, 50, 55) : Color.FromArgb(90, 225, 225, 230));
            Set("KadrCard", d ? Color.FromRgb(0x2A, 0x2A, 0x2D) : Colors.White);
            Set("KadrCardBorder", d ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            Set("KadrGroup", d ? Color.FromRgb(0x32, 0x32, 0x36) : Color.FromRgb(0xF5, 0xF5, 0xF7));
            Set("KadrText", d ? Color.FromRgb(0xF2, 0xF2, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F));
            Set("KadrMuted", d ? Color.FromArgb(160, 235, 235, 245) : Color.FromArgb(155, 60, 60, 67));
            Set("KadrFaint", d ? Color.FromArgb(96, 235, 235, 245) : Color.FromArgb(92, 60, 60, 67));
            Set("KadrSeparator", d ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            Set("KadrHover", d ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
            Set("KadrPressed", d ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
            Set("KadrControl", d ? Color.FromRgb(0x48, 0x48, 0x4C) : Colors.White);
            Set("KadrControlHover", d ? Color.FromRgb(0x52, 0x52, 0x57) : Color.FromRgb(0xF6, 0xF6, 0xF8));
            Set("KadrControlBorder", d ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0));
            Set("KadrField", d ? Color.FromRgb(0x1E, 0x1E, 0x20) : Colors.White);
            Set("KadrSwitchOff", d ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(32, 0, 0, 0));
            Set("KadrDanger", d ? Color.FromRgb(0xFF, 0x6B, 0x6B) : Color.FromRgb(0xD7, 0x2C, 0x2C));
            Set("KadrSuccess", d ? Color.FromRgb(0x32, 0xD7, 0x4B) : Color.FromRgb(0x24, 0xA1, 0x48));
            Set("KadrSuccessSoft", d ? Color.FromArgb(40, 0x32, 0xD7, 0x4B) : Color.FromArgb(34, 0x24, 0xA1, 0x48));
            Set("KadrWarning", d ? Color.FromRgb(0xFF, 0xD6, 0x0A) : Color.FromRgb(0xA8, 0x62, 0x00));
            Set("KadrWarningSoft", d ? Color.FromArgb(40, 255, 214, 10) : Color.FromArgb(34, 255, 170, 0));
            res["KadrLogo"] = new LinearGradientBrush(Mix(a, Colors.White, 0.18), Mix(a, Colors.Black, 0.12), 90);
            Changed?.Invoke();
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public static bool BackdropSupported => Environment.OSVersion.Version.Build >= 22621;

        /// <summary>Cadre Windows 11 : coins arrondis, mode sombre, matière Mica sous la fenêtre.</summary>
        public static void StyleWindow(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = IsDark ? 1 : 0, round = 2;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            int border = IsDark ? 0x003C3C3F : 0x00D2D2D7;
            DwmSetWindowAttribute(hwnd, 34, ref border, 4);
            // Sans menu système, Windows ne dessine plus ses boutons –, □, × par-dessus les feux tricolores.
            int style = GetWindowLong(hwnd, -16);
            if ((style & 0x00080000) != 0)
            {
                SetWindowLong(hwnd, -16, style & ~0x00080000);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0027);
            }
            if (BackdropSupported)
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                int mica = 2;
                DwmSetWindowAttribute(hwnd, 38, ref mica, 4);
            }
        }

        public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

        static double Luminance(Color c)
        {
            double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
    }
}
