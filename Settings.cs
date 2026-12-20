using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;

namespace Kadr
{
    public static class Paths
    {
        /// <summary>Replacement folder (self-test): nothing is written to the user's folders.</summary>
        public static string Override { get; set; }

        public static string HistoryDir => Override != null ? Path.Combine(Override, "history") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Kadr");
        public static string RecordDir => Override != null ? Path.Combine(Override, "videos") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Kadr");
        public static string DataDir => Override != null ? Path.Combine(Override, "data") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kadr");
        public static string OcrDir => Path.Combine(DataDir, "ocr");
        public static string LogFile => Path.Combine(DataDir, "kadr.log");
        public static string SettingsFile => Override != null ? Path.Combine(Override, "settings.json")
                                                              : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kadr", "settings.json");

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

    /// <summary>Ids of the global shortcuts (keys of AppSettings.Hotkeys).</summary>
    public static class HotkeyIds
    {
        public const string Region = "capture.zone";
        public const string LastRegion = "capture.derniere";
        public const string FullScreen = "capture.ecran";
        public const string Backup = "capture.secours";
        public const string Scroll = "capture.defilement";
        public const string Video = "enregistrer.video";
        public const string Gif = "enregistrer.gif";
        public const string Settings = "reglages";
        public const string Delayed = "capture.retardee";
        public const string RecipePrefix = "recette:";

        public static readonly (string Id, string Label, string Default)[] All =
        {
            (Region, "Capturer une zone", "PrintScreen"),
            (LastRegion, "Recapturer la dernière zone", "Ctrl+PrintScreen"),
            (FullScreen, "Capturer l'écran entier", "Shift+PrintScreen"),
            (Backup, "Capturer une zone (secours)", "Ctrl+Alt+K"),
            (Scroll, "Capture avec défilement", "Ctrl+Alt+S"),
            (Video, "Enregistrer une vidéo", "Ctrl+Alt+R"),
            (Gif, "Enregistrer un GIF", "Ctrl+Alt+G"),
            (Settings, "Ouvrir les réglages", "Ctrl+Alt+P"),
            (Delayed, "Capture avec retardateur", ""),
        };

        public static Dictionary<string, string> Defaults() => All.ToDictionary(a => a.Id, a => a.Default);
    }

    public sealed class AppSettings
    {
        // ---- Capture
        public int LastX { get; set; } = -1;
        public int LastY { get; set; } = -1;
        public int LastW { get; set; }
        public int LastH { get; set; }
        public string Color { get; set; } = "#FF5A1F";
        public int Thickness { get; set; } = 1;
        public bool KeepHistory { get; set; } = true;
        public bool FirstRunDone { get; set; }
        /// <summary>On hover, the window under the mouse is offered (a click captures it).</summary>
        public bool AutoDetectWindows { get; set; } = true;
        /// <summary>Border around the chosen area; without it, only the handles stay visible.</summary>
        public bool ShowSelectionBorder { get; set; } = true;
        /// <summary>Long horizontal and vertical lines following the mouse while the area is drawn.</summary>
        public bool ShowCrosshair { get; set; } = true;
        /// <summary>After a recording: "edit" (editor), "save" or "copy" (copy without saving).</summary>
        public string AfterRecording { get; set; } = "edit";
        /// <summary>Check on GitHub for a newer version (once, when Kadr starts with the PC).</summary>
        public bool CheckUpdates { get; set; } = true;
        /// <summary>Version the user chose to skip ("0.4.2").</summary>
        public string SkippedVersion { get; set; } = "";
        /// <summary>Version of the last run: a completed update is announced at the next startup.</summary>
        public string LastRunVersion { get; set; } = "";
        /// <summary>File name template (see FileNames) and {type} words.</summary>
        public string FileNameTemplate { get; set; } = FileNames.DefaultTemplate;
        public string NamePhoto { get; set; } = "Photo";
        public string NameVideo { get; set; } = "Vidéo";
        public string NameGif { get; set; } = "GIF";
        /// <summary>Colors picked with the wheel, the code or the eyedropper (most recent first).</summary>
        public List<string> CustomColors { get; set; } = new List<string>();

        // ---- Appearance: "auto" (like Windows), "light", "dark"; accent: "kadr", "windows" or #RRGGBB
        public string ThemeMode { get; set; } = "auto";
        public string Accent { get; set; } = "kadr";

        // ---- Raccourcis
        public Dictionary<string, string> Hotkeys { get; set; } = HotkeyIds.Defaults();
        /// <summary>Kadr goes before other apps (ShareX, Lightshot…) for the Print Screen key.</summary>
        public bool ForcePrintScreen { get; set; } = true;
        /// <summary>Win+Shift+S opens Kadr instead of the Windows Snipping Tool.</summary>
        public bool ReplaceWinShiftS { get; set; } = true;

