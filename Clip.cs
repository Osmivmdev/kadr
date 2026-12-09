using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    /// <summary>Une vidéo ou un GIF qui vient d'être enregistré, encore dans le dossier temporaire.</summary>
    public sealed class RecordedClip
    {
        public string Path;
        public RecordKind Kind;
        public int Width, Height, Fps;
        public long DurationMs;
        /// <summary>Images réduites pour l'aperçu et la frise (instant en ms, image).</summary>
        public List<(long Time, BitmapSource Image)> Preview = new List<(long, BitmapSource)>();

        public bool IsVideo => Kind == RecordKind.Video;
        public string Extension => IsVideo ? ".mp4" : ".gif";
        public string Noun => IsVideo ? "vidéo" : "GIF";

        /// <summary>Image d'aperçu affichée à l'instant donné.</summary>
        public BitmapSource FrameAt(long timeMs)
        {
            if (Preview.Count == 0) return null;
            int lo = 0, hi = Preview.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Preview[mid].Time <= timeMs) lo = mid; else hi = mid - 1;
            }
            return Preview[lo].Image;
        }

        /// <summary>Lit un fichier déjà écrit (essais, ou si l'enregistreur n'a pas gardé d'aperçu).</summary>
        public static RecordedClip FromFile(string path, int fps = 30)
        {
            var clip = new RecordedClip { Path = path, Fps = fps, Kind = path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? RecordKind.Video : RecordKind.Gif };
            var collector = new PreviewCollector();
            if (clip.IsVideo)
            {
                using var video = new VideoReader(path);
                clip.Width = video.Width;
                clip.Height = video.Height;
                clip.DurationMs = (long)video.Duration.TotalMilliseconds;
                collector.Size(video.Width, video.Height);
                while (video.ReadFrame(out var t) is byte[] px) collector.Add(px, (long)t.TotalMilliseconds);
            }
            else
            {
                using var gif = new GifReader(path);
                clip.Width = gif.Width;
                clip.Height = gif.Height;
                collector.Size(gif.Width, gif.Height);
                foreach (var (px, t) in gif.Frames()) collector.Add(px, t);
                clip.DurationMs = gif.DurationMs;
            }
            clip.Preview = collector.Result();
            return clip;
        }
    }

    /// <summary>
    /// Garde une version réduite de chaque image pour l'aperçu du montage, sans dépasser un budget de mémoire :
    /// au-delà, une image sur deux est oubliée (l'aperçu devient moins fluide, jamais plus lourd).
    /// </summary>
    public sealed class PreviewCollector
    {
        const int MaxSide = 480;
        const long Budget = 160L << 20;
        int _w, _h, _pw, _ph, _step = 1, _seen;
        readonly List<(long Time, byte[] Px)> _frames = new List<(long, byte[])>();

        public void Size(int w, int h)
        {
            _w = w;
            _h = h;
            double f = Math.Min(1.0, (double)MaxSide / Math.Max(w, h));
            _pw = Math.Max(1, (int)Math.Round(w * f));
            _ph = Math.Max(1, (int)Math.Round(h * f));
        }

        int Cap => (int)Math.Max(60, Budget / ((long)_pw * _ph * 4));

        public void Add(byte[] bgra, long timeMs)
        {
            if (_seen++ % _step != 0) return;
            // Réduction au plus proche voisin, pixel par pixel (4 octets d'un coup) : rapide, sur le fil de capture
            var small = new byte[_pw * _ph * 4];
            var src = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(bgra.AsSpan());
            var dst = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(small.AsSpan());
            for (int y = 0; y < _ph; y++)
            {
                int row = y * _h / _ph * _w, o = y * _pw;
                for (int x = 0; x < _pw; x++) dst[o + x] = src[row + x * _w / _pw];
            }
            lock (_frames)
            {
                _frames.Add((timeMs, small));
                if (_frames.Count > Cap)
                {
                    for (int i = _frames.Count - 1; i > 0; i -= 2) _frames.RemoveAt(i);
                    _step *= 2;
                }
            }
        }

        public List<(long Time, BitmapSource Image)> Result()
        {
            lock (_frames)
                return _frames.Select(f =>
                {
                    var bmp = BitmapSource.Create(_pw, _ph, 96, 96, PixelFormats.Bgra32, null, f.Px, _pw * 4);
                    bmp.Freeze();
                    return (f.Time, (BitmapSource)bmp);
                }).ToList();
        }
    }

    /// <summary>Découpe, enregistrement, copie ou suppression d'un enregistrement.</summary>
    public static class ClipActions
    {
        /// <summary>Dossier des enregistrements pas encore enregistrés (et des copies) : vidé au démarrage de Kadr.</summary>
        public static string TempDir => System.IO.Path.Combine(Paths.Override ?? System.IO.Path.GetTempPath(), "Kadr-enregistrements");

        public static void CleanTemp()
        {
            try
            {
                if (!Directory.Exists(TempDir)) return;
                foreach (var f in Directory.GetFiles(TempDir))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f);
            }
            catch (Exception ex) { Log.Write("Nettoyage des enregistrements temporaires : " + ex.Message); }
        }

        /// <summary>Nouvel enregistrement : ce que les Réglages demandent (montage, enregistrer, copier).</summary>
        public static void Handle(RecordedClip clip, AppSettings s)
        {
            switch (s.AfterRecording)
            {
                case "save":
                    _ = SaveAsync(clip, 0, clip.DurationMs);
                    break;
                case "copy":
                    _ = CopyAsync(clip, 0, clip.DurationMs);
                    break;
                default:
                    ClipWindow.Open(clip);
                    break;
            }
        }

        public static async Task<string> SaveAsync(RecordedClip clip, long startMs, long endMs)
        {
            try
            {
                Directory.CreateDirectory(Paths.RecordDir);
                string name = System.IO.Path.GetFileNameWithoutExtension(clip.Path);
                string dest = Unique(Paths.RecordDir, name, clip.Extension);
                await ExportAsync(clip, startMs, endMs, dest, move: true);
                string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(dest));
                Toast.Show(clip.IsVideo ? "Vidéo enregistrée" : "GIF enregistré", $"{folder}\\{System.IO.Path.GetFileName(dest)} · {Recorder.FormatSize(new FileInfo(dest).Length)}",
                           4000, "Afficher", () => ImageActions.ShowInFolder(dest));
                Log.Write($"Enregistrement gardé : {dest} ({startMs}–{endMs} ms)");
                return dest;
            }
            catch (Exception ex)
            {
                Log.Write("Enregistrement du clip : " + ex);
                Toast.Show("Enregistrement impossible", ex.Message);
                return null;
            }
        }

        /// <summary>Copie le clip (ou l'extrait) sans l'enregistrer dans le dossier des vidéos.</summary>
        public static async Task<string> CopyAsync(RecordedClip clip, long startMs, long endMs)
        {
            try
            {
                string dest = clip.Path;
                if (!IsWhole(clip, startMs, endMs))
                {
                    dest = Unique(TempDir, System.IO.Path.GetFileNameWithoutExtension(clip.Path) + "_extrait", clip.Extension);
                    await ExportAsync(clip, startMs, endMs, dest, move: false);
                }
                ImageActions.CopyFile(dest);
                Toast.Show(clip.IsVideo ? "Vidéo copiée" : "GIF copié", "Collez-la dans une conversation, un e-mail ou un dossier. Rien n'est enregistré dans vos vidéos.", 4000);
                Log.Write($"Enregistrement copié sans être gardé : {dest}");
                return dest;
            }
            catch (Exception ex)
            {
                Log.Write("Copie du clip : " + ex);
                Toast.Show("Copie impossible", ex.Message);
                return null;
            }
        }

        public static void Delete(RecordedClip clip)
        {
            try { File.Delete(clip.Path); } catch (Exception ex) { Log.Write("Suppression du clip : " + ex.Message); }
            Log.Write("Enregistrement supprimé sans être gardé");
            Toast.Show(clip.IsVideo ? "Vidéo supprimée" : "GIF supprimé", "Rien n'a été enregistré.");
        }

        static bool IsWhole(RecordedClip clip, long startMs, long endMs) => startMs <= 0 && endMs >= clip.DurationMs - 1;

        /// <summary>Écrit l'extrait voulu dans dest (le fichier entier est simplement déplacé ou copié).</summary>
        public static async Task ExportAsync(RecordedClip clip, long startMs, long endMs, string dest, bool move)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
            if (IsWhole(clip, startMs, endMs))
            {
                if (move) { File.Move(clip.Path, dest); clip.Path = dest; }
                else File.Copy(clip.Path, dest, true);
                return;
            }
            if (clip.IsVideo) await TrimVideoAsync(clip, startMs, endMs, dest);
            else await Task.Run(() => GifReader.Trim(clip.Path, dest, startMs, endMs));
            if (move) { TryDelete(clip.Path); clip.Path = dest; }
        }

        /// <summary>
        /// Garde l'extrait [début, fin[ d'une vidéo : décodée puis réencodée par Windows (H.264, matériel quand il
        /// existe). La première image est celle affichée au début de l'extrait.
        /// </summary>
        public static Task TrimVideoAsync(RecordedClip clip, long startMs, long endMs, string dest) => Task.Run(() =>
        {
            using var reader = new VideoReader(clip.Path);
            using var writer = new VideoWriter(dest, reader.Width, reader.Height, Math.Max(1, clip.Fps));
            reader.Seek(TimeSpan.FromMilliseconds(startMs));
            byte[] shown = null;
            bool started = false;
            while (reader.ReadFrame(out var time) is byte[] px)
            {
                long t = (long)time.TotalMilliseconds;
                if (t <= startMs) { shown = px; continue; }
                if (!started) { writer.AddFrame(shown ?? px, 0); started = true; }
                if (t >= endMs) break;
                writer.AddFrame(px, t - startMs);
            }
            if (!started && shown != null) writer.AddFrame(shown, 0);
            writer.Finish(endMs - startMs);
        });

        static void TryDelete(string path) { try { File.Delete(path); } catch { } }

        public static string Unique(string folder, string name, string ext)
        {
            string path = System.IO.Path.Combine(folder, name + ext);
            for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(folder, $"{name} ({i}){ext}");
            return path;
        }
    }

    /// <summary>Lit un GIF image par image, images recomposées en entier (BGRA), avec leur instant.</summary>
    public sealed class GifReader : IDisposable
    {
        readonly FileStream _fs;
        readonly GifBitmapDecoder _dec;
        public int Width { get; }
        public int Height { get; }
        public long DurationMs { get; private set; }

        public GifReader(string path)
        {
            _fs = File.OpenRead(path);
            _dec = new GifBitmapDecoder(_fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            try
            {
                Width = Convert.ToInt32(_dec.Metadata.GetQuery("/logscrdesc/Width"));
                Height = Convert.ToInt32(_dec.Metadata.GetQuery("/logscrdesc/Height"));
            }
            catch
            {
                Width = _dec.Frames[0].PixelWidth;
                Height = _dec.Frames[0].PixelHeight;
            }
        }

        static int Query(BitmapMetadata m, string q)
        {
            try { return m?.GetQuery(q) is object v ? Convert.ToInt32(v) : 0; } catch { return 0; }
        }

        public IEnumerable<(byte[] Bgra, long TimeMs)> Frames()
        {
            var canvas = new byte[Width * Height * 4];
            long t = 0;
            foreach (var frame in _dec.Frames)
            {
                var md = frame.Metadata as BitmapMetadata;
                int left = Query(md, "/imgdesc/Left"), top = Query(md, "/imgdesc/Top");
                int delay = Query(md, "/grctlext/Delay"), disposal = Query(md, "/grctlext/Disposal");
                var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
                int fw = bgra.PixelWidth, fh = bgra.PixelHeight;
                var px = new byte[fw * fh * 4];
                bgra.CopyPixels(px, fw * 4, 0);
                byte[] restore = disposal == 3 ? (byte[])canvas.Clone() : null;
                for (int y = 0; y < fh; y++)
                {
                    int cy = top + y;
                    if (cy < 0 || cy >= Height) continue;
                    for (int x = 0; x < fw; x++)
                    {
                        int cx = left + x;
                        if (cx < 0 || cx >= Width) continue;
                        int s = (y * fw + x) * 4;
                        if (px[s + 3] < 128) continue; // pixel transparent : l'image d'avant reste visible
                        int d = (cy * Width + cx) * 4;
                        canvas[d] = px[s]; canvas[d + 1] = px[s + 1]; canvas[d + 2] = px[s + 2]; canvas[d + 3] = 255;
                    }
                }
                yield return ((byte[])canvas.Clone(), t);
                t += Math.Max(2, delay) * 10L;
                if (disposal == 2)
                    for (int y = Math.Max(0, top); y < Math.Min(Height, top + fh); y++)
                        Array.Clear(canvas, (y * Width + Math.Max(0, left)) * 4, (Math.Min(Width, left + fw) - Math.Max(0, left)) * 4);
                else if (restore != null) canvas = restore;
            }
            DurationMs = t;
        }

        /// <summary>Garde l'extrait [début, fin[ d'un GIF : la première image est celle affichée au début.</summary>
        public static void Trim(string src, string dest, long startMs, long endMs)
        {
            using var reader = new GifReader(src);
            using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            using var gif = new GifWriter(output, reader.Width, reader.Height);
            byte[] shown = null;
            bool started = false;
            foreach (var (px, t) in reader.Frames())
            {
                if (t <= startMs) { shown = px; continue; }
                if (!started) { gif.AddFrame(shown ?? px, 0); started = true; }
                if (t >= endMs) break;
                gif.AddFrame(px, t - startMs);
            }
            if (!started && shown != null) gif.AddFrame(shown, 0);
            gif.Finish(endMs - startMs);
        }

        public void Dispose() => _fs.Dispose();
    }
}
