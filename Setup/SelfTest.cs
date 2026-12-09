using System;
using System.Collections.Generic;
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
    /// ni au Kadr en cours d'exécution, ni aux autres applis installées.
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
                SetupTheme.Apply("auto", "kadr");

                var payload = Payload.Find(App.ExePath);
                Check(payload != null, payload == null ? "Paquet de Kadr introuvable dans l'installateur"
                    : $"Paquet de Kadr dans l'installateur : {payload.FileCount} fichiers, {Engine.FormatSize(payload.UncompressedSize)} une fois installé, {Engine.FormatSize(payload.Length)} compressé");
                if (payload == null) return Finish(dir, report, failures);

                // Réglage Windows de départ : Impr. écran ouvre l'Outil Capture (valeur 1)
                using (var kb = t.UserRoot.CreateSubKey(Engine.KeyboardSubKey))
                    kb.SetValue(Engine.PrintScreenValue, 1, RegistryValueKind.DWord);

                // ---------------------------------------------------------- 1. Première installation
                report.AppendLine().AppendLine("1. Première installation");
                Check(Engine.FindExisting(t) == null, "Aucune installation trouvée au départ");
                string app = Path.Combine(sandbox, "Programmes", "Kadr");
                var o = new InstallOptions { Dir = app, MakeDefault = true, StartWithWindows = true, DesktopShortcut = true, ThemeMode = "light", Accent = "#F7821B" };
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
                    Check((run?.GetValue(Engine.RunValue) as string) == Engine.Quote(exe) + " --background", "Lancement au démarrage de Windows (en arrière-plan)");
                using (var kb = t.UserRoot.OpenSubKey(Engine.KeyboardSubKey))
                    Check((kb?.GetValue(Engine.PrintScreenValue) as int?) == 0 && result.PrintScreenChanged, "Impr. écran retirée à l'Outil Capture de Windows");
                string stamp1;
                using (var s = t.UserRoot.OpenSubKey(Engine.SetupSubKey))
                {
                    stamp1 = s?.GetValue("ChoicesStamp") as string;
                    Check((s?.GetValue("Theme") as string) == "light" && (s?.GetValue("Accent") as string) == "#F7821B"
                          && (s?.GetValue("ForcePrintScreen") as int?) == 1 && !string.IsNullOrEmpty(stamp1),
                          "Choix de l'assistant transmis à Kadr (thème clair, accent orange, Impr. écran prioritaire)");
                }
                var found = Engine.FindExisting(t);
                Check(found?.Dir == app && found.Version == Engine.Version, "L'installation est retrouvée (dossier et version)");

                // ---------------------------------------------------------- 2. Kadr installé démarre
                report.AppendLine().AppendLine("2. Kadr installé (il s'appuie sur le .NET 10 de Microsoft)");
                string kadrTest = Path.Combine(dir, "autotest-kadr-installe");
                clock.Restart();
                using (var p = Process.Start(new ProcessStartInfo(exe, "--selftest " + Engine.Quote(kadrTest)) { UseShellExecute = false }))
                {
                    bool exited = p.WaitForExit(240000);
                    if (!exited) { try { p.Kill(); } catch { } }
                    Check(exited && p.ExitCode == 0, $"Kadr.exe installé réussit son propre autotest ({clock.Elapsed.TotalSeconds:0.0} s)");
                }

                // ---------------------------------------------------------- 3. Mise à jour (jamais une seconde installation)
                report.AppendLine().AppendLine("3. Mise à jour d'une version plus ancienne, au même endroit");
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey, true)) k.SetValue("DisplayVersion", "0.1.0");
                var older = Engine.FindExisting(t);
                Check(older?.Version == "0.1.0" && Engine.CompareVersions(older.Version, Engine.Version) < 0, "Kadr 0.1.0 détecté comme plus ancien que " + Engine.Version);
                string stale = Path.Combine(app, "ancienne-version.dll");
                File.WriteAllText(stale, "fichier d'une version précédente");
                File.AppendAllText(Path.Combine(app, Engine.ManifestName), "ancienne-version.dll\r\n");
                var choices = Engine.ReadChoices(t, older);
                Check(choices.MakeDefault && choices.StartWithWindows && choices.DesktopShortcut, "Les choix précédents sont repris");
                // Mise à jour express : même dossier, Kadr garde ses réglages
                Engine.Install(new InstallOptions { Dir = older.Dir, MakeDefault = true, StartWithWindows = true, DesktopShortcut = false, WriteChoices = false },
                               t, payload, null, App.ExePath, ChildMode.Never);
                Check(!File.Exists(stale), "Fichier de l'ancienne version retiré");
                Check(File.Exists(exe) && Engine.ReadManifest(app).Count == payload.FileCount + 1, "Nouvelle version complète, au même endroit");
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey))
                    Check((k?.GetValue("DisplayVersion") as string) == Engine.Version, "Paramètres > Applications affiche la nouvelle version");
                using (var parent = t.UserRoot.OpenSubKey(Engine.UninstallParent))
                using (var machine = t.MachineRoot.OpenSubKey(Engine.UninstallSubKey))
                    Check(parent.GetSubKeyNames().Count(n => n.StartsWith("Kadr", StringComparison.OrdinalIgnoreCase)) == 1 && machine == null,
                          "Une seule entrée Kadr : pas de seconde installation");
                using (var s = t.UserRoot.OpenSubKey(Engine.SetupSubKey))
                    Check((s?.GetValue("ChoicesStamp") as string) == stamp1, "Mise à jour express : l'apparence choisie dans Kadr n'est pas écrasée");
                Check(!File.Exists(Path.Combine(t.Desktop, Engine.ShortcutName)), "Raccourci du Bureau retiré (case décochée)");

                // Entrée de Paramètres > Applications effacée, et une autre entrée orpheline (dossier supprimé à la main) :
                // l'installation est quand même retrouvée grâce au dossier noté par l'installateur.
                t.UserRoot.DeleteSubKeyTree(Engine.UninstallSubKey, false);
                using (var k = t.MachineRoot.CreateSubKey(Engine.UninstallSubKey)) k.SetValue("InstallLocation", Path.Combine(sandbox, "dossier-disparu"));
                var recovered = Engine.FindExisting(t);
                Check(recovered?.Dir == app && !recovered.AllUsers,
                      "Entrée orpheline ignorée, et installation retrouvée sans son entrée : ce sera une mise à jour, pas un doublon");
                t.MachineRoot.DeleteSubKeyTree(Engine.UninstallSubKey, false);
                Engine.Install(new InstallOptions { Dir = recovered.Dir, MakeDefault = true, StartWithWindows = true, WriteChoices = false }, t, payload, null, App.ExePath, ChildMode.Never);
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey)) Check(k != null, "… et son entrée dans Paramètres > Applications est recréée");

                // ---------------------------------------------------------- 4. Désinstallation
                report.AppendLine().AppendLine("4. Désinstallation (réglages gardés)");
                Directory.CreateDirectory(t.RoamingData);
                File.WriteAllText(Path.Combine(t.RoamingData, "settings.json"), "{ \"ThemeMode\": \"dark\", \"Accent\": \"#30B455\" }");
                var read = Engine.ReadChoices(t, Engine.FindExisting(t));
                Check(read.ThemeMode == "dark" && read.Accent == "#30B455", "L'apparence actuelle de Kadr est proposée par défaut");
                var un = Engine.Uninstall(app, false, false, t, null, App.ExePath, ChildMode.Never);
                Check(!Directory.Exists(app), "Dossier de Kadr supprimé");
                Check(!File.Exists(Path.Combine(t.UserPrograms, Engine.ShortcutName)), "Raccourci du menu Démarrer supprimé");
                using (var k = t.UserRoot.OpenSubKey(Engine.UninstallSubKey)) Check(k == null, "Entrée retirée de Paramètres > Applications");
                using (var run = t.UserRoot.OpenSubKey(Engine.RunSubKey)) Check(run?.GetValue(Engine.RunValue) == null, "Lancement au démarrage retiré");
                using (var kb = t.UserRoot.OpenSubKey(Engine.KeyboardSubKey))
                    Check((kb?.GetValue(Engine.PrintScreenValue) as int?) == 1 && un.PrintScreenRestored, "Réglage Windows d'Impr. écran remis comme avant");
                using (var s = t.UserRoot.OpenSubKey(Engine.SetupSubKey)) Check(s == null, "Mémoire de l'installation effacée");
                Check(File.Exists(Path.Combine(t.RoamingData, "settings.json")), "Réglages de l'utilisateur gardés");
                Check(Engine.FindExisting(t) == null, "Plus aucune installation trouvée");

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
                for (int i = 0; i < 40 && leftovers.Any(File.Exists); i++) Thread.Sleep(250);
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

                // ---------------------------------------------------------- 7. Autres applis de capture
                report.AppendLine().AppendLine("7. Autres applis de capture (fausses entrées dans le bac à sable)");
                AddFakeApp(t.UserRoot, Engine.UninstallParent, "ShareX_is1", "ShareX", "16.1.0", "ShareX Team",
                           $"\"{Environment.GetFolderPath(Environment.SpecialFolder.System)}\\reg.exe\" delete \"HKCU\\{Target.SandboxKey}\\HKCU\\{Engine.UninstallParent}\\ShareX_is1\" /f");
                AddFakeApp(t.MachineRoot, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", "Lightshot-5.5.0.7_is1", "Lightshot 5.5.0.7", "5.5.0.7", "Skillbrains",
                           "MsiExec.exe /I{6C2B6E55-0000-4000-8000-000000000000}");
                AddFakeApp(t.MachineRoot, Engine.UninstallParent, "Notepad++", "Notepad++ (64-bit x64)", "8.6", "Notepad++ Team", "notepad-uninstall.exe");
                AddFakeApp(t.UserRoot, Engine.UninstallParent, "GreenshotComposant", "Greenshot (composant)", "1.2", "Greenshot", "x.exe", systemComponent: true);
                var competitors = Engine.FindCompetitors(t);
                Check(competitors.Select(c => c.Name).SequenceEqual(new[] { "Lightshot", "ShareX" }),
                      "ShareX et Lightshot trouvés (pour l'utilisateur et pour tous, 32 et 64 bits) ; les autres applis et composants système ignorés : "
                      + string.Join(", ", competitors.Select(c => c.DisplayName)));
                var (msiExe, msiArgs) = Engine.SplitCommand("MsiExec.exe /I{6C2B6E55-0000-4000-8000-000000000000}");
                var (quotedExe, quotedArgs) = Engine.SplitCommand("\"C:\\Program Files\\ShareX\\unins000.exe\" /SILENT");
                Check(msiExe == "MsiExec.exe" && msiArgs.StartsWith("/I{") && quotedExe == @"C:\Program Files\ShareX\unins000.exe" && quotedArgs == "/SILENT",
                      "Commandes de désinstallation découpées (Inno Setup, MSI)");
                var sharex = competitors.First(c => c.Name == "ShareX");
                Check(sharex.StillInstalled && Engine.UninstallCompetitor(sharex) && !sharex.StillInstalled,
                      "Son propre programme de désinstallation est lancé, puis l'appli a bien disparu de la liste");
                Check(Engine.FindCompetitors(t).Select(c => c.Name).SequenceEqual(new[] { "Lightshot" }), "Lightshot, non choisi, reste installé");

                // ---------------------------------------------------------- 8. Règles sur le dossier
                report.AppendLine().AppendLine("8. Contrôle du dossier choisi");
                long need = payload.UncompressedSize;
                Check(Engine.ValidateDir(@"C:\", need, out _) != null, "Refuse la racine d'un disque");
                Check(Engine.ValidateDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Kadr"), need, out _) != null, "Refuse le dossier Windows");
                Check(Engine.ValidateDir(@"Outils\Kadr", need, out _) != null, "Refuse un chemin relatif");
                Check(Engine.ValidateDir(@"\\serveur\partage\Kadr", need, out _) != null, "Refuse un dossier réseau");
                Check(Engine.ValidateDir(@"C:\Outils\Ka|dr", need, out _) != null, "Refuse les caractères interdits");
                Check(Engine.ValidateDir(@"C:\" + new string('d', 245) + @"\Kadr", need, out _, payload.LongestPath) != null, "Refuse un chemin trop long pour Windows");
                Check(Engine.ValidateDir(Engine.DefaultDir, need, out _, payload.LongestPath) == null, "Accepte le dossier proposé : " + Engine.DefaultDir);
                Check(!Engine.NeedsAdmin(Engine.DefaultDir), "Le dossier proposé ne demande pas de droits administrateur");
                if (!Native.IsElevated)
                {
                    string pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kadr");
                    Check(Engine.NeedsAdmin(pf) && Engine.IsMachineWide(pf), "Program Files demande les droits administrateur (installation pour tous)");
                }

                // ---------------------------------------------------------- 8b. .NET de Microsoft
                report.AppendLine().AppendLine("8b. .NET 10 de Microsoft (Kadr ne l'embarque plus)");
                string rt = Runtime.InstalledVersion();
                Check(rt != null, rt != null ? $"{Runtime.Name} présent sur ce PC : {rt}" : $"{Runtime.Name} absent de ce PC");
                string dotnetExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
                Check(File.Exists(dotnetExe) && Runtime.IsSignedByMicrosoft(dotnetExe), "Signature de Microsoft reconnue (dotnet.exe)");
                string unsigned = Path.Combine(sandbox, "pas-signe.exe");
                File.WriteAllBytes(unsigned, File.ReadAllBytes(App.ExePath).Take(4096).ToArray());
                Check(!Runtime.IsSignedByMicrosoft(unsigned), "Un fichier sans signature de Microsoft est refusé");
                Check(payload.FileCount < 40 && payload.UncompressedSize < (25L << 20),
                      $"Paquet léger : {payload.FileCount} fichiers, {Engine.FormatSize(payload.UncompressedSize)} installés");

                // ---------------------------------------------------------- 9. Écrans
                report.AppendLine().AppendLine("9. Écrans de l'assistant (rendus hors écran)");
                var (shots, notes) = RenderScreens(dir, t, payload, sandbox);
                foreach (var n in notes) Check(n.Ok, n.What);
                Check(shots >= 10, $"{shots} écrans enregistrés + planche apercu-installateur.png");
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

        static void AddFakeApp(RegistryKey root, string parent, string key, string name, string version, string publisher, string uninstall, bool systemComponent = false)
        {
            using (var k = root.CreateSubKey(parent + "\\" + key))
            {
                k.SetValue("DisplayName", name);
                k.SetValue("DisplayVersion", version);
                k.SetValue("Publisher", publisher);
                k.SetValue("UninstallString", uninstall);
                if (systemComponent) k.SetValue("SystemComponent", 1, RegistryValueKind.DWord);
            }
        }

        static int Finish(string dir, StringBuilder report, int failures)
        {
            report.AppendLine();
            report.AppendLine(failures == 0 ? "Résultat : tout est OK" : $"Résultat : {failures} échec(s)");
            File.WriteAllText(Path.Combine(dir, "rapport.txt"), report.ToString(), new UTF8Encoding(true));
            return failures == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ Captures des écrans

        static (int Count, List<(bool Ok, string What)> Notes) RenderScreens(string dir, Target t, Payload payload, string sandbox)
        {
            const double W = 820, H = 580, Scale = 2;
            var notes = new List<(bool, string)>();
            var shots = new List<BitmapSource>();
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

            // Première installation (une appli concurrente, Lightshot, est encore « installée » dans le bac à sable)
            var install = new MainWindow(SetupMode.Install, t, payload);
            notes.Add((install.Flow.SequenceEqual(new[] { SetupPage.Welcome, SetupPage.Location, SetupPage.Options, SetupPage.Apps, SetupPage.Progress, SetupPage.Done }),
                       "Première installation : Introduction, Destination, Réglages, Autres applis, Installation, Résumé"));
            Save(install, "ecran-1-introduction.png");
            install.ShowPage(SetupPage.Location);
            Save(install, "ecran-2-destination.png");
            install.ShowPage(SetupPage.Options);
            Save(install, "ecran-3-reglages.png");
            install.PreviewAccent("#F7821B", "light");
            Save(install, "ecran-3b-reglages-clair-orange.png");
            install.PreviewAccent("kadr", "auto");
            install.PreviewSelectApp(0);
            install.ShowPage(SetupPage.Apps);
            Save(install, "ecran-4-autres-applis.png");
            install.PreviewProgress(0.62, "Copie de PresentationFramework.dll");
            Save(install, "ecran-5-installation.png");
            install.PreviewDone(true);
            Save(install, "ecran-6-resume.png");

            // PC sans .NET 10 : l'introduction l'annonce (téléchargé chez Microsoft pendant l'installation)
            Runtime.Override = false;
            var noRuntime = new MainWindow(SetupMode.Install, t, payload);
            notes.Add((noRuntime.RuntimeBanner.Visibility == Visibility.Visible && noRuntime.RuntimeText.Text.Contains("Microsoft"),
                       "Sans .NET 10 : l'introduction annonce son téléchargement chez Microsoft"));
            Save(noRuntime, "ecran-1b-sans-dotnet.png");
            noRuntime.PreviewRuntimeDownload(0.41);
            Save(noRuntime, "ecran-5b-telechargement-dotnet.png");
            Runtime.Override = null;
            var withRuntime = new MainWindow(SetupMode.Install, t, payload);
            notes.Add((withRuntime.RuntimeBanner.Visibility != Visibility.Visible, "Avec .NET 10 déjà là : rien à télécharger, pas d'annonce"));

            // Mise à jour : Kadr 0.1.0 déjà installé
            string old = Path.Combine(sandbox, "ancien", "Kadr");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, Engine.ExeName), "exe de test");
            using (var k = t.UserRoot.CreateSubKey(Engine.UninstallSubKey))
            {
                k.SetValue("InstallLocation", old);
                k.SetValue("DisplayVersion", "0.1.0");
            }
            var upgrade = new MainWindow(SetupMode.Install, t, payload);
            notes.Add((upgrade.Flow.SequenceEqual(new[] { SetupPage.Welcome, SetupPage.Apps, SetupPage.Progress, SetupPage.Done }),
                       "Mise à jour : pas de choix de dossier, on met à jour l'installation existante (Introduction, Autres applis, Installation, Résumé)"));
            Save(upgrade, "ecran-0-mise-a-jour.png");
            upgrade.PreviewCustomize();
            notes.Add((upgrade.Flow.Contains(SetupPage.Options) && !upgrade.Flow.Contains(SetupPage.Location), "« Personnaliser… » ajoute les réglages, jamais le dossier"));
            t.UserRoot.DeleteSubKeyTree(Engine.UninstallSubKey, false);

            var protectedDir = new MainWindow(SetupMode.Install, t, payload);
            protectedDir.DirBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Kadr");
            protectedDir.ShowPage(SetupPage.Location);
            protectedDir.ValidateDir();
            Save(protectedDir, "ecran-2b-dossier-protege.png", keep: false);

            var uninstall = new MainWindow(SetupMode.Uninstall, t, null, Engine.DefaultDir, false);
            Save(uninstall, "ecran-7-desinstallation.png", keep: false);

            // Planche : 2 colonnes, à taille réelle
            const double gap = 28;
            int cols = 2, rows = (shots.Count + 1) / 2;
            double sheetW = cols * W + (cols + 1) * gap, sheetH = rows * H + (rows + 1) * gap;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x1B, 0x2A, 0x45), Color.FromRgb(0x47, 0x2C, 0x5C), 35), null, new Rect(0, 0, sheetW, sheetH));
                for (int i = 0; i < shots.Count; i++)
                {
                    double x = gap + (i % cols) * (W + gap), y = gap + (i / cols) * (H + gap);
                    dc.PushClip(new RectangleGeometry(new Rect(x, y, W, H), 11, 11));
                    dc.DrawImage(shots[i], new Rect(x, y, W, H));
                    dc.Pop();
                    dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 1), new Rect(x, y, W, H), 11, 11);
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
            return (count, notes);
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
