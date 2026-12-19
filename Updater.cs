using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kadr
{
    /// <summary>A Kadr version published on GitHub.</summary>
    public sealed class ReleaseInfo
    {
        public Version Version;
        public string Tag, Name, PageUrl, AssetName, AssetUrl, Sha256;
        public long Size;
        /// <summary>What's new, one line per item, without the Markdown formatting.</summary>
        public List<string> Notes = new List<string>();
    }

    /// <summary>
    /// Updates: Kadr's only connection to the Internet. Once, when Kadr starts (with the PC),
    /// it asks GitHub for the latest published version (no data sent, except Kadr's version).
    /// The downloaded installer is verified (SHA-256 provided by GitHub) before it runs.
    /// </summary>
    public static class Updater
    {
        public const string Repo = "Osmivmdev/kadr";
        public static string ReleasesPage => $"https://github.com/{Repo}/releases/latest";

        static readonly HttpClient Http = CreateClient();

        /// <summary>Result of the last check, for the Settings.</summary>
        public static string LastStatus { get; private set; }
        public static DateTime? LastCheck { get; private set; }
        /// <summary>The last check failed for lack of network (at PC startup it sometimes comes up after Kadr).</summary>
        public static bool LastFailedNetwork { get; private set; }
        /// <summary>Latest version found that is newer than this one (null: Kadr is up to date).</summary>
        public static ReleaseInfo Available { get; private set; }

        public static Version Current => Version.TryParse(App.Version, out var v) ? v : new Version(0, 0, 0);

        static HttpClient CreateClient()
        {
            var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(30) };
            // GitHub requires a User-Agent: the app name and its version, nothing else.
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Kadr/" + App.Version);
            return c;
        }

        /// <summary>Asks GitHub for the latest version. Returns it if it is newer, otherwise null.</summary>
        public static async Task<ReleaseInfo> CheckAsync(CancellationToken ct = default)
        {
            LastCheck = DateTime.Now;
            LastFailedNetwork = false;
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                using var resp = await Http.SendAsync(req, ct);
                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    LastStatus = "Aucune version publique de Kadr sur GitHub pour l'instant.";
                    Log.Write("Mises à jour : aucune version publique sur GitHub (404)");
                    return Available = null;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    LastStatus = $"GitHub ne répond pas pour l'instant ({(int)resp.StatusCode}).";
                    Log.Write($"Mises à jour : GitHub répond {(int)resp.StatusCode}");
                    return Available;
                }
                var latest = Parse(await resp.Content.ReadAsStringAsync(ct));
                if (latest == null) { LastStatus = "Réponse de GitHub illisible."; return Available = null; }
                Available = latest.Version > Current ? latest : null;
                LastStatus = Available != null ? $"Kadr {latest.Version.ToString(3)} est disponible." : $"Kadr est à jour ({Current.ToString(3)}).";
                Log.Write($"Mises à jour : dernière version {latest.Version.ToString(3)}");
                return Available;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is IOException)
            {
                LastFailedNetwork = true;
                LastStatus = "Pas de connexion à GitHub pour l'instant.";
                Log.Write("Mises à jour : " + ex.GetBaseException().Message);
                return Available;
            }
        }

        /// <summary>Reads the GitHub API answer (latest release); null if it does not fit.</summary>
        public static ReleaseInfo Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var p) && p.ValueKind == JsonValueKind.True) return null;
            string tag = Str(root, "tag_name");
            if (tag == null || !Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;
            string body = Str(root, "body") ?? "";
            var r = new ReleaseInfo
            {
                Version = new Version(version.Major, version.Minor, Math.Max(0, version.Build)),
                Tag = tag,
                Name = Str(root, "name") ?? "Kadr " + tag.TrimStart('v'),
                PageUrl = Str(root, "html_url") is string page && page.StartsWith($"https://github.com/{Repo}/", StringComparison.OrdinalIgnoreCase) ? page : ReleasesPage,
                Notes = Notes(body)
            };
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = Str(a, "name") ?? "";
                    if (!Regex.IsMatch(name, @"^Kadr-Setup-[\d.]+\.exe$", RegexOptions.IgnoreCase)) continue;
                    r.AssetName = name;
                    r.AssetUrl = Str(a, "browser_download_url");
                    r.Size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
                    string digest = Str(a, "digest");
                    if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) r.Sha256 = digest.Substring(7).ToLowerInvariant();
                    break;
                }
            }
            // No digest from GitHub: use the one written in the release notes ("Vérification" block)
            if (r.Sha256 == null)
            {
                var m = Regex.Match(body, @"\b([0-9a-fA-F]{64})\b");
                if (m.Success) r.Sha256 = m.Groups[1].Value.ToLowerInvariant();
            }
            return r;
        }

        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        /// <summary>The items of the "What's new" (or "Nouveautés") part of the notes, or of the whole text, without Markdown.</summary>
        public static List<string> Notes(string body)
        {
            var lines = body.Replace("\r", "").Split('\n');
            int start = Array.FindIndex(lines, l => Regex.IsMatch(l, @"^#+\s*(Nouveaut|What.?s new)", RegexOptions.IgnoreCase));
            var list = new List<string>();
            for (int i = start < 0 ? 0 : start + 1; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                if (start >= 0 && l.StartsWith("#")) break;
                if (!l.StartsWith("- ") && !l.StartsWith("* ")) continue;
                l = l.Substring(2);
                l = Regex.Replace(l, @"!\[[^\]]*\]\([^)]*\)", "");
                l = Regex.Replace(l, @"\[([^\]]*)\]\([^)]*\)", "$1");
                l = l.Replace("**", "").Replace("`", "").Trim();
                if (l.Length > 0) list.Add(l);
            }
            return list;
        }

        /// <summary>The address really comes from Kadr's releases on GitHub.</summary>
        public static bool IsTrustedAsset(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && u.AbsolutePath.StartsWith($"/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase);

        /// <summary>For the self-test: a local server instead of GitHub.</summary>
        internal static Func<string, bool> TestAllowUrl;

        public static string Sha256Of(string path)
        {
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }

        /// <summary>Downloads the installer of the version and verifies its digest. Returns its path.</summary>
        public static async Task<string> DownloadAsync(ReleaseInfo r, IProgress<double> progress, CancellationToken ct)
        {
            if (r.AssetUrl == null || !(IsTrustedAsset(r.AssetUrl) || TestAllowUrl?.Invoke(r.AssetUrl) == true)) throw new InvalidOperationException("L'installateur de cette version est introuvable sur GitHub.");
            if (r.Sha256 == null) throw new InvalidOperationException("GitHub ne donne pas l'empreinte de l'installateur : il ne sera pas lancé.");
            string dir = Path.Combine(Path.GetTempPath(), "Kadr-maj");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, r.AssetName);
            string part = path + ".part";
            using (var resp = await Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? r.Size;
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
                }
            }
            if (!Sha256Of(part).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch { }
                throw new InvalidOperationException("L'installateur téléchargé ne correspond pas à l'empreinte publiée : il a été supprimé.");
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(part, path);
            return path;
        }

        /// <summary>
        /// Runs the installer as a silent update: it closes Kadr, updates it in place
        /// (settings, captures and shortcuts kept), then starts it again.
        /// </summary>
        public static void Install(string installer, AppSettings s)
        {
            var args = new StringBuilder("--quiet --launch");
            if (!TrayIcon.IsStartupEnabled()) args.Append(" --no-startup");
            if (!s.ForcePrintScreen) args.Append(" --no-default");
            Log.Write($"Mise à jour : lancement de {Path.GetFileName(installer)} {args}");
            Process.Start(new ProcessStartInfo(installer, args.ToString()) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(installer) });
        }

        public static void OpenPage(string url = null)
        {
            try { Process.Start(new ProcessStartInfo(url ?? ReleasesPage) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Page des versions : " + ex.Message); }
        }
    }
}
