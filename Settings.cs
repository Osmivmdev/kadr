using System;
using System.IO;
using System.Text.Json;
using System.Windows.Media;

namespace Kadr
{
    public static class Paths
    {
        /// <summary>Dossier de remplacement (autotest) : rien n'est écrit dans les dossiers de l'utilisateur.</summary>
        public static string Override { get; set; }

        public static string HistoryDir => Override != null ? Path.Combine(Override, "history") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kadr");
        public static string DataDir => Override != null ? Path.Combine(Override, "data") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kadr");
        public static string OcrDir => Path.Combine(DataDir, "ocr");
        public static string LogFile => Path.Combine(DataDir, "kadr.log");
        public static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kadr", "settings.json");

        public static string OcrFileFor(string imagePath) => Path.Combine(OcrDir, Path.GetFileNameWithoutExtension(imagePath) + ".txt");
    }

    public static class Log
    {
        static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Paths.DataDir);
                    File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
                }
            }
            catch { }
        }
    }

    public sealed class AppSettings
    {
        public int LastX { get; set; } = -1;
        public int LastY { get; set; } = -1;
        public int LastW { get; set; }
        public int LastH { get; set; }
        public string Color { get; set; } = "#FF5A1F";
        public int Thickness { get; set; } = 1;
        public bool KeepHistory { get; set; } = true;
        public bool FirstRunDone { get; set; }

        public Color GetColor()
        {
            try { return (Color)ColorConverter.ConvertFromString(Color); }
            catch { return Colors.OrangeRed; }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(Paths.SettingsFile))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Paths.SettingsFile)) ?? new AppSettings();
            }
            catch (Exception ex) { Log.Write("Réglages illisibles : " + ex.Message); }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Paths.SettingsFile));
                File.WriteAllText(Paths.SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log.Write("Réglages non enregistrés : " + ex.Message); }
        }
    }

    /// <summary>Couleurs de l'interface (reprises des maquettes).</summary>
    public static class Theme
    {
        public static readonly Color AccentColor = Color.FromRgb(0x3D, 0x7B, 0xFF);
        public static readonly SolidColorBrush Accent = Frozen(AccentColor);
        public static readonly SolidColorBrush Panel = Frozen(Color.FromRgb(0x15, 0x18, 0x1E));
        public static readonly SolidColorBrush PanelBorder = Frozen(Color.FromRgb(0x2E, 0x34, 0x40));
        public static readonly SolidColorBrush Text = Frozen(Color.FromRgb(0xE6, 0xE9, 0xEF));
        public static readonly SolidColorBrush Muted = Frozen(Color.FromRgb(0xAE, 0xB5, 0xC2));

        public static readonly string[] Palette =
        {
            "#FF5A1F", "#E5484D", "#FFC400", "#16A34A",
            "#3D7BFF", "#9333EA", "#111111", "#FFFFFF"
        };

        public static SolidColorBrush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
