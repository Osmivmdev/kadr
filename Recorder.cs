using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace Kadr
{
    public enum RecordKind { Video, Gif }

    /// <summary>Destination des images enregistrées (MP4 ou GIF).</summary>
    public interface IFrameSink
    {
        /// <summary>Faux si l'encodeur est en retard (l'image est alors sautée).</summary>
        bool Add(byte[] bgra, long timeMs);
        Task FinishAsync(long endTimeMs);
        void Abort();
    }

    /// <summary>
    /// Vidéo MP4 (H.264) avec l'encodeur de Windows (matériel quand il existe) :
    /// les images passent par une MediaStreamSource que MediaTranscoder lit au fil de l'eau.
    /// </summary>
    public sealed class Mp4Sink : IFrameSink
    {
        static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        readonly BlockingCollection<(byte[] Data, long Time)> _queue = new BlockingCollection<(byte[], long)>(90);
        readonly Task _transcode;
        readonly CancellationTokenSource _abort = new CancellationTokenSource();

        public Mp4Sink(string path, int width, int height, int fps)
        {
            var props = VideoEncodingProperties.CreateUncompressed(MediaEncodingSubtypes.Bgra8, (uint)width, (uint)height);
            // Pas positif = image de haut en bas (sinon Media Foundation la lit à l'envers, comme un BMP)
            props.Properties[MF_MT_DEFAULT_STRIDE] = (uint)(width * 4);
            var source = new MediaStreamSource(new VideoStreamDescriptor(props)) { BufferTime = TimeSpan.Zero, CanSeek = false };
            source.Starting += (s, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
            source.SampleRequested += OnSampleRequested;

            var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
            profile.Audio = null;
            profile.Video.Width = (uint)width;
            profile.Video.Height = (uint)height;
            profile.Video.FrameRate.Numerator = (uint)fps;
            profile.Video.FrameRate.Denominator = 1;
            profile.Video.PixelAspectRatio.Numerator = 1;
            profile.Video.PixelAspectRatio.Denominator = 1;
            profile.Video.Bitrate = (uint)Math.Clamp((long)width * height * fps / 6, 1_500_000, 24_000_000);

            _transcode = Task.Run(async () =>
            {
                string dir = System.IO.Path.GetDirectoryName(path);
                Directory.CreateDirectory(dir);
                var folder = await StorageFolder.GetFolderFromPathAsync(dir);
                var file = await folder.CreateFileAsync(System.IO.Path.GetFileName(path), CreationCollisionOption.ReplaceExisting);
                using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
                var transcoder = new MediaTranscoder { HardwareAccelerationEnabled = true };
                var prepared = await transcoder.PrepareMediaStreamSourceTranscodeAsync(source, stream, profile);
                if (!prepared.CanTranscode) throw new InvalidOperationException("Encodage vidéo impossible : " + prepared.FailureReason);
                await prepared.TranscodeAsync();
            });
            // Une panne de l'encodeur doit se voir tout de suite dans le journal, pas seulement à l'arrêt.
            _transcode.ContinueWith(t => Log.Write("Encodeur vidéo en échec : " + t.Exception?.GetBaseException()), TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>L'encodeur a échoué (le fichier ne pourra pas être écrit).</summary>
        public bool Failed => _transcode.IsFaulted;

        void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
        {
            var request = args.Request;
            var deferral = request.GetDeferral();
            Task.Run(() =>
            {
                try
                {
                    while (true)
                    {
                        if (_queue.TryTake(out var frame, 450, _abort.Token))
                        {
                            request.Sample = MediaStreamSample.CreateFromBuffer(frame.Data.AsBuffer(), TimeSpan.FromMilliseconds(frame.Time));
                            break;
                        }
                        if (_queue.IsCompleted) { request.Sample = null; break; }
                        request.ReportSampleProgress(0); // en pause : on reste en attente
                    }
                }
                catch (OperationCanceledException) { request.Sample = null; }
                catch (Exception ex) { Log.Write("Vidéo, image : " + ex.Message); request.Sample = null; }
                finally { deferral.Complete(); }
            });
        }

        public bool Add(byte[] bgra, long timeMs) => !_queue.IsAddingCompleted && _queue.TryAdd((bgra, timeMs));

        public async Task FinishAsync(long endTimeMs)
        {
            _queue.CompleteAdding();
            await _transcode;
        }

        public void Abort()
        {
            _queue.CompleteAdding();
            _abort.Cancel();
        }
    }

    /// <summary>GIF animé, encodé au fil de l'eau sur un fil à part.</summary>
    public sealed class GifSink : IFrameSink
    {
        readonly BlockingCollection<(byte[] Data, long Time)> _queue = new BlockingCollection<(byte[], long)>(6);
        readonly Task _worker;
        readonly GifWriter _gif;
        long _end;

        public GifSink(string path, int width, int height)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            _gif = new GifWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16), width, height);
            _worker = Task.Run(() =>
            {
                foreach (var (data, time) in _queue.GetConsumingEnumerable()) _gif.AddFrame(data, time);
                _gif.Finish(_end);
                _gif.Dispose();
            });
        }

        public bool Add(byte[] bgra, long timeMs) => !_queue.IsAddingCompleted && _queue.TryAdd((bgra, timeMs));

        public async Task FinishAsync(long endTimeMs)
        {
            _end = endTimeMs;
            _queue.CompleteAdding();
            await _worker;
        }

        public void Abort()
        {
            _queue.CompleteAdding();
            try { _worker.Wait(3000); } catch { }
        }
    }

    /// <summary>Enregistrement d'une zone de l'écran : cadre pointillé, barre de contrôle, capture régulière.</summary>
    public sealed class Recorder
    {
        public static Recorder Current { get; private set; }

        readonly Int32Rect _zone;
        readonly RecordKind _kind;
        readonly AppSettings _s;
        readonly string _path;
        readonly IFrameSink _sink;
        readonly Stopwatch _clock = new Stopwatch();
        readonly ZoneFrame _frame;
        readonly FloatingPill _bar;
        readonly DispatcherTimer _tick;
        Thread _thread;
        volatile bool _stop, _paused;
        long _pausedMs, _pauseStart;
        int _frames, _dropped;

        Recorder(Int32Rect zone, RecordKind kind, AppSettings s)
        {
            _kind = kind;
            _s = s;
            // H.264 demande des dimensions paires
            _zone = kind == RecordKind.Video ? new Int32Rect(zone.X, zone.Y, Math.Max(2, zone.Width & ~1), Math.Max(2, zone.Height & ~1)) : zone;
            string name = ImageActions.DefaultName(DateTime.Now) + (kind == RecordKind.Video ? ".mp4" : ".gif");
            _path = System.IO.Path.Combine(Paths.RecordDir, name);
            _sink = kind == RecordKind.Video ? new Mp4Sink(_path, _zone.Width, _zone.Height, s.VideoFps) : new GifSink(_path, _zone.Width, _zone.Height);

            _frame = new ZoneFrame(_zone);
            _bar = new FloatingPill(_zone, kind == RecordKind.Video ? "Enregistrement vidéo" : "Enregistrement GIF", "00:00", Icons.Record);
            var pause = PillButton(Icons.Pause, "Pause");
            pause.Click += (o, e) => TogglePause(pause);
            var stop = PillButton(null, "Terminer et enregistrer le fichier (ou de nouveau le raccourci)");
            stop.Click += (o, e) => Stop();
            var cancel = PillButton(Icons.Close, "Annuler : rien n'est enregistré");
            cancel.Click += (o, e) => Cancel();
            _bar.Buttons.Children.Add(pause);
            _bar.Buttons.Children.Add(stop);
            _bar.Buttons.Children.Add(cancel);
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _tick.Tick += (o, e) => _bar.SetDetail(Elapsed.ToString(@"mm\:ss") + (_paused ? " · en pause" : ""));
        }

        static Button PillButton(string icon, string tip)
        {
            if (icon == null)
            {
                // Bouton principal : carré rouge + « Terminer »
                var sq = new Rectangle { Width = 10, Height = 10, RadiusX = 2.5, RadiusY = 2.5, Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(sq);
                sp.Children.Add(new TextBlock { Text = "Terminer", Margin = new Thickness(7, 0, 0, 0), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                var main = new Button { Content = sp, ToolTip = tip, Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(4, 0, 4, 0) };
                main.SetResourceReference(FrameworkElement.StyleProperty, "KadrActionButton");
                main.SetResourceReference(Control.BackgroundProperty, "KadrDanger");
                return main;
            }
            var b = new Button { Content = Icons.Make(icon, 16), ToolTip = tip, Width = 32, Height = 32 };
            b.SetResourceReference(FrameworkElement.StyleProperty, "KadrIconButton");
            return b;
        }

        TimeSpan Elapsed => TimeSpan.FromMilliseconds(Math.Max(0, _clock.ElapsedMilliseconds - _pausedMs - (_paused ? _clock.ElapsedMilliseconds - _pauseStart : 0)));

        public static void Start(Int32Rect zone, RecordKind kind, AppSettings s)
        {
            if (Current != null) { Current.Stop(); return; }
            if (zone.Width < 16 || zone.Height < 16) { Toast.Show("Zone trop petite", "Tracez une zone d'au moins 16 × 16 pixels."); return; }
            try
            {
                Current = new Recorder(zone, kind, s);
                Current.Begin();
            }
            catch (Exception ex)
            {
                Current = null;
                Log.Write("Enregistrement impossible : " + ex);
                Toast.Show("Enregistrement impossible", ex.Message);
            }
        }

        void Begin()
        {
            _frame.Show();
            _bar.Show();
            _tick.Start();
            _clock.Start();
            int fps = _kind == RecordKind.Video ? _s.VideoFps : _s.GifFps;
            bool cursor = _s.RecordCursor;
            _thread = new Thread(() => Loop(fps, cursor)) { IsBackground = true, Name = "Kadr enregistrement", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            Log.Write($"Enregistrement {_kind} : {_zone.Width}×{_zone.Height} à {fps} i/s → {_path}");
        }

        void Loop(int fps, bool cursor)
        {
            using var grab = new RegionGrabber(_zone);
            double interval = 1000.0 / fps;
            long next = 0;
            while (!_stop)
            {
                if (_paused) { Thread.Sleep(30); continue; }
                long now = _clock.ElapsedMilliseconds - _pausedMs;
                if (now < next) { Thread.Sleep((int)Math.Max(1, Math.Min(15, next - now))); continue; }
                var px = grab.Grab(cursor);
                if (_sink.Add(px, now)) _frames++; else _dropped++;
                next += (long)interval;
                if (next < now - interval * 3) next = now; // retard : on ne rattrape pas
            }
        }

        void TogglePause(Button b)
        {
            if (!_paused) { _pauseStart = _clock.ElapsedMilliseconds; _paused = true; b.ToolTip = "Reprendre"; }
            else { _pausedMs += _clock.ElapsedMilliseconds - _pauseStart; _paused = false; b.ToolTip = "Pause"; }
        }

        public async void Stop()
        {
            if (_stop) return;
            if (_paused) TogglePause(new Button());
            _stop = true;
            long end = _clock.ElapsedMilliseconds - _pausedMs;
            _thread?.Join(2000);
            _tick.Stop();
            _frame.Close();
            _bar.SetTitle(_kind == RecordKind.Video ? "Finalisation de la vidéo…" : "Finalisation du GIF…");
            _bar.Buttons.Children.Clear();
            try
            {
                await _sink.FinishAsync(end);
                _bar.Close();
                Current = null;
                var size = new FileInfo(_path).Length;
                Log.Write($"Enregistrement terminé : {_frames} images ({_dropped} sautées), {end / 1000.0:0.0} s, {size / 1024} Ko");
                string detail = $"{_zone.Width} × {_zone.Height} px · {TimeSpan.FromMilliseconds(end):mm\\:ss} · {FormatSize(size)}";
                Finished?.Invoke(_path, _frames, end);
                if (ShowResult) ResultWindow.ShowFile(_path, _kind == RecordKind.Video ? "Vidéo enregistrée" : "GIF enregistré", detail);
            }
            catch (Exception ex)
            {
                _bar.Close();
                Current = null;
                Log.Write("Finalisation de l'enregistrement : " + ex);
                Toast.Show("Enregistrement perdu", ex.Message);
                Finished?.Invoke(null, _frames, end);
            }
        }

        /// <summary>Pour les essais : fichier écrit (null en cas d'échec), images, durée en ms.</summary>
        internal static event Action<string, int, long> Finished;
        internal static bool ShowResult = true;

        public void Cancel()
        {
            Log.Write($"Enregistrement annulé après {Elapsed.TotalSeconds:0.0} s ({_frames} images)");
            _stop = true;
            _thread?.Join(2000);
            _tick.Stop();
            _sink.Abort();
            _frame.Close();
            _bar.Close();
            Current = null;
            Task.Run(async () => { await Task.Delay(1500); try { File.Delete(_path); } catch { } });
            Toast.Show("Enregistrement annulé", null);
        }

        public static string FormatSize(long bytes) => bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.0} Mo" : $"{Math.Max(1, bytes / 1024)} Ko";
    }

    /// <summary>Cadre pointillé autour de la zone enregistrée : traversé par les clics, absent de l'enregistrement.</summary>
    sealed class ZoneFrame : Window
    {
        readonly Int32Rect _zone;
        const int Border = 3;

        public ZoneFrame(Int32Rect zone)
        {
            _zone = zone;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Title = "Kadr";
            var rect = new Rectangle { StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, Margin = new Thickness(1) };
            rect.SetResourceReference(Shape.StrokeProperty, "KadrDanger");
            Content = rect;
            Left = -10000;
            Top = -10000;
            Width = Height = 50;
            SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                Native.MakeClickThrough(hwnd);
                Native.ExcludeFromCapture(hwnd);
                Place();
            };
            ContentRendered += (s, e) => Place();
        }

        void Place()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _zone.X - Border, _zone.Y - Border, _zone.Width + 2 * Border, _zone.Height + 2 * Border, Native.SWP_NOACTIVATE);
        }
    }
}
