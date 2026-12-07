using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Autotest : Kadr.exe --selftest [dossier]
    /// Mesure la vraie capture (sans l'enregistrer), puis teste tout le reste sur un bureau de démonstration
    /// synthétique : overlay, export, OCR, masquage, recettes, assemblage
    /// du défilement, GIF, MP4, thèmes, raccourcis, réglages, et enregistre les écrans en PNG.
    /// Ne touche ni au presse-papiers, ni aux réglages, ni aux captures de l'utilisateur.
    /// </summary>
    public static class SelfTest
    {
        static StringBuilder _report;
        static int _failures;

        static void Check(bool ok, string what) { _report.AppendLine((ok ? "OK    " : "ÉCHEC ") + what); if (!ok) _failures++; }
        static void Section(string title) => _report.AppendLine().AppendLine(title);

        public static int Run(string outDir)
        {
            _report = new StringBuilder();
            _failures = 0;
            var report = _report;
            Toast.Silent = true;
            try
            {
                Directory.CreateDirectory(outDir);
                Paths.Override = outDir;
                foreach (var d in new[] { Paths.HistoryDir, Paths.RecordDir, Paths.DataDir })
                    if (Directory.Exists(d)) Directory.Delete(d, true);
                if (File.Exists(Paths.SettingsFile)) File.Delete(Paths.SettingsFile);
                var settings = new AppSettings();
                Theme.Apply(new AppSettings { ThemeMode = "dark" });
                report.AppendLine($"Autotest de Kadr {App.Version} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

                // 1. Vraie capture : uniquement chronométrée, l'image est jetée.
                Section("1. Capture réelle (chronométrée puis jetée)");
                var sw = Stopwatch.StartNew();
                CaptureResult real = null;
                for (int i = 0; i < 3; i++)
                {
                    sw.Restart();
                    real = ScreenCapture.Capture();
                    report.AppendLine($"      capture : {sw.ElapsedMilliseconds} ms (inventaire {real.EnumMs} ms, pixels {real.BlitMs} ms)");
                }
                report.AppendLine($"      bureau : {real.Width}×{real.Height}, {real.Monitors.Count} écran(s), {real.Windows.Count} fenêtre(s)");
                Check(real.Width > 0 && real.Height > 0 && real.Pixels.Length == real.Width * real.Height * 4, "capture GDI du bureau virtuel");
                for (int pass = 1; pass <= 2; pass++)
                {
                    sw.Restart();
                    var warm = new OverlayView(real, settings, CaptureMode.Region);
                    warm.TestSetSelection(new Rect(100, 100, 900, 500));
                    Render(warm, real.Width, real.Height, 1.0, null);
                    report.AppendLine($"      overlay avec barres en verre dépoli, rendu hors écran : {sw.ElapsedMilliseconds} ms ({(pass == 1 ? "premier passage, JIT compris" : "deuxième passage")})");
                }
                real = null;

                // 2. Bureau synthétique sur deux écrans (2560×1440 + 1920×1080).
                Section("2. Écran de capture et annotation");
                var cap = DemoDesktop();
                var view = new OverlayView(cap, settings, CaptureMode.Region);
                view.TestSetCursor(new Point(900, 560));
                Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "1-selection.png"), new Int32Rect(0, 0, 2560, 1440));
                Check(view.Hover.HasValue && view.Hover.Value.Width == 1400, "survol : la fenêtre sous le curseur est détectée");

                view.TestSetSelection(new Rect(150, 110, 1100, 640));
                view.SetTool(ToolKind.Arrow);
                AddDemoAnnotations(view, cap);
                Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2-annotation.png"), new Int32Rect(0, 0, 2560, 1440));
                Check(view.Annotations.Count == 7, "7 annotations posées");
                view.Undo();
                Check(view.Annotations.Count == 6, "annuler retire la dernière annotation");
                view.Redo();
                Check(view.Annotations.Count == 7, "rétablir la remet");

                sw.Restart();
                var export = view.Compose();
                report.AppendLine($"      export {export.PixelWidth}×{export.PixelHeight} : {sw.ElapsedMilliseconds} ms");
                Check(export.PixelWidth == 1100 && export.PixelHeight == 640, "l'export a la taille de la zone");
                Save(export, Path.Combine(outDir, "3-export.png"));

                Section("3. OCR local");
                sw.Restart();
                string text = Wait(Ocr.RecognizeAsync(export));
                report.AppendLine($"      OCR : {sw.ElapsedMilliseconds} ms");
                File.WriteAllText(Path.Combine(outDir, "4-ocr.txt"), text ?? "(aucune langue OCR installée)");
                Check(text != null && text.Contains("Facture", StringComparison.OrdinalIgnoreCase), "l'OCR lit « Facture » dans la capture");
                Check(text != null && !text.Contains("kd_live", StringComparison.OrdinalIgnoreCase), "la clé d'API floutée à la main n'est plus lisible");

                TestRedaction(cap, settings, outDir);

                Section("5. Historique");
                Wait(ImageActions.SaveToHistoryAsync(export, new DateTime(2026, 12, 6, 14, 32, 5)));
                var plain = new OverlayView(cap, settings, CaptureMode.Region);
                plain.TestSetSelection(new Rect(1600, 160, 700, 600));
                Wait(ImageActions.SaveToHistoryAsync(plain.Compose(), new DateTime(2026, 12, 5, 9, 41, 0)));
                var history = new HistoryWindow();
                history.Reload();
                Pump(1500);
                history.TestSearch("facture");
                Pump(200);
                RenderFrame(history, 1120, 720, Path.Combine(outDir, "5-historique.png"));
                Check(Directory.GetFiles(Paths.HistoryDir).Length == 2, "2 captures rangées dans l'historique");
                Check(File.Exists(Path.Combine(Paths.OcrDir, "Kadr_2026-12-06_14-32-05.txt")), "le texte de la capture est indexé pour la recherche");

                Section("6. Placement des barres et échelle");
                var edge = new OverlayView(cap, settings, CaptureMode.Region);
                edge.TestSetSelection(new Rect(3900, 500, 560, 400));
                Render(edge, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "6-bord-ecran2.png"), new Int32Rect(2560, 0, 1920, 1080));
                var scaled = new OverlayView(cap, settings, CaptureMode.Region);
                scaled.SetScale(1.25);
                scaled.TestSetSelection(new Rect(150, 110, 1100, 640));
                AddDemoAnnotations(scaled, cap);
                Render(scaled, cap.Width / 1.25, cap.Height / 1.25, 1.25, Path.Combine(outDir, "7-echelle-125.png"), new Int32Rect(0, 0, 2560, 1440));
                Check(true, "écran au bord et écran à 125 % rendus");

                TestHotkeysAndSettings(outDir);
                TestRecipes(export, settings, outDir);
                TestStitcher(outDir);
                TestGif(outDir);
                TestMp4(outDir);
                TestThemesAndScreens(cap, outDir);
            }
            catch (Exception ex)
            {
                report.AppendLine("ERREUR : " + ex);
                _failures++;
            }

            report.AppendLine().AppendLine(_failures == 0 ? "Résultat : tout est OK" : $"Résultat : {_failures} échec(s)");
            File.WriteAllText(Path.Combine(outDir, "rapport.txt"), report.ToString(), new UTF8Encoding(true));
            return _failures == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ masquage automatique

        static void TestRedaction(CaptureResult cap, AppSettings settings, string outDir)
        {
            Section("4. Masquage automatique des infos sensibles");
            int lineNo = 0;
            OcrLine Line(params string[] words)
            {
                var l = new OcrLine();
                double x = 0, y = 30 * lineNo++;
                foreach (var w in words) { l.Words.Add(new OcrWord { Text = w, Rect = new Rect(x, y, w.Length * 8, 16) }); x += w.Length * 8 + 6; }
                return l;
            }
            var lines = new List<OcrLine>
            {
                Line("Contact", ":", "jeanne.dupont@exemple.fr"),
                Line("Carte", "4111", "1111", "1111", "1111"),
                Line("Commande", "1234", "5678", "9012", "3456"),       // clé de Luhn fausse : pas une carte
                Line("IBAN", "FR76", "3000", "6000", "0112", "3456", "7890", "189"),
                Line("OPENAI_API_KEY=sk-proj-AbCdEf1234567890XyZ"),
                Line("Mot", "de", "passe", ":", "Hunter2025!"),
                Line("Appelez", "le", "06", "12", "34", "56", "78"),
                Line("CB", "4532", "OI51", "1283", "O366"),               // l'OCR a lu des O et des I à la place de 0 et 1
            };
            var hits = Redactor.Detect(lines, settings);
            Check(hits.Any(h => h.Kind == "e-mail"), "e-mail repéré");
            Check(hits.Count(h => h.Kind == "carte") == 2, "numéros de carte repérés, même mal lus (O/0, I/1), et un faux numéro ignoré grâce à la clé de Luhn");
            Check(hits.Any(h => h.Kind == "IBAN") && Redactor.IbanValid("FR7630006000011234567890189"), "IBAN repéré et vérifié");
            Check(hits.Any(h => h.Kind == "clé" && h.Text.StartsWith("sk-")), "clé d'API repérée");
            Check(hits.Any(h => h.Kind == "secret" && h.Text == "Hunter2025!"), "mot de passe repéré, seule la valeur est masquée");
            Check(!hits.Any(h => h.Kind == "téléphone"), "téléphones ignorés par défaut");
            var withPhones = settings.Clone();
            withPhones.RedactPhones = true;
            Check(Redactor.Detect(lines, withPhones).Any(h => h.Kind == "téléphone"), "téléphones repérés quand l'option est activée");
            var card = hits.First(h => h.Kind == "carte").Rect;
            double firstGroup = 5 * 8 + 6, lastGroupEnd = firstGroup + 4 * (4 * 8 + 6) - 6;
            Check(card.Left <= firstGroup && card.Right >= lastGroupEnd, "la zone masquée couvre les 4 groupes de chiffres de la carte");

            // Sur la vraie capture de démonstration, avec l'OCR de Windows
            var view = new OverlayView(cap, settings, CaptureMode.Region);
            view.TestSetSelection(new Rect(150, 110, 1100, 640));
            var crop = new CroppedBitmap(cap.Image, new Int32Rect(150, 110, 1100, 640));
            var ocrLines = Wait(Ocr.RecognizeLinesAsync(crop)) ?? new List<OcrLine>();
            File.WriteAllLines(Path.Combine(outDir, "4b-ocr-lignes.txt"), ocrLines.Select(l => string.Join(" | ", l.Words.Select(w => $"{w.Text}@{w.Rect.X:0},{w.Rect.Y:0}"))));
            Redactor.Trace = new List<string>();
            var sw = Stopwatch.StartNew();
            int added = Wait(view.TestRedactAsync());
            File.WriteAllLines(Path.Combine(outDir, "4c-relecture.txt"), Redactor.Trace);
            Redactor.Trace = null;
            _report.AppendLine($"      masquage dans l'écran de capture : {added} zone(s) en {sw.ElapsedMilliseconds} ms ({view.FlashMessage})");
            string flash = view.FlashMessage ?? "";
            Check(added >= 4 && flash.Contains("e-mail") && flash.Contains("clé") && flash.Contains("carte") && flash.Contains("IBAN"),
                  "touche M : e-mail, clé d'API, carte et IBAN de la facture masqués (la ligne de la carte, que l'OCR de Windows tait, est relue mot par mot)");
            Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2b-masquage.png"), new Int32Rect(0, 0, 2560, 1440));
            var clean = view.Compose();
            Save(clean, Path.Combine(outDir, "3b-export-masque.png"));
            string after = Wait(Ocr.RecognizeAsync(clean)) ?? "";
            Check(!after.Contains("compta@") && !after.Contains("4539") && !after.Contains("FR76") && after.Contains("Facture"),
                  "après masquage, l'OCR ne lit plus l'e-mail, la carte ni l'IBAN (mais lit toujours le reste)");
            Check(view.Annotations.Count == added && Do(view.Undo) && view.Annotations.Count == added - 1, "le masquage s'annule avec Ctrl+Z, zone par zone");
        }

        static bool Do(Action a) { a(); return true; }

        // ------------------------------------------------------------------ raccourcis et réglages

        static void TestHotkeysAndSettings(string outDir)
        {
            Section("7. Raccourcis et réglages");
            var h = Hotkey.Parse("Shift+PrintScreen");
            Check(h.IsPrintScreen && h.Mods == System.Windows.Input.ModifierKeys.Shift && h.Display == "Maj+Impr. écran" && h.ToString() == "Shift+PrintScreen",
                  "Maj+Impr. écran : lu, affiché en français, réécrit à l'identique");
            var k = Hotkey.Parse("Ctrl+Alt+K");
            Check(k.Vk == 0x4B && k.NativeMods == (Native.MOD_CONTROL | Native.MOD_ALT) && Hotkey.Parse(k.ToString()).Equals(k), "Ctrl+Alt+K : codes Windows corrects");
            Check(Hotkey.Parse("").IsEmpty && Hotkey.Parse("").Display == "Aucun", "raccourci vide accepté (« Aucun »)");

            // Réglages d'une v0.1 : complétés avec les nouveautés
            File.WriteAllText(Paths.SettingsFile, "{ \"LastX\": 10, \"LastY\": 20, \"LastW\": 300, \"LastH\": 200, \"Color\": \"#3D7BFF\", \"Thickness\": 2, \"KeepHistory\": true, \"FirstRunDone\": true }");
            var old = AppSettings.Load();
            Check(old.LastW == 300 && old.Color == "#3D7BFF" && old.HotkeyFor(HotkeyIds.Region) == "PrintScreen" && old.Recipes.Count == 4 && old.ForcePrintScreen && old.ThemeMode == "auto",
                  "réglages de la v0.1 repris et complétés (raccourcis, recettes, thème)");
            old.ThemeMode = "light";
            old.Accent = "#F7821B";
            old.Hotkeys[HotkeyIds.Gif] = "Ctrl+Shift+G";
            old.Recipes.Add(new Recipe { Id = "test", Name = "Test", Steps = { RecipeSteps.Beautify, RecipeSteps.Save }, Hotkey = "Ctrl+Alt+1" });
            old.Save();
            var back = AppSettings.Load();
            Check(back.ThemeMode == "light" && back.Accent == "#F7821B" && back.HotkeyFor(HotkeyIds.Gif) == "Ctrl+Shift+G"
                  && back.FindRecipe("test")?.Steps.SequenceEqual(new[] { RecipeSteps.Beautify, RecipeSteps.Save }) == true,
                  "réglages enregistrés puis relus à l'identique");
            File.Delete(Paths.SettingsFile);
        }

        // ------------------------------------------------------------------ recettes

        static void TestRecipes(BitmapSource export, AppSettings settings, string outDir)
        {
            Section("8. Recettes");
            var sw = Stopwatch.StartNew();
            var pretty = Beautifier.Apply(export);
            _report.AppendLine($"      « Style Mac » : {pretty.PixelWidth}×{pretty.PixelHeight} en {sw.ElapsedMilliseconds} ms");
            Save(pretty, Path.Combine(outDir, "20-recette-style-mac.png"));
            var px = new byte[pretty.PixelWidth * pretty.PixelHeight * 4];
            pretty.CopyPixels(px, pretty.PixelWidth * 4, 0);
            Check(pretty.PixelWidth > export.PixelWidth + 40 && px[3] == 0 && px[(pretty.PixelHeight / 2 * pretty.PixelWidth + pretty.PixelWidth / 2) * 4 + 3] == 255,
                  "Style Mac : marge transparente, ombre et image intacte au centre");

            var r = new Recipe { Id = "t", Name = "Archiver", Steps = { RecipeSteps.Beautify, RecipeSteps.Save }, Folder = Path.Combine(outDir, "recette-dossier") };
            if (Directory.Exists(r.Folder)) Directory.Delete(r.Folder, true); // reste d'un passage précédent
            var s = settings.Clone();
            s.KeepHistory = false;
            string summary = Wait(CaptureActions.RunRecipeAsync(r, export, new CaptureContext { Time = new DateTime(2026, 12, 7, 10, 0, 0) }, s, toast: true));
            var saved = Directory.Exists(r.Folder) ? Directory.GetFiles(r.Folder, "*.png") : new string[0];
            Check(saved.Length == 1 && Path.GetFileName(saved[0]) == "Kadr_2026-12-07_10-00-00.png", "recette Embellir → Enregistrer : fichier daté dans le dossier choisi (" + summary + ")");
            if (Toast.LastCard != null) RenderElement(Toast.LastCard, 470, 120, Path.Combine(outDir, "15-notification.png"));
            Check(Recipe.Defaults().Select(x => x.Id).SequenceEqual(new[] { "copier", "masquer", "style-mac", "archiver" }), "4 recettes prêtes à l'emploi");

            // Recette enregistrée avec une étape qui n'existe plus (partage en ligne, retiré) : l'étape disparaît
            File.WriteAllText(Paths.SettingsFile, "{ \"Recipes\": [ { \"Id\": \"x\", \"Name\": \"Ancienne\", \"Steps\": [ \"masquer\", \"partager\", \"copier\" ] } ], \"EnterRecipe\": \"x\" }");
            var cleaned = AppSettings.Load().FindRecipe("x");
            Check(cleaned != null && cleaned.Steps.SequenceEqual(new[] { RecipeSteps.Redact, RecipeSteps.Copy }), "une étape qui n'existe plus est retirée des recettes enregistrées");
            File.Delete(Paths.SettingsFile);
            Check(new AppSettings().RedactOnCopy, "masquage automatique avant la copie activé par défaut");
        }

        // ------------------------------------------------------------------ défilement : assemblage

        static void TestStitcher(string outDir)
        {
            Section("9. Capture avec défilement : assemblage des images");
            const int W = 600, Hview = 520, header = 60, footer = 40, page = 3200, body = Hview - header - footer;
            var full = SyntheticPage(W, page);
            byte[] Frame(int offset, out int thumb)
            {
                var f = new byte[W * Hview * 4];
                for (int y = 0; y < Hview; y++)
                {
                    int dst = y * W * 4;
                    if (y < header) FillRow(f, dst, W, 0xFF242933, y % 9 == 0 ? 0xFF3D7BFF : 0xFF242933);
                    else if (y >= Hview - footer) FillRow(f, dst, W, 0xFF3D7BFF, (y & 1) == 0 ? 0xFFFFFFFF : 0xFF3D7BFF);
                    else Buffer.BlockCopy(full, (offset + y - header) * W * 4, f, dst, W * 4);
                }
                // barre de défilement (12 px à droite) qui bouge avec la page
                thumb = header + offset * body / page;
                for (int y = header; y < Hview - footer; y++)
                    for (int x = W - 12; x < W; x++)
                    {
                        int i = (y * W + x) * 4;
                        bool on = y >= thumb && y < thumb + 60;
                        f[i] = f[i + 1] = f[i + 2] = on ? (byte)120 : (byte)235;
                    }
                return f;
            }
            var st = new Stitcher(W, Hview);
            var offsets = new List<int>();
            for (int o = 0; o < page - body; o += 137) offsets.Add(o);
            offsets.Add(page - body); // dernière image : la fin de la page (pas plus court que les autres)
            foreach (var o in offsets) st.Add(Frame(o, out _));
            Check(!st.Add(Frame(page - body, out _)), "fin de page détectée (l'image n'a plus bougé)");
            var img = st.Finish();
            Save(img, Path.Combine(outDir, "10-defilement-assemble.png"));
            Check(st.Header == header && st.Footer >= footer && st.Footer <= footer + 20, $"en-tête ({st.Header} px) et pied ({st.Footer} px, dont des lignes blanches identiques) fixes repérés");
            Check(img.PixelHeight == header + page + footer, $"hauteur exacte : {img.PixelHeight} px (attendu {header + page + footer})");
            var px = new byte[W * img.PixelHeight * 4];
            img.CopyPixels(px, W * 4, 0);
            int bad = 0;
            for (int y = 0; y < page; y++)
                for (int x = 0; x < W - 12; x++)
                {
                    int a = ((y + header) * W + x) * 4, b = (y * W + x) * 4;
                    if (px[a] != full[b] || px[a + 1] != full[b + 1] || px[a + 2] != full[b + 2]) { bad++; break; }
                }
            Check(bad == 0, "toute la page est reconstituée au pixel près" + (bad > 0 ? $" ({bad} lignes fausses)" : ""));
            Check(st.Frames == offsets.Count, $"{st.Frames} images assemblées");

            // Le résultat dans sa fenêtre
            var preview = ResultWindow.Preview(img, "Capture avec défilement", $"{img.PixelWidth} × {img.PixelHeight} px · {st.Frames} images assemblées", out var w);
            RenderFrame(w, 860, 600, Path.Combine(outDir, "17-defilement-resultat.png"));
        }

        static void FillRow(byte[] f, int offset, int w, uint a, uint b)
        {
            for (int x = 0; x < w; x++)
            {
                uint c = x % 40 < 20 ? a : b;
                f[offset + x * 4] = (byte)c;
                f[offset + x * 4 + 1] = (byte)(c >> 8);
                f[offset + x * 4 + 2] = (byte)(c >> 16);
                f[offset + x * 4 + 3] = 255;
            }
        }

        /// <summary>Page longue : lignes de texte, blocs de couleur et bandes blanches répétées.</summary>
        static byte[] SyntheticPage(int w, int h)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                var tf = new Typeface("Segoe UI");
                for (int i = 0; i * 52 < h; i++)
                {
                    double y = i * 52;
                    if (i % 7 == 3) continue; // grandes bandes blanches identiques
                    var c = Color.FromRgb((byte)(i * 37 % 200 + 30), (byte)(i * 53 % 180 + 40), (byte)(i * 71 % 160 + 60));
                    dc.DrawRoundedRectangle(new SolidColorBrush(c), null, new Rect(16, y + 10, 32, 32), 8, 8);
                    dc.DrawText(new FormattedText($"Message {i + 1} — texte de démonstration {i * 13 % 97}", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 15, Brushes.Black, 1), new Point(60, y + 16));
                }
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new byte[w * h * 4];
            new FormatConvertedBitmap(rtb, PixelFormats.Bgr32, null, 0).CopyPixels(px, w * 4, 0);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return px;
        }

        // ------------------------------------------------------------------ GIF

        static void TestGif(string outDir)
        {
            Section("10. GIF animé");
            const int W = 320, H = 200, N = 24;
            string path = Path.Combine(outDir, "11-test.gif");
            var sw = Stopwatch.StartNew();
            using (var fs = File.Create(path))
            {
                var gif = new GifWriter(fs, W, H);
                for (int i = 0; i < N; i++) gif.AddFrame(GifFrame(W, H, i), i * 66);
                gif.AddFrame(GifFrame(W, H, N - 1), N * 66); // image identique : pas réécrite
                gif.Finish(N * 66 + 500);
                Check(gif.FramesWritten == N, $"{gif.FramesWritten} images écrites (les doublons sont fusionnés)");
            }
            long size = new FileInfo(path).Length;
            _report.AppendLine($"      {N} images {W}×{H} en {sw.ElapsedMilliseconds} ms, {size / 1024} Ko");
            using (var fs = File.OpenRead(path))
            {
                var dec = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Check(dec.Frames.Count == N, $"le GIF se relit : {dec.Frames.Count} images");
                var first = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
                var px = new byte[W * H * 4];
                first.CopyPixels(px, W * 4, 0);
                var expect = GifFrame(W, H, 0);
                int diff = 0;
                for (int i = 0; i < px.Length; i += 4) if (px[i] != expect[i] || px[i + 1] != expect[i + 1] || px[i + 2] != expect[i + 2]) diff++;
                Check(diff == 0, "couleurs exactes (interface à peu de couleurs : palette sans perte)");
                var second = dec.Frames[1];
                Check(second.PixelWidth < W || second.PixelHeight < H, $"seule la zone qui bouge est réécrite ({second.PixelWidth}×{second.PixelHeight})");
            }
            // Dégradé à beaucoup de couleurs : palette réduite, doit rester proche
            string path2 = Path.Combine(outDir, "11-test-degrade.gif");
            using (var fs = File.Create(path2))
            {
                var gif = new GifWriter(fs, 256, 128);
                var g = new byte[256 * 128 * 4];
                for (int y = 0; y < 128; y++) for (int x = 0; x < 256; x++) { int i = (y * 256 + x) * 4; g[i] = (byte)x; g[i + 1] = (byte)(y * 2); g[i + 2] = (byte)(255 - x); g[i + 3] = 255; }
                gif.AddFrame(g, 0);
                gif.Finish(1000);
            }
            using (var fs = File.OpenRead(path2))
            {
                var f = new FormatConvertedBitmap(new GifBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
                var px = new byte[256 * 128 * 4];
                f.CopyPixels(px, 256 * 4, 0);
                double err = 0;
                for (int y = 0; y < 128; y++) for (int x = 0; x < 256; x++) { int i = (y * 256 + x) * 4; err += Math.Abs(px[i] - x) + Math.Abs(px[i + 1] - y * 2) + Math.Abs(px[i + 2] - (255 - x)); }
                err /= 256 * 128 * 3;
                Check(err < 6, $"dégradé de 32 768 couleurs réduit à 256 : écart moyen {err:0.0} sur 255");
            }
        }

        static byte[] GifFrame(int w, int h, int i)
        {
            var f = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int p = (y * w + x) * 4;
                    bool bar = y < 24;
                    bool square = x >= 20 + i * 10 && x < 60 + i * 10 && y >= 80 && y < 120;
                    byte b = bar ? (byte)0x33 : square ? (byte)0xFF : (byte)0xF5, g = bar ? (byte)0x29 : square ? (byte)0x7B : (byte)0xF5, r = bar ? (byte)0x24 : square ? (byte)0x3D : (byte)0xF5;
                    f[p] = b; f[p + 1] = g; f[p + 2] = r; f[p + 3] = 255;
                }
            return f;
        }

        // ------------------------------------------------------------------ MP4

        static void TestMp4(string outDir)
        {
            Section("11. Vidéo MP4 (encodeur de Windows)");
            const int W = 640, H = 360, N = 45;
            string path = Path.Combine(outDir, "12-test.mp4");
            try
            {
                var sw = Stopwatch.StartNew();
                var sink = new Mp4Sink(path, W, H, 30);
                for (int i = 0; i < N; i++)
                {
                    var f = new byte[W * H * 4];
                    for (int y = 0; y < H; y++)
                        for (int x = 0; x < W; x++)
                        {
                            int p = (y * W + x) * 4;
                            bool top = y < H / 2;
                            bool moving = x >= i * 10 && x < i * 10 + 60 && y >= 150 && y < 210;
                            bool mark = x < 96 && y < 64; // repère vert en haut à gauche
                            f[p] = mark ? (byte)40 : moving ? (byte)255 : top ? (byte)40 : (byte)230;      // B
                            f[p + 1] = mark ? (byte)220 : moving ? (byte)255 : (byte)40;                    // G
                            f[p + 2] = mark ? (byte)40 : moving ? (byte)255 : top ? (byte)230 : (byte)40;  // R
                            f[p + 3] = 255;
                        }
                    while (!sink.Add(f, i * 1000 / 30)) System.Threading.Thread.Sleep(5);
                }
                Wait(sink.FinishAsync(N * 1000 / 30));
                long size = File.Exists(path) ? new FileInfo(path).Length : 0;
                _report.AppendLine($"      {N} images {W}×{H} encodées en {sw.ElapsedMilliseconds} ms, {size / 1024} Ko");
                Check(size > 1000, "fichier MP4 écrit");
                var (duration, vw, vh, topColor, bottomColor, marker) = Wait(ProbeMp4(path));
                _report.AppendLine($"      relu : {vw}×{vh}, {duration.TotalSeconds:0.00} s, haut ≈ RVB({topColor.R},{topColor.G},{topColor.B}), bas ≈ RVB({bottomColor.R},{bottomColor.G},{bottomColor.B}), repère haut-gauche ≈ RVB({marker.R},{marker.G},{marker.B})");
                Check(vw == W && vh == H && duration.TotalSeconds > 1.2 && duration.TotalSeconds < 2.0, "dimensions et durée correctes");
                Check(marker.G > 150 && topColor.R > 150 && topColor.B < 110 && bottomColor.B > 150 && bottomColor.R < 110, "image à l'endroit, couleurs justes (repère vert en haut à gauche, rouge en haut, bleu en bas)");
            }
            catch (Exception ex) { Check(false, "vidéo : " + ex.Message); }
        }

        static async Task<(TimeSpan, int, int, Color, Color, Color)> ProbeMp4(string path)
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            var props = await file.Properties.GetVideoPropertiesAsync();
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(file);
            var comp = new Windows.Media.Editing.MediaComposition();
            comp.Clips.Add(clip);
            var thumb = await comp.GetThumbnailAsync(TimeSpan.FromMilliseconds(300), 160, 90, Windows.Media.Editing.VideoFramePrecision.NearestFrame);
            var dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(thumb);
            var data = await dec.GetPixelDataAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                new Windows.Graphics.Imaging.BitmapTransform(), Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation, Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
            var px = data.DetachPixelData();
            int w = (int)dec.PixelWidth, h = (int)dec.PixelHeight;
            Color At(int x, int y) { int i = (y * w + x) * 4; return Color.FromRgb(px[i + 2], px[i + 1], px[i]); }
            return (props.Duration, (int)props.Width, (int)props.Height, At(w - 8, h / 6), At(w - 8, h * 5 / 6), At(w / 30, h / 20));
        }

        // ------------------------------------------------------------------ thèmes et écrans

        static void TestThemesAndScreens(CaptureResult cap, string outDir)
        {
            Section("12. Thèmes et écrans");
            var app = Application.Current as App;
            Theme.Apply(new AppSettings { ThemeMode = "dark", Accent = "kadr" });
            Check(Theme.IsDark && Res("KadrAccent") == Theme.KadrBlue, "thème sombre, bleu Kadr");
            Theme.Apply(new AppSettings { ThemeMode = "light", Accent = "#F5BD02" });
            Check(!Theme.IsDark && Res("KadrAccent") == Color.FromRgb(0xF5, 0xBD, 0x02) && Theme.OnAccentColor != Colors.White,
                  "thème clair, accent jaune : texte foncé sur l'accent (lisible)");
            var win = Theme.WindowsAccent();
            Theme.Apply(new AppSettings { ThemeMode = "dark", Accent = "windows" });
            Check(win != null && Theme.AccentColor == win.Value, $"accent « comme Windows » : {Theme.Hex(Theme.AccentColor)}");

            // Écrans en sombre, bleu Kadr
            Theme.Apply(new AppSettings { ThemeMode = "dark", Accent = "kadr" });
            var s = new AppSettings();
            var screens = new List<(string File, Func<FrameworkElement> Build, double W, double H)>();
            SettingsShots(s, outDir, "sombre");
            RenderElement(new TrayMenu(app).Card, 450, 520, Path.Combine(outDir, "14-menu.png"));

            // Overlay et réglages en clair, accent orange
            Theme.Apply(new AppSettings { ThemeMode = "light", Accent = "#F7821B" });
            var light = new OverlayView(cap, new AppSettings(), CaptureMode.Region);
            light.TestSetSelection(new Rect(150, 110, 1100, 640));
            AddDemoAnnotations(light, cap);
            Render(light, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "16-overlay-clair.png"), new Int32Rect(0, 0, 2560, 1440));
            RenderFrame(new SettingsWindow(Fake(new AppSettings { ThemeMode = "light", Accent = "#F7821B" }), "apparence"), 900, 640, Path.Combine(outDir, "9b-reglages-apparence-clair.png"));
            RenderElement(new TrayMenu(app).Card, 450, 520, Path.Combine(outDir, "14b-menu-clair.png"));
            Theme.Apply(new AppSettings { ThemeMode = "dark", Accent = "kadr" });
            Check(File.Exists(Path.Combine(outDir, "8-reglages-general.png")) && File.Exists(Path.Combine(outDir, "16-overlay-clair.png")), "écrans enregistrés (réglages, menu, notification, overlay clair)");
        }

        static Color Res(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;

        static App Fake(AppSettings s)
        {
            var app = Application.Current as App;
            app?.TestSetSettings(s);
            return app;
        }

        static void SettingsShots(AppSettings s, string outDir, string suffix)
        {
            var app = Fake(s);
            foreach (var (id, file) in new[] { ("general", "8-reglages-general"), ("apparence", "9-reglages-apparence"), ("raccourcis", "9c-reglages-raccourcis"),
                                               ("recettes", "12-reglages-recettes"), ("confidentialite", "13-reglages-confidentialite"), ("capture", "13b-reglages-capture") })
                RenderFrame(new SettingsWindow(app, id), 900, 640, Path.Combine(outDir, file + ".png"));
            var editor = new SettingsWindow(app, "recettes");
            editor.TestEditRecipe(s.Recipes[1]);
            RenderFrame(editor, 900, 640, Path.Combine(outDir, "12b-recette-edition.png"));
        }


        // ------------------------------------------------------------------ démo

        static void AddDemoAnnotations(OverlayView view, CaptureResult cap)
        {
            double k = view.Scale;
            var orange = (Color)ColorConverter.ConvertFromString("#FF5A1F");
            var arrow = new ShapeAnnotation(ToolKind.Arrow, orange, 4 * k, new Point(800, 668));
            arrow.Update(new Point(866, 608), false);
            view.AddAnnotation(arrow);
            var rect = new ShapeAnnotation(ToolKind.Rectangle, orange, 4 * k, new Point(846, 558));
            rect.Update(new Point(1200, 600), false);
            view.AddAnnotation(rect);
            view.AddAnnotation(new StepAnnotation(orange, new Point(520, 166), 1, 14 * k));
            view.AddAnnotation(new StepAnnotation(orange, new Point(560, 424), 2, 14 * k));
            var hl = new StrokeAnnotation((Color)ColorConverter.ConvertFromString("#FFC400"), 4 * k, true, new Point(178, 378));
            hl.Update(new Point(352, 378), true);
            view.AddAnnotation(hl);
            view.AddAnnotation(new PixelateAnnotation(cap, new Rect(420, 638, 240, 38), 12 * k));
            view.AddAnnotation(new TextAnnotation(orange, new Point(880, 642), "À régler avant vendredi", 22 * k));
        }

        static CaptureResult DemoDesktop()
        {
            const int W = 4480, H = 1440;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x1C, 0x2B, 0x45), Color.FromRgb(0x4A, 0x2D, 0x5E), 25), null, new Rect(0, 0, 2560, 1440));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(150, 0xFF, 0x8A, 0x3D)), null, new Point(2100, 1100), 520, 300);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 0x30, 0xB0, 0xC7)), null, new Point(500, 1250), 600, 260);
                dc.DrawRectangle(Brush("#22303F"), null, new Rect(2560, 0, 1920, 1080));
                dc.DrawRectangle(Brushes.Black, null, new Rect(2560, 1080, 1920, 360));

                // Fenêtre « navigateur » avec une facture
                var win = new Rect(120, 80, 1400, 900);
                dc.DrawRoundedRectangle(Brushes.White, null, win, 10, 10);
                dc.DrawRectangle(Brush("#E9ECF1"), null, new Rect(120, 80, 1400, 44));
                Txt(dc, "Facture F-2026-0412 — Atelier Morel", 13, "#333A45", 140, 93);
                dc.DrawRoundedRectangle(Brush("#F2F4F7"), null, new Rect(140, 134, 1360, 32), 16, 16);
                Txt(dc, "app.exemple.fr/factures/F-2026-0412", 13, "#5B6270", 160, 141);
                Txt(dc, "Facture F-2026-0412", 30, "#0F1115", 180, 145 + 0, true);
                Txt(dc, "Atelier Morel · 12 rue des Tanneurs, 69002 Lyon", 17, "#3A404B", 180, 235);
                Txt(dc, "compta@exemple.fr · émise le 2 décembre 2026", 17, "#3A404B", 180, 262);
                string[,] rows =
                {
                    { "Désignation", "Qté", "Prix unitaire", "Total" },
                    { "Licence annuelle Pro", "1", "1 200,00 €", "1 200,00 €" },
                    { "Formation équipe (demi-journée)", "2", "450,00 €", "900,00 €" },
                    { "Support prioritaire", "1", "300,00 €", "300,00 €" }
                };
                double[] cols = { 180, 640, 800, 1050 };
                for (int r = 0; r < 4; r++)
                {
                    double y = 320 + r * 46;
                    for (int c = 0; c < 4; c++) Txt(dc, rows[r, c], 17, r == 0 ? "#5B6270" : "#0F1115", cols[c], y, r == 0);
                    dc.DrawRectangle(Brush("#E3E6EB"), null, new Rect(180, y + 34, 1300, 1));
                }
                Txt(dc, "Total HT", 17, "#0F1115", 860, 505); Txt(dc, "2 400,00 €", 17, "#0F1115", 1050, 505);
                Txt(dc, "TVA 20 %", 17, "#0F1115", 860, 533); Txt(dc, "480,00 €", 17, "#0F1115", 1050, 533);
                Txt(dc, "Total TTC", 20, "#0F1115", 860, 565, true); Txt(dc, "2 880,00 €", 20, "#0F1115", 1050, 565, true);
                dc.DrawRoundedRectangle(Brush("#F6F7F9"), null, new Rect(180, 630, 1300, 56), 8, 8);
                Txt(dc, "Clé d'API client", 17, "#5B6270", 200, 646);
                Txt(dc, "kd_live_4f9a7c21e8b3d6", 17, "#0F1115", 430, 646);
                Txt(dc, "Réglé par carte 4539 1488 0343 6467 · IBAN FR76 3000 6000 0112 3456 7890 189", 17, "#3A404B", 180, 700);

                // Fenêtre de messages
                var chat = new Rect(1600, 160, 700, 600);
                dc.DrawRoundedRectangle(Brushes.White, null, chat, 10, 10);
                Txt(dc, "Messages · Équipe compta", 18, "#0F1115", 1625, 180, true);
                dc.DrawRoundedRectangle(Brush("#F2F4F7"), null, new Rect(1625, 240, 420, 44), 12, 12);
                Txt(dc, "Tu peux m'envoyer la facture Morel ?", 16, "#0F1115", 1640, 251);
                dc.DrawRoundedRectangle(Brush("#E6EEFF"), null, new Rect(1960, 300, 315, 44), 12, 12);
                Txt(dc, "Je te fais une capture, 2 s", 16, "#0F1115", 1975, 311);

                // Fenêtre sur le 2e écran
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(3000, 200, 1100, 700), 10, 10);
                Txt(dc, "Tableau des dépenses T4", 24, "#0F1115", 3030, 230, true);

                // Barre des tâches
                dc.DrawRectangle(Brush("#101319"), null, new Rect(0, 1392, 2560, 48));
            }
            var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var bgr = new FormatConvertedBitmap(rtb, PixelFormats.Bgr32, null, 0);
            int stride = W * 4;
            var px = new byte[stride * H];
            bgr.CopyPixels(px, stride, 0);
            var img = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgr32, null, px, stride);
            img.Freeze();

            var cap = new CaptureResult { Image = img, Pixels = px, Stride = stride, Width = W, Height = H, Time = DateTime.Now };
            cap.Monitors.Add(new Int32Rect(0, 0, 2560, 1440));
            cap.Monitors.Add(new Int32Rect(2560, 0, 1920, 1080));
            cap.Windows.Add(new Int32Rect(1600, 160, 700, 600));
            cap.Windows.Add(new Int32Rect(120, 80, 1400, 900));
            cap.Windows.Add(new Int32Rect(3000, 200, 1100, 700));
            cap.Windows.Add(new Int32Rect(0, 1392, 2560, 48));
            return cap;
        }

        static SolidColorBrush Brush(string hex) => Theme.Frozen((Color)ColorConverter.ConvertFromString(hex));

        static void Txt(DrawingContext dc, string s, double size, string hex, double x, double y, bool bold = false)
        {
            var ft = new FormattedText(s, CultureInfo.GetCultureInfo("fr-FR"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                size, Brush(hex), 1.0);
            dc.DrawText(ft, new Point(x, y));
        }

        // ------------------------------------------------------------------ rendu hors écran

        static T Wait<T>(Task<T> t)
        {
            var frame = new DispatcherFrame();
            t.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            return t.GetAwaiter().GetResult();
        }

        static void Wait(Task t)
        {
            var frame = new DispatcherFrame();
            t.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            t.GetAwaiter().GetResult();
        }

        static void Render(FrameworkElement el, double w, double h, double scale, string path, Int32Rect? crop = null)
        {
            el.Measure(new Size(w, h));
            el.Arrange(new Rect(0, 0, w, h));
            el.UpdateLayout();
            if (el is OverlayView ov) { ov.SetScale(scale); el.UpdateLayout(); }
            var rtb = new RenderTargetBitmap((int)Math.Round(w * scale), (int)Math.Round(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(el);
            if (path == null) return;
            BitmapSource result = rtb;
            if (crop is Int32Rect c) result = new CroppedBitmap(rtb, c);
            Save(result, path);
        }

        /// <summary>Une fenêtre « style Mac » telle qu'à l'écran (cadre, feux tricolores), en 1,5×.</summary>
        static void RenderFrame(Window w, double width, double height, string path)
        {
            var frame = MacWindow.PreviewFrame(w, width, height);
            var host = new Border { Padding = new Thickness(30, 24, 30, 40), Child = frame, Background = Brushes.Transparent };
            frame.Effect = Ui.Shadow(36, 10, 0.45);
            RenderElement(host, width + 60, height + 64, path, 1.5);
        }

        static void RenderElement(FrameworkElement el, double w, double h, string path, double scale = 1.5)
        {
            el.Measure(new Size(w, h));
            el.Arrange(new Rect(0, 0, w, h));
            el.UpdateLayout();
            Pump(30);
            el.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Round(w * scale), (int)Math.Round(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(el);
            Save(rtb, path);
        }

        static void Save(BitmapSource img, string path)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var fs = File.Create(path);
            enc.Save(fs);
        }

        static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}
