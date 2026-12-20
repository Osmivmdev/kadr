using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Self-test: Kadr.exe --selftest [folder]
    /// Measures the real capture (without saving it), then tests everything else on a synthetic demo
    /// desktop: overlay, export, OCR, masking, recipes, scroll
    /// stitching, GIF, MP4, themes, shortcuts, settings, and saves the screens as PNG.
    /// Touches neither the clipboard, nor the settings, nor the user's captures.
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

                // 1. Real capture: only timed, the image is dropped.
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

                // 2. Synthetic desktop on two monitors (2560×1440 + 1920×1080).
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
                TestEditing(cap, settings, outDir);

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
                Check(File.Exists(Path.Combine(Paths.OcrDir, "Photo_06-12-2026_14-32.txt")), "le texte de la capture est indexé pour la recherche");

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
                TestClips(cap, outDir);
                TestHistoryMedia(outDir);
                TestReopen(outDir);
                TestHighlights(cap, outDir);
                TestShortcutsAndNames(cap, outDir);
                TestUpdates(outDir);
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

        /// <summary>Exact location (pixels of the demo screen) of each sensitive item drawn.</summary>
        static readonly List<(string Name, Rect Box)> SensitiveBoxes = new List<(string, Rect)>();

        /// <summary>Is the whole value box under a pixelated area? (points every 2 pixels)</summary>
        static bool Covered(Rect box, List<Rect> masks)
        {
            for (double y = box.Top + 1; y < box.Bottom - 1; y += 2)
                for (double x = box.Left + 1; x < box.Right - 1; x += 2)
                    if (!masks.Any(m => m.Contains(x, y))) return false;
            return true;
        }

        static void TestRedaction(CaptureResult cap, AppSettings settings, string outDir)
        {
            Section("4. Masquage automatique des infos sensibles");
            int lineNo = 0;
            OcrLine LineAt(double x0, double y, params string[] words)
            {
                var l = new OcrLine();
                double x = x0;
                foreach (var w in words) { l.Words.Add(new OcrWord { Text = w, Rect = new Rect(x, y, w.Length * 8, 16) }); x += w.Length * 8 + 6; }
                return l;
            }
            OcrLine Line(params string[] words) => LineAt(0, 30 * lineNo++, words);
            var lines = new List<OcrLine>
            {
                Line("Contact", ":", "jeanne.dupont@exemple.fr"),
                Line("Carte", "4111", "1111", "1111", "1111"),
                Line("Commande", "1234", "5678", "9012", "3456"),       // wrong Luhn check: not a card
                Line("IBAN", "FR76", "3000", "6000", "0112", "3456", "7890", "189"),
                Line("OPENAI_API_KEY=sk-proj-AbCdEf1234567890XyZ"),
                Line("Mot", "de", "passe", ":", "Hunter2025!"),
                Line("Appelez", "le", "06", "12", "34", "56", "78"),
                Line("CB", "4532", "OI51", "1283", "O366"),               // the OCR read O and I instead of 0 and 1
            };
            var hits = Redactor.Detect(lines, settings);
            Check(hits.Any(h => h.Kind == "e-mail"), "e-mail repéré");
            Check(hits.Count(h => h.Kind == "carte") == 2, "numéros de carte repérés, même mal lus (O/0, I/1), et un faux numéro ignoré grâce à la clé de Luhn");
            Check(hits.Any(h => h.Kind == "IBAN") && Redactor.IbanValid("FR7630006000011234567890189"), "IBAN repéré et vérifié");
            Check(hits.Any(h => h.Kind == "clé" && h.Text.Contains("sk-proj")), "clé d'API repérée (le mot entier est masqué)");
            Check(hits.Any(h => h.Kind == "secret" && h.Text == "Hunter2025!"), "mot de passe repéré, seule la valeur est masquée");
            Check(hits.Any(h => h.Kind == "téléphone"), "téléphones masqués par défaut");
            var noPhones = settings.Clone();
            noPhones.RedactPhones = false;
            Check(!Redactor.Detect(lines, noPhones).Any(h => h.Kind == "téléphone"), "téléphones ignorés quand l'option est coupée");
            var card = hits.First(h => h.Kind == "carte").Rect;
            double firstGroup = 5 * 8 + 6, lastGroupEnd = firstGroup + 4 * (4 * 8 + 6) - 6;
            Check(card.Left <= firstGroup && card.Right >= lastGroupEnd, "la zone masquée couvre les 4 groupes de chiffres de la carte");

            // Markers and labels
            lineNo = 20;
            var marks = new List<OcrLine>
            {
                Line("Écris-moi", "à", "compta", "@exemple.", "fr", "demain"),     // address split by the OCR
                Line("Appelle", "le", "+33", "6", "12", "34", "56", "78", "ce", "soir"),
                Line("Tél.", ":", "01", "45", "67", "89", "10"),
                Line("N°", "de", "sécu", ":", "1", "85", "05", "78", "006", "084", "91"),
                Line("Serveur", ":", "192.168.1.42"),
                Line("Envoie-moi", "un", "mail", "demain", "matin"),                // no value: nothing to mask
                Line("Identifiant", ":", "jdupont42"),
            };
            var right = LineAt(400, 30 * lineNo, "Hunter2025!");                    // label and value in two columns
            marks.Add(LineAt(0, 30 * lineNo, "Mot", "de", "passe"));
            marks.Add(right);
            var mh = Redactor.Detect(marks, settings);
            bool Masked(string text) => mh.Any(h => h.Text.Contains(text));
            Check(Masked("compta") && Masked("fr") && mh.First(h => h.Text.Contains("compta")).Text.Contains("@exemple."),
                  "repère « @ » : une adresse coupée en morceaux par l'OCR est masquée en entier");
            Check(mh.Any(h => h.Kind == "téléphone" && h.Text.StartsWith("+33") && h.Text.EndsWith("78")), "repère « +33 » : tout le numéro est masqué");
            Check(mh.Any(h => h.Kind == "téléphone" && h.Text.Contains("01 45")), "libellé « Tél. : » : le numéro qui suit est masqué");
            Check(mh.Any(h => h.Text.Contains("085") || h.Text.Contains("85 05")) && Redactor.NirValid("185057800608491"), "n° de sécurité sociale repéré et vérifié par sa clé");
            Check(mh.Any(h => h.Kind == "adresse IP" && h.Text.Contains("192.168.1.42")), "adresse IP repérée");
            Check(!mh.Any(h => h.Text.Contains("demain")), "« un mail demain matin » n'est pas masqué (pas de valeur après le mot)");
            Check(mh.Any(h => h.Text == "jdupont42"), "libellé « Identifiant : » : la valeur est masquée");
            Check(mh.Any(h => h.Text == "Hunter2025!" && h.Rect.Left >= 390 && h.Rect.Left < 400), "libellé dans une colonne, valeur dans la suivante : la valeur est masquée");

            // On the real demo capture, with the Windows OCR
            var view = new OverlayView(cap, settings, CaptureMode.Region);
            view.TestSetSelection(new Rect(150, 110, 1100, 640));
            Redactor.Trace = new List<string>();
            var sw = Stopwatch.StartNew();
            int added = Wait(view.TestRedactAsync());
            File.WriteAllLines(Path.Combine(outDir, "4c-relecture.txt"), Redactor.Trace);
            Redactor.Trace = null;
            _report.AppendLine($"      facture : {added} zone(s) en {sw.ElapsedMilliseconds} ms ({view.FlashMessage})");
            var masks = view.Annotations.OfType<PixelateAnnotation>().Select(a => a.Bounds).ToList();
            foreach (var (name, box) in SensitiveBoxes.Where(b => b.Box.IntersectsWith(new Rect(150, 110, 1100, 640))))
                Check(Covered(box, masks), $"facture : « {name} » entièrement masqué, au pixel près");
            Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2b-masquage.png"), new Int32Rect(0, 0, 2560, 1440));
            var clean = view.Compose();
            Save(clean, Path.Combine(outDir, "3b-export-masque.png"));
            string after = Wait(Ocr.RecognizeAsync(clean)) ?? "";
            Check(!after.Contains("compta@") && !after.Contains("4539") && !after.Contains("FR76") && after.Contains("Facture"),
                  "après masquage, l'OCR ne lit plus l'e-mail, la carte ni l'IBAN (mais lit toujours le reste)");
            Check(view.Annotations.Count == added && Do(view.Undo) && view.Annotations.Count == added - 1, "le masquage s'annule avec Ctrl+Z, zone par zone");

            // Messages: phone, password, social security number, IP address, e-mail
            var chat = new OverlayView(cap, settings, CaptureMode.Region);
            chat.TestSetSelection(new Rect(1600, 160, 700, 600));
            sw.Restart();
            Redactor.Trace = new List<string>();
            int chatAdded = Wait(chat.TestRedactAsync());
            File.WriteAllLines(Path.Combine(outDir, "4d-relecture-messages.txt"), Redactor.Trace);
            Redactor.Trace = null;
            _report.AppendLine($"      messages : {chatAdded} zone(s) en {sw.ElapsedMilliseconds} ms ({chat.FlashMessage})");
            var chatMasks = chat.Annotations.OfType<PixelateAnnotation>().Select(a => a.Bounds).ToList();
            foreach (var (name, box) in SensitiveBoxes.Where(b => b.Box.IntersectsWith(new Rect(1600, 160, 700, 600))))
            {
                bool ok = Covered(box, chatMasks);
                Check(ok, $"messages : « {name} » entièrement masqué, au pixel près");
                if (!ok) _report.AppendLine($"      valeur {box.X:0},{box.Y:0} {box.Width:0}×{box.Height:0} ; zones proches : " + string.Join(" ; ", chatMasks.Where(m => Math.Abs(m.Y - box.Y) < 40).Select(m => $"{m.X:0},{m.Y:0} {m.Width:0}×{m.Height:0}")));
            }
            Check(Covered(new Rect(1640, 251, 200, 20), chatMasks) == false, "le texte ordinaire des messages reste lisible");
            Render(chat, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2e-masquage-messages.png"), new Int32Rect(1560, 120, 800, 680));
        }

        // ------------------------------------------------------------------ editing: bar, moving, colors, keyboard

        static void TestEditing(CaptureResult cap, AppSettings settings, string outDir)
        {
            Section("4b. Barre avant la capture, éléments déplaçables, couleurs, clavier");
            var s = settings.Clone();

            // Bar before the capture
            var start = new OverlayView(cap, s, CaptureMode.Region);
            start.TestSetCursor(new Point(900, 560));
            Check(start.StartBarVisible, "avant de tracer : barre Zone, Défilement, Vidéo, GIF, fenêtres auto, écran entier, Réglages");
            Render(start, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "0-barre-avant-capture.png"), new Int32Rect(0, 0, 2560, 1440));
            start.TestSetSelection(new Rect(150, 110, 1100, 640));
            Check(!start.StartBarVisible, "la barre disparaît dès que la zone est tracée");

            // Timer: from the bar before the capture, then a countdown
            var timerView = new OverlayView(cap, s, CaptureMode.Region);
            timerView.TestSetCursor(new Point(900, 560));
            OverlayAction? asked = null;
            timerView.ActionRequested += a => asked = a;
            timerView.TestDelay(5);
            Check(asked == OverlayAction.Delay && timerView.PendingDelay == 5 && s.CaptureDelay == 5,
                  "barre avant la capture : « 5 s » lance le retardateur et le retient pour le menu de l'icône");
            bool fired = false;
            var countdown = new Countdown(1, () => fired = true, showPill: false);
            Check(countdown.Remaining == 1 && !fired, "retardateur : le compte à rebours démarre (1 s)");
            Pump(1400);
            Check(fired && !countdown.Running, "… et la capture part à la fin, une seule fois");
            bool cancelled = false;
            var stopped = new Countdown(1, () => cancelled = true, showPill: false);
            stopped.Cancel();
            Pump(1300);
            Check(!cancelled && !stopped.Running, "retardateur annulé : aucune capture");
            bool early = false;
            var rushed = new Countdown(10, () => early = true, showPill: false);
            rushed.Now();
            Check(early && !rushed.Running, "« Maintenant » : la capture part tout de suite");
            var pill = Countdown.BuildPill(3, () => { }, () => { });
            RenderElement((FrameworkElement)pill.Content, 520, 120, Path.Combine(outDir, "0b-retardateur.png"));
            pill.Close();

            // Automatic window selection
            var autoOff = s.Clone();
            autoOff.AutoDetectWindows = false;
            var noAuto = new OverlayView(cap, autoOff, CaptureMode.Region);
            noAuto.TestSetCursor(new Point(900, 560));
            Check(noAuto.Hover == null, "sélection automatique coupée : aucune fenêtre proposée au survol");
            noAuto.TestToggleAutoWindows();
            noAuto.TestSetCursor(new Point(900, 560));
            Check(autoOff.AutoDetectWindows && noAuto.Hover?.Width == 1400, "touche W : la sélection automatique revient");

            // Movable elements
            var view = new OverlayView(cap, s, CaptureMode.Region);
            view.TestSetSelection(new Rect(150, 110, 1100, 640));
            var orange = (Color)ColorConverter.ConvertFromString("#FF5A1F");
            var arrow = new ShapeAnnotation(ToolKind.Arrow, orange, 4, new Point(400, 300));
            arrow.Update(new Point(600, 400), false);
            view.AddAnnotation(arrow);
            var rect = new ShapeAnnotation(ToolKind.Rectangle, orange, 4, new Point(700, 200));
            rect.Update(new Point(900, 300), false);
            view.AddAnnotation(rect);
            var step = new StepAnnotation(orange, new Point(1000, 500), 1, 14);
            view.AddAnnotation(step);
            var text = new TextAnnotation(orange, new Point(300, 600), "Déplace-moi", 24);
            view.AddAnnotation(text);
            Check(view.TestHit(new Point(500, 350)) == arrow && view.TestHit(new Point(800, 200)) == rect && view.TestHit(new Point(800, 250)) == null
                  && view.TestHit(new Point(1000, 500)) == step && view.TestHit(new Point(330, 615)) == text,
                  "on attrape une flèche, le bord d'un rectangle (pas son intérieur), un numéro, un texte");
            var before = arrow.Bounds;
            view.TestMoveAnnotation(arrow, new Vector(120, 60));
            Check(Math.Abs(arrow.Bounds.X - before.X - 120) < 0.01 && view.TestHit(new Point(620, 410)) == arrow, "la flèche se déplace");
            view.TestMoveAnnotation(text, new Vector(-40, 30));
            view.TestSetHover(text);
            Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2d-deplacement.png"), new Int32Rect(0, 0, 2560, 1440));
            view.Undo();
            view.Undo();
            Check(Math.Abs(arrow.Bounds.X - before.X) < 0.01, "Ctrl+Z annule les déplacements");
            view.Redo();
            Check(Math.Abs(arrow.Bounds.X - before.X - 120) < 0.01, "Ctrl+Y les refait");
            view.TestMoveAnnotation(rect, new Vector(0, 0));
            view.TestDeleteSelected();
            Check(!view.Annotations.Contains(rect) && view.Annotations.Count == 3, "Suppr retire l'élément choisi");
            view.Undo();
            Check(view.Annotations.Contains(rect), "… et Ctrl+Z le remet");
            var blur = new PixelateAnnotation(cap, new Rect(420, 638, 240, 38), 12);
            view.AddAnnotation(blur);
            view.TestMoveAnnotation(blur, new Vector(0, -380));
            Check(blur.Bounds.Y < 300, "un flou déplacé floute sa nouvelle place");

            // Changing a placed element: color, thickness, handles, text typed again
            var blue = (Color)ColorConverter.ConvertFromString("#3D7BFF");
            view.TestSelect(arrow);
            Check(view.TestSetColor(blue) && arrow.Color == blue && rect.Color == orange && step.Color == orange,
                  "élément choisi : la couleur prise va à lui seul");
            view.Undo();
            Check(arrow.Color == orange, "… et Ctrl+Z lui rend sa couleur d'avant");
            view.TestSelect(rect);
            int undoBefore = view.TestUndoCount;
            view.TestWheelDrag(Colors.Red, Colors.Gold, Colors.LimeGreen);
            Check(rect.Color == Colors.LimeGreen && view.TestUndoCount == undoBefore + 1, "roue des couleurs glissée sur un élément : une seule étape à annuler");
            view.Undo();
            Check(rect.Color == orange, "… qui remet la couleur d'origine");
            view.TestSelect(step);
            double stepSize = step.Bounds.Width;
            view.TestCycleThickness();
            Check(step.Bounds.Width > stepSize, "bouton épaisseur avec un numéro choisi : le numéro grossit");
            view.Undo();
            Check(Math.Abs(step.Bounds.Width - stepSize) < 0.01, "… et Ctrl+Z lui rend sa taille");
            view.TestSelect(text);
            double textHeight = text.Bounds.Height;
            view.TestCycleThickness();
            Check(text.FontSize == 30 && text.Bounds.Height > textHeight, "bouton épaisseur avec un texte choisi : le texte grandit (22 → 30 px)");
            view.Undo();
            view.TestSelect(blur);
            Check(!view.TestSetColor(blue) && view.CurrentColor == blue, "un flou n'a pas de couleur : la couleur prise reste pour les prochains dessins");
            view.TestSelect(blur);
            view.TestCycleThickness();
            Check(blur.Style.Size == 18, "bouton épaisseur avec un flou choisi : des pavés plus gros (12 → 18 px)");
            view.Undo();

            view.TestSelect(arrow);
            var tail = arrow.Handles[0];
            var tip = arrow.Handles[1];
            Check(view.TestDragHandle(tip, new Vector(80, -60)) && arrow.Handles[1] == tip + new Vector(80, -60) && arrow.Handles[0] == tail,
                  "poignée au bout d'une flèche : la pointe se déplace, la queue reste");
            view.TestSelect(rect);
            var rb = rect.Bounds;
            Check(view.TestDragHandle(new Point(900, 300), new Vector(100, 50)) && Math.Abs(rect.Bounds.Width - rb.Width - 100) < 0.01 && Math.Abs(rect.Bounds.Height - rb.Height - 50) < 0.01
                  && Math.Abs(rect.Bounds.X - rb.X) < 0.01, "poignée au coin d'un rectangle : il s'agrandit, le coin opposé reste");
            var ellipse = new ShapeAnnotation(ToolKind.Ellipse, orange, 4, new Point(300, 150));
            ellipse.Update(new Point(500, 250), false);
            view.AddAnnotation(ellipse);
            view.TestSelect(null);
            view.TestSetHover(ellipse);
            Check(view.TestDragHandle(new Point(500, 150), new Vector(50, -30)) && ellipse.Handles[1] == new Point(550, 120) && ellipse.Handles[3] == new Point(300, 250),
                  "coin d'une ellipse (hors de son contour) : attrapé au survol, elle se redimensionne");
            view.Undo();
            Check(ellipse.Handles[1] == new Point(500, 150), "Ctrl+Z annule le redimensionnement");
            view.TestSelect(blur);
            var bb = blur.Bounds;
            Check(view.TestDragHandle(blur.Handles[2], new Vector(60, 20)) && blur.Bounds.Width > bb.Width && blur.Bounds.Height > bb.Height, "poignée d'un flou : la zone floutée grandit");
            view.TestSelect(rect);
            Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2i-element-modifie.png"), new Int32Rect(0, 0, 2560, 1440));

            int textIndex = view.Annotations.IndexOf(text);
            Check(view.TestRetype(new Point(330, 615), "Réécrit") && text.Text == "Réécrit" && view.Annotations.IndexOf(text) == textIndex,
                  "double-clic sur un texte : on le réécrit, il garde sa place parmi les éléments");
            view.Undo();
            Check(text.Text == "Déplace-moi", "… et Ctrl+Z remet les mots d'avant");
            view.Redo();
            Check(view.TestRetype(new Point(330, 615), null) && text.Text == "Réécrit" && view.Annotations.Contains(text), "Échap pendant la réécriture : le texte reste comme il était");
            Check(view.TestRetype(new Point(330, 615), "") && !view.Annotations.Contains(text), "texte vidé : il est retiré");
            view.Undo();
            Check(view.Annotations.Contains(text) && text.Text == "Réécrit", "… et Ctrl+Z le remet");

            // Eyedropper and colors
            var bubble = cap.GetPixel(1970, 310);
            var chat = new OverlayView(cap, s, CaptureMode.Region);
            chat.TestSetSelection(new Rect(1600, 160, 700, 600));
            chat.TestPick(new Point(1970, 310));
            Check(chat.CurrentColor == bubble && s.CustomColors.FirstOrDefault() == Theme.Hex(bubble) && chat.Tool == ToolKind.Arrow,
                  $"pipette : la couleur cliquée ({Theme.Hex(bubble)}) devient la couleur courante et rejoint les couleurs récentes");
            var hsvOk = new[] { "#FF5A1F", "#3D7BFF", "#16A34A", "#808080", "#000000", "#FFFFFF" }.All(hex =>
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var (h, sat, v) = Theme.ToHsv(c);
                var back = Theme.FromHsv(h, sat, v);
                return Math.Abs(back.R - c.R) <= 1 && Math.Abs(back.G - c.G) <= 1 && Math.Abs(back.B - c.B) <= 1;
            });
            Check(hsvOk, "roue des couleurs : conversions teinte/saturation/luminosité exactes");
            chat.TestShowPalette();
            Render(chat, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2c-palette.png"), new Int32Rect(1500, 80, 1060, 900));

            // Keyboard: Print Screen reserved for Kadr, Win+Shift+S
            var bound = new[] { Hotkey.Parse("PrintScreen"), Hotkey.Parse("Ctrl+PrintScreen"), Hotkey.Parse("Shift+PrintScreen") };
            const int Prt = Native.VK_SNAPSHOT;
            Check(HotkeyManager.Decide(Prt, ModifierKeys.None, bound, true, true) == HotkeyManager.HookDecision.Binding
                  && HotkeyManager.Decide(Prt, ModifierKeys.Control, bound, true, true) == HotkeyManager.HookDecision.Binding,
                  "Impr. écran et Ctrl+Impr. écran : capturées par Kadr");
            Check(HotkeyManager.Decide(Prt, ModifierKeys.Alt, bound, true, true) == HotkeyManager.HookDecision.RegionFallback
                  && HotkeyManager.Decide(Prt, ModifierKeys.Windows, bound, true, true) == HotkeyManager.HookDecision.FullScreenFallback,
                  "Alt+Impr. écran et Win+Impr. écran : aussi pour Kadr (plus rien ne part vers Windows)");
            Check(HotkeyManager.Decide(Prt, ModifierKeys.None, bound, false, true) == HotkeyManager.HookDecision.PassThrough,
                  "option coupée : Impr. écran redevient libre");
            Check(HotkeyManager.Decide(0x53, ModifierKeys.Windows | ModifierKeys.Shift, bound, true, true) == HotkeyManager.HookDecision.WinShiftS
                  && HotkeyManager.Decide(0x53, ModifierKeys.Shift, bound, true, true) == HotkeyManager.HookDecision.PassThrough
                  && HotkeyManager.Decide(0x53, ModifierKeys.Windows | ModifierKeys.Shift, bound, true, false) == HotkeyManager.HookDecision.PassThrough,
                  "Win+Maj+S ouvre Kadr (Maj+S seul reste une lettre ; option coupée : Windows reprend la main)");
            Check(s.HotkeyFor(HotkeyIds.Settings) == "Ctrl+Alt+P", "raccourci global des Réglages : Ctrl+Alt+P");

            // The gear
            var gear = Geometry.Parse(Icons.Gear);
            var gb = gear.Bounds;
            Check(gb.Width > 16 && gb.Width < 18.2 && gb.Height > 16 && gb.Height < 18.2, "icône des Réglages : un rouage à 8 dents dans la grille de 20");
            var gearImg = new Border { Width = 96, Height = 96, Background = Brushes.White, Child = new Viewbox { Child = new Canvas { Width = 20, Height = 20, Children = { new System.Windows.Shapes.Path { Data = gear, Stroke = Brushes.Black, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round } } } } };
            RenderElement(gearImg, 96, 96, Path.Combine(outDir, "rouage.png"), 2);
        }

        static bool Do(Action a) { a(); return true; }

        // ------------------------------------------------------------------ history: kept videos and GIFs

        static void TestHistoryMedia(string outDir)
        {
            Section("5b. Historique : vidéos et GIF gardés");
            Directory.CreateDirectory(Paths.RecordDir);
            string video = Path.Combine(Paths.RecordDir, "Vidéo_06-12-2026_15-00.mp4");
            File.Copy(Path.Combine(outDir, "12-test.mp4"), video, true);
            File.SetLastWriteTime(video, new DateTime(2026, 12, 6, 15, 0, 0));
            var history = new HistoryWindow();
            history.Reload();
            Pump(2500);
            var items = history.TestItems;
            var vid = items.FirstOrDefault(i => i.Kind == MediaKind.Video);
            var gif = items.FirstOrDefault(i => i.Kind == MediaKind.Gif);
            Check(items.Count(i => i.IsPhoto) == 2 && vid != null && gif != null, "l'historique montre les 2 captures, la vidéo et le GIF gardés (Vidéos\\Kadr)");
            Check(vid?.Thumb != null && vid.Badge.StartsWith("▶ 0:0") && vid.Meta.StartsWith("Vidéo · ") && vid.Meta.Contains("640 × 360"),
                  $"vidéo : sa première image, sa durée et sa taille (« {vid?.Badge} » ; « {vid?.Meta} »)");
            Check(gif?.Thumb != null && gif.Badge == "GIF · 0:01" && gif.Meta.StartsWith("GIF · 0:01 · "),
                  $"GIF : sa première image et sa durée lue sans le décoder en entier (« {gif?.Badge} » ; « {gif?.Meta} »)");
            history.TestSelect(vid);
            var b = history.TestButtons;
            Check(b.Copy == "Copier la vidéo" && !b.Text && !b.Pin, "vidéo choisie : « Copier la vidéo » (le fichier, à coller dans Discord ou un dossier), sans texte ni épingle");
            history.TestSelect(items.First(i => i.IsPhoto));
            Check(history.TestButtons.Copy == "Copier l'image" && history.TestButtons.Pin, "capture choisie : « Copier l'image » et « Épingler » comme avant");
            Check(history.TestAnnotateEnabled, "capture choisie : « Annoter » la rouvre dans l'écran de capture");
            history.TestSelect(vid);
            Check(!history.TestAnnotateEnabled, "vidéo choisie : pas d'« Annoter »");
            history.TestFilter(2);
            Check(history.TestShown.Count == 2 && history.TestShown.All(i => !i.IsPhoto) && history.TestCount.StartsWith("2 vidéos et GIF"),
                  "filtre « Vidéos et GIF » : « " + history.TestCount + " »");
            history.TestFilter(1);
            Check(history.TestShown.Count == 2 && history.TestShown.All(i => i.IsPhoto), "filtre « Captures » : les captures seules");
            history.TestFilter(0);
            history.TestSearch("gif");
            Pump(100);
            Check(history.TestShown.Count == 1 && history.TestShown[0] == gif, "recherche « gif » : le GIF");
            history.TestSearch("");
            Pump(100);
            Check(history.TestCount == "2 captures · 2 vidéos et GIF", "en-tête : « " + history.TestCount + " »");
            Check(HistoryWindow.FormatDuration(7400) == "0:07" && HistoryWindow.FormatDuration(84_000) == "1:24" && HistoryWindow.FormatDuration(3_725_000) == "1:02:05",
                  "durées : 0:07, 1:24, 1:02:05");
            RenderFrame(history, 1120, 720, Path.Combine(outDir, "5b-historique-videos.png"));
        }

        // ------------------------------------------------------------------ a capture of the history annotated again

        static void TestReopen(string outDir)
        {
            Section("5c. Rouvrir une capture pour l'annoter");
            // A capture of the history: 4 colored quarters, the bottom right one half transparent
            const int W = 600, H = 400;
            var px = new byte[W * H * 4];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int i = (y * W + x) * 4;
                    bool right = x >= W / 2, bottom = y >= H / 2;
                    var c = !right && !bottom ? Color.FromRgb(220, 40, 40) : right && !bottom ? Color.FromRgb(40, 200, 40) : !right ? Color.FromRgb(40, 60, 220) : Colors.Black;
                    px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = right && bottom ? (byte)128 : (byte)255;
                }
            var img = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, px, W * 4);
            img.Freeze();
            var cap = DemoDesktop();
            Check(ScreenCapture.Embed(cap, img, new Point(3000, 500)) && cap.Reopened == new Int32Rect(2560 + (1920 - W) / 2, (1080 - H) / 2, W, H),
                  "posée au centre de l'écran sous la souris (ici le 2e), à sa taille réelle");
            var at = cap.Reopened ?? default;
            Check(cap.GetPixel(at.X + 10, at.Y + 10) == Color.FromRgb(220, 40, 40) && cap.GetPixel(at.X + W - 10, at.Y + H - 10) == Color.FromRgb(127, 127, 127),
                  "pixels recopiés à l'identique ; les parties transparentes posées sur du blanc");
            var view = new OverlayView(cap, new AppSettings(), CaptureMode.Reopen);
            Check(view.Selection == new Rect(at.X, at.Y, W, H) && view.IsEditing, "l'écran de capture s'ouvre sur l'image, prêt à annoter");
            var arrow = new ShapeAnnotation(ToolKind.Arrow, Colors.Gold, 4, new Point(at.X + 350, at.Y + 300));
            arrow.Update(new Point(at.X + 470, at.Y + 240), false);
            view.AddAnnotation(arrow);
            view.AddAnnotation(new TextAnnotation(Colors.Gold, new Point(at.X + 330, at.Y + 310), "Annotée à nouveau", 22));
            Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "3c-capture-rouverte.png"), new Int32Rect(2560, 0, 1920, 1080));
            var result = view.Compose();
            var rpx = new byte[W * H * 4];
            new FormatConvertedBitmap(result, PixelFormats.Bgra32, null, 0).CopyPixels(rpx, W * 4, 0);
            Color At(int x, int y) { int i = (y * W + x) * 4; return Color.FromRgb(rpx[i + 2], rpx[i + 1], rpx[i]); }
            Check(result.PixelWidth == W && result.PixelHeight == H && At(10, 10) == Color.FromRgb(220, 40, 40) && At(W - 10, 10) == Color.FromRgb(40, 200, 40)
                  && At(410, 270).R > 200 && At(410, 270).B < 90, // a point on the gold arrow
                  "résultat : l'image d'origine à la même taille, avec ce qui a été ajouté");
            view.TestSetSelection(new Rect(0, 0, 4480, 1440));
            Check(view.Selection == new Rect(at.X, at.Y, W, H), "la zone ne déborde pas de l'image (on la recadre, on ne l'agrandit pas)");
            view.TestSetSelection(new Rect(at.X + 100, at.Y + 50, 300, 200));
            Check(view.Compose().PixelWidth == 300, "recadrer : une zone plus petite donne une image plus petite");
            OverlayAction? asked = null;
            view.ActionRequested += a => asked = a;
            view.HandleKey(Key.R, ModifierKeys.Control);
            Check(asked == null && view.FlashMessage != null, "vidéo, GIF, défilement : refusés (ils filmeraient l'écran réel, pas l'image)");
            view.HandleKey(Key.C, ModifierKeys.Control);
            Check(asked == OverlayAction.Copy, "Ctrl+C copie, comme après une capture");
            var big = BitmapSource.Create(3000, 1000, 96, 96, PixelFormats.Bgra32, null, new byte[3000 * 1000 * 4], 3000 * 4);
            Check(!ScreenCapture.Embed(DemoDesktop(), big, new Point(100, 100)), "trop grande pour tous les écrans (3000 × 1000) : refusée, rien n'est ouvert");
        }

        // ------------------------------------------------------------------ shortcuts and settings

        static void TestHotkeysAndSettings(string outDir)
        {
            Section("7. Raccourcis et réglages");
            var h = Hotkey.Parse("Shift+PrintScreen");
            Check(h.IsPrintScreen && h.Mods == System.Windows.Input.ModifierKeys.Shift && h.Display == "Maj+Impr. écran" && h.ToString() == "Shift+PrintScreen",
                  "Maj+Impr. écran : lu, affiché en français, réécrit à l'identique");
            var k = Hotkey.Parse("Ctrl+Alt+K");
            Check(k.Vk == 0x4B && k.NativeMods == (Native.MOD_CONTROL | Native.MOD_ALT) && Hotkey.Parse(k.ToString()).Equals(k), "Ctrl+Alt+K : codes Windows corrects");
            Check(Hotkey.Parse("").IsEmpty && Hotkey.Parse("").Display == "Aucun", "raccourci vide accepté (« Aucun »)");

            // Settings from a v0.1: completed with the new options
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
            if (Directory.Exists(r.Folder)) Directory.Delete(r.Folder, true); // leftover from a previous run
            var s = settings.Clone();
            s.KeepHistory = false;
            string summary = Wait(CaptureActions.RunRecipeAsync(r, export, new CaptureContext { Time = new DateTime(2026, 12, 7, 10, 0, 0) }, s, toast: true));
            var saved = Directory.Exists(r.Folder) ? Directory.GetFiles(r.Folder, "*.png") : new string[0];
            Check(saved.Length == 1 && Path.GetFileName(saved[0]) == "Photo_07-12-2026_10-00.png", "recette Embellir → Enregistrer : fichier daté dans le dossier choisi (" + summary + ")");
            if (Toast.LastCard != null) RenderElement(Toast.LastCard, 470, 120, Path.Combine(outDir, "15-notification.png"));
            Check(Recipe.Defaults().Select(x => x.Id).SequenceEqual(new[] { "copier", "masquer", "style-mac", "archiver" }), "4 recettes prêtes à l'emploi");

            // Recipe saved with a step that no longer exists (online sharing, removed): the step disappears
            File.WriteAllText(Paths.SettingsFile, "{ \"Recipes\": [ { \"Id\": \"x\", \"Name\": \"Ancienne\", \"Steps\": [ \"masquer\", \"partager\", \"copier\" ] } ], \"EnterRecipe\": \"x\" }");
            var cleaned = AppSettings.Load().FindRecipe("x");
            Check(cleaned != null && cleaned.Steps.SequenceEqual(new[] { RecipeSteps.Redact, RecipeSteps.Copy }), "une étape qui n'existe plus est retirée des recettes enregistrées");
            File.Delete(Paths.SettingsFile);
            Check(new AppSettings().RedactOnCopy, "masquage automatique avant la copie activé par défaut");
        }

        // ------------------------------------------------------------------ scrolling: stitching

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
                // scroll bar (12 px on the right) that moves with the page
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
            offsets.Add(page - body); // last frame: the end of the page (no shorter than the others)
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

            // The result in its window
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

        /// <summary>Long page: text lines, color blocks and repeated white bands.</summary>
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
                gif.AddFrame(GifFrame(W, H, N - 1), N * 66); // identical frame: not written again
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
            // Gradient with many colors: reduced palette, must stay close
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
                            bool mark = x < 96 && y < 64; // green marker at the top left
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

        internal static async Task<(TimeSpan, int, int, Color, Color, Color)> ProbeMp4(string path)
        {
            return await Task.Run(() =>
            {
                using var video = new VideoReader(path);
                var px = video.FrameAt(TimeSpan.FromMilliseconds(300));
                int w = video.Width, h = video.Height;
                Color At(int x, int y) { int i = (y * w + x) * 4; return Color.FromRgb(px[i + 2], px[i + 1], px[i]); }
                return (video.Duration, w, h, At(w - 8, h / 6), At(w - 8, h * 5 / 6), At(w / 30, h / 20));
            });
        }

        // ------------------------------------------------------------------ recording editor

        static void TestClips(CaptureResult cap, string outDir)
        {
            Section("11b. Montage : couper, copier sans enregistrer, supprimer ; cadre de la zone");
            try
            {
                // GIF: keep [0.5 s; 1.5 s[ of the test GIF (one frame every 66 ms)
                string gifSrc = Path.Combine(outDir, "11-test.gif");
                var gifClip = RecordedClip.FromFile(gifSrc, 15);
                Check(gifClip.Width == 320 && gifClip.Height == 200 && gifClip.Preview.Count == 24 && Math.Abs(gifClip.DurationMs - 2084) <= 20,
                      $"GIF relu image par image : {gifClip.Preview.Count} images, {gifClip.DurationMs} ms");
                string gifCut = Path.Combine(outDir, "11b-extrait.gif");
                GifReader.Trim(gifSrc, gifCut, 500, 1500);
                using (var r = new GifReader(gifCut))
                {
                    var frames = r.Frames().ToList();
                    var first = frames[0].Bgra;
                    var expect = GifFrame(320, 200, 7); // frame shown at 0.5 s
                    int diff = 0;
                    for (int i = 0; i < first.Length; i += 4) if (first[i] != expect[i] || first[i + 1] != expect[i + 1] || first[i + 2] != expect[i + 2]) diff++;
                    var last = frames[^1].Bgra;
                    var expectLast = GifFrame(320, 200, 22);
                    int diffLast = 0;
                    for (int i = 0; i < last.Length; i += 4) if (last[i] != expectLast[i] || last[i + 1] != expectLast[i + 1] || last[i + 2] != expectLast[i + 2]) diffLast++;
                    _report.AppendLine($"      extrait GIF : {frames.Count} images, {r.DurationMs} ms");
                    Check(frames.Count == 16 && Math.Abs(r.DurationMs - 1000) <= 20 && diff == 0 && diffLast == 0,
                          "GIF coupé : 1 s gardée, de l'image affichée à 0,5 s jusqu'à la dernière avant 1,5 s, pixels exacts");
                }

                // Video: keep [0.3 s; 1.1 s[ of the test MP4 (the white square moves 10 px per frame)
                string mp4Src = Path.Combine(outDir, "12-test.mp4");
                var videoClip = RecordedClip.FromFile(mp4Src, 30);
                Check(videoClip.Width == 640 && videoClip.Height == 360 && videoClip.Preview.Count >= 44, $"vidéo relue image par image : {videoClip.Preview.Count} images");
                string mp4Cut = Path.Combine(outDir, "12b-extrait.mp4");
                var sw = Stopwatch.StartNew();
                Wait(ClipActions.TrimVideoAsync(videoClip, 300, 1100, mp4Cut));
                using (var v = new VideoReader(mp4Cut))
                {
                    var f = v.FrameAt(TimeSpan.Zero);
                    Color At(int x, int y) { int i = (y * v.Width + x) * 4; return Color.FromRgb(f[i + 2], f[i + 1], f[i]); }
                    var inBlock = At(120, 170); var before = At(60, 170);
                    _report.AppendLine($"      extrait vidéo : {v.Duration.TotalSeconds:0.00} s en {sw.ElapsedMilliseconds} ms ; à 0 s, x=120 ≈ RVB({inBlock.R},{inBlock.G},{inBlock.B}), x=60 ≈ RVB({before.R},{before.G},{before.B})");
                    Check(v.Width == 640 && v.Height == 360 && Math.Abs(v.Duration.TotalSeconds - 0.8) < 0.07, "vidéo coupée : 0,8 s gardée, mêmes dimensions");
                    Check(inBlock.R > 200 && inBlock.G > 200 && inBlock.B > 200 && before.R > 150 && before.G < 110,
                          "la vidéo coupée commence bien à 0,3 s (le carré blanc est déjà à x = 90–150)");
                }

                // Saving an excerpt: stored in the videos folder, the temporary file disappears
                Directory.CreateDirectory(ClipActions.TempDir);
                string temp = Path.Combine(ClipActions.TempDir, "Kadr_essai.gif");
                File.Copy(gifSrc, temp, true);
                var toSave = RecordedClip.FromFile(temp, 15);
                string saved = Wait(ClipActions.SaveAsync(toSave, 500, 1500));
                Check(saved != null && File.Exists(saved) && Path.GetFullPath(Path.GetDirectoryName(saved)) == Path.GetFullPath(Paths.RecordDir) && !File.Exists(temp),
                      "Enregistrer : l'extrait arrive dans le dossier des vidéos, l'enregistrement temporaire est retiré");
                // Copy without saving: the excerpt is prepared outside the videos folder (the clipboard is not touched here)
                File.Copy(gifSrc, temp, true);
                var toCopy = RecordedClip.FromFile(temp, 15);
                string copyDest = ClipActions.Unique(ClipActions.TempDir, "Kadr_essai_extrait", ".gif");
                Wait(ClipActions.ExportAsync(toCopy, 0, 1000, copyDest, move: false));
                Check(File.Exists(copyDest) && File.Exists(temp) && !copyDest.StartsWith(Paths.RecordDir), "Copier : l'extrait reste hors du dossier des vidéos");
                // Delete: nothing is kept
                ClipActions.Delete(toCopy);
                Check(!File.Exists(temp), "Supprimer : l'enregistrement disparaît");

                // Preview: memory stays bounded even for a very long recording
                var collector = new PreviewCollector();
                collector.Size(1920, 1080);
                var big = new byte[1920 * 1080 * 4];
                for (int i = 0; i < 3000; i++) collector.Add(big, i * 16);
                var kept = collector.Result();
                long bytes = kept.Sum(k => (long)k.Image.PixelWidth * k.Image.PixelHeight * 4);
                Check(kept.Count >= 60 && bytes <= 170L << 20 && kept.Zip(kept.Skip(1), (a, b) => a.Time < b.Time).All(x => x),
                      $"aperçu d'un enregistrement de 48 s en 1080p : {kept.Count} images, {bytes >> 20} Mo");

                // Editor window
                var w = ClipWindow.TestCreate(gifClip);
                w.TestBar.SetRange(500, 1500);
                w.TestBar.Position = 900;
                Check(w.TestRangeText.Contains("1,0 s") && w.TestRangeText.Contains("2,1 s"), "montage : « " + w.TestRangeText + " »");
                RenderFrame(w, 900, 690, Path.Combine(outDir, "18-montage-gif.png"));
                w.TestDiscard();
                var wv = ClipWindow.TestCreate(videoClip);
                wv.TestBar.SetRange(300, 1100);
                wv.TestBar.Position = 600;
                RenderFrame(wv, 900, 690, Path.Combine(outDir, "18b-montage-video.png"));
                wv.TestDiscard();
                Check(File.Exists(Path.Combine(outDir, "18-montage-gif.png")), "écrans du montage enregistrés");

                // Area border turned off: no more line, the handles stay
                var with = new OverlayView(cap, new AppSettings { ShowSelectionBorder = true }, CaptureMode.Region);
                with.TestSetSelection(new Rect(150, 110, 1100, 640));
                var without = new OverlayView(cap, new AppSettings { ShowSelectionBorder = false }, CaptureMode.Region);
                without.TestSetSelection(new Rect(150, 110, 1100, 640));
                var a = RenderPixels(with, cap.Width, cap.Height);
                var b = RenderPixels(without, cap.Width, cap.Height);
                Color Px(byte[] p, int x, int y) { int i = (y * cap.Width + x) * 4; return Color.FromRgb(p[i + 2], p[i + 1], p[i]); }
                var lineWith = Px(a, 400, 110); var lineWithout = Px(b, 400, 110);
                var handle = Px(b, 150 + 550, 110); // handle in the middle of the top edge
                Check(lineWith != lineWithout && Math.Abs(handle.R - 255) + Math.Abs(handle.G - 255) + Math.Abs(handle.B - 255) < 60,
                      $"sans le trait : le bord n'est plus tracé (RVB {lineWith.R},{lineWith.G},{lineWith.B} → {lineWithout.R},{lineWithout.G},{lineWithout.B}), les poignées restent");
                Render(without, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "1b-zone-sans-trait.png"), new Int32Rect(100, 60, 1300, 760));

                // Lines following the mouse: can be turned off, the magnifier stays
                var lines = new OverlayView(cap, new AppSettings { ShowCrosshair = true }, CaptureMode.Region);
                lines.TestSetCursor(new Point(900, 560));
                var noLines = new OverlayView(cap, new AppSettings { ShowCrosshair = false }, CaptureMode.Region);
                noLines.TestSetCursor(new Point(900, 560));
                var c1 = RenderPixels(lines, cap.Width, cap.Height);
                var c2 = RenderPixels(noLines, cap.Width, cap.Height);
                // on the horizontal line (away from the mouse and the magnifier), then right next to it (background)
                var onH1 = Px(c1, 300, 560); var onH2 = Px(c2, 300, 560); var besideH = Px(c2, 300, 566);
                var onV1 = Px(c1, 900, 1300); var onV2 = Px(c2, 900, 1300); var besideV = Px(c2, 906, 1300);
                Check(onH1 != onH2 && onV1 != onV2 && onH2 == besideH && onV2 == besideV && lines.ShowMagnifier == noLines.ShowMagnifier,
                      $"sans les lignes de la souris : plus de trait horizontal ni vertical (RVB {onH1.R},{onH1.G},{onH1.B} → {onH2.R},{onH2.G},{onH2.B}), la loupe reste");
                Render(noLines, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "1c-sans-lignes.png"), new Int32Rect(300, 160, 1300, 760));
            }
            catch (Exception ex) { Check(false, "montage : " + ex); }
        }

        // ------------------------------------------------------------------ spotlight, bubble loupe, clicks and keys

        static Color PixelOf(BitmapSource img, int x, int y)
        {
            var c = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            var p = new byte[4];
            c.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0);
            return Color.FromRgb(p[2], p[1], p[0]);
        }

        static int Diff(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        static double Luma(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;

        static byte[] Region(CaptureResult cap, Int32Rect r)
        {
            var c = new FormatConvertedBitmap(new CroppedBitmap(cap.Image, r), PixelFormats.Bgra32, null, 0);
            var px = new byte[r.Width * r.Height * 4];
            c.CopyPixels(px, r.Width * 4, 0);
            return px;
        }

        static void TestHighlights(CaptureResult cap, string outDir)
        {
            Section("13. Projecteur, loupe-bulle, clics et touches");
            try
            {
                var s = new AppSettings();
                var sel = new Rect(150, 110, 1100, 640);
                var orange = (Color)ColorConverter.ConvertFromString("#FF5A1F");
                // Pixel of the export at capture position (x, y)
                Color At(BitmapSource img, double x, double y) => PixelOf(img, (int)(x - sel.X), (int)(y - sel.Y));

                // --- Projecteur
                var view = new OverlayView(cap, s, CaptureMode.Region);
                view.TestSetSelection(sel);
                var raw = view.Compose();
                var arrow = new ShapeAnnotation(ToolKind.Arrow, orange, 6, new Point(300, 640));
                arrow.Update(new Point(420, 560), false);
                view.AddAnnotation(arrow);
                view.TestDraw(ToolKind.Spotlight, new Point(840, 550), new Point(1210, 612));
                var spot = view.Annotations.OfType<SpotlightAnnotation>().SingleOrDefault();
                var lit = view.Compose();
                Check(spot != null && Diff(At(lit, 1000, 580), At(raw, 1000, 580)) == 0 && Luma(At(lit, 400, 300)) < Luma(At(raw, 400, 300)) * 0.6,
                      $"projecteur : la zone reste intacte, le reste s'assombrit (luminosité {Luma(At(raw, 400, 300)):0} → {Luma(At(lit, 400, 300)):0})");
                Check(Diff(At(lit, 360, 600), orange) < 40, "une flèche posée dans la partie sombre reste vive (le voile passe dessous)");
                Check(view.TestHit(new Point(1000, 580)) == null && view.TestHit(new Point(842, 580)) == spot,
                      "on dessine librement dans la zone éclairée ; son bord se saisit pour la déplacer");
                Render(view, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2f-projecteur.png"), new Int32Rect(90, 60, 1420, 760));
                view.TestDraw(ToolKind.Spotlight, new Point(170, 340), new Point(460, 400));
                var two = view.Compose();
                Check(view.Annotations.OfType<SpotlightAnnotation>().Count() == 2 && Diff(At(two, 1000, 580), At(raw, 1000, 580)) == 0
                      && Diff(At(two, 300, 370), At(raw, 300, 370)) == 0 && Luma(At(two, 700, 250)) < Luma(At(raw, 700, 250)) * 0.6,
                      "deux projecteurs éclairent leurs deux zones ensemble");
                view.Undo();
                Check(view.Annotations.OfType<SpotlightAnnotation>().Count() == 1, "Ctrl+Z retire le dernier projecteur");

                // --- Bubble loupe: the detail appears three times larger in the bubble
                var lv = new OverlayView(cap, s, CaptureMode.Region);
                lv.TestSetSelection(sel);
                var rawL = lv.Compose();
                var src = new Point(540, 657);   // the API key, in clear in the capture
                var ctr = new Point(900, 300);
                lv.TestDraw(ToolKind.Loupe, src, ctr);
                var loupe = lv.Annotations.OfType<LoupeAnnotation>().SingleOrDefault();
                var big = lv.Compose();
                var offsets = new[] { (0, 0), (-7, -3), (5, 2), (8, -6), (-4, 6), (2, -8) };
                int worst = offsets.Max(o => Diff(At(big, ctr.X + 3 * o.Item1 + 1, ctr.Y + 3 * o.Item2 + 1), At(rawL, src.X + o.Item1, src.Y + o.Item2)));
                Check(loupe != null && Math.Abs(loupe.Radius - 80) < 0.01 && worst <= 24, $"loupe-bulle : le détail apparaît agrandi trois fois dans la bulle (écart max {worst})");

                lv.AddAnnotation(new PixelateAnnotation(cap, new Rect(420, 638, 240, 38), 12));
                var masked = lv.Compose();
                int worstMasked = offsets.Max(o => Diff(At(masked, ctr.X + 3 * o.Item1 + 1, ctr.Y + 3 * o.Item2 + 1), At(masked, src.X + o.Item1, src.Y + o.Item2)));
                int changed = offsets.Count(o => Diff(At(masked, ctr.X + 3 * o.Item1 + 1, ctr.Y + 3 * o.Item2 + 1), At(big, ctr.X + 3 * o.Item1 + 1, ctr.Y + 3 * o.Item2 + 1)) > 30);
                Check(worstMasked <= 24 && changed >= 2, "un flou posé sur le détail apparaît aussi dans la bulle : rien de masqué ne réapparaît en grand");

                var c0 = loupe.Center; var s0 = loupe.Source;
                bool bubbleMoved = lv.TestDrag(c0, new Vector(60, 40)) && loupe.Center == c0 + new Vector(60, 40) && loupe.Source == s0;
                bool sourceMoved = lv.TestDrag(s0, new Vector(-30, 0)) && loupe.Source == s0 + new Vector(-30, 0) && loupe.Center == c0 + new Vector(60, 40);
                lv.Undo();
                Check(bubbleMoved && sourceMoved && loupe.Source == s0, "glisser la bulle la déplace seule, glisser le petit cercle change le détail, Ctrl+Z le remet");
                bool lineMoves = lv.TestDrag(s0 + (loupe.Center - s0) * 0.5, new Vector(0, 20)) && loupe.Source == s0 + new Vector(0, 20);
                lv.Undo();
                Check(lineMoves && loupe.Source == s0, "glisser le trait déplace tout l'ensemble");

                var lv2 = new OverlayView(cap, s, CaptureMode.Region);
                lv2.TestSetSelection(sel);
                lv2.TestDraw(ToolKind.Loupe, new Point(1210, 150), new Point(1210, 150));
                var auto = lv2.Annotations.OfType<LoupeAnnotation>().SingleOrDefault();
                Check(auto != null && sel.Contains(new Rect(auto.Center.X - auto.Radius, auto.Center.Y - auto.Radius, 2 * auto.Radius, 2 * auto.Radius)),
                      "un simple clic pose la bulle à côté du détail, sans sortir de la zone");

                // Preview: the loupe on "TVA 20 %", bubble in the empty part left of the totals
                var demo = new OverlayView(cap, s, CaptureMode.Region);
                demo.TestSetSelection(sel);
                demo.AddAnnotation(new LoupeAnnotation(orange, 3, cap, demo.Annotations, new Point(895, 545), new Point(560, 520), 110));
                Render(demo, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2g-loupe.png"), new Int32Rect(90, 60, 1420, 760));

                // Preview of both together: the lit total, its amount magnified in the dark part
                var duo = new OverlayView(cap, s, CaptureMode.Region);
                duo.TestSetSelection(sel);
                duo.AddAnnotation(new PixelateAnnotation(cap, new Rect(420, 638, 240, 38), 12));
                duo.AddAnnotation(new PixelateAnnotation(cap, new Rect(178, 698, 616, 30), 12));
                duo.AddAnnotation(new SpotlightAnnotation(cap.Bounds, new Rect(842, 548, 372, 64), 6));
                duo.AddAnnotation(new LoupeAnnotation(orange, 3, cap, duo.Annotations, new Point(1097, 580), new Point(640, 420), 130));
                Render(duo, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "2h-projecteur-loupe.png"), new Int32Rect(90, 60, 1420, 760));

                // --- Clicks and keys in recordings
                string J(string[] k) => k == null ? "—" : string.Join("+", k);
                Check(InputOverlay.Describe(0x41, false, false, false, false, false) == null && InputOverlay.Describe(0x41, false, false, true, false, false) == null
                      && InputOverlay.Describe(0x30, false, false, false, false, true) == null && InputOverlay.Describe(0x08, false, false, false, false, false) == null
                      && InputOverlay.Describe(0x20, false, false, false, false, false) == null,
                      "lettres, Maj + lettre, AltGr + touche, Espace et Retour arrière seuls ne s'affichent jamais (mots de passe)");
                Check(J(InputOverlay.Describe(0x43, true, false, false, false, false)) == "Ctrl+C" && J(InputOverlay.Describe(0x53, true, false, true, false, false)) == "Ctrl+Maj+S"
                      && J(InputOverlay.Describe(0x0D, false, false, false, false, false)) == "Entrée" && J(InputOverlay.Describe(0x09, false, true, false, false, false)) == "Alt+Tab"
                      && J(InputOverlay.Describe(0x74, false, false, false, false, false)) == "F5",
                      "raccourcis et touches spéciales reconnus (Ctrl+C, Ctrl+Maj+S, Entrée, Alt+Tab, F5)");

                var zone = new Int32Rect((int)sel.X, (int)sel.Y, (int)sel.Width, 500);
                var frame = Region(cap, zone);
                var basePx = (byte[])frame.Clone();
                var ov = new InputOverlay(zone, true, true, Dispatcher.CurrentDispatcher);
                var click = new Point(zone.X + 760, zone.Y + 470);
                ov.OnButton(click, true, false);
                ov.OnButton(click, false, false);
                ov.ShowKeys(new[] { "Ctrl", "C" });
                Pump(150);
                ov.Draw(frame, zone.Width, zone.Height);
                int Count(byte[] p, int cx, int cy, int r, Func<Color, bool> f)
                {
                    int n = 0;
                    for (int y = Math.Max(0, cy - r); y < Math.Min(zone.Height, cy + r); y++)
                        for (int x = Math.Max(0, cx - r); x < Math.Min(zone.Width, cx + r); x++)
                        {
                            int i = (y * zone.Width + x) * 4;
                            if (f(Color.FromRgb(p[i + 2], p[i + 1], p[i]))) n++;
                        }
                    return n;
                }
                bool Yellow(Color c) => c.R > 200 && c.G > 140 && c.B < 110;
                bool Dark(Color c) => c.R < 90 && c.G < 90 && c.B < 90;
                int ring = Count(frame, 760, 470, 40, Yellow) - Count(basePx, 760, 470, 40, Yellow);
                int badge = Count(frame, zone.Width / 2, zone.Height - 60, 120, Dark) - Count(basePx, zone.Width / 2, zone.Height - 60, 120, Dark);
                Check(ring > 40 && badge > 1500, $"un clic dessine un cercle jaune ({ring} px), Ctrl+C s'affiche en touches en bas de l'image ({badge} px)");
                SavePng(frame, zone.Width, zone.Height, Path.Combine(outDir, "19-clics-touches.png"));

                var frame2 = Region(cap, zone);
                var base2 = (byte[])frame2.Clone();
                var held = new Point(zone.X + 300, zone.Y + 300);
                ov.OnMove(held);
                ov.OnButton(held, true, true);
                Thread.Sleep(600); // the click ring is over, the button stays down
                ov.Draw(frame2, zone.Width, zone.Height);
                bool Red(Color c) => c.R > 200 && c.G < 140 && c.B < 120;
                int dot = Count(frame2, 300, 300, 16, Red) - Count(base2, 300, 300, 16, Red);
                Check(dot > 100, $"clic droit maintenu : un point rouge reste sous la souris ({dot} px)");

                var hooks = new InputOverlay(zone, true, true, Dispatcher.CurrentDispatcher);
                bool hooked = hooks.Start() && hooks.Hooked;
                InputOverlay.PokeForTest();
                var seen = hooks.Seen;
                for (int i = 0; i < 40 && (seen.Mouse == 0 || seen.Keys == 0); i++) { Thread.Sleep(25); seen = hooks.Seen; }
                hooks.Dispose();
                Check(hooked && seen.Mouse > 0 && seen.Keys > 0,
                      $"crochets souris et clavier posés pendant l'enregistrement : Windows leur livre les événements ({seen.Mouse} souris, {seen.Keys} clavier), sans rien bloquer");
            }
            catch (Exception ex) { Check(false, "projecteur, loupe, clics : " + ex); }
        }

        static void SavePng(byte[] bgra, int w, int h, string path)
        {
            var img = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bgra, w * 4);
            Save(img, path);
        }

        // ------------------------------------------------------------------ shortcuts and file names

        static void TestShortcutsAndNames(CaptureResult cap, string outDir)
        {
            Section("14. Raccourcis, icône et noms des fichiers");
            var app = Application.Current as App;
            var previous = app?.Settings;
            try
            {
                // Shift held, despite the fake Shift events many keyboards send around Print Screen
                Check(KeyboardHook.TestShift(false, (true, false), (false, true))
                      && !KeyboardHook.TestShift(true, (true, true))
                      && KeyboardHook.TestShift(true, (true, false))
                      && !KeyboardHook.TestShift(false, (true, false), (false, false)),
                      "Maj+Impr. écran : Maj reconnue même si le clavier envoie un faux relâchement (ou un faux appui) de Maj");
                var all = HotkeyIds.All.Select(a => Hotkey.Parse(a.Default)).ToArray();
                const ModifierKeys CA = ModifierKeys.Control | ModifierKeys.Alt;
                Check(HotkeyManager.Decide(0x53, CA, all, true, true) == HotkeyManager.HookDecision.Binding
                      && HotkeyManager.Decide(0x50, CA, all, true, true) == HotkeyManager.HookDecision.Binding
                      && HotkeyManager.Decide(0x53, ModifierKeys.Control, all, true, true) == HotkeyManager.HookDecision.PassThrough
                      && HotkeyManager.Decide(0x53, ModifierKeys.None, all, true, true) == HotkeyManager.HookDecision.PassThrough,
                      "Ctrl+Alt+S, Ctrl+Alt+P… passent par le crochet de Kadr, avant les autres applis ; Ctrl+S et S restent libres");

                // Capture screen keys
                var s = new AppSettings();
                var v = new OverlayView(cap, s, CaptureMode.Region);
                v.TestSetSelection(new Rect(150, 110, 1100, 640));
                v.TestSetCursor(new Point(900, 560));
                var actions = new List<OverlayAction>();
                v.ActionRequested += a => actions.Add(a);
                OverlayAction? Act(Key k, ModifierKeys m) { actions.Clear(); v.HandleKey(k, m); return actions.Count == 1 ? actions[0] : null; }
                const ModifierKeys C = ModifierKeys.Control;
                var table = new (Key Key, ModifierKeys Mods, OverlayAction Action, string Name)[]
                {
                    (Key.Enter, ModifierKeys.None, OverlayAction.Enter, "Entrée"), (Key.C, C, OverlayAction.Copy, "Ctrl+C"),
                    (Key.S, C, OverlayAction.Save, "Ctrl+S"), (Key.P, C, OverlayAction.Pin, "Ctrl+P"), (Key.T, C, OverlayAction.Ocr, "Ctrl+T"),
                    (Key.D, C, OverlayAction.Scroll, "Ctrl+D"), (Key.R, C, OverlayAction.Video, "Ctrl+R"), (Key.G, C, OverlayAction.Gif, "Ctrl+G"),
                    (Key.OemComma, C, OverlayAction.Settings, "Ctrl+,"), (Key.D1, ModifierKeys.None, OverlayAction.Recipe, "1"),
                };
                var badActions = table.Where(t => Act(t.Key, t.Mods) != t.Action).Select(t => t.Name).ToList();
                Check(badActions.Count == 0, "écran de capture : Entrée, Ctrl+C, Ctrl+S, Ctrl+P, Ctrl+T, Ctrl+D, Ctrl+R, Ctrl+G, Ctrl+, et 1 à 9 lancent la bonne action"
                                             + (badActions.Count > 0 ? " (en défaut : " + string.Join(", ", badActions) + ")" : ""));
                var tools = new (Key Key, ToolKind Tool)[]
                {
                    (Key.V, ToolKind.None), (Key.P, ToolKind.Pen), (Key.L, ToolKind.Line), (Key.A, ToolKind.Arrow), (Key.F, ToolKind.Arrow),
                    (Key.R, ToolKind.Rectangle), (Key.E, ToolKind.Ellipse), (Key.H, ToolKind.Highlighter), (Key.T, ToolKind.Text), (Key.N, ToolKind.Step),
                    (Key.S, ToolKind.Spotlight), (Key.G, ToolKind.Loupe), (Key.B, ToolKind.Pixelate), (Key.I, ToolKind.Picker),
                };
                var badTools = new List<string>();
                foreach (var (k, t) in tools)
                {
                    v.SetTool(t == ToolKind.Pen ? ToolKind.Line : ToolKind.Pen);
                    v.HandleKey(k, ModifierKeys.None);
                    if (v.Tool != t) badTools.Add(k.ToString());
                }
                v.SetTool(ToolKind.None);
                Check(badTools.Count == 0, "outils au clavier : V P L A F R E H T N S G B I" + (badTools.Count > 0 ? " (en défaut : " + string.Join(", ", badTools) + ")" : ""));

                var arrow = new ShapeAnnotation(ToolKind.Arrow, Colors.Red, 4, new Point(400, 300));
                arrow.Update(new Point(600, 400), false);
                v.AddAnnotation(arrow);
                v.HandleKey(Key.Z, C); bool undo = v.Annotations.Count == 0;
                v.HandleKey(Key.Y, C); bool redo = v.Annotations.Count == 1;
                v.HandleKey(Key.Z, C | ModifierKeys.Shift); bool redoAgain = v.Annotations.Count == 1;
                v.TestMoveAnnotation(arrow, new Vector(0, 0));
                v.HandleKey(Key.Delete, ModifierKeys.None); bool del = v.Annotations.Count == 0;
                var before = v.Selection.Value;
                v.HandleKey(Key.Right, ModifierKeys.None); bool nudge = v.Selection.Value.X == before.X + 1;
                v.HandleKey(Key.Left, ModifierKeys.Shift); bool nudge10 = v.Selection.Value.X == before.X - 9;
                Check(undo && redo && redoAgain && del && nudge && nudge10, "Ctrl+Z, Ctrl+Y, Suppr, flèches (Maj : 10 pixels)");
                var fresh = new OverlayView(cap, s, CaptureMode.Region);
                fresh.TestSetSelection(new Rect(150, 110, 1100, 640));
                fresh.TestSetCursor(new Point(900, 560));
                fresh.HandleKey(Key.A, C);
                Check(fresh.Selection == new Rect(0, 0, 2560, 1440), "Ctrl+A : tout l'écran sous la souris");
                actions.Clear();
                Check(Act(Key.Escape, ModifierKeys.None) == OverlayAction.Cancel, "Échap ferme l'écran de capture");
                var auto = new OverlayView(cap, s, CaptureMode.Region);
                bool autoBefore = s.AutoDetectWindows;
                auto.HandleKey(Key.W, ModifierKeys.None);
                Check(s.AutoDetectWindows != autoBefore, "W (avant de tracer) : sélection automatique des fenêtres");
                s.AutoDetectWindows = autoBefore;
                v.HandleKey(Key.M, ModifierKeys.None);
                bool redacting = v.Redacting;
                for (int i = 0; i < 300 && v.Redacting; i++) Pump(20);
                Check(redacting, "M : masquage des infos sensibles lancé");

                // Full screen (Shift+Print Screen): the whole area, toolbars visible on the screen
                foreach (var (cursor, mon, file) in new[] { (new Point(900, 560), new Rect(0, 0, 2560, 1440), "1d-ecran-entier.png"),
                                                            (new Point(3500, 500), new Rect(2560, 0, 1920, 1080), "1e-ecran-entier-ecran2.png") })
                {
                    var full = new OverlayView(cap, s, CaptureMode.FullScreen);
                    full.TestSetCursor(cursor);
                    full.TestSetSelection(mon);
                    Render(full, cap.Width, cap.Height, 1.0, Path.Combine(outDir, file), new Int32Rect((int)mon.X, (int)mon.Y, (int)mon.Width, (int)mon.Height));
                    var tb = full.TestBarRect(true); var ab = full.TestBarRect(false);
                    Check(mon.Contains(tb) && mon.Contains(ab) && tb.Width > 10 && ab.Width > 10,
                          $"écran entier ({mon.Width}×{mon.Height}) : barres d'outils et d'actions visibles dans l'écran");
                }
                var bigFull = new OverlayView(cap, s, CaptureMode.FullScreen);
                Check(bigFull.Selection is Rect fr && (fr == new Rect(0, 0, 2560, 1440) || fr == new Rect(2560, 0, 1920, 1080)), "mode écran entier : l'écran sous la souris est choisi d'emblée");

                // File names
                var t0 = new DateTime(2026, 12, 19, 14, 32, 5);
                var ns = new AppSettings();
                Check(FileNames.For(ns, MediaKind.Photo, t0) == "Photo_19-12-2026_14-32" && FileNames.For(ns, MediaKind.Video, t0) == "Vidéo_19-12-2026_14-32"
                      && FileNames.For(ns, MediaKind.Gif, t0) == "GIF_19-12-2026_14-32",
                      "noms par défaut : Photo_19-12-2026_14-32.png, Vidéo_19-12-2026_14-32.mp4, GIF_19-12-2026_14-32.gif");
                string letters = FileNames.Make(FileNames.Presets[3].Template, "Photo", t0);
                Check(letters == "Photo du samedi 19 décembre 2026 à 14h32", "modèle en toutes lettres : « " + letters + " »");
                string sorted = FileNames.Make(FileNames.Presets[2].Template, "GIF", t0);
                Check(sorted == "GIF_2026-12-19_14-32", "modèle « année d'abord » : " + sorted);
                Check(FileNames.Make("{type}_{jour}/{mois}:{année}?", "", t0) == "19-12-2026" && FileNames.Make("CON", "", t0) == "CON_"
                      && FileNames.Make("   ", "Photo", t0) == "Photo_19-12-2026_14-32" && FileNames.Make("{TYPE} {Jour}", "Photo", t0) == "Photo 19"
                      && FileNames.Unknown("{type}_{truc}").SequenceEqual(new[] { "truc" }) && FileNames.Unknown("{annee}").Length == 0,
                      "noms toujours valides : caractères interdits remplacés, nom réservé, modèle vide, type vide, majuscules, élément inconnu signalé");

                var dir = Path.Combine(outDir, "noms");
                if (Directory.Exists(dir)) Directory.Delete(dir, true); // a previous run would leave "(2)" files
                Directory.CreateDirectory(dir);
                var img = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgr32, null, new byte[64], 16);
                app?.TestSetSettings(ns);
                string first = ImageActions.SaveToFolder(img, dir, t0);
                string second = ImageActions.SaveToFolder(img, dir, t0.AddSeconds(20));
                Check(Path.GetFileName(first) == "Photo_19-12-2026_14-32.png" && Path.GetFileName(second) == "Photo_19-12-2026_14-32 (2).png"
                      && File.GetLastWriteTime(first) == t0,
                      "capture enregistrée : Photo_19-12-2026_14-32.png, puis « (2) » dans la même minute ; le fichier porte l'heure de la capture");
                var custom = new AppSettings { FileNameTemplate = "Kadr {type} {année}{mois}{jour}-{heure}{minute}{seconde}", NamePhoto = "capture" };
                app?.TestSetSettings(custom);
                string mine = ImageActions.SaveToFolder(img, dir, t0);
                Check(Path.GetFileName(mine) == "Kadr capture 20261219-143205.png", "modèle et mot personnels : " + Path.GetFileName(mine));

                // Screens: lights and shortcut test, file names, icon menu
                app.TestSetSettings(new AppSettings());
                app.TestHotkeyActive = id => true;
                app.TestHotkeyShared = id => false;
                var keys = new SettingsWindow(app, "raccourcis");
                keys.TestHotkeyTest(true);
                keys.TestReceive(HotkeyIds.FullScreen, Hotkey.Parse("Shift+PrintScreen"));
                RenderFrame(keys, 900, 760, Path.Combine(outDir, "9d-raccourcis-voyants.png"));
                keys.Close();
                var names = new SettingsWindow(app, "general");
                names.TestScrollToEnd();
                RenderFrame(names, 900, 640, Path.Combine(outDir, "8b-noms-des-fichiers.png"));
                app.TestHotkeyActive = null;
                app.TestHotkeyShared = null;
                Check(File.Exists(Path.Combine(outDir, "9d-raccourcis-voyants.png")) && File.Exists(Path.Combine(outDir, "8b-noms-des-fichiers.png")),
                      "écrans des voyants, de l'essai des raccourcis et des noms des fichiers enregistrés");
            }
            catch (Exception ex) { Check(false, "raccourcis et noms : " + ex); }
            finally
            {
                if (app != null) { app.TestHotkeyActive = null; app.TestHotkeyShared = null; if (previous != null) app.TestSetSettings(previous); }
            }
        }

        // ------------------------------------------------------------------ updates

        static string ReleaseJson(string tag, string sha, bool prerelease = false)
        {
            string body = "## Installer\n\nTéléchargez **Kadr-Setup.exe** ci-dessous.\n\n## Nouveautés\n\n"
                        + "- **Projecteur** (touche S) : tout s'assombrit sauf la zone tracée.\n"
                        + "- **Loupe-bulle** : un détail agrandi ; voir [le guide](https://example.com).\n"
                        + "- Les flous restent sous les dessins.\n\n![image](https://github.com/x.png)\n\n## Vérification\n\n```\n" + sha + "\n```\n";
            var o = new
            {
                tag_name = tag,
                name = "Kadr " + tag.TrimStart('v'),
                draft = false,
                prerelease,
                html_url = "https://github.com/Osmivmdev/kadr/releases/tag/" + tag,
                body,
                assets = new[]
                {
                    new { name = "Kadr-Setup-" + tag.TrimStart('v') + ".exe", size = 2041153, digest = "sha256:" + sha,
                          browser_download_url = "https://github.com/Osmivmdev/kadr/releases/download/" + tag + "/Kadr-Setup-" + tag.TrimStart('v') + ".exe" }
                }
            };
            return System.Text.Json.JsonSerializer.Serialize(o);
        }

        static void TestUpdates(string outDir)
        {
            Section("15. Mises à jour");
            try
            {
                const string sha = "f97ddcf0412971bd28592502acbb665fa36a2ac9846e9bb76a4df0df3fed7001";
                var next = Updater.Parse(ReleaseJson("v9.8.7", sha));
                Check(next != null && next.Version == new Version(9, 8, 7) && next.Version > Updater.Current && next.Sha256 == sha
                      && next.AssetName == "Kadr-Setup-9.8.7.exe" && Updater.IsTrustedAsset(next.AssetUrl),
                      $"réponse de GitHub lue : version 9.8.7 plus récente que {Updater.Current.ToString(3)}, installateur et empreinte trouvés");
                var english = Updater.Notes("## Install\n\nRun it.\n\n## What's new\n\n- **Spotlight**: dims the rest.\n- `Ctrl+A` works.\n\n## Verification\n\n- not a note\n");
                Check(next.Notes.Count == 3 && next.Notes[0] == "Projecteur (touche S) : tout s'assombrit sauf la zone tracée."
                      && next.Notes[1] == "Loupe-bulle : un détail agrandi ; voir le guide."
                      && english.Count == 2 && english[0] == "Spotlight: dims the rest." && english[1] == "Ctrl+A works.",
                      "nouveautés reprises des notes de la version (« Nouveautés » ou « What's new »), sans la mise en forme");
                var same = Updater.Parse(ReleaseJson("v" + Updater.Current.ToString(3), sha));
                Check(same != null && !(same.Version > Updater.Current) && Updater.Parse(ReleaseJson("v9.9.9", sha, prerelease: true)) == null,
                      "la même version n'est pas proposée ; une préversion non plus");
                Check(!Updater.IsTrustedAsset("http://github.com/Osmivmdev/kadr/releases/download/v1/Kadr-Setup-1.exe")
                      && !Updater.IsTrustedAsset("https://evil.example/Osmivmdev/kadr/releases/download/v1/Kadr-Setup-1.exe")
                      && !Updater.IsTrustedAsset("https://github.com/autre/kadr/releases/download/v1/Kadr-Setup-1.exe")
                      && !Updater.IsTrustedAsset("https://github.com/Osmivmdev/kadr-releases/releases/download/v1/Kadr-Setup-1.exe"),
                      "seul un installateur des versions de Kadr sur GitHub (https) peut être téléchargé");

                // Verified download, served locally
                var payload = new byte[300_000];
                new Random(7).NextBytes(payload);
                string good = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)).ToLowerInvariant();
                int port = 18000 + new Random().Next(2000);
                using var http = new HttpListener();
                http.Prefixes.Add($"http://localhost:{port}/");
                http.Start();
                _ = Task.Run(async () =>
                {
                    while (http.IsListening)
                    {
                        try
                        {
                            var ctx = await http.GetContextAsync();
                            ctx.Response.ContentLength64 = payload.Length;
                            await ctx.Response.OutputStream.WriteAsync(payload);
                            ctx.Response.Close();
                        }
                        catch { break; }
                    }
                });
                Updater.TestAllowUrl = u => u.StartsWith($"http://localhost:{port}/");
                var rel = new ReleaseInfo { Version = new Version(9, 8, 7), AssetName = "Kadr-Setup-9.8.7.exe", AssetUrl = $"http://localhost:{port}/Kadr-Setup-9.8.7.exe", Sha256 = good, Size = payload.Length };
                double last = 0;
                string file = Wait(Updater.DownloadAsync(rel, new SyncProgress(f => last = f), CancellationToken.None));
                bool okFile = File.Exists(file) && Updater.Sha256Of(file) == good && last > 0.99;
                rel.Sha256 = new string('0', 64);
                bool refused = false;
                try { Wait(Updater.DownloadAsync(rel, null, CancellationToken.None)); } catch (Exception ex) { refused = ex.GetBaseException() is InvalidOperationException; }
                bool cleaned = !File.Exists(file + ".part");
                Updater.TestAllowUrl = null;
                http.Stop();
                Check(okFile && refused && cleaned, "installateur téléchargé puis vérifié (SHA-256) ; une empreinte fausse le fait supprimer sans le lancer");
                try { File.Delete(file); } catch { }

                // The window
                var w = UpdateWindow.TestCreate(next, new AppSettings());
                RenderFrame(w, 560, 470, Path.Combine(outDir, "21-mise-a-jour.png"));
                w.Close();
                Check(File.Exists(Path.Combine(outDir, "21-mise-a-jour.png")), "fenêtre « Nouvelle version de Kadr » enregistrée");
            }
            catch (Exception ex) { Check(false, "mises à jour : " + ex); Updater.TestAllowUrl = null; }
        }

        /// <summary>Progress&lt;T&gt; without going through the UI thread (the self-test waits for the result on it).</summary>
        sealed class SyncProgress : IProgress<double>
        {
            readonly Action<double> _a;
            public SyncProgress(Action<double> a) => _a = a;
            public void Report(double v) => _a(v);
        }

        static byte[] RenderPixels(FrameworkElement el, int w, int h)
        {
            el.Measure(new Size(w, h));
            el.Arrange(new Rect(0, 0, w, h));
            el.UpdateLayout();
            if (el is OverlayView ov) { ov.SetScale(1.0); el.UpdateLayout(); }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(el);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            return px;
        }

        // ------------------------------------------------------------------ themes and screens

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

            // Screens in dark mode, Kadr blue
            Theme.Apply(new AppSettings { ThemeMode = "dark", Accent = "kadr" });
            var s = new AppSettings();
            var screens = new List<(string File, Func<FrameworkElement> Build, double W, double H)>();
            SettingsShots(s, outDir, "sombre");
            RenderElement(new TrayMenu(app).Card, 450, 520, Path.Combine(outDir, "14-menu.png"));

            // Overlay and settings in light mode, orange accent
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


        // ------------------------------------------------------------------ demo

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
            SensitiveBoxes.Clear();
            const int W = 4480, H = 1440;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x1C, 0x2B, 0x45), Color.FromRgb(0x4A, 0x2D, 0x5E), 25), null, new Rect(0, 0, 2560, 1440));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(150, 0xFF, 0x8A, 0x3D)), null, new Point(2100, 1100), 520, 300);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 0x30, 0xB0, 0xC7)), null, new Point(500, 1250), 600, 260);
                dc.DrawRectangle(Brush("#22303F"), null, new Rect(2560, 0, 1920, 1080));
                dc.DrawRectangle(Brushes.Black, null, new Rect(2560, 1080, 1920, 360));

                // "Browser" window with an invoice
                var win = new Rect(120, 80, 1400, 900);
                dc.DrawRoundedRectangle(Brushes.White, null, win, 10, 10);
                dc.DrawRectangle(Brush("#E9ECF1"), null, new Rect(120, 80, 1400, 44));
                Txt(dc, "Facture F-2026-0412 — Atelier Morel", 13, "#333A45", 140, 93);
                dc.DrawRoundedRectangle(Brush("#F2F4F7"), null, new Rect(140, 134, 1360, 32), 16, 16);
                Txt(dc, "app.exemple.fr/factures/F-2026-0412", 13, "#5B6270", 160, 141);
                Txt(dc, "Facture F-2026-0412", 30, "#0F1115", 180, 145 + 0, true);
                Txt(dc, "Atelier Morel · 12 rue des Tanneurs, 69002 Lyon", 17, "#3A404B", 180, 235);
                TxtValue(dc, "", "compta@exemple.fr", " · émise le 2 décembre 2026", 17, "#3A404B", 180, 262, "e-mail");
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
                TxtValue(dc, "", "kd_live_4f9a7c21e8b3d6", "", 17, "#0F1115", 430, 646, "clé d'API");
                TxtValue(dc, "Réglé par carte ", "4539 1488 0343 6467", " · IBAN FR76 3000 6000 0112 3456 7890 189", 17, "#3A404B", 180, 700, "carte");
                TxtValue(dc, "Réglé par carte 4539 1488 0343 6467 · IBAN ", "FR76 3000 6000 0112 3456 7890 189", "", 17, "#3A404B", 180, 700, "IBAN", draw: false);

                // Messages window
                var chat = new Rect(1600, 160, 700, 600);
                dc.DrawRoundedRectangle(Brushes.White, null, chat, 10, 10);
                Txt(dc, "Messages · Équipe compta", 18, "#0F1115", 1625, 180, true);
                dc.DrawRoundedRectangle(Brush("#F2F4F7"), null, new Rect(1625, 240, 420, 44), 12, 12);
                Txt(dc, "Tu peux m'envoyer la facture Morel ?", 16, "#0F1115", 1640, 251);
                dc.DrawRoundedRectangle(Brush("#E6EEFF"), null, new Rect(1960, 300, 315, 44), 12, 12);
                Txt(dc, "Je te fais une capture, 2 s", 16, "#0F1115", 1975, 311);
                var bubbles = new[]
                {
                    ("Mon mail : ", "jean.dupont@exemple.fr", "", "e-mail du message"),
                    ("Appelle-moi au ", "+33 6 12 34 56 78", " ce soir", "téléphone +33"),
                    ("Tél. : ", "01 45 67 89 10", "", "téléphone fixe"),
                    ("Mot de passe wifi : ", "Hunter2025!", "", "mot de passe"),
                    ("N° de sécu : ", "1 85 05 78 006 084 91", "", "n° de sécu"),
                    ("Serveur : ", "192.168.1.42", "", "adresse IP"),
                };
                for (int i = 0; i < bubbles.Length; i++)
                {
                    var (pre, val, post, name) = bubbles[i];
                    double by = 380 + i * 58;
                    dc.DrawRoundedRectangle(Brush("#F2F4F7"), null, new Rect(1625, by - 11, 480, 44), 12, 12);
                    TxtValue(dc, pre, val, post, 16, "#0F1115", 1640, by, name);
                }

                // Window on the 2nd monitor
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(3000, 200, 1100, 700), 10, 10);
                Txt(dc, "Tableau des dépenses T4", 24, "#0F1115", 3030, 230, true);

                // Taskbar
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

        /// <summary>Draws "before + value + after" and records the exact box of the value (ink included).</summary>
        static void TxtValue(DrawingContext dc, string before, string value, string afterText, double size, string hex, double x, double y, string name, bool draw = true)
        {
            var tf = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            FormattedText Ft(string t) => new FormattedText(t, CultureInfo.GetCultureInfo("fr-FR"), FlowDirection.LeftToRight, tf, size, Brush(hex), 1.0);
            if (draw) dc.DrawText(Ft(before + value + afterText), new Point(x, y));
            double left = before.Length == 0 ? 0 : Ft(before).WidthIncludingTrailingWhitespace;
            var geo = Ft(value).BuildGeometry(new Point(x + left, y));
            SensitiveBoxes.Add((name, geo.Bounds));
        }

        static void Txt(DrawingContext dc, string s, double size, string hex, double x, double y, bool bold = false)
        {
            var ft = new FormattedText(s, CultureInfo.GetCultureInfo("fr-FR"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                size, Brush(hex), 1.0);
            dc.DrawText(ft, new Point(x, y));
        }

        // ------------------------------------------------------------------ off-screen rendering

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

        /// <summary>A "Mac-style" window as on screen (frame, traffic lights), at 1.5×.</summary>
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
