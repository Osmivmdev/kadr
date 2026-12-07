using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Kadr
{
    /// <summary>
    /// Couleurs de l'interface : clair ou sombre (ou comme Windows), et couleur d'accent
    /// (bleu Kadr, accent de Windows ou couleur libre). Les fenêtres utilisent les ressources
    /// dynamiques « Kadr… » ; le dessin direct (overlay) lit les propriétés ci-dessous.
    /// </summary>
    public static class Theme
    {
        public static readonly Color KadrBlue = Color.FromRgb(0x3D, 0x7B, 0xFF);

        /// <summary>Couleurs d'accent proposées (comme le réglage « Couleur d'accent » de macOS).</summary>
        public static readonly (string Name, string Hex)[] AccentChoices =
        {
            ("Bleu Kadr", "#3D7BFF"), ("Violet", "#8E5CF7"), ("Rose", "#F2568C"), ("Rouge", "#F2484B"),
            ("Orange", "#F7821B"), ("Jaune", "#F5BD02"), ("Vert", "#30B455"), ("Graphite", "#8C8C91")
        };

        public static readonly string[] Palette =
        {
            "#FF5A1F", "#E5484D", "#FFC400", "#16A34A",
            "#3D7BFF", "#9333EA", "#111111", "#FFFFFF"
        };

        public static bool IsDark { get; private set; } = true;
        public static Color AccentColor { get; private set; } = KadrBlue;
        public static Color OnAccentColor { get; private set; } = Colors.White;

        public static SolidColorBrush Accent { get; private set; }
        public static SolidColorBrush AccentSoft { get; private set; }
        public static SolidColorBrush OnAccent { get; private set; }
        /// <summary>Teinte des barres « verre dépoli » posées sur la capture.</summary>
        public static SolidColorBrush GlassTint { get; private set; }
        public static SolidColorBrush GlassBorder { get; private set; }
        /// <summary>Fond des bulles dessinées sur l'overlay (taille, loupe, aide).</summary>
        public static SolidColorBrush Panel { get; private set; }
        public static SolidColorBrush PanelBorder { get; private set; }
        public static SolidColorBrush Text { get; private set; }
        public static SolidColorBrush Muted { get; private set; }
        public static SolidColorBrush Hover { get; private set; }
        public static SolidColorBrush Separator { get; private set; }

        public static event Action Changed;

        public static readonly FontFamily UiFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");

        static Theme() => Build(true, KadrBlue);

        // ------------------------------------------------------------------ application des réglages

        public static void Apply(AppSettings s)
        {
            bool dark = s.ThemeMode == "dark" || (s.ThemeMode != "light" && SystemIsDark());
            Build(dark, ResolveAccent(s.Accent));
            PushResources();
            Changed?.Invoke();
        }

        public static Color ResolveAccent(string accent)
        {
            if (accent == "windows") return WindowsAccent() ?? KadrBlue;
            if (!string.IsNullOrEmpty(accent) && accent.StartsWith("#"))
            {
                try { return (Color)ColorConverter.ConvertFromString(accent); } catch { }
            }
            return KadrBlue;
        }

        public static bool SystemIsDark()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return !(k?.GetValue("AppsUseLightTheme") is int v && v != 0);
            }
            catch { return true; }
        }

        /// <summary>Couleur d'accent choisie dans Paramètres Windows > Personnalisation > Couleurs.</summary>
        public static Color? WindowsAccent()
        {
            try
            {
                var c = new Windows.UI.ViewManagement.UISettings().GetColorValue(Windows.UI.ViewManagement.UIColorType.Accent);
                return Color.FromRgb(c.R, c.G, c.B);
            }
            catch
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                    if (k?.GetValue("AccentColor") is int abgr)
                        return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
                }
                catch { }
                return null;
            }
        }

        static void Build(bool dark, Color accent)
        {
            IsDark = dark;
            AccentColor = accent;
            OnAccentColor = Luminance(accent) > 0.45 ? Color.FromRgb(0x1D, 0x1D, 0x1F) : Colors.White;
            Accent = Frozen(accent);
            AccentSoft = Frozen(Color.FromArgb(dark ? (byte)56 : (byte)36, accent.R, accent.G, accent.B));
            OnAccent = Frozen(OnAccentColor);
            if (dark)
            {
                GlassTint = Frozen(Color.FromArgb(198, 30, 30, 34));
                GlassBorder = Frozen(Color.FromArgb(46, 255, 255, 255));
                Panel = Frozen(Color.FromArgb(232, 28, 28, 31));
                PanelBorder = Frozen(Color.FromArgb(40, 255, 255, 255));
                Text = Frozen(Color.FromRgb(0xF2, 0xF2, 0xF7));
                Muted = Frozen(Color.FromArgb(160, 235, 235, 245));
                Hover = Frozen(Color.FromArgb(26, 255, 255, 255));
                Separator = Frozen(Color.FromArgb(30, 255, 255, 255));
            }
            else
            {
                GlassTint = Frozen(Color.FromArgb(196, 248, 248, 250));
                GlassBorder = Frozen(Color.FromArgb(30, 0, 0, 0));
                Panel = Frozen(Color.FromArgb(240, 250, 250, 252));
                PanelBorder = Frozen(Color.FromArgb(32, 0, 0, 0));
                Text = Frozen(Color.FromRgb(0x1D, 0x1D, 0x1F));
                Muted = Frozen(Color.FromArgb(150, 60, 60, 67));
                Hover = Frozen(Color.FromArgb(16, 0, 0, 0));
                Separator = Frozen(Color.FromArgb(24, 0, 0, 0));
            }
        }

        /// <summary>Met à jour les ressources « Kadr… » de l'application (fenêtres, menus, styles).</summary>
        static void PushResources()
        {
            var res = Application.Current?.Resources;
            if (res == null) return;
            bool d = IsDark;
            var a = AccentColor;
            void Set(string key, Color c) => res[key] = Frozen(c);
            Set("KadrAccent", a);
            Set("KadrAccentHover", Mix(a, d ? Colors.White : Colors.Black, 0.12));
            Set("KadrAccentPressed", Mix(a, Colors.Black, 0.18));
            Set("KadrAccentSoft", Color.FromArgb(d ? (byte)60 : (byte)38, a.R, a.G, a.B));
            Set("KadrAccentText", d ? Mix(a, Colors.White, 0.25) : Mix(a, Colors.Black, 0.1));
            Set("KadrOnAccent", OnAccentColor);
            Set("KadrWindow", d ? Color.FromRgb(0x1E, 0x1E, 0x20) : Color.FromRgb(0xF5, 0xF5, 0xF7));
            Set("KadrWindowSolid", d ? Color.FromRgb(0x23, 0x23, 0x26) : Color.FromRgb(0xEC, 0xEC, 0xEF));
            Set("KadrSidebar", d ? Color.FromArgb(110, 40, 40, 44) : Color.FromArgb(120, 228, 228, 233));
            Set("KadrContent", d ? Color.FromArgb(235, 30, 30, 32) : Color.FromArgb(240, 246, 246, 248));
            Set("KadrCard", d ? Color.FromArgb(255, 0x2B, 0x2B, 0x2E) : Colors.White);
            Set("KadrCardBorder", d ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
            Set("KadrPanel", d ? Color.FromArgb(236, 32, 32, 35) : Color.FromArgb(240, 250, 250, 252));
            Set("KadrPanelBorder", d ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
            Set("KadrMenu", d ? Color.FromArgb(242, 40, 40, 43) : Color.FromArgb(245, 246, 246, 248));
            Set("KadrHover", d ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
            Set("KadrPressed", d ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
            Set("KadrText", d ? Color.FromRgb(0xF2, 0xF2, 0xF7) : Color.FromRgb(0x1D, 0x1D, 0x1F));
            Set("KadrMuted", d ? Color.FromArgb(158, 235, 235, 245) : Color.FromArgb(150, 60, 60, 67));
            Set("KadrFaint", d ? Color.FromArgb(92, 235, 235, 245) : Color.FromArgb(88, 60, 60, 67));
            Set("KadrSeparator", d ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(22, 0, 0, 0));
            Set("KadrControl", d ? Color.FromRgb(0x3A, 0x3A, 0x3D) : Colors.White);
            Set("KadrControlHover", d ? Color.FromRgb(0x45, 0x45, 0x49) : Color.FromRgb(0xF6, 0xF6, 0xF8));
            Set("KadrControlBorder", d ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(38, 0, 0, 0));
            Set("KadrField", d ? Color.FromArgb(255, 0x1C, 0x1C, 0x1E) : Colors.White);
            Set("KadrSwitchOff", d ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
            Set("KadrDanger", d ? Color.FromRgb(0xFF, 0x6B, 0x6B) : Color.FromRgb(0xD7, 0x2C, 0x2C));
            Set("KadrSuccess", d ? Color.FromRgb(0x32, 0xD7, 0x4B) : Color.FromRgb(0x24, 0xA1, 0x48));
            Set("KadrWarning", d ? Color.FromRgb(0xFF, 0xD6, 0x0A) : Color.FromRgb(0xB2, 0x6B, 0x00));
            Set("KadrWarningSoft", d ? Color.FromArgb(40, 255, 214, 10) : Color.FromArgb(34, 255, 170, 0));
            Set("KadrScrollThumb", d ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(70, 0, 0, 0));
            res["KadrShadowColor"] = d ? Colors.Black : Color.FromRgb(0x30, 0x30, 0x40);
            res["KadrShadowOpacity"] = d ? 0.55 : 0.22;
        }

        // ------------------------------------------------------------------ cadre des fenêtres (Windows 11)

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        const int GWL_STYLE = -16, WS_SYSMENU = 0x00080000;
        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34, DWMWA_SYSTEMBACKDROP_TYPE = 38;

        /// <summary>Mica (fond qui laisse deviner le bureau) disponible : Windows 11 22H2 ou plus récent.</summary>
        public static bool BackdropSupported => Environment.OSVersion.Version.Build >= 22621;

        /// <summary>
        /// Fenêtre « style Mac » : coins arrondis, bordure discrète, mode sombre du cadre, et matière Mica
        /// (ou Acrylique pour les menus) sous les zones transparentes de la fenêtre.
        /// </summary>
        public static void StyleWindow(Window w, bool acrylic = false)
        {
            void Apply()
            {
                var hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero) return;
                int dark = IsDark ? 1 : 0, round = 2;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
                int border = IsDark ? 0x003A3A3C : 0x00D2D2D7; // COLORREF (BGR)
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, 4);
                // Sans menu système, Windows ne dessine plus ses boutons –, □, × par-dessus nos feux tricolores.
                int style = GetWindowLong(hwnd, GWL_STYLE);
                if ((style & WS_SYSMENU) != 0)
                {
                    SetWindowLong(hwnd, GWL_STYLE, style & ~WS_SYSMENU);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0027); // SWP_FRAMECHANGED | NOMOVE | NOSIZE | NOZORDER
                }
                if (BackdropSupported)
                {
                    var src = HwndSource.FromHwnd(hwnd);
                    if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                    int type = acrylic ? 3 : 2;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, 4);
                }
            }
            w.SourceInitialized += (s, e) => Apply();
            Action onChange = () => w.Dispatcher.BeginInvoke(new Action(Apply));
            Changed += onChange;
            w.Closed += (s, e) => Changed -= onChange;
            if (new WindowInteropHelper(w).Handle != IntPtr.Zero) Apply();
        }

        // ------------------------------------------------------------------ outils

        public static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

        public static double Luminance(Color c)
        {
            static double Lin(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }

        public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        /// <summary>Teinte en degrés (0-360), saturation et valeur entre 0 et 1.</summary>
        public static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            double r, g, b;
            if (h < 60) (r, g, b) = (c, x, 0);
            else if (h < 120) (r, g, b) = (x, c, 0);
            else if (h < 180) (r, g, b) = (0, c, x);
            else if (h < 240) (r, g, b) = (0, x, c);
            else if (h < 300) (r, g, b) = (x, 0, c);
            else (r, g, b) = (c, 0, x);
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }

        public static (double H, double S, double V) ToHsv(Color col)
        {
            double r = col.R / 255.0, g = col.G / 255.0, b = col.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            double h = 0;
            if (d > 1e-9)
            {
                if (max == r) h = 60 * (((g - b) / d) % 6);
                else if (max == g) h = 60 * ((b - r) / d + 2);
                else h = 60 * ((r - g) / d + 4);
            }
            if (h < 0) h += 360;
            return (h, max < 1e-9 ? 0 : d / max, max);
        }

        public static bool TryParseHex(string s, out Color c)
        {
            c = default;
            s = (s ?? "").Trim();
            if (!s.StartsWith("#")) s = "#" + s;
            if (s.Length != 7) return false;
            if (!int.TryParse(s.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
            c = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }
    }
}
