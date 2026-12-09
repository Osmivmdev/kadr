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
        /// <summary>Dossier de remplacement (autotest) : rien n'est écrit dans les dossiers de l'utilisateur.</summary>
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

    /// <summary>Identifiants des raccourcis globaux (clés de AppSettings.Hotkeys).</summary>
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
        /// <summary>Au survol, la fenêtre sous la souris est proposée (un clic la capture).</summary>
        public bool AutoDetectWindows { get; set; } = true;
        /// <summary>Trait autour de la zone choisie ; sans lui, seules les poignées restent visibles.</summary>
        public bool ShowSelectionBorder { get; set; } = true;
        /// <summary>Grandes lignes horizontale et verticale qui suivent la souris pendant le tracé de la zone.</summary>
        public bool ShowCrosshair { get; set; } = true;
        /// <summary>Après un enregistrement : "edit" (montage), "save" (enregistrer) ou "copy" (copier sans enregistrer).</summary>
        public string AfterRecording { get; set; } = "edit";
        /// <summary>Couleurs choisies à la roue, au code ou à la pipette (les plus récentes d'abord).</summary>
        public List<string> CustomColors { get; set; } = new List<string>();

        // ---- Apparence : "auto" (comme Windows), "light", "dark" ; accent : "kadr", "windows" ou #RRGGBB
        public string ThemeMode { get; set; } = "auto";
        public string Accent { get; set; } = "kadr";

        // ---- Raccourcis
        public Dictionary<string, string> Hotkeys { get; set; } = HotkeyIds.Defaults();
        /// <summary>Kadr passe devant les autres applis (ShareX, Lightshot…) pour la touche Impr. écran.</summary>
        public bool ForcePrintScreen { get; set; } = true;
        /// <summary>Win+Maj+S ouvre Kadr au lieu de l'Outil Capture de Windows.</summary>
        public bool ReplaceWinShiftS { get; set; } = true;

        // ---- Recettes
        public List<Recipe> Recipes { get; set; } = Recipe.Defaults();
        public string EnterRecipe { get; set; } = "copier";

        // ---- Masquage automatique des infos sensibles, avant chaque copie (Entrée, Ctrl+C)
        public bool RedactOnCopy { get; set; } = true;
        public bool RedactEmails { get; set; } = true;
        public bool RedactKeys { get; set; } = true;
        public bool RedactCards { get; set; } = true;
        public bool RedactIban { get; set; } = true;
        public bool RedactPhones { get; set; } = true;
        /// <summary>Identité : n° de sécurité sociale, date de naissance, adresse, identifiants de connexion.</summary>
        public bool RedactIdentity { get; set; } = true;

        // ---- Enregistrement
        public int VideoFps { get; set; } = 30;
        public int GifFps { get; set; } = 15;
        public bool RecordCursor { get; set; } = true;
        /// <summary>Un cercle à chaque clic dans les vidéos et GIF.</summary>
        public bool RecordClicks { get; set; } = true;
        /// <summary>Les raccourcis (Ctrl+C, Entrée…) en bas des vidéos et GIF ; jamais les lettres tapées seules.</summary>
        public bool RecordKeys { get; set; } = true;
        /// <summary>Défilement : "lent", "normal", "rapide".</summary>
        public string ScrollSpeed { get; set; } = "normal";

        /// <summary>Version du format des réglages (pour adapter ceux d'une version précédente).</summary>
        public int SchemaVersion { get; set; }

        /// <summary>Dernier passage de l'installateur dont les choix ont été repris (voir App.ApplySetupChoices).</summary>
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

        /// <summary>Complète un fichier de réglages plus ancien (v0.1) avec les valeurs par défaut de cette version.</summary>
        void Normalize()
        {
            Hotkeys ??= new Dictionary<string, string>();
            foreach (var (id, _, def) in HotkeyIds.All)
                if (!Hotkeys.ContainsKey(id)) Hotkeys[id] = def;
            if (Recipes == null || Recipes.Count == 0) Recipes = Recipe.Defaults();
            foreach (var r in Recipes)
            {
                r.Steps ??= new List<string>();
                r.Steps.RemoveAll(st => !RecipeSteps.All.Any(a => a.Id == st)); // étape qui n'existe plus
            }
            if (FindRecipe(EnterRecipe) == null) EnterRecipe = Recipes[0].Id;
            CustomColors ??= new List<string>();
            if (SchemaVersion < 2)
            {
                // 0.2.1 : téléphones masqués par défaut, Win+Maj+S suit « Impr. écran ouvre toujours Kadr »
                RedactPhones = true;
                RedactIdentity = true;
                ReplaceWinShiftS = ForcePrintScreen;
                SchemaVersion = 2;
            }
            if (ThemeMode != "light" && ThemeMode != "dark") ThemeMode = "auto";
            if (string.IsNullOrWhiteSpace(Accent)) Accent = "kadr";
            VideoFps = VideoFps >= 50 ? 60 : 30;
            GifFps = Math.Clamp(GifFps, 5, 30);
            if (AfterRecording != "save" && AfterRecording != "copy") AfterRecording = "edit";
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
