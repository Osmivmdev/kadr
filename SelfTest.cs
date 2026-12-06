using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Autotest : Kadr.exe --selftest [dossier]
    /// Mesure la vraie capture (sans l'enregistrer), puis rend l'overlay, l'export, l'OCR et l'historique
    /// sur un bureau de démonstration synthétique, pour ne jamais enregistrer le vrai écran.
    /// </summary>
    public static class SelfTest
    {
        public static int Run(string outDir)
        {
            var report = new StringBuilder();
            int failures = 0;
            void Check(bool ok, string what) { report.AppendLine((ok ? "OK    " : "ÉCHEC ") + what); if (!ok) failures++; }

            try
            {
                Directory.CreateDirectory(outDir);
                Paths.Override = outDir;
                if (Directory.Exists(Paths.HistoryDir)) Directory.Delete(Paths.HistoryDir, true);

                // 1. Vraie capture : uniquement chronométrée, l'image est jetée.
                var sw = Stopwatch.StartNew();
                CaptureResult real = null;
                foreach (bool blt in new[] { true, false })
                {
                    for (int i = 0; i < 3; i++)
                    {
                        sw.Restart();
                        real = ScreenCapture.Capture(blt);
                        report.AppendLine($"Capture réelle {(blt ? "avec" : "sans")} CAPTUREBLT : {sw.ElapsedMilliseconds} ms (inventaire {real.EnumMs} ms, pixels {real.BlitMs} ms)");
                    }
                }
                report.AppendLine($"Bureau : {real.Width}×{real.Height}, origine {real.OriginX},{real.OriginY}, {real.Monitors.Count} écran(s), {real.Windows.Count} fenêtre(s)");
                Check(real.Width > 0 && real.Height > 0 && real.Pixels.Length == real.Width * real.Height * 4, "capture GDI du bureau virtuel");
                sw.Restart();
                var warm = new OverlayView(real, new AppSettings(), CaptureMode.Region);
                Render(warm, real.Width, real.Height, 1.0, null);
                report.AppendLine($"Overlay construit et rendu hors écran : {sw.ElapsedMilliseconds} ms (premier passage, JIT compris)");
                sw.Restart();
                var warm2 = new OverlayView(real, new AppSettings(), CaptureMode.Region);
                Render(warm2, real.Width, real.Height, 1.0, null);
                report.AppendLine($"Overlay construit et rendu hors écran : {sw.ElapsedMilliseconds} ms (deuxième passage)");
                real = null; warm = null; warm2 = null;

                // 2. Bureau synthétique sur deux écrans (2560×1440 + 1920×1080).
                var cap = DemoDesktop();
                var settings = new AppSettings();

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
                report.AppendLine($"Export {export.PixelWidth}×{export.PixelHeight} : {sw.ElapsedMilliseconds} ms");
                Check(export.PixelWidth == 1100 && export.PixelHeight == 640, "l'export a la taille de la zone");
                Save(export, Path.Combine(outDir, "3-export.png"));

                // 3. OCR local sur l'export.
                sw.Restart();
                string text = Task.Run(() => Ocr.RecognizeAsync(export)).GetAwaiter().GetResult();
                report.AppendLine($"OCR : {sw.ElapsedMilliseconds} ms");
                File.WriteAllText(Path.Combine(outDir, "4-ocr.txt"), text ?? "(aucune langue OCR installée)");
                Check(text != null && text.Contains("Facture", StringComparison.OrdinalIgnoreCase), "l'OCR lit « Facture » dans la capture");
                Check(text != null && !text.Contains("kd_live", StringComparison.OrdinalIgnoreCase), "la clé d'API floutée n'est plus lisible");

                // 4. Historique : enregistrement, OCR en arrière-plan, recherche.
                ImageActions.SaveToHistoryAsync(export, new DateTime(2026, 12, 6, 14, 32, 5)).GetAwaiter().GetResult();
                var plain = new OverlayView(cap, settings, CaptureMode.Region);
                plain.TestSetSelection(new Rect(1600, 160, 700, 600));
                ImageActions.SaveToHistoryAsync(plain.Compose(), new DateTime(2026, 12, 5, 9, 41, 0)).GetAwaiter().GetResult();
                var history = new HistoryWindow();
                history.Reload();
                Pump(1500);
                history.TestSearch("facture");
                var content = (FrameworkElement)history.Content;
                history.Content = null;
                Pump(200);
                Render(content, 1120, 760, 1.0, Path.Combine(outDir, "5-historique.png"));
                Check(Directory.GetFiles(Paths.HistoryDir).Length == 2, "2 captures rangées dans l'historique");
                Check(File.Exists(Path.Combine(Paths.OcrDir, "Kadr_2026-12-06_14-32-05.txt")), "le texte de la capture est indexé pour la recherche");

                // 5. Zone au bord droit du 2e écran : les barres doivent rester visibles.
                var edge = new OverlayView(cap, settings, CaptureMode.Region);
                edge.TestSetSelection(new Rect(3900, 500, 560, 400));
                Render(edge, cap.Width, cap.Height, 1.0, Path.Combine(outDir, "6-bord-ecran2.png"), new Int32Rect(2560, 0, 1920, 1080));

                // 6. Écran à 125 % : même rendu en pixels physiques.
                var scaled = new OverlayView(cap, settings, CaptureMode.Region);
                scaled.SetScale(1.25);
                scaled.TestSetSelection(new Rect(150, 110, 1100, 640));
                AddDemoAnnotations(scaled, cap);
                Render(scaled, cap.Width / 1.25, cap.Height / 1.25, 1.25, Path.Combine(outDir, "7-echelle-125.png"), new Int32Rect(0, 0, 2560, 1440));
            }
            catch (Exception ex)
            {
                report.AppendLine("ERREUR : " + ex);
                failures++;
            }

            report.AppendLine(failures == 0 ? "Résultat : tout est OK" : $"Résultat : {failures} échec(s)");
            File.WriteAllText(Path.Combine(outDir, "rapport.txt"), report.ToString());
            return failures == 0 ? 0 : 1;
        }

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

        // ------------------------------------------------------------------ bureau de démonstration

        static CaptureResult DemoDesktop()
        {
            const int W = 4480, H = 1440;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brush("#1C2633"), null, new Rect(0, 0, 2560, 1440));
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
