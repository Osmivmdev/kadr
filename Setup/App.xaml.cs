using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;

namespace KadrSetup
{
    /// <summary>
    /// Kadr-Setup.exe : assistant d'installation (sans argument), désinstallation (--uninstall, qui rend la main
    /// tout de suite : la suite se fait dans une copie temporaire),
    /// mode silencieux (--quiet), étapes en administrateur (--child-*), autotest (--selftest).
    /// </summary>
    public partial class App : Application
    {
        public static string ExePath { get; } = Process.GetCurrentProcess().MainModule.FileName;

        Mutex _wizardMutex;
        bool _deleteSelfOnExit;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            DispatcherUnhandledException += (s, ex) =>
            {
                Log.Write("Erreur non gérée : " + ex.Exception);
                ex.Handled = true;
                MessageBox.Show(ex.Exception.Message, "Installation de Kadr", MessageBoxButton.OK, MessageBoxImage.Error);
            };

            var a = new Args(e.Args);
            if (e.Args.Length > 0) Log.Write("Arguments : " + string.Join(" ", e.Args));
            try
            {
                if (a.Has("--selftest"))
                {
                    Shutdown(SelfTest.Run(a.Get("--selftest") ?? Path.Combine(Path.GetTempPath(), "kadr-setup-autotest")));
                    return;
                }

                Target target = a.Has("--sandbox") ? Target.Sandbox(a.Get("--sandbox")) : Target.System();

                if (a.Has("--child-install"))
                {
                    Shutdown(RunChild(a, () => Engine.InstallFiles(a.Get("--dir"), a.Has("--all-users"), target, Payload.Find(ExePath), null)));
                    return;
                }
                if (a.Has("--child-uninstall"))
                {
                    Shutdown(RunChild(a, () => Engine.UninstallFiles(a.Get("--dir"), a.Has("--all-users"), target, null)));
                    return;
                }
                if (a.Has("--uninstall"))
                {
                    StartUninstall(a, target);
                    return;
                }
                StartInstall(a, target);
            }
            catch (Exception ex)
            {
                Log.Write("Échec au démarrage : " + ex);
                MessageBox.Show(ex.Message, "Installation de Kadr", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        void StartInstall(Args a, Target target)
        {
            var payload = Payload.Find(ExePath);
            if (payload == null)
            {
                MessageBox.Show("Ce programme d'installation est incomplet : Kadr n'y est pas. Téléchargez-le de nouveau.",
                                "Installation de Kadr", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(2);
                return;
            }
            if (a.Has("--quiet"))
            {
                Shutdown(QuietInstall(a, target, payload));
                return;
            }
            _wizardMutex = new Mutex(true, "Kadr.Setup.Wizard", out bool first);
            if (!first)
            {
                Shutdown(0); // l'assistant est déjà ouvert
                return;
            }
            ShowWindow(new MainWindow(SetupMode.Install, target, payload));
        }

        /// <summary>
        /// Le désinstalleur se copie d'abord dans %TEMP% et s'y relance : un exe ne peut pas supprimer son propre dossier.
        /// </summary>
        void StartUninstall(Args a, Target target)
        {
            bool quiet = a.Has("--quiet");
            if (!a.Has("--from-temp"))
            {
                string dir = a.Get("--dir") ?? Path.GetDirectoryName(ExePath);
                string temp = Path.Combine(Path.GetTempPath(), "Kadr-Desinstallation-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                Payload.WriteStub(ExePath, temp);
                var args = new StringBuilder("--uninstall --from-temp --dir " + Engine.Quote(dir));
                if (a.Has("--all-users")) args.Append(" --all-users");
                if (quiet) args.Append(" --quiet");
                if (a.Has("--remove-data")) args.Append(" --remove-data");
                if (a.Has("--sandbox")) args.Append(" --sandbox ").Append(Engine.Quote(a.Get("--sandbox")));
                // La copie attend que ce processus soit fermé : sinon uninstall.exe resterait verrouillé.
                args.Append(" --parent ").Append(Process.GetCurrentProcess().Id);
                Process.Start(new ProcessStartInfo(temp, args.ToString()) { UseShellExecute = false })?.Dispose();
                Shutdown(0);
                return;
            }

            _deleteSelfOnExit = true;
            if (int.TryParse(a.Get("--parent"), out int parentId))
            {
                try
                {
                    using (var parent = Process.GetProcessById(parentId))
                        parent.WaitForExit(15000);
                }
                catch (ArgumentException) { } // déjà fermé
            }
            string installDir = a.Get("--dir");
            bool allUsers = a.Has("--all-users");
            if (quiet)
            {
                try
                {
                    Engine.Uninstall(installDir, allUsers, a.Has("--remove-data"), target, null, ExePath, ChildMode.Auto);
                    Shutdown(0);
                }
                catch (Exception ex)
                {
                    Log.Write("Désinstallation silencieuse en échec : " + ex);
                    Shutdown(1);
                }
                return;
            }
            ShowWindow(new MainWindow(SetupMode.Uninstall, target, null, installDir, allUsers));
        }

        int QuietInstall(Args a, Target target, Payload payload)
        {
            var existing = Engine.FindExisting(target);
            string error = Engine.ValidateDir(a.Get("--dir") ?? existing?.Dir ?? Engine.DefaultDir, payload.UncompressedSize, out string dir, payload.LongestPath);
            if (error != null)
            {
                Log.Write("Installation silencieuse refusée : " + error);
                return 3;
            }
            try
            {
                var o = new InstallOptions
                {
                    Dir = dir,
                    MakeDefault = !a.Has("--no-default"),
                    StartWithWindows = !a.Has("--no-startup"),
                    DesktopShortcut = a.Has("--desktop"),
                    // Mise à jour silencieuse : Kadr garde son apparence et ses réglages
                    WriteChoices = existing == null
                };
                // Kadr s'appuie sur le .NET 10 de Microsoft : téléchargé et installé s'il manque (sauf --no-runtime)
                if (target.IsReal && !Runtime.IsInstalled && !a.Has("--no-runtime"))
                {
                    string installer = Runtime.Download(null, System.Threading.CancellationToken.None);
                    if (!Runtime.IsSignedByMicrosoft(installer)) { Log.Write("Runtime téléchargé sans signature de Microsoft : abandon"); return 4; }
                    int code = Runtime.Install(installer, quiet: true);
                    Engine.TryDelete(installer);
                    if (!Runtime.Succeeded(code) || !Runtime.IsInstalled) return 5;
                }
                Engine.Install(o, target, payload, null, ExePath, ChildMode.Auto);
                if (a.Has("--launch")) Engine.LaunchKadr(dir);
                return 0;
            }
            catch (Exception ex)
            {
                Log.Write("Installation silencieuse en échec : " + ex);
                return 1;
            }
        }

        /// <summary>Étape lancée par l'installateur (souvent en administrateur) : le résultat repart par un fichier.</summary>
        static int RunChild(Args a, Action step)
        {
            string resultFile = a.Get("--result");
            try
            {
                step();
                if (resultFile != null) File.WriteAllText(resultFile, "OK", Encoding.UTF8);
                return 0;
            }
            catch (Exception ex)
            {
                Log.Write("Étape séparée en échec : " + ex);
                string message = ex is SetupException ? ex.Message : "Erreur inattendue : " + ex.Message;
                try { if (resultFile != null) File.WriteAllText(resultFile, message, Encoding.UTF8); } catch { }
                return 1;
            }
        }

        void ShowWindow(Window w)
        {
            MainWindow = w;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            w.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _wizardMutex?.Dispose();
            if (_deleteSelfOnExit)
            {
                // La copie temporaire du désinstalleur s'efface une fois fermée.
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 > nul & del /f /q " + Engine.Quote(ExePath))
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
                catch { }
            }
            base.OnExit(e);
        }
    }

    /// <summary>Lecture simple des arguments : --nom [valeur].</summary>
    sealed class Args
    {
        readonly List<string> _args;
        public Args(string[] args) { _args = new List<string>(args); }

        public bool Has(string name) => _args.Exists(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));

        public string Get(string name)
        {
            int i = _args.FindIndex(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || i + 1 >= _args.Count || _args[i + 1].StartsWith("--")) return null;
            return _args[i + 1];
        }
    }
}
