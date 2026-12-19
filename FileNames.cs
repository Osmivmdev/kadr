using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;

namespace Kadr
{
    public enum MediaKind { Photo, Video, Gif }

    /// <summary>
    /// Names of saved files, from an editable template:
    /// "{type}_{jour}-{mois}-{année}_{heure}-{minute}" gives "Photo_19-12-2026_14-32".
    /// </summary>
    public static class FileNames
    {
        public const string DefaultTemplate = "{type}_{jour}-{mois}-{année}_{heure}-{minute}";

        /// <summary>The template elements, in the order the Settings offer them.</summary>
        public static readonly (string Token, string Help)[] Tokens =
        {
            ("{type}", "Photo, Vidéo ou GIF"),
            ("{jour}", "19"),
            ("{mois}", "12"),
            ("{année}", "2026"),
            ("{heure}", "14"),
            ("{minute}", "32"),
            ("{seconde}", "05"),
            ("{an}", "26"),
            ("{nom-du-jour}", "samedi"),
            ("{nom-du-mois}", "décembre"),
        };

        /// <summary>Ready-made templates (the first one is the default).</summary>
        public static readonly (string Template, string Label)[] Presets =
        {
            (DefaultTemplate, "Type, date et heure"),
            ("{jour}-{mois}-{année}_{heure}-{minute}", "Date et heure, sans le type"),
            ("{type}_{année}-{mois}-{jour}_{heure}-{minute}", "Année d'abord (se trie bien par nom)"),
            ("{type} du {nom-du-jour} {jour} {nom-du-mois} {année} à {heure}h{minute}", "En toutes lettres"),
            ("Kadr_{année}-{mois}-{jour}_{heure}-{minute}-{seconde}", "Comme avant (Kadr_…)"),
        };

        static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
        static readonly Regex TokenRx = new Regex(@"\{([^{}]+)\}", RegexOptions.Compiled);
        static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                                              "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        static AppSettings Current => (Application.Current as App)?.Settings ?? new AppSettings();

        /// <summary>The type word (editable), or the default one.</summary>
        public static string TypeWord(AppSettings s, MediaKind kind) => kind switch
        {
            MediaKind.Video => s.NameVideo ?? "Vidéo",
            MediaKind.Gif => s.NameGif ?? "GIF",
            _ => s.NamePhoto ?? "Photo"
        };

        /// <summary>Name (without extension) of a capture or recording made at this time.</summary>
        public static string For(MediaKind kind, DateTime t) => For(Current, kind, t);

        public static string For(AppSettings s, MediaKind kind, DateTime t) => Make(s.FileNameTemplate, TypeWord(s, kind), t);

        /// <summary>Applies the template; the result is always a valid Windows file name.</summary>
        public static string Make(string template, string type, DateTime t)
        {
            string name = Expand(string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template, type, t);
            name = Clean(name);
            if (name.Length == 0) name = Clean(Expand(DefaultTemplate, type, t));
            if (name.Length == 0) name = Clean(Expand(DefaultTemplate, "Capture", t));
            return name;
        }

        static string Expand(string template, string type, DateTime t) => TokenRx.Replace(template, m =>
        {
            string key = m.Groups[1].Value.Trim().ToLowerInvariant();
            return key switch
            {
                "type" => type ?? "",
                "jour" => t.ToString("dd", CultureInfo.InvariantCulture),
                "mois" => t.ToString("MM", CultureInfo.InvariantCulture),
                "année" or "annee" => t.ToString("yyyy", CultureInfo.InvariantCulture),
                "an" => t.ToString("yy", CultureInfo.InvariantCulture),
                "heure" => t.ToString("HH", CultureInfo.InvariantCulture),
                "minute" => t.ToString("mm", CultureInfo.InvariantCulture),
                "seconde" => t.ToString("ss", CultureInfo.InvariantCulture),
                "nom-du-jour" => t.ToString("dddd", French),
                "nom-du-mois" => t.ToString("MMMM", French),
                _ => m.Value // unknown element: left as is, it shows in the preview
            };
        });

        /// <summary>Removes what Windows refuses in a name (\ / : * ? " &lt; &gt; |), and extra spaces and dots.</summary>
        public static string Clean(string name)
        {
            var bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name) sb.Append(bad.Contains(c) || c < 32 ? '-' : c);
            string r = Regex.Replace(sb.ToString(), @"\s+", " ");
            // An empty type leaves no orphan separator at the start or the end
            r = r.Trim(' ', '.', '_', '-');
            if (r.Length > 120) r = r.Substring(0, 120).TrimEnd(' ', '.');
            if (Reserved.Contains(r.ToUpperInvariant())) r += "_";
            return r;
        }

        /// <summary>What the template contains that is not recognized (to warn in the Settings).</summary>
        public static string[] Unknown(string template) => TokenRx.Matches(template ?? "")
            .Select(m => m.Groups[1].Value.Trim().ToLowerInvariant())
            .Where(k => !Tokens.Any(t => t.Token == "{" + k + "}") && k != "annee")
            .Distinct().ToArray();

        /// <summary>A free path in the folder: "name.ext", then "name (2).ext", "name (3).ext"…</summary>
        public static string Unique(string folder, string name, string ext)
        {
            string path = Path.Combine(folder, name + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{name} ({i}){ext}");
            return path;
        }
    }
}