        // ---- Recettes
        public List<Recipe> Recipes { get; set; } = Recipe.Defaults();
        public string EnterRecipe { get; set; } = "copier";

        // ---- Automatic masking of sensitive info, before each copy (Enter, Ctrl+C)
        public bool RedactOnCopy { get; set; } = true;
        public bool RedactEmails { get; set; } = true;
        public bool RedactKeys { get; set; } = true;
        public bool RedactCards { get; set; } = true;
        public bool RedactIban { get; set; } = true;
        public bool RedactPhones { get; set; } = true;
        /// <summary>Identity: social security number, birth date, address, login ids.</summary>
        public bool RedactIdentity { get; set; } = true;

        // ---- Enregistrement
        public int VideoFps { get; set; } = 30;
        public int GifFps { get; set; } = 15;
        public bool RecordCursor { get; set; } = true;
        /// <summary>A ring at each click in videos and GIFs.</summary>
        public bool RecordClicks { get; set; } = true;
        /// <summary>Shortcuts (Ctrl+C, Enter…) at the bottom of videos and GIFs; never letters typed alone.</summary>
        public bool RecordKeys { get; set; } = true;
        /// <summary>Timer before a delayed capture (3, 5 or 10 s): tray menu and "Capture avec retardateur" shortcut.</summary>
        public int CaptureDelay { get; set; } = 3;
        /// <summary>Scrolling: "lent", "normal", "rapide".</summary>
        public string ScrollSpeed { get; set; } = "normal";

        /// <summary>Settings format version (to adapt those of a previous version).</summary>
        public int SchemaVersion { get; set; }

        /// <summary>Last installer run whose choices were applied (see App.ApplySetupChoices).</summary>
        public string SetupStamp { get; set; } = "";

        public Color GetColor()
        {
            try { return (Color)ColorConverter.ConvertFromString(Color); }
            catch { return Colors.OrangeRed; }
        }

        public string HotkeyFor(string id)
        {
            if (Hotkeys != null && Hotkeys.TryGetValue(id, out var v)) return v;
            return HotkeyIds.All.FirstOrDefault(a => a.Id == id).Default;
        }

        public Recipe FindRecipe(string id) => Recipes?.FirstOrDefault(r => r.Id == id);

        /// <summary>Completes an older settings file (v0.1) with the defaults of this version.</summary>
        void Normalize()
        {
            Hotkeys ??= new Dictionary<string, string>();
            foreach (var (id, _, def) in HotkeyIds.All)
                if (!Hotkeys.ContainsKey(id)) Hotkeys[id] = def;
            if (Recipes == null || Recipes.Count == 0) Recipes = Recipe.Defaults();
            foreach (var r in Recipes)
            {
                r.Steps ??= new List<string>();
                r.Steps.RemoveAll(st => !RecipeSteps.All.Any(a => a.Id == st)); // step that no longer exists
            }
            if (FindRecipe(EnterRecipe) == null) EnterRecipe = Recipes[0].Id;
            CustomColors ??= new List<string>();
            if (SchemaVersion < 2)
            {
                // 0.2.1: phone numbers masked by default, Win+Shift+S follows "Print Screen always opens Kadr"
                RedactPhones = true;
                RedactIdentity = true;
                ReplaceWinShiftS = ForcePrintScreen;
                SchemaVersion = 2;
            }
            if (ThemeMode != "light" && ThemeMode != "dark") ThemeMode = "auto";
            if (string.IsNullOrWhiteSpace(Accent)) Accent = "kadr";
            VideoFps = VideoFps >= 50 ? 60 : 30;
            GifFps = Math.Clamp(GifFps, 5, 30);
            CaptureDelay = CaptureDelay <= 3 ? 3 : CaptureDelay <= 7 ? 5 : 10;
            if (AfterRecording != "save" && AfterRecording != "copy") AfterRecording = "edit";
            if (string.IsNullOrWhiteSpace(FileNameTemplate)) FileNameTemplate = FileNames.DefaultTemplate;
            NamePhoto ??= "Photo";
            NameVideo ??= "Vidéo";
            NameGif ??= "GIF";
        }

        public static AppSettings Load()
        {
            AppSettings s = null;
            try
            {
                if (File.Exists(Paths.SettingsFile))
                    s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Paths.SettingsFile));
            }
            catch (Exception ex) { Log.Write("Réglages illisibles : " + ex.Message); }
            s ??= new AppSettings();
            s.Normalize();
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Paths.SettingsFile));
                string tmp = Paths.SettingsFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, Paths.SettingsFile, true);
            }
            catch (Exception ex) { Log.Write("Réglages non enregistrés : " + ex.Message); }
        }

        public AppSettings Clone() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this));
    }
}
