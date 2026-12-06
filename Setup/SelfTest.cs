using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace KadrSetup
{
    /// <summary>
    /// Autotest de l'installateur, dans un bac à sable : dossiers de test et clé de registre
    /// HKCU\Software\KadrSetupSelfTest. Ne touche ni au Kadr installé, ni aux réglages Windows,
    /// ni au Kadr en cours d'exécution.
    /// </summary>
    static class SelfTest
    {
        public static int Run(string dir)
        {
            var report = new StringBuilder();
            int failures = 0;
            void Check(bool ok, string what)
            {
                report.AppendLine((ok ? "OK      " : "ÉCHEC   ") + what);
                if (!ok) failures++;
            }

            report.AppendLine($"Autotest de l'installateur Kadr {Engine.Version} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            report.AppendLine();
            string sandbox = Path.Combine(dir, "bac-a-sable");
            try
            {
                Directory.CreateDirectory(dir);
                if (Directory.Exists(sandbox)) Directory.Delete(sandbox, true);
                Directory.CreateDirectory(sandbox);
                Registry.CurrentUser.DeleteSubKeyTree(Target.SandboxKey, false);
                var t = Target.Sandbox(sandbox);

                var payload = Payload.Find(App.ExePath);
                Check(payload != null, payload == null ? "Paquet de Kadr introuvable dans l'installateur"
                    : $"Paquet de Kadr dans l'installateur : {payload.FileCount} fichiers, {Engine.FormatSize(payload.UncompressedSize)} une fois installé, {Engine.FormatSize(payload.Length)} compressé");
                if (payload == null) return Finish(dir, report, failures);

                // Réglage Windows de départ : Impr. écran ouvre l'Outil Capture (valeur 1)
                using (var kb = t.UserRoot.CreateSubKey(Engine.KeyboardSubKey))
                    kb.SetValue(Engine.PrintScreenValue, 1, RegistryValueKind.DWord);

                // ---------------------------------------------------------- 1. Première installation
                report.AppendLine().AppendLine("1. Première installation");
                string app = Path.Combine(sandbox, "Programmes", "Kadr");
                var o = new InstallOptions { Dir = app, MakeDefault = true, StartWithWindows = true, DesktopShortcut = true };
                var clock = Stopwatch.StartNew();
                double lastFraction = 0;
                bool monotonic = true;
                var result = Engine.Install(o, t, payload, p =>
                {
                    if (p.Fraction >= 0 && p.Fraction + 1e-9 < lastFraction) monotonic = false;
                    if (p.Fraction >= 0) lastFraction = p.Fraction;
                }, App.ExePath, ChildMode.Never);
                report.AppendLine($"        durée : {clock.ElapsedMilliseconds} ms");
                Check(monotonic && Math.Abs(lastFraction - 1) < 1e-9, "Progression continue jusqu'à 100 %");

                string exe = Path.Combine(app, Engine.ExeName);
                Check(File.Exists(exe), "Kadr.exe installé");
                var manifest = Engine.ReadManifest(app);
                Check(manifest.Count == payload.FileCount + 1, $"Liste des fichiers installés : {manifest.Count} (paquet {payload.FileCount} + désinstalleur)");
                Check(manifest.All(f => File.Exists(Path.Combine(app, f))), "Tous les fichiers listés sont présents");
                long size = manifest.Sum(f => new FileInfo(Path.Combine(app, f)).Length);
                var uninstaller = new FileInfo(Path.Combine(app, Engine.UninstallerName));
                Check(uninstaller.Exists && uninstaller.Length == payload.StubLength && Payload.Find(uninstaller.FullName) == null,
                      $"Désinstalleur sans le paquet : {uninstaller.Length / 1024} Ko");
                Check(Native.ReadShortcutTarget(Path.Combine(t.UserPrograms, Engine.ShortcutName))?.Equals(exe, StringComparison.OrdinalIgnoreCase) == true,
                      "Raccourci du menu Démarrer vers Kadr.exe");
                Check(Native.ReadShortcutTarget(Path.Combine(t.Desktop, Engine.ShortcutName))?.Equals(exe, StringComparison.OrdinalIgnoreCase) == true,
                      "Raccourci du Bureau vers Kadr.exe");
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey))
                {
                    int estimatedKb = k?.GetValue("EstimatedSize") as int? ?? 0;
                    Check(k != null
                          && (k.GetValue("DisplayName") as string) == "Kadr"
                          && (k.GetValue("InstallLocation") as string) == app
                          && (k.GetValue("DisplayVersion") as string) == Engine.Version
                          && (k.GetValue("UninstallString") as string)?.Contains(Engine.UninstallerName) == true
                          && Math.Abs(estimatedKb - size / 1024) <= 2048,
                          $"Entrée dans Paramètres > Applications (nom, version, dossier, désinstallation, taille {estimatedKb / 1024} Mo)");
                }
                using (var run = t.UserRoot.OpenSubKey(Engine.RunSubKey))
                    Check((run?.GetValue(Engine.RunValue) as string) == Engine.Quote(exe), "Lancement au démarrage de Windows");
                using (var kb = t.UserRoot.OpenSubKey(Engine.KeyboardSubKey))
                    Check((kb?.GetValue(Engine.PrintScreenValue) as int?) == 0 && result.PrintScreenChanged, "Impr. écran retirée à l'Outil Capture de Windows");
                Check(Engine.FindExisting(t)?.Dir == app, "L'installation est retrouvée pour une mise à jour");

                // ---------------------------------------------------------- 2. Kadr installé démarre
                report.AppendLine().AppendLine("2. Kadr installé (version autonome, sans .NET à installer)");
                string kadrTest = Path.Combine(dir, "autotest-kadr-installe");
                clock.Restart();
                using (var p = Process.Start(new ProcessStartInfo(exe, "--selftest " + Engine.Quote(kadrTest)) { UseShellExecute = false }))
                {
                    bool exited = p.WaitForExit(180000);
                    if (!exited) { try { p.Kill(); } catch { } }
                    Check(exited && p.ExitCode == 0, $"Kadr.exe installé réussit son propre autotest ({clock.Elapsed.TotalSeconds:0.0} s)");
                }

                // ---------------------------------------------------------- 3. Mise à jour
                report.AppendLine().AppendLine("3. Mise à jour par-dessus");
                string stale = Path.Combine(app, "ancienne-version.dll");
                File.WriteAllText(stale, "fichier d'une version précédente");
                File.AppendAllText(Path.Combine(app, Engine.ManifestName), "ancienne-version.dll\r\n");
                var choices = Engine.ReadChoices(t, Engine.FindExisting(t));
                Check(choices.MakeDefault && choices.StartWithWindows && choices.DesktopShortcut, "Les choix précédents sont proposés par défaut");
                o.DesktopShortcut = false;
                Engine.Install(o, t, payload, null, App.ExePath, ChildMode.Never);
                Check(!File.Exists(stale), "Fichier de l'ancienne version retiré");
                Check(File.Exists(exe) && Engine.ReadManifest(app).Count == payload.FileCount + 1, "Nouvelle version complète");
                Check(!File.Exists(Path.Combine(t.Desktop, Engine.ShortcutName)), "Raccourci du Bureau retiré (case décochée)");

                // ---------------------------------------------------------- 4. Désinstallation
                report.AppendLine().AppendLine("4. Désinstallation (réglages gardés)");
                Directory.CreateDirectory(t.RoamingData);
                File.WriteAllText(Path.Combine(t.RoamingData, "settings.json"), "{}");
                var un = Engine.Uninstall(app, false, false, t, null, App.ExePath, ChildMode.Never);
                Check(!Directory.Exists(app), "Dossier de Kadr supprimé");
                Check(!File.Exists(Path.Combine(t.UserPrograms, Engine.ShortcutName)), "Raccourci du menu Démarrer supprimé");
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey)) Check(k == null, "Entrée retirée de Paramètres > Applications");
                using (var run = t.UserRoot.OpenSubKey(Engine.RunSubKey)) Check(run?.GetValue(Engine.RunValue) == null, "Lancement au démarrage retiré");
                using (var kb = t.UserRoot.OpenSubKey(Engine.KeyboardSubKey))
                    Check((kb?.GetValue(Engine.PrintScreenValue) as int?) == 1 && un.PrintScreenRestored, "Réglage Windows d'Impr. écran remis comme avant");
                using (var s = t.UserRoot.OpenSubKey(Engine.SetupSubKey)) Check(s == null, "Mémoire de l'installation effacée");
                Check(File.Exists(Path.Combine(t.RoamingData, "settings.json")), "Réglages de l'utilisateur gardés");

                // ---------------------------------------------------------- 5. Processus séparés
                report.AppendLine().AppendLine("5. Étapes dans un processus séparé (le chemin des droits administrateur) et vrai désinstalleur");
                string app2 = Path.Combine(sandbox, "Programmes 2", "Kadr");
                Engine.Install(new InstallOptions { Dir = app2, MakeDefault = false, StartWithWindows = false }, t, payload, null, App.ExePath, ChildMode.PlainForTest);
                Check(File.Exists(Path.Combine(app2, Engine.ExeName)) && Engine.FindExisting(t)?.Dir == app2, "Installation par un processus séparé (chemin avec espace)");
                using (var run = t.UserRoot.OpenSubKey(Engine.RunSubKey)) Check(run?.GetValue(Engine.RunValue) == null, "Sans lancement au démarrage (décoché)");
                string uninstallExe = Path.Combine(app2, Engine.UninstallerName);
                string tempDir = Path.GetTempPath();
                var tempCopiesBefore = Directory.GetFiles(tempDir, "Kadr-Desinstallation-*.exe");
                clock.Restart();
                using (var p = Process.Start(new ProcessStartInfo(uninstallExe, "--uninstall --quiet --remove-data --sandbox " + Engine.Quote(sandbox)) { UseShellExecute = false }))
                {
                    bool exited = p.WaitForExit(30000);
                    // Le désinstalleur passe la main à sa copie dans %TEMP% : on attend qu'elle ait fini.
                    bool copyDone = true;
                    foreach (var copy in Process.GetProcesses())
                    {
                        using (copy)
                        {
                            bool isCopy;
                            try { isCopy = copy.ProcessName.StartsWith("Kadr-Desinstallation-", StringComparison.OrdinalIgnoreCase); }
                            catch { isCopy = false; }
                            if (isCopy && !copy.WaitForExit(60000)) copyDone = false;
                        }
                    }
                    Check(exited && p.ExitCode == 0 && copyDone, $"uninstall.exe --quiet passe la main à sa copie dans %TEMP%, qui termine ({clock.Elapsed.TotalSeconds:0.0} s)");
                }
                var leftovers = Directory.GetFiles(tempDir, "Kadr-Desinstallation-*.exe").Except(tempCopiesBefore).ToList();
                for (int i = 0; i < 40 && leftovers.Any(File.Exists); i++) Thread.Sleep(250); // elle s'efface ~2 s après sa fermeture
                Check(!leftovers.Any(File.Exists), "La copie temporaire du désinstalleur s'efface ensuite");
                Check(!Directory.Exists(app2), "Dossier supprimé par le vrai désinstalleur");
                Check(!Directory.Exists(t.RoamingData), "Réglages supprimés (option cochée)");
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey)) Check(k == null, "Entrée retirée de Paramètres > Applications");

                // ---------------------------------------------------------- 6. Dossier partagé
                report.AppendLine().AppendLine("6. Installation dans un dossier qui contient déjà des fichiers");
                string shared = Path.Combine(sandbox, "Outils");
                Directory.CreateDirectory(Path.Combine(shared, "mes-scripts"));
                File.WriteAllText(Path.Combine(shared, "mes-notes.txt"), "à garder");
                Engine.Install(new InstallOptions { Dir = shared, MakeDefault = false, StartWithWindows = false }, t, payload, null, App.ExePath, ChildMode.Never);
                Engine.Uninstall(shared, false, false, t, null, App.ExePath, ChildMode.PlainForTest);
                Check(File.Exists(Path.Combine(shared, "mes-notes.txt")) && Directory.Exists(Path.Combine(shared, "mes-scripts"))
                      && !File.Exists(Path.Combine(shared, Engine.ExeName)) && Directory.GetFileSystemEntries(shared).Length == 2,
                      "Seuls les fichiers de Kadr sont retirés, le reste est intact");

                // ---------------------------------------------------------- 7. Règles sur le dossier
                report.AppendLine().AppendLine("7. Contrôle du dossier choisi");
                long need = payload.UncompressedSize;
                Check(Engine.ValidateDir(@"C:\", need, out _) != null, "Refuse la racine d'un disque");
                Check(Engine.ValidateDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Kadr"), need, out _) != null, "Refuse le dossier Windows");
                Check(Engine.ValidateDir(@"Outils\Kadr", need, out _) != null, "Refuse un chemin relatif");
                Check(Engine.ValidateDir(@"\\serveur\partage\Kadr", need, out _) != null, "Refuse un dossier réseau");
                Check(Engine.ValidateDir(@"C:\Outils\Ka|dr", need, out _) != null, "Refuse les caractères interdits");
                Check(Engine.ValidateDir(@"C:\" + new string('d', 200) + @"\Kadr", need, out _, payload.LongestPath) != null, "Refuse un chemin trop long pour Windows");
                Check(Engine.ValidateDir(Engine.DefaultDir, need, out _, payload.LongestPath) == null, "Accepte le dossier proposé : " + Engine.DefaultDir);
                Check(!Engine.NeedsAdmin(Engine.DefaultDir), "Le dossier proposé ne demande pas de droits administrateur");
                if (!Native.IsElevated)
                {
                    string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kadr");
                    Check(Engine.NeedsAdmin(pf) && Engine.IsMachineWide(pf), "Program Files demande les droits administrateur (installation pour tous)");
                }

                // ---------------------------------------------------------- 8. Écrans
                report.AppendLine().AppendLine("8. Écrans de l'assistant (rendus hors écran)");
                int shots = RenderScreens(dir, t, payload);
                Check(shots == 7, $"{shots} écrans enregistrés + planche apercu-installateur.png");
            }
            catch (Exception ex)
            {
                report.AppendLine("ERREUR : " + ex);
                failures++;
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(Target.SandboxKey, false); } catch { }
                try { Directory.Delete(sandbox, true); } catch { }
            }
            return Finish(dir, report, failures);
        }

        static int Finish(string dir, StringBuilder report, int failures)
        {
            report.AppendLine();
            report.AppendLine(failures == 0 ? "Résultat : tout est OK" : $"Résultat : {failures} échec(s)");
            File.WriteAllText(Path.Combine(dir, "rapport.txt"), report.ToString(), new UTF8Encoding(true));
            return failures == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ Captures des écrans

        static int RenderScreens(string dir, Target t, Payload payload)
        {
            const double W = 760, H = 540, Scale = 2;
            var shots = new System.Collections.Generic.List<BitmapSource>();
            int count = 0;
            void Save(MainWindow w, string name, bool keep = true)
            {
                var img = Render(w.PreviewRoot, W, H, Scale);
                using (var fs = File.Create(Path.Combine(dir, name)))
                {
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(img));
                    enc.Save(fs);
                }
                if (keep) shots.Add(img);
                count++;
            }

            var install = new MainWindow(SetupMode.Install, t, payload);
            Save(install, "ecran-1-bienvenue.png");
            install.ShowPage(SetupPage.Location);
            Save(install, "ecran-2-emplacement.png");
            install.ShowPage(SetupPage.Options);
            Save(install, "ecran-3-options.png");
            install.PreviewProgress(0.62, "Copie de PresentationFramework.dll");
            Save(install, "ecran-4-installation.png");
            install.PreviewDone(true);
            Save(install, "ecran-5-termine.png");

            var protectedDir = new MainWindow(SetupMode.Install, t, payload);
            protectedDir.DirBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kadr");
            protectedDir.ShowPage(SetupPage.Location);
            protectedDir.ValidateDir();
            Save(protectedDir, "ecran-2b-dossier-protege.png", keep: false);

            var uninstall = new MainWindow(SetupMode.Uninstall, t, null, Engine.DefaultDir, false);
            Save(uninstall, "ecran-6-desinstallation.png");

            // Planche : 2 colonnes x 3 lignes, à taille réelle
            const double gap = 28;
            int cols = 2, rows = 3;
            double sheetW = cols * W + (cols + 1) * gap, sheetH = rows * H + (rows + 1) * gap;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x10)), null, new Rect(0, 0, sheetW, sheetH));
                for (int i = 0; i < shots.Count; i++)
                {
                    double x = gap + (i % cols) * (W + gap), y = gap + (i / cols) * (H + gap);
                    dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromRgb(0x2E, 0x34, 0x40)), 2), new Rect(x - 1, y - 1, W + 2, H + 2), 9, 9);
                    dc.PushClip(new RectangleGeometry(new Rect(x, y, W, H), 8, 8));
                    dc.DrawImage(shots[i], new Rect(x, y, W, H));
                    dc.Pop();
                }
            }
            var sheet = new RenderTargetBitmap((int)(sheetW * 1.5), (int)(sheetH * 1.5), 144, 144, PixelFormats.Pbgra32);
            sheet.Render(dv);
            using (var fs = File.Create(Path.Combine(dir, "apercu-installateur.png")))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(sheet));
                enc.Save(fs);
            }
            return count;
        }

        static BitmapSource Render(FrameworkElement root, double w, double h, double scale)
        {
            root.Measure(new Size(w, h));
            root.Arrange(new Rect(0, 0, w, h));
            root.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)(w * scale), (int)(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(root);
            rtb.Freeze();
            return rtb;
        }
    }
}
