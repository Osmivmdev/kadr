using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace KadrSetup
{
    /// <summary>Error whose message is shown as is to the user.</summary>
    public sealed class SetupException : Exception
    {
        public SetupException(string message) : base(message) { }
    }

    public sealed class InstallOptions
    {
        public string Dir;
        public bool MakeDefault = true;
        public bool StartWithWindows = true;
        public bool DesktopShortcut;
        /// <summary>Appearance chosen in the wizard: "auto", "light", "dark"; accent: "kadr", "windows" or #RRGGBB.</summary>
        public string ThemeMode = "auto", Accent = "kadr";
        /// <summary>False for an express update: Kadr keeps its current settings.</summary>
        public bool WriteChoices = true;
    }

    /// <summary>Another capture app installed on the PC.</summary>
    public sealed class Competitor
    {
        public string Name, DisplayName, Version, Publisher, UninstallString, DisplayIcon, KeyPath;
        public RegistryKey Root;
        public bool Machine;

        public bool StillInstalled
        {
            get
            {
                try { using (var k = Root.OpenSubKey(KeyPath)) return k != null; }
                catch { return false; }
            }
        }
    }

    public struct ProgressInfo
    {
        /// <summary>From 0 to 1; negative = unknown duration.</summary>
        public double Fraction;
        public string Text;
        public ProgressInfo(double fraction, string text) { Fraction = fraction; Text = text; }
    }

    /// <summary>Does file handling need a second process (administrator rights)?</summary>
    public enum ChildMode { Auto, Never, PlainForTest }

    public sealed class ExistingInstall
    {
        public string Dir, Version;
        public bool AllUsers;
    }

    public sealed class Choices
    {
        public bool MakeDefault = true, StartWithWindows = true, DesktopShortcut;
        public string ThemeMode = "auto", Accent = "kadr";
    }

    public sealed class InstallResult
    {
        /// <summary>The Windows setting "Print Screen opens the Snipping Tool" was on and has just been turned off.</summary>
        public bool PrintScreenChanged;
    }

    public sealed class UninstallResult
    {
        /// <summary>The Windows setting from before the installation (Print Screen → Snipping Tool) was restored.</summary>
        public bool PrintScreenRestored;
    }

    /// <summary>
    /// Where the installation writes outside its folder: the real system,
    /// or a sandbox (registry and test folders) for the self-test.
    /// </summary>
    public sealed class Target
    {
        public bool IsReal;
        public string SandboxDir;
        public RegistryKey UserRoot, MachineRoot;
        public string UserPrograms, CommonPrograms, Desktop, RoamingData, LocalData;

        public const string SandboxKey = @"Software\KadrSetupSelfTest";

        public static Target System() => new Target
        {
            IsReal = true,
            UserRoot = Registry.CurrentUser,
            MachineRoot = Registry.LocalMachine,
            UserPrograms = Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            CommonPrograms = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            RoamingData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kadr"),
            LocalData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kadr")
        };

        public static Target Sandbox(string dir)
        {
            var root = Registry.CurrentUser.CreateSubKey(SandboxKey);
            return new Target
            {
                IsReal = false,
                SandboxDir = dir,
                UserRoot = root.CreateSubKey("HKCU"),
                MachineRoot = root.CreateSubKey("HKLM"),
                UserPrograms = Path.Combine(dir, "menu-demarrer"),
                CommonPrograms = Path.Combine(dir, "menu-demarrer-tous"),
                Desktop = Path.Combine(dir, "bureau"),
                RoamingData = Path.Combine(dir, "donnees", "Roaming", "Kadr"),
                LocalData = Path.Combine(dir, "donnees", "Local", "Kadr")
            };
        }
    }

    public static class Engine
    {
        public const string AppName = "Kadr";
        public const string Publisher = "Kadr";
        public const string Description = "Capture d'écran style Lightshot, en mieux";
        public const string ExeName = "Kadr.exe";
        public const string UninstallerName = "uninstall.exe";
        public const string ManifestName = "uninstall.dat";
        public const string ShortcutName = "Kadr.lnk";

        public const string UninstallParent = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        public const string UninstallSubKey = UninstallParent + @"\Kadr";
        public const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValue = "Kadr";
        public const string KeyboardSubKey = @"Control Panel\Keyboard";
        public const string PrintScreenValue = "PrintScreenKeyForSnippingEnabled";
        public const string SetupSubKey = @"Software\Kadr\Setup";
        const string PrevPrintScreenValue = "PrevPrintScreenSnipping";

        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        const StringComparison NoCase = StringComparison.OrdinalIgnoreCase;

        public static string Version => typeof(Engine).Assembly.GetName().Version.ToString(3);

        public static string DefaultDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);

        // =====================================================================
        // Questions de l'assistant
        // =====================================================================

        /// <summary>
        /// Kadr already installed on this PC? In order: the Settings > Apps entry (for the user,
        /// then for everyone), the folder recorded by the last installation, the usual folders, then a
        /// running installed Kadr. An entry whose folder is gone is ignored.
        /// This way the installer updates the existing installation instead of creating a second one.
        /// </summary>
        public static ExistingInstall FindExisting(Target t)
        {
            foreach (var (root, allUsers) in new[] { (t.UserRoot, false), (t.MachineRoot, true) })
            {
                try
                {
                    using (var k = root.OpenSubKey(UninstallSubKey))
                    {
                        string dir = (k?.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                        if (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, ExeName)))
                            return new ExistingInstall { Dir = dir, Version = k.GetValue("DisplayVersion") as string ?? FileVersion(dir), AllUsers = allUsers };
                        if (!string.IsNullOrEmpty(dir)) Log.Write($"Entrée d'installation sans fichiers ignorée : {dir}");
                    }
                }
                catch { }
            }

            var candidates = new List<string>();
            try
            {
                using (var setup = t.UserRoot.OpenSubKey(SetupSubKey))
                    if (setup?.GetValue("InstallDir") is string noted) candidates.Add(noted);
            }
            catch { }
            if (t.IsReal)
            {
                candidates.Add(DefaultDir);
                candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), AppName));
                candidates.AddRange(FindRunningKadr());
            }
            foreach (string dir in candidates.Where(d => !string.IsNullOrEmpty(d)).Select(d => d.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // An installation has its uninstaller and its file list; a development copy does not.
                if (File.Exists(Path.Combine(dir, ExeName)) && File.Exists(Path.Combine(dir, ManifestName)))
                    return new ExistingInstall { Dir = dir, Version = FileVersion(dir), AllUsers = IsMachineWide(dir) };
            }
            return null;
        }

        static string FileVersion(string dir)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(Path.Combine(dir, ExeName));
                return $"{v.FileMajorPart}.{v.FileMinorPart}.{v.FileBuildPart}";
            }
            catch { return "?"; }
        }

        /// <summary>Folders of the Kadr.exe processes running in this session (installed or not).</summary>
        public static List<string> FindRunningKadr()
        {
            var dirs = new List<string>();
            int session = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName("Kadr"))
            {
                using (p)
                {
                    try
                    {
                        if (p.SessionId != session) continue;
                        string path = p.MainModule?.FileName;
                        if (path != null) dirs.Add(Path.GetDirectoryName(path));
                    }
                    catch { }
                }
            }
            return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Compares two "0.2.0" versions; negative if a is older than b.</summary>
        public static int CompareVersions(string a, string b)
        {
            System.Version va, vb;
            if (!System.Version.TryParse(a ?? "", out va)) va = new System.Version(0, 0);
            if (!System.Version.TryParse(b ?? "", out vb)) vb = new System.Version(0, 0);
            return va.CompareTo(vb);
        }

        // =====================================================================
        // Autres applis de capture
        // =====================================================================

        static readonly string[] CompetitorNames =
        {
            "ShareX", "Lightshot", "Greenshot", "Snagit", "PicPick", "Flameshot", "Gyazo", "Monosnap", "Screenpresso",
            "Snipaste", "FastStone Capture", "ScreenRec", "Jing", "Droplr", "Zight", "CloudApp", "Screenshot Captor",
            "Ashampoo Snap", "Apowersoft Screen Capture", "Nimbus Capture", "Xnapper"
        };

        /// <summary>Installed capture apps (read from Settings > Apps, for the user and for everyone).</summary>
        public static List<Competitor> FindCompetitors(Target t)
        {
            var found = new List<Competitor>();
            var sources = new List<(RegistryKey Root, string Path, bool Machine)>
            {
                (t.UserRoot, UninstallParent, false),
                (t.MachineRoot, UninstallParent, true),
                (t.MachineRoot, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", true)
            };
            foreach (var (root, path, machine) in sources)
            {
                try
                {
                    using (var parent = root.OpenSubKey(path))
                    {
                        if (parent == null) continue;
                        foreach (string name in parent.GetSubKeyNames())
                        {
                            using (var k = parent.OpenSubKey(name))
                            {
                                string display = k?.GetValue("DisplayName") as string;
                                string uninstall = k?.GetValue("UninstallString") as string;
                                if (string.IsNullOrEmpty(display) || string.IsNullOrEmpty(uninstall)) continue;
                                if ((k.GetValue("SystemComponent") as int? ?? 0) == 1) continue;
                                if (display.Equals(AppName, StringComparison.OrdinalIgnoreCase)) continue;
                                string match = CompetitorNames.FirstOrDefault(c => display.IndexOf(c, NoCase) >= 0);
                                if (match == null) continue;
                                if (found.Any(f => f.DisplayName.Equals(display, NoCase))) continue;
                                found.Add(new Competitor
                                {
                                    Name = match,
                                    DisplayName = display,
                                    Version = k.GetValue("DisplayVersion") as string ?? "",
                                    Publisher = k.GetValue("Publisher") as string ?? "",
                                    UninstallString = uninstall,
                                    DisplayIcon = k.GetValue("DisplayIcon") as string,
                                    Root = root,
                                    KeyPath = path + "\\" + name,
                                    Machine = machine
                                });
                            }
                        }
                    }
                }
                catch { }
            }
            return found.OrderBy(c => c.Name).ToList();
        }

        /// <summary>
        /// Runs the app's uninstall program (its own, with its own window: the user
        /// stays in control), waits for it to finish, then checks that the app is gone from the list.
        /// </summary>
        public static bool UninstallCompetitor(Competitor c)
        {
            var (exe, args) = SplitCommand(c.UninstallString);
            if (Path.GetFileName(exe).StartsWith("msiexec", NoCase))
                args = System.Text.RegularExpressions.Regex.Replace(args, @"/I\s*(\{)", "/X$1", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Log.Write($"Désinstallation de {c.DisplayName} : {exe} {args}");
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true }))
                    p?.WaitForExit(15 * 60 * 1000);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                Log.Write($"{c.DisplayName} : droits administrateur refusés.");
                return false;
            }
            catch (Exception ex)
            {
                Log.Write($"{c.DisplayName} : lancement impossible ({ex.Message}).");
                return false;
            }
            // Some uninstallers restart from %TEMP% and return right away.
            for (int i = 0; i < 80; i++)
            {
                if (!c.StillInstalled) { Log.Write($"{c.DisplayName} désinstallé."); return true; }
                Thread.Sleep(250);
            }
            Log.Write($"{c.DisplayName} : toujours présent (désinstallation annulée ou encore en cours).");
            return false;
        }

        /// <summary>Splits ""C:\x\unins000.exe" /SILENT" or "MsiExec.exe /I{…}" into program and arguments.</summary>
        public static (string Exe, string Args) SplitCommand(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                if (end > 0) return (cmd.Substring(1, end - 1), cmd.Substring(end + 1).Trim());
            }
            int exe = cmd.IndexOf(".exe", NoCase);
            if (exe > 0) return (cmd.Substring(0, exe + 4), cmd.Substring(exe + 4).Trim());
            int space = cmd.IndexOf(' ');
            return space > 0 ? (cmd.Substring(0, space), cmd.Substring(space + 1)) : (cmd, "");
        }

        /// <summary>Choices offered by default: those of the last installation, otherwise the recommended ones.</summary>
        public static Choices ReadChoices(Target t, ExistingInstall existing)
        {
            var c = new Choices();
            // Current appearance of Kadr (user settings), to offer it unchanged
            try
            {
                string json = Path.Combine(t.RoamingData, "settings.json");
                if (File.Exists(json))
                {
                    string text = File.ReadAllText(json);
                    var theme = System.Text.RegularExpressions.Regex.Match(text, "\"ThemeMode\"\\s*:\\s*\"(\\w+)\"");
                    var accent = System.Text.RegularExpressions.Regex.Match(text, "\"Accent\"\\s*:\\s*\"(#?\\w+)\"");
                    if (theme.Success) c.ThemeMode = theme.Groups[1].Value;
                    if (accent.Success) c.Accent = accent.Groups[1].Value;
                }
            }
            catch { }
            using (var setup = t.UserRoot.OpenSubKey(SetupSubKey))
            {
                if (setup == null || existing == null) return c;
                c.MakeDefault = (setup.GetValue("MakeDefault") as int? ?? 1) != 0;
                using (var run = t.UserRoot.OpenSubKey(RunSubKey))
                    c.StartWithWindows = run?.GetValue(RunValue) != null;
                string desk = Path.Combine(t.Desktop, ShortcutName);
                c.DesktopShortcut = File.Exists(desk) && ShortcutPointsInto(desk, existing.Dir);
            }
            return c;
        }

        /// <summary>Checks the typed folder; returns an error message, or null if it is fine.</summary>
        public static string ValidateDir(string input, long requiredBytes, out string fullPath, int longestFile = 0)
        {
            fullPath = null;
            string s = (input ?? "").Trim().Trim('"').Trim();
            if (s.Length == 0) return "Indiquez le dossier où installer Kadr.";
            if (s.StartsWith(@"\\")) return "Choisissez un dossier sur ce PC, pas sur le réseau.";
            if (s.Length < 3 || !char.IsLetter(s[0]) || s[1] != ':' || (s[2] != '\\' && s[2] != '/'))
                return @"Indiquez un chemin complet, par exemple C:\Outils\Kadr.";
            if (s.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || s.Substring(2).IndexOfAny(new[] { '*', '?', '<', '>', '|', '"', ':' }) >= 0)
                return "Ce chemin contient des caractères interdits.";
            string full;
            try { full = Path.GetFullPath(s).TrimEnd('\\'); }
            catch { return "Ce chemin n'est pas valide."; }

            string root = Path.GetPathRoot(full);
            string drive = root.TrimEnd('\\');
            if (full.Length <= drive.Length) return "Choisissez un dossier, pas la racine du disque.";
            if (IsUnder(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
                return "Choisissez un dossier en dehors de Windows.";
            if (File.Exists(full)) return "Un fichier porte déjà ce nom.";
            // Windows limits a full path to 260 characters: some Kadr files could not be written.
            if (full.Length + 1 + Math.Max(longestFile, 40) > 259)
                return $"Ce chemin est trop long pour Windows ({full.Length} caractères). Choisissez un dossier plus court, comme C:\\Outils\\Kadr.";

            var info = new DriveInfo(root);
            bool ready;
            try { ready = info.IsReady; } catch { ready = false; }
            if (!ready) return $"Le lecteur {drive} n'est pas disponible.";
            long need = requiredBytes + 20L * 1024 * 1024;
            long free = info.AvailableFreeSpace;
            if (free < need) return $"Il faut {FormatSize(need)} libres sur {drive}, il n'en reste que {FormatSize(free)}.";

            fullPath = full;
            return null;
        }

        /// <summary>True if this folder cannot be written without administrator rights.</summary>
        public static bool NeedsAdmin(string dir)
        {
            if (Native.IsElevated) return false;
            string probe = dir;
            while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe)) probe = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(probe)) return false;
            string test = Path.Combine(probe, ".kadr-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (File.Create(test, 1, FileOptions.DeleteOnClose)) { }
                return false;
            }
            catch (UnauthorizedAccessException) { return true; }
            catch (IOException) { return false; }
        }

        /// <summary>Installation for all users (Program Files, or any protected folder).</summary>
        public static bool IsMachineWide(string dir)
        {
            return IsUnder(dir, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
                || IsUnder(dir, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86))
                || IsUnder(dir, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))
                || NeedsAdmin(dir);
        }

        /// <summary>Known capture app that is running and often keeps Print Screen.</summary>
        public static string FindConflictingApp()
        {
            var known = new[] { ("ShareX", "ShareX"), ("Lightshot", "Lightshot"), ("Greenshot", "Greenshot"), ("Snagit32", "Snagit"),
                                ("SnagitCapture", "Snagit"), ("PicPick", "PicPick"), ("flameshot", "Flameshot"), ("Gyazo", "Gyazo"),
                                ("Monosnap", "Monosnap"), ("Screenpresso", "Screenpresso") };
            foreach (var (process, label) in known)
            {
                try
                {
                    var found = Process.GetProcessesByName(process);
                    bool any = found.Length > 0;
                    foreach (var p in found) p.Dispose();
                    if (any) return label;
                }
                catch { }
            }
            return null;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0", Fr) + " Go";
            return Math.Max(1, (long)Math.Round(bytes / (double)(1 << 20))).ToString("0", Fr) + " Mo";
        }

        // =====================================================================
        // Installation
        // =====================================================================

        public static InstallResult Install(InstallOptions o, Target t, Payload payload, Action<ProgressInfo> report, string exePath, ChildMode mode)
        {
            report = report ?? (_ => { });
            o.Dir = Path.GetFullPath(o.Dir).TrimEnd('\\');
            Log.Write($"Installation de Kadr {Version} dans {o.Dir} (par défaut={o.MakeDefault}, démarrage={o.StartWithWindows}, bureau={o.DesktopShortcut}, réel={t.IsReal})");

            report(new ProgressInfo(0, "Préparation…"));
            if (CloseRunningKadr(t)) Log.Write("Kadr était ouvert : fermé avant la copie.");

            bool allUsers = IsMachineWide(o.Dir);
            bool child = mode == ChildMode.PlainForTest || (mode == ChildMode.Auto && t.IsReal && allUsers && !Native.IsElevated);
            if (child)
            {
                report(new ProgressInfo(-1, mode == ChildMode.PlainForTest ? "Copie des fichiers (processus séparé)…" : "Copie des fichiers avec les droits administrateur…"));
                RunChild(exePath, "--child-install --dir " + Quote(o.Dir) + (allUsers ? " --all-users" : ""), mode != ChildMode.PlainForTest, t,
                         "Windows n'a pas accordé les droits administrateur. Choisissez un dossier qui n'en demande pas, comme celui proposé au départ.");
            }
            else
            {
                InstallFiles(o.Dir, allUsers, t, payload, report);
            }

            report(new ProgressInfo(0.97, "Réglages…"));
            var result = ApplyUserChoices(o, t);
            report(new ProgressInfo(1, "Terminé"));
            Log.Write("Installation terminée.");
            return result;
        }

        /// <summary>"Files" part: copy, uninstaller, Start menu, Settings > Apps entry.</summary>
        public static void InstallFiles(string dir, bool allUsers, Target t, Payload payload, Action<ProgressInfo> report)
        {
            report = report ?? (_ => { });
            if (payload == null) throw new SetupException("Le paquet de Kadr est introuvable dans l'installateur.");
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            string root = dir + "\\";
            Directory.CreateDirectory(dir);

            var previous = ReadManifest(dir);
            var installed = new List<string>();
            long total, done = 0;
            using (var zip = payload.OpenZip())
            {
                var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
                total = Math.Max(1, entries.Sum(e => e.Length));
                var clock = Stopwatch.StartNew();
                long lastReport = -1000;
                foreach (var entry in entries)
                {
                    string rel = entry.FullName.Replace('/', '\\');
                    string dest = SafeCombine(root, rel) ?? throw new SetupException("Le paquet contient un chemin invalide : " + entry.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    Retry(dest, () =>
                    {
                        using (var src = entry.Open())
                        using (var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                            src.CopyTo(dst, 1 << 16);
                    });
                    installed.Add(rel);
                    done += entry.Length;
                    if (clock.ElapsedMilliseconds - lastReport >= 40)
                    {
                        lastReport = clock.ElapsedMilliseconds;
                        report(new ProgressInfo(0.9 * done / total, "Copie de " + entry.Name));
                    }
                }
            }

            report(new ProgressInfo(0.91, "Désinstalleur…"));
            string uninstaller = Path.Combine(dir, UninstallerName);
            Retry(uninstaller, () => Payload.WriteStub(payload.ExePath, uninstaller));
            installed.Add(UninstallerName);

            // Files of a previous version that no longer exist in this one
            var keep = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);
            var stale = previous.Where(p => !keep.Contains(p)).ToList();
            foreach (string rel in stale)
            {
                string path = SafeCombine(root, rel);
                if (path != null) TryDelete(path);
            }
            PruneDirs(root, stale, removeRoot: false);
            WriteManifest(dir, installed);

            report(new ProgressInfo(0.93, "Raccourci du menu Démarrer…"));
            string exe = Path.Combine(dir, ExeName);
            Native.CreateShortcut(Path.Combine(allUsers ? t.CommonPrograms : t.UserPrograms, ShortcutName), exe, dir, Description);

            report(new ProgressInfo(0.95, "Inscription dans Paramètres > Applications…"));
            using (var k = (allUsers ? t.MachineRoot : t.UserRoot).CreateSubKey(UninstallSubKey))
            {
                string uninstall = Quote(uninstaller) + " --uninstall" + (allUsers ? " --all-users" : "");
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", Publisher);
                k.SetValue("Comments", Description);
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", uninstall);
                k.SetValue("QuietUninstallString", uninstall + " --quiet");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, total / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            Log.Write($"Fichiers installés : {installed.Count} ({FormatSize(total)}), anciens retirés : {stale.Count}, pour tous={allUsers}");
        }

        /// <summary>"User" part: Desktop, startup, Print Screen key. Never elevated.</summary>
        static InstallResult ApplyUserChoices(InstallOptions o, Target t)
        {
            var result = new InstallResult();
            string exe = Path.Combine(o.Dir, ExeName);

            string desk = Path.Combine(t.Desktop, ShortcutName);
            if (o.DesktopShortcut) Native.CreateShortcut(desk, exe, o.Dir, Description);
            else if (File.Exists(desk) && ShortcutPointsInto(desk, o.Dir)) TryDelete(desk);

            // Kadr must be running for Print Screen to open it: "default" implies starting with Windows.
            bool startup = o.StartWithWindows || o.MakeDefault;
            using (var run = t.UserRoot.CreateSubKey(RunSubKey))
            {
                if (startup) run.SetValue(RunValue, Quote(exe) + " --background");
                else if (run.GetValue(RunValue) is string v && v.IndexOf(o.Dir, NoCase) >= 0) run.DeleteValue(RunValue, false);
            }

            using (var setup = t.UserRoot.CreateSubKey(SetupSubKey))
            using (var keyboard = t.UserRoot.CreateSubKey(KeyboardSubKey))
            {
                object current = keyboard.GetValue(PrintScreenValue);
                bool snippingMayOwnKey = !(current is int value && value == 0);
                if (o.MakeDefault && snippingMayOwnKey)
                {
                    // The original setting is kept (only once) to restore it at uninstall.
                    if (setup.GetValue(PrevPrintScreenValue) == null)
                        setup.SetValue(PrevPrintScreenValue, current == null ? "absent" : Convert.ToString(current, CultureInfo.InvariantCulture));
                    keyboard.SetValue(PrintScreenValue, 0, RegistryValueKind.DWord);
                    result.PrintScreenChanged = current is int on && on != 0;
                }
                else if (!o.MakeDefault)
                {
                    RestorePrintScreen(setup, keyboard);
                }
                setup.SetValue("MakeDefault", o.MakeDefault ? 1 : 0, RegistryValueKind.DWord);
                setup.SetValue("InstallDir", o.Dir);
                setup.SetValue("Version", Version);
                if (o.WriteChoices)
                {
                    // Applied once by Kadr at startup (App.ApplySetupChoices), then the user stays in control.
                    setup.SetValue("Theme", o.ThemeMode ?? "auto");
                    setup.SetValue("Accent", o.Accent ?? "kadr");
                    setup.SetValue("ForcePrintScreen", o.MakeDefault ? 1 : 0, RegistryValueKind.DWord);
                    setup.SetValue("ChoicesStamp", Guid.NewGuid().ToString("N"));
                }
            }
            return result;
        }

        /// <summary>Restores the original Windows setting; true if the Snipping Tool gets Print Screen back.</summary>
        static bool RestorePrintScreen(RegistryKey setup, RegistryKey keyboard)
        {
            if (!(setup.GetValue(PrevPrintScreenValue) is string previous)) return false;
            bool snippingBack = false;
            if (previous == "absent") keyboard.DeleteValue(PrintScreenValue, false);
            else if (int.TryParse(previous, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
            {
                keyboard.SetValue(PrintScreenValue, v, RegistryValueKind.DWord);
                snippingBack = v != 0;
            }
            setup.DeleteValue(PrevPrintScreenValue, false);
            return snippingBack;
        }

        // =====================================================================
        // Uninstall
        // =====================================================================

        public static UninstallResult Uninstall(string dir, bool allUsers, bool removeData, Target t, Action<ProgressInfo> report, string exePath, ChildMode mode)
        {
            report = report ?? (_ => { });
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            Log.Write($"Désinstallation de {dir} (pour tous={allUsers}, réglages supprimés={removeData}, réel={t.IsReal})");

            report(new ProgressInfo(0, "Fermeture de Kadr…"));
            CloseRunningKadr(t);

            bool child = mode == ChildMode.PlainForTest || (mode == ChildMode.Auto && t.IsReal && !Native.IsElevated && (allUsers || NeedsAdmin(dir)));
            if (child)
            {
                report(new ProgressInfo(-1, mode == ChildMode.PlainForTest ? "Suppression des fichiers (processus séparé)…" : "Suppression des fichiers avec les droits administrateur…"));
                RunChild(exePath, "--child-uninstall --dir " + Quote(dir) + (allUsers ? " --all-users" : ""), mode != ChildMode.PlainForTest, t,
                         "Windows n'a pas accordé les droits administrateur : ils sont nécessaires pour retirer Kadr de ce dossier.");
            }
            else
            {
                UninstallFiles(dir, allUsers, t, report);
            }

            report(new ProgressInfo(0.95, "Réglages…"));
            var result = new UninstallResult();
            using (var run = t.UserRoot.OpenSubKey(RunSubKey, true))
                if (run?.GetValue(RunValue) is string v && v.IndexOf(dir, NoCase) >= 0) run.DeleteValue(RunValue, false);
            string desk = Path.Combine(t.Desktop, ShortcutName);
            if (File.Exists(desk) && ShortcutPointsInto(desk, dir)) TryDelete(desk);
            using (var setup = t.UserRoot.OpenSubKey(SetupSubKey, true))
                if (setup != null)
                    using (var keyboard = t.UserRoot.CreateSubKey(KeyboardSubKey))
                        result.PrintScreenRestored = RestorePrintScreen(setup, keyboard);
            t.UserRoot.DeleteSubKeyTree(SetupSubKey, false);
            using (var kadrKey = t.UserRoot.OpenSubKey(@"Software\Kadr"))
            {
                bool empty = kadrKey != null && kadrKey.SubKeyCount == 0 && kadrKey.ValueCount == 0;
                kadrKey?.Close();
                if (empty) t.UserRoot.DeleteSubKey(@"Software\Kadr", false);
            }
            if (removeData)
            {
                TryDeleteDir(t.RoamingData);
                TryDeleteDir(t.LocalData);
            }
            report(new ProgressInfo(1, "Terminé"));
            Log.Write("Désinstallation terminée.");
            return result;
        }

        /// <summary>"Files" part: only the files listed at installation are deleted.</summary>
        public static void UninstallFiles(string dir, bool allUsers, Target t, Action<ProgressInfo> report)
        {
            report = report ?? (_ => { });
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            string root = dir + "\\";
            var files = ReadManifest(dir);
            var failed = new List<string>();
            for (int i = 0; i < files.Count; i++)
            {
                string path = SafeCombine(root, files[i]);
                if (path == null) continue;
                if (!TryDelete(path)) failed.Add(files[i]);
                if (i % 8 == 0) report(new ProgressInfo(0.9 * i / files.Count, "Suppression de " + Path.GetFileName(path)));
            }
            if (failed.Count > 0)
                throw new SetupException($"{failed.Count} fichier(s) de Kadr sont encore utilisés, par exemple {failed[0]}. "
                                       + "Fermez Kadr (y compris dans les autres sessions Windows), puis relancez la désinstallation.");
            TryDelete(root + ManifestName);
            TryDelete(root + UninstallerName);
            PruneDirs(root, files, removeRoot: true);

            foreach (string programs in allUsers ? new[] { t.CommonPrograms, t.UserPrograms } : new[] { t.UserPrograms })
            {
                string lnk = Path.Combine(programs, ShortcutName);
                if (File.Exists(lnk) && ShortcutPointsInto(lnk, dir)) TryDelete(lnk);
            }
            (allUsers ? t.MachineRoot : t.UserRoot).DeleteSubKeyTree(UninstallSubKey, false);
            Log.Write($"Fichiers supprimés : {files.Count}");
        }

        // =====================================================================
        // Outils
        // =====================================================================

        /// <summary>Closes Kadr if it runs in this session: politely first, by force otherwise.</summary>
        public static bool CloseRunningKadr(Target t)
        {
            if (!t.IsReal) return false; // the self-test never touches the user's Kadr
            int session = Process.GetCurrentProcess().SessionId;
            var running = Process.GetProcessesByName("Kadr").Where(p => SafeSession(p) == session).ToList();
            if (running.Count == 0) return false;
            try
            {
                if (EventWaitHandle.TryOpenExisting("Kadr.QuitSignal." + Environment.UserName, out EventWaitHandle quit))
                    using (quit) quit.Set();
            }
            catch { }
            var clock = Stopwatch.StartNew();
            foreach (var p in running)
            {
                try
                {
                    int left = (int)Math.Max(0, 4000 - clock.ElapsedMilliseconds);
                    if (!p.WaitForExit(left))
                    {
                        Log.Write($"Kadr (PID {p.Id}) ne répond pas au signal : arrêt forcé.");
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            return true;
        }

        static int SafeSession(Process p)
        {
            try { return p.SessionId; } catch { return -1; }
        }

        public static void LaunchKadr(string dir)
        {
            string exe = Path.Combine(dir, ExeName);
            // Installer running elevated: Kadr must still start as a standard user.
            if (Native.IsElevated) Process.Start(new ProcessStartInfo("explorer.exe", Quote(exe)) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(exe, "--background") { UseShellExecute = true, WorkingDirectory = dir });
        }

        public static List<string> ReadManifest(string dir)
        {
            string path = Path.Combine(dir, ManifestName);
            if (!File.Exists(path)) return new List<string>();
            return File.ReadAllLines(path, Encoding.UTF8)
                       .Select(l => l.Trim())
                       .Where(l => l.Length > 0 && !l.StartsWith("#"))
                       .ToList();
        }

        static void WriteManifest(string dir, IEnumerable<string> files)
        {
            var lines = new List<string> { $"# Kadr {Version} : fichiers installés. La désinstallation ne supprime que ceux-là." };
            lines.AddRange(files);
            File.WriteAllLines(Path.Combine(dir, ManifestName), lines, new UTF8Encoding(false));
        }

        /// <summary>Runs a step in a second process (elevated if needed) and waits for its result.</summary>
        static void RunChild(string exePath, string args, bool elevate, Target t, string declinedMessage)
        {
            string resultFile = Path.Combine(Path.GetTempPath(), "kadr-setup-" + Guid.NewGuid().ToString("N") + ".txt");
            args += " --result " + Quote(resultFile);
            if (!t.IsReal) args += " --sandbox " + Quote(t.SandboxDir);
            var psi = new ProcessStartInfo(exePath, args) { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
            if (elevate) psi.Verb = "runas";
            Log.Write("Étape séparée" + (elevate ? " (administrateur)" : "") + " : " + args);
            Process p;
            try { p = Process.Start(psi); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { throw new SetupException(declinedMessage); }
            using (p)
            {
                p.WaitForExit();
                string message = null;
                try { if (File.Exists(resultFile)) message = File.ReadAllText(resultFile, Encoding.UTF8).Trim(); } catch { }
                TryDelete(resultFile);
                if (p.ExitCode != 0)
                    throw new SetupException(string.IsNullOrEmpty(message) ? $"L'étape séparée a échoué (code {p.ExitCode})." : message);
            }
        }

        public static string Quote(string s) => "\"" + s.TrimEnd('\\') + "\"";

        public static bool IsUnder(string path, string parent)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(parent)) return false;
            path = path.TrimEnd('\\');
            parent = parent.TrimEnd('\\');
            return path.Equals(parent, NoCase) || path.StartsWith(parent + "\\", NoCase);
        }

        public static bool ShortcutPointsInto(string lnk, string dir)
        {
            string target = Native.ReadShortcutTarget(lnk);
            return target != null && IsUnder(target, dir);
        }

        /// <summary>Path inside the installation folder, or null if it would leave it.</summary>
        static string SafeCombine(string root, string rel)
        {
            if (string.IsNullOrEmpty(rel) || Path.IsPathRooted(rel)) return null;
            string full;
            try { full = Path.GetFullPath(Path.Combine(root, rel)); } catch { return null; }
            return full.StartsWith(root, NoCase) ? full : null;
        }

        /// <summary>Deletes the folders left empty among those that held these files.</summary>
        static void PruneDirs(string root, IEnumerable<string> files, bool removeRoot)
        {
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rel in files)
            {
                string path = SafeCombine(root, rel);
                for (string d = path == null ? null : Path.GetDirectoryName(path); d != null && d.Length >= root.Length; d = Path.GetDirectoryName(d))
                    dirs.Add(d);
            }
            foreach (string d in dirs.OrderByDescending(x => x.Length))
            {
                try { if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            }
            if (removeRoot)
            {
                string r = root.TrimEnd('\\');
                try { if (Directory.Exists(r) && !Directory.EnumerateFileSystemEntries(r).Any()) Directory.Delete(r); } catch { }
            }
        }

        static void Retry(string path, Action write)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    write();
                    return;
                }
                catch (IOException) when (attempt < 8)
                {
                    Thread.Sleep(250);
                }
                catch (UnauthorizedAccessException) when (attempt < 1 && File.Exists(path))
                {
                    try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
                }
                catch (IOException ex)
                {
                    throw new SetupException($"Impossible d'écrire {Path.GetFileName(path)} : le fichier est utilisé. Fermez Kadr puis réessayez. ({ex.Message})");
                }
                catch (UnauthorizedAccessException)
                {
                    throw new SetupException($"Accès refusé à {path}. Choisissez un autre dossier.");
                }
            }
        }

        public static bool TryDelete(string path)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (!File.Exists(path)) return true;
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    return true;
                }
                catch { Thread.Sleep(200); }
            }
            return !File.Exists(path);
        }

        static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) { Log.Write($"Dossier {dir} non supprimé : {ex.Message}"); }
        }
    }
}
