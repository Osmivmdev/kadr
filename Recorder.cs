using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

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
    /// Vidéo MP4 (H.264) avec l'encodeur de Windows (matériel quand il existe), par Media Foundation :
    /// les images sont encodées au fil de l'eau sur un fil à part.
    /// </summary>
    public sealed class Mp4Sink : IFrameSink
    {
        readonly BlockingCollection<(byte[] Data, long Time)> _queue = new BlockingCollection<(byte[], long)>(90);
        readonly Task _worker;
        volatile bool _abort;
        long _end;

        public Mp4Sink(string path, int width, int height, int fps)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            _worker = Task.Run(() =>
            {
                using var video = new VideoWriter(path, width, height, fps);
                foreach (var (data, time) in _queue.GetConsumingEnumerable())
                {
                    if (_abort) return;
                    video.AddFrame(data, time);
                }
                if (!_abort) video.Finish(_end);
            });
            // Une panne de l'encodeur doit se voir tout de suite dans le journal, pas seulement à l'arrêt.
            _worker.ContinueWith(t => Log.Write("Encodeur vidéo en échec : " + t.Exception?.GetBaseException()), TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>L'encodeur a échoué (le fichier ne pourra pas être écrit).</summary>
        public bool Failed => _worker.IsFaulted;

        public bool Add(byte[] bgra, long timeMs) => !_queue.IsAddingCompleted && !_worker.IsFaulted && _queue.TryAdd((bgra, timeMs));

        public async Task FinishAsync(long endTimeMs)
        {
            _end = endTimeMs;
            _queue.CompleteAdding();
            await _worker;
        }

        public void Abort()
        {
            _abort = true;
            _queue.CompleteAdding();
            try { _worker.Wait(3000); } catch { }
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
        readonly PreviewCollector _preview = new PreviewCollector();
        /// <summary>Clics et raccourcis dessinés dans les images (selon les réglages).</summary>
        InputOverlay _input;
        int _fps;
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
            // Dossier temporaire : rien n'arrive dans les vidéos tant que l'utilisateur ne l'a pas choisi
            _path = System.IO.Path.Combine(ClipActions.TempDir, name);
            _preview.Size(_zone.Width, _zone.Height);
            _sink = kind == RecordKind.Video ? new Mp4Sink(_path, _zone.Width, _zone.Height, s.VideoFps) : new GifSink(_path, _zone.Width, _zone.Height);

            _frame = new ZoneFrame(_zone);
            _bar = new FloatingPill(_zone, kind == RecordKind.Video ? "Enregistrement vidéo" : "Enregistrement GIF", "00:00", Icons.Record);
            var pause = PillButton(Icons.Pause, "Pause");
            pause.Click += (o, e) => TogglePause(pause);
            var stop = PillButton(null, "Terminer, puis couper, copier ou enregistrer (ou de nouveau le raccourci)");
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

        /// <summary>Pour les essais : les clics et touches de l'enregistrement en cours.</summary>
        internal InputOverlay Input => _input;

        internal TimeSpan Elapsed => TimeSpan.FromMilliseconds(Math.Max(0, _clock.ElapsedMilliseconds - _pausedMs - (_paused ? _clock.ElapsedMilliseconds - _pauseStart : 0)));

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
            int fps = _fps = _kind == RecordKind.Video ? _s.VideoFps : _s.GifFps;
            bool cursor = _s.RecordCursor;
            if (_s.RecordClicks || _s.RecordKeys)
            {
                _input = new InputOverlay(_zone, _s.RecordClicks, _s.RecordKeys, Dispatcher.CurrentDispatcher);
                _input.Start();
            }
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
                _input?.Draw(px, _zone.Width, _zone.Height);
                if (_sink.Add(px, now)) { _frames++; _preview.Add(px, now); } else _dropped++;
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
            _input?.Dispose();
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
                var clip = new RecordedClip { Path = _path, Kind = _kind, Width = _zone.Width, Height = _zone.Height, Fps = _fps, DurationMs = end, Preview = _preview.Result() };
                Finished?.Invoke(_path, _frames, end);
                if (ShowResult) ClipActions.Handle(clip, _s);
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
            _input?.Dispose();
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
