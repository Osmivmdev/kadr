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
    /// <summary>A video or GIF that has just been recorded, still in the temporary folder.</summary>
    public sealed class RecordedClip
    {
        public string Path;
        public RecordKind Kind;
        public int Width, Height, Fps;
        public long DurationMs;
        /// <summary>Downscaled frames for the preview and the filmstrip (time in ms, image).</summary>
        public List<(long Time, BitmapSource Image)> Preview = new List<(long, BitmapSource)>();

        public bool IsVideo => Kind == RecordKind.Video;
        public string Extension => IsVideo ? ".mp4" : ".gif";
        public string Noun => IsVideo ? "vidéo" : "GIF";

        /// <summary>Preview frame shown at the given time.</summary>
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

        /// <summary>Reads a file already written (tests, or when the recorder kept no preview).</summary>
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
    /// Keeps a downscaled copy of each frame for the editor preview, within a memory budget:
    /// beyond it, every other frame is dropped (the preview gets less smooth, never heavier).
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
            // Nearest-neighbor downscale, pixel by pixel (4 bytes at a time): fast, on the capture thread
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

    /// <summary>Trimming, saving, copying or deleting a recording.</summary>
    public static class ClipActions
    {
        /// <summary>Folder of recordings not saved yet (and of copies): emptied when Kadr starts.</summary>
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

        /// <summary>New recording: what the Settings ask for (editor, save, copy).</summary>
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
                // Without the possible "(2)" from the temporary folder: it is computed again in the videos folder
                string name = System.Text.RegularExpressions.Regex.Replace(System.IO.Path.GetFileNameWithoutExtension(clip.Path), @" \(\d+\)$", "");
                string dest = Unique(Paths.RecordDir, name, clip.Extension);
                await ExportAsync(clip, startMs, endMs, dest, move: true);
                string folder = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(dest));
                Toast.Show(clip.IsVideo ? "Vidéo enregistrée" : "GIF enregistré", $"{folder}\\{System.IO.Path.GetFileName(dest)} · {Recorder.FormatSize(new FileInfo(dest).Length)}",
                           4000, "Afficher", () => ImageActions.ShowInFolder(dest));
                Log.Write($"Enregistrement gardé : {dest} ({startMs}–{endMs} ms)");
                ImageActions.RaiseHistoryChanged(dest); // the history lists the kept videos and GIFs too
                return dest;
            }
            catch (Exception ex)
            {
                Log.Write("Enregistrement du clip : " + ex);
                Toast.Show("Enregistrement impossible", ex.Message);
                return null;
            }
        }

        /// <summary>Copies the clip (or the excerpt) without saving it to the videos folder.</summary>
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

        /// <summary>Writes the wanted excerpt to dest (the whole file is simply moved or copied).</summary>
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
        /// Keeps the excerpt [start, end[ of a video: decoded then re-encoded by Windows (H.264, hardware when
        /// available). The first frame is the one shown at the start of the excerpt.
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

    /// <summary>Reads a GIF frame by frame, fully composited frames (BGRA), with their time.</summary>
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

        /// <summary>Size and length of a GIF from its metadata alone, without compositing its frames (history).</summary>
        public static (int Width, int Height, long DurationMs) Probe(string path)
        {
            using var fs = File.OpenRead(path);
            var dec = new GifBitmapDecoder(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            int w = Query(dec.Metadata, "/logscrdesc/Width"), h = Query(dec.Metadata, "/logscrdesc/Height");
            if (w <= 0 || h <= 0) { w = dec.Frames[0].PixelWidth; h = dec.Frames[0].PixelHeight; }
            long ms = 0;
            foreach (var frame in dec.Frames) ms += Math.Max(2, Query(frame.Metadata as BitmapMetadata, "/grctlext/Delay")) * 10L;
            return (w, h, ms);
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

        /// <summary>Keeps the excerpt [start, end[ of a GIF: the first frame is the one shown at the start.</summary>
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
