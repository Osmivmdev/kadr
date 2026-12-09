using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using Microsoft.Win32;

namespace KadrSetup
{
    /// <summary>
    /// .NET Desktop Runtime de Microsoft : Kadr s'en sert au lieu d'embarquer son propre .NET (installateur de
    /// quelques Mo au lieu de 72). S'il manque, l'installateur le télécharge chez Microsoft, vérifie la signature
    /// de Microsoft, puis l'installe. Kadr lui-même ne se connecte jamais à Internet.
    /// </summary>
    public static class Runtime
    {
        public const int Major = 10;
        public const string Name = ".NET 10 Desktop Runtime";
        /// <summary>Lien officiel de Microsoft vers la dernière version 10.0.x (x64).</summary>
        public const string DownloadUrl = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
        public const long ApproxSize = 60L << 20;

        /// <summary>Pour l'autotest : force la réponse de IsInstalled.</summary>
        internal static bool? Override;

        /// <summary>Version installée de Microsoft.WindowsDesktop.App (10 ou plus récente), ou null.</summary>
        public static string InstalledVersion()
        {
            if (Override == false) return null;
            if (Override == true) return "10.0.0";
            Version best = null;
            void Consider(string v)
            {
                if (Version.TryParse(v.Split('-')[0], out var parsed) && parsed.Major >= Major && (best == null || parsed > best)) best = parsed;
            }
            try
            {
                // Emplacement noté par l'installation de .NET (x64)
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                           .OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App"))
                    if (k != null) foreach (var v in k.GetValueNames()) Consider(v);
            }
            catch { }
            try
            {
                string dir = Path.Combine(InstallRoot(), "shared", "Microsoft.WindowsDesktop.App");
                if (Directory.Exists(dir))
                    foreach (var d in Directory.GetDirectories(dir))
                        if (File.Exists(Path.Combine(d, "PresentationFramework.dll"))) Consider(Path.GetFileName(d));
            }
            catch { }
            return best?.ToString(3);
        }

        public static bool IsInstalled => InstalledVersion() != null;

        static string InstallRoot()
        {
            try
            {
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64"))
                    if (k?.GetValue("InstallLocation") is string loc && Directory.Exists(loc)) return loc;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        }

        /// <summary>Télécharge l'installateur de Microsoft ; renvoie son chemin.</summary>
        public static string Download(Action<long, long> progress, CancellationToken cancel)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string dir = Path.Combine(Path.GetTempPath(), "Kadr-Setup");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "windowsdesktop-runtime-win-x64.exe");
            var req = (HttpWebRequest)WebRequest.Create(DownloadUrl);
            req.UserAgent = "KadrSetup";
            req.AllowAutoRedirect = true;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : ApproxSize, done = 0;
                var buffer = new byte[1 << 16];
                int n;
                while ((n = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    dst.Write(buffer, 0, n);
                    done += n;
                    progress?.Invoke(done, total);
                }
            }
            Log.Write($"{Name} téléchargé : {new FileInfo(path).Length} octets");
            return path;
        }

        /// <summary>Le fichier porte une signature Authenticode valide, et c'est celle de Microsoft.</summary>
        public static bool IsSignedByMicrosoft(string path)
        {
            try
            {
                if (!Native.VerifyAuthenticode(path)) return false;
                var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
                return cert.Subject.Contains("O=Microsoft Corporation");
            }
            catch { return false; }
        }

        /// <summary>Installe le runtime (Windows demande les droits administrateur). Renvoie le code de sortie.</summary>
        public static int Install(string installer, bool quiet)
        {
            var psi = new ProcessStartInfo(installer, "/install /quiet /norestart") { UseShellExecute = true, Verb = "runas" };
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                Log.Write($"Installation de {Name} : code {p.ExitCode}");
                return p.ExitCode;
            }
        }

        /// <summary>0 : installé ; 3010 : installé, redémarrage conseillé ; 1638 : déjà présent.</summary>
        public static bool Succeeded(int code) => code == 0 || code == 3010 || code == 1638 || code == 1641;
    }
}
