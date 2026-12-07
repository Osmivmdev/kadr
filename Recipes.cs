using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Une recette : des actions enchaînées automatiquement sur une capture.</summary>
    public sealed class Recipe
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public List<string> Steps { get; set; } = new List<string>();
        /// <summary>Raccourci global facultatif (forme enregistrée, ex. « Ctrl+Alt+1 »).</summary>
        public string Hotkey { get; set; } = "";
        /// <summary>Avec le raccourci : la recette se lance dès que la zone est tracée, sans passer par l'annotation.</summary>
        public bool Instant { get; set; } = true;
        /// <summary>Dossier de l'étape « Enregistrer » (vide : Images\Kadr\Recettes).</summary>
        public string Folder { get; set; } = "";

        public static List<Recipe> Defaults() => new List<Recipe>
        {
            new Recipe { Id = "copier", Name = "Copier", Steps = { RecipeSteps.Copy } },
            new Recipe { Id = "masquer", Name = "Masquer puis copier", Steps = { RecipeSteps.Redact, RecipeSteps.Copy } },
            new Recipe { Id = "style-mac", Name = "Style Mac", Steps = { RecipeSteps.Beautify, RecipeSteps.Copy } },
            new Recipe { Id = "archiver", Name = "Archiver avec le texte", Steps = { RecipeSteps.Save, RecipeSteps.CopyText } },
        };

        public string Summary => Steps.Count == 0 ? "Aucune étape" : string.Join(" → ", Steps.Select(RecipeSteps.Label));
    }

    public static class RecipeSteps
    {
        public const string Redact = "masquer";
        public const string Beautify = "embellir";
        public const string Copy = "copier";
        public const string Save = "enregistrer";
        public const string CopyText = "texte";
        public const string Pin = "epingler";

        public static readonly (string Id, string Label, string Description, string Icon)[] All =
        {
            (Redact, "Masquer les infos sensibles", "E-mails, téléphones, mots de passe, cartes, IBAN…", Icons.EyeSlash),
            (Beautify, "Embellir (style Mac)", "Coins arrondis et ombre douce, fond transparent", Icons.Sparkles),
            (Copy, "Copier l'image", "Prête à coller avec Ctrl+V", Icons.Copy),
            (Save, "Enregistrer dans un dossier", "PNG daté, sans boîte de dialogue", Icons.Save),
            (CopyText, "Copier le texte (OCR)", "Lu sur le PC, sans Internet", Icons.Ocr),
            (Pin, "Épingler à l'écran", "Toujours au premier plan", Icons.Pin),
        };

        public static string Label(string id) => All.FirstOrDefault(a => a.Id == id).Label ?? id;
        public static string Icon(string id) => All.FirstOrDefault(a => a.Id == id).Icon ?? Icons.Wand;
    }

    /// <summary>Où et quand la capture a été faite (pour épingler au bon endroit, nommer les fichiers).</summary>
    public sealed class CaptureContext
    {
        public DateTime Time = DateTime.Now;
        public int ScreenX, ScreenY;
    }

    /// <summary>Actions sur une image terminée : recettes et copie. Tout reste sur le PC.</summary>
    public static class CaptureActions
    {
        static AppSettings S => (Application.Current as App)?.Settings ?? new AppSettings();

        /// <summary>Exécute une recette ; renvoie le résumé affiché à l'utilisateur.</summary>
        public static async Task<string> RunRecipeAsync(Recipe r, BitmapSource img, CaptureContext ctx, AppSettings s = null, bool toast = true)
        {
            s ??= S;
            var notes = new List<string>();
            string clipboard = null, ocrText = null, saved = null;
            foreach (var step in r.Steps)
            {
                switch (step)
                {
                    case RecipeSteps.Redact:
                        var (clean, hits) = await Redactor.RedactAsync(img, s);
                        img = clean;
                        notes.Add(Redactor.Describe(hits));
                        break;
                    case RecipeSteps.Beautify:
                        img = Beautifier.Apply(img);
                        break;
                    case RecipeSteps.Copy:
                        ImageActions.CopyImage(img);
                        clipboard = "l'image";
                        break;
                    case RecipeSteps.Save:
                        string folder = string.IsNullOrWhiteSpace(r.Folder) ? Path.Combine(Paths.HistoryDir, "Recettes") : r.Folder;
                        saved = ImageActions.SaveToFolder(img, folder, ctx.Time);
                        notes.Add("Enregistrée : " + Path.GetFileName(saved));
                        break;
                    case RecipeSteps.CopyText:
                        ocrText = await Ocr.RecognizeAsync(img);
                        if (!string.IsNullOrWhiteSpace(ocrText))
                        {
                            ImageActions.CopyText(ocrText);
                            clipboard = "le texte";
                        }
                        else notes.Add("Aucun texte lu");
                        break;
                    case RecipeSteps.Pin:
                        new PinWindow(img, ctx.ScreenX, ctx.ScreenY).Show();
                        break;
                }
            }
            if (s.KeepHistory) _ = ImageActions.SaveToHistoryAsync(img, ctx.Time, ocrText);
            string title = clipboard switch
            {
                null => $"« {r.Name} » terminée",
                "l'image" => "Image copiée",
                _ => "Texte copié"
            };
            string message = string.Join(" · ", notes);
            if (toast) Toast.Show(title, string.IsNullOrEmpty(message) ? $"Recette « {r.Name} »" : message,
                                  4200, saved != null ? "Afficher" : null, saved != null ? () => ImageActions.ShowInFolder(saved) : null);
            return title + (message.Length > 0 ? " — " + message : "");
        }

        /// <summary>Copie simple (Entrée par défaut), après masquage automatique des infos sensibles (réglable).</summary>
        public static async Task CopyAsync(BitmapSource img, CaptureContext ctx, AppSettings s = null)
        {
            s ??= S;
            string note = null;
            if (s.RedactOnCopy)
            {
                var (clean, hits) = await Redactor.RedactAsync(img, s);
                img = clean;
                if (hits.Count > 0) note = Redactor.Describe(hits) + " avant la copie";
            }
            ImageActions.CopyImage(img);
            Toast.Show("Copié dans le presse-papiers", note ?? $"{img.PixelWidth} × {img.PixelHeight} px · collez avec Ctrl+V");
            if (s.KeepHistory) _ = ImageActions.SaveToHistoryAsync(img, ctx.Time);
        }

    }

    /// <summary>« Style Mac » : coins arrondis et ombre portée douce, sur fond transparent.</summary>
    public static class Beautifier
    {
        public static BitmapSource Apply(BitmapSource img)
        {
            int w = img.PixelWidth, h = img.PixelHeight;
            double radius = Math.Clamp(Math.Min(w, h) * 0.022, 8, 16);
            double blur = Math.Clamp(Math.Max(w, h) * 0.05, 28, 64);
            double pad = Math.Round(blur * 1.25);

            var rounded = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(radius),
                Background = new ImageBrush(img) { Stretch = Stretch.Fill },
                BorderBrush = new SolidColorBrush(Color.FromArgb(36, 0, 0, 0)),
                BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = blur, ShadowDepth = blur * 0.32, Direction = 270, Opacity = 0.42, Color = Colors.Black }
            };
            var host = new Grid { Width = w + 2 * pad, Height = h + 2 * pad, Background = Brushes.Transparent };
            rounded.Margin = new Thickness(pad, pad * 0.75, pad, pad * 1.25);
            host.Children.Add(rounded);
            host.Measure(new Size(host.Width, host.Height));
            host.Arrange(new Rect(0, 0, host.Width, host.Height));
            host.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)host.Width, (int)host.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            rtb.Freeze();
            return rtb;
        }
    }
}
