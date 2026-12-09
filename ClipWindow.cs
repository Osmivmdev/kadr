using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Montage d'un enregistrement : aperçu, frise pour ne garder qu'un extrait, puis Enregistrer, Copier (sans
    /// rien enregistrer) ou Supprimer. Fermer la fenêtre enregistre, pour ne jamais perdre un enregistrement.
    /// </summary>
    public sealed class ClipWindow : MacWindow
    {
        readonly RecordedClip _clip;
        readonly TrimBar _bar;
        readonly Image _poster;
        readonly MediaElement _media;
        readonly TextBlock _detail, _range, _time;
        readonly Button _play, _save, _copy, _delete;
        readonly DispatcherTimer _timer;
        readonly Stopwatch _clock = new Stopwatch();
        long _clockBase;
        bool _playing, _done, _busy;

        public static ClipWindow Current { get; private set; }

        ClipWindow(RecordedClip clip)
        {
            _clip = clip;
            Title = "Kadr · Montage";
            Width = 900;
            Height = 690;
            MinWidth = 640;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel { Margin = new Thickness(96, 12, 24, 12) };
            head.Children.Add(Ui.Title(clip.IsVideo ? "Nouvelle vidéo" : "Nouveau GIF", 16));
            _detail = Ui.Text("", 12, null, "KadrMuted");
            head.Children.Add(_detail);
            root.Children.Add(head);

            // Aperçu : image réduite (toujours), la vraie vidéo par-dessus quand elle joue
            var stage = new Border { Margin = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(10), ClipToBounds = true, Cursor = Cursors.Hand };
            stage.SetResourceReference(Border.BackgroundProperty, "KadrField");
            var stageGrid = new Grid { Margin = new Thickness(14) };
            _poster = new Image { Stretch = Stretch.Uniform, MaxWidth = clip.Width, MaxHeight = clip.Height };
            RenderOptions.SetBitmapScalingMode(_poster, BitmapScalingMode.HighQuality);
            stageGrid.Children.Add(_poster);
            if (clip.IsVideo)
            {
                _media = new MediaElement { LoadedBehavior = MediaState.Manual, ScrubbingEnabled = true, IsMuted = true, Stretch = Stretch.Uniform, MaxWidth = clip.Width, MaxHeight = clip.Height, Opacity = 0 };
                _media.MediaOpened += (s, e) => { _media.Pause(); Seek(_bar.Position); _media.Opacity = 1; };
                stageGrid.Children.Add(_media);
            }
            stage.Child = stageGrid;
            stage.MouseLeftButtonUp += (s, e) => TogglePlay();
            Grid.SetRow(stage, 1);
            root.Children.Add(stage);

            // Lecture + frise
            var timeline = new Grid { Margin = new Thickness(20, 14, 20, 0) };
            timeline.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            timeline.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            timeline.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            timeline.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _play = new Button { Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0), ToolTip = "Lire l'extrait (Espace)", VerticalAlignment = VerticalAlignment.Center };
            _play.SetResourceReference(StyleProperty, "KadrIconButton");
            _play.Click += (s, e) => TogglePlay();
            timeline.Children.Add(_play);
            _bar = new TrimBar(clip) { Height = 58 };
            _bar.PositionChanged += () => { if (!_playing) Seek(_bar.Position); UpdateLabels(); };
            _bar.RangeChanged += () => { if (!_playing) Seek(_bar.Position); UpdateLabels(); };
            Grid.SetColumn(_bar, 1);
            timeline.Children.Add(_bar);

            var info = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
            Grid.SetColumn(info, 1);
            Grid.SetRow(info, 1);
            _time = Ui.Text("", 12, null, "KadrMuted");
            _time.VerticalAlignment = VerticalAlignment.Center;
            info.Children.Add(_time);
            var presets = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(presets, Dock.Right);
            presets.Children.Add(Ui.Text("Garder", 12, null, "KadrMuted"));
            ((TextBlock)presets.Children[0]).Margin = new Thickness(0, 0, 8, 0);
            ((TextBlock)presets.Children[0]).VerticalAlignment = VerticalAlignment.Center;
            foreach (var (label, sec) in new[] { ("Tout", 0), ("3 s", 3), ("5 s", 5), ("10 s", 10) })
            {
                if (sec > 0 && sec * 1000 >= clip.DurationMs) continue;
                var chip = Ui.Button(label, () => Keep(sec), "MacButton");
                chip.Padding = new Thickness(10, 0, 10, 0);
                chip.Margin = new Thickness(0, 0, 6, 0);
                chip.ToolTip = sec == 0 ? "Garder tout l'enregistrement" : $"Garder {sec} secondes à partir de la tête de lecture";
                presets.Children.Add(chip);
            }
            info.Children.Add(presets);
            _range = Ui.Text("", 12, FontWeights.SemiBold);
            _range.VerticalAlignment = VerticalAlignment.Center;
            _range.Margin = new Thickness(18, 0, 0, 0);
            info.Children.Add(_range);
            timeline.Children.Add(info);
            Grid.SetRow(timeline, 2);
            root.Children.Add(timeline);

            // Actions
            var actions = new DockPanel { Margin = new Thickness(20, 16, 20, 18), LastChildFill = false };
            _delete = Ui.Button("Supprimer", Delete, "MacButton", Icons.Trash);
            _delete.ToolTip = "Jeter l'enregistrement : rien n'est gardé (Suppr)";
            _delete.SetResourceReference(ForegroundProperty, "KadrDanger");
            actions.Children.Add(_delete);
            _save = Ui.Button("Enregistrer", Save, "MacPrimaryButton", Icons.Save);
            _save.IsDefault = true;
            _save.ToolTip = "Ranger l'extrait dans " + Path.GetFileName(Paths.RecordDir) + " (Entrée)";
            DockPanel.SetDock(_save, Dock.Right);
            _copy = Ui.Button("Copier", Copy, "MacButton", Icons.Copy);
            _copy.ToolTip = "Copier l'extrait pour le coller ailleurs, sans l'enregistrer (Ctrl+C)";
            _copy.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(_copy, Dock.Right);
            actions.Children.Add(_save);
            actions.Children.Add(_copy);
            Grid.SetRow(actions, 3);
            root.Children.Add(actions);
            Content = root;

            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            _timer.Tick += (s, e) => Tick();
            PreviewKeyDown += OnKey;
            Loaded += (s, e) =>
            {
                if (_media != null) _media.Source = new Uri(clip.Path);
                Keyboard.Focus(_save);
            };
            Closing += (s, e) =>
            {
                if (_busy) { e.Cancel = true; return; }
                if (!_done) { _done = true; StopMedia(); _ = ClipActions.SaveAsync(_clip, _bar.Start, _bar.End); }
            };
            Closed += (s, e) => { _timer.Stop(); StopMedia(); if (Current == this) Current = null; };
            UpdatePlayIcon();
            Seek(0);
            UpdateLabels();
        }

        public static void Open(RecordedClip clip)
        {
            var w = new ClipWindow(clip);
            Current = w;
            w.Show();
            w.Activate();
        }

        // ------------------------------------------------------------------ lecture

        void TogglePlay()
        {
            if (_playing) { Pause(); return; }
            if (_bar.Position >= _bar.End - 30 || _bar.Position < _bar.Start) _bar.Position = _bar.Start;
            _playing = true;
            _clockBase = _bar.Position;
            _clock.Restart();
            if (_media != null) { Seek(_bar.Position); _media.Play(); }
            _timer.Start();
            UpdatePlayIcon();
        }

        void Pause()
        {
            _playing = false;
            _timer.Stop();
            _media?.Pause();
            UpdatePlayIcon();
        }

        void Tick()
        {
            long t = _media != null && _media.Opacity > 0 ? (long)_media.Position.TotalMilliseconds : _clockBase + _clock.ElapsedMilliseconds;
            if (t >= _bar.End || t < _bar.Start - 50)
            {
                // en boucle sur l'extrait
                t = _bar.Start;
                _clockBase = t;
                _clock.Restart();
                if (_media != null) _media.Position = TimeSpan.FromMilliseconds(t);
            }
            _bar.SetPositionQuiet(t);
            _poster.Source = _clip.FrameAt(t);
            UpdateLabels();
        }

        void Seek(long t)
        {
            _poster.Source = _clip.FrameAt(t);
            if (_media != null && _media.Opacity > 0) _media.Position = TimeSpan.FromMilliseconds(t);
        }

        void StopMedia()
        {
            if (_media == null) return;
            try { _media.Stop(); _media.Close(); _media.Source = null; } catch { }
        }

        void UpdatePlayIcon() => _play.Content = Icons.Make(_playing ? Icons.Pause : Icons.Play, 18);

        void Keep(int seconds)
        {
            if (seconds == 0) _bar.SetRange(0, _clip.DurationMs);
            else
            {
                long start = Math.Min(_bar.Position, Math.Max(0, _clip.DurationMs - seconds * 1000L));
                _bar.SetRange(start, start + seconds * 1000L);
            }
            _bar.Position = _bar.Start;
        }

        // ------------------------------------------------------------------ textes

        public static string Format(long ms)
        {
            var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            return $"{(int)t.TotalMinutes}:{t.Seconds:00},{t.Milliseconds / 100}";
        }

        static string Seconds(long ms) => (ms / 1000.0).ToString(ms < 10000 ? "0.0" : "0", CultureInfo.GetCultureInfo("fr-FR")) + " s";

        void UpdateLabels()
        {
            long kept = _bar.End - _bar.Start;
            bool whole = _bar.Start <= 0 && _bar.End >= _clip.DurationMs - 1;
            string size = File.Exists(_clip.Path) ? " · " + Recorder.FormatSize(new FileInfo(_clip.Path).Length) : "";
            _detail.Text = $"{_clip.Width} × {_clip.Height} px · {Seconds(_clip.DurationMs)}{size} · pas encore enregistré{(_clip.IsVideo ? "e" : "")}";
            _range.Text = whole ? "Tout l'enregistrement" : $"Extrait gardé : {Seconds(kept)} sur {Seconds(_clip.DurationMs)}";
            _time.Text = $"{Format(_bar.Position)}   ·   {Format(_bar.Start)} → {Format(_bar.End)}";
        }

        // ------------------------------------------------------------------ actions

        async void Save() => await Finish(() => ClipActions.SaveAsync(_clip, _bar.Start, _bar.End));

        async void Copy() => await Finish(() => ClipActions.CopyAsync(_clip, _bar.Start, _bar.End));

        void Delete()
        {
            if (_busy) return;
            _done = true;
            Pause();
            StopMedia();
            ClipActions.Delete(_clip);
            Close();
        }

        async Task Finish(Func<Task<string>> action)
        {
            if (_busy) return;
            Pause();
            StopMedia();
            _busy = true;
            _save.IsEnabled = _copy.IsEnabled = _delete.IsEnabled = false;
            bool whole = _bar.Start <= 0 && _bar.End >= _clip.DurationMs - 1;
            if (!whole) _detail.Text = "Découpe de l'extrait…";
            string result = await action();
            _busy = false;
            if (result != null) { _done = true; Close(); }
            else { _save.IsEnabled = _copy.IsEnabled = _delete.IsEnabled = true; UpdateLabels(); }
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            switch (e.Key)
            {
                case Key.Space: TogglePlay(); break;
                case Key.Escape: Close(); break;
                case Key.Delete: Delete(); break;
                case Key.C when ctrl: Copy(); break;
                case Key.S when ctrl: Save(); break;
                case Key.I: _bar.SetRange(_bar.Position, _bar.End); break;
                case Key.O: _bar.SetRange(_bar.Start, _bar.Position); break;
                case Key.Left: _bar.Position = _bar.Position - FrameMs(); break;
                case Key.Right: _bar.Position = _bar.Position + FrameMs(); break;
                default: return;
            }
            e.Handled = true;
        }

        long FrameMs() => Math.Max(10, 1000 / Math.Max(1, _clip.Fps));

        // ------------------------------------------------------------------ autotest

        internal TrimBar TestBar => _bar;
        internal string TestRangeText => _range.Text;
        internal static ClipWindow TestCreate(RecordedClip clip) => new ClipWindow(clip);
        internal void TestDiscard() { _done = true; Close(); }
    }

    /// <summary>
    /// Frise du montage : images de l'enregistrement, extrait gardé encadré de deux poignées, tête de lecture.
    /// Glisser une poignée règle le début ou la fin ; cliquer ou glisser ailleurs déplace la tête de lecture.
    /// </summary>
    public sealed class TrimBar : FrameworkElement
    {
        readonly RecordedClip _clip;
        long _start, _end, _pos;
        enum Drag { None, Start, End, Head }
        Drag _drag;
        const double HandleW = 14, Radius = 8;

        public event Action PositionChanged, RangeChanged;

        public TrimBar(RecordedClip clip)
        {
            _clip = clip;
            _end = Math.Max(1, clip.DurationMs);
            Cursor = Cursors.IBeam;
            Focusable = false;
        }

        public long Start => _start;
        public long End => _end;
        long MinLength => Math.Min(_clip.DurationMs, Math.Max(200, 2000 / Math.Max(1, _clip.Fps)));

        public long Position
        {
            get => _pos;
            set { _pos = Math.Clamp(value, 0, _clip.DurationMs); InvalidateVisual(); PositionChanged?.Invoke(); }
        }

        public void SetPositionQuiet(long t) { _pos = Math.Clamp(t, 0, _clip.DurationMs); InvalidateVisual(); }

        public void SetRange(long start, long end)
        {
            start = Math.Clamp(start, 0, _clip.DurationMs);
            end = Math.Clamp(end, 0, _clip.DurationMs);
            if (end - start < MinLength) { if (start + MinLength <= _clip.DurationMs) end = start + MinLength; else start = end - MinLength; }
            _start = Math.Max(0, start);
            _end = end;
            if (_pos < _start || _pos > _end) _pos = _start;
            InvalidateVisual();
            RangeChanged?.Invoke();
        }

        Rect Track => new Rect(HandleW, 0, Math.Max(1, ActualWidth - 2 * HandleW), ActualHeight);
        double X(long t) => Track.X + Track.Width * t / Math.Max(1, _clip.DurationMs);
        long T(double x) => (long)Math.Round((x - Track.X) / Track.Width * _clip.DurationMs);

        protected override void OnRender(DrawingContext dc)
        {
            var track = Track;
            if (track.Width < 4) return;
            var accent = (Brush)FindResource("KadrAccent");
            var field = (Brush)FindResource("KadrField");
            var clip = new RectangleGeometry(track, Radius, Radius);
            dc.PushClip(clip);
            dc.DrawRectangle(field, null, track);

            // Frise : des vignettes côte à côte, chacune prise à l'instant qu'elle couvre
            double aspect = _clip.Height > 0 ? (double)_clip.Width / _clip.Height : 16.0 / 9;
            double tileW = Math.Max(24, track.Height * aspect);
            int tiles = Math.Max(1, (int)Math.Ceiling(track.Width / tileW));
            for (int i = 0; i < tiles; i++)
            {
                double x = track.X + i * tileW;
                long t = T(x + tileW / 2);
                var img = _clip.FrameAt(Math.Clamp(t, 0, _clip.DurationMs));
                if (img != null) dc.DrawImage(img, new Rect(x, track.Y, tileW, track.Height));
            }

            // Hors de l'extrait : assombri
            var dim = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
            double xs = X(_start), xe = X(_end);
            if (xs > track.X) dc.DrawRectangle(dim, null, new Rect(track.X, 0, xs - track.X, track.Height));
            if (xe < track.Right) dc.DrawRectangle(dim, null, new Rect(xe, 0, track.Right - xe, track.Height));
            dc.Pop();

            // Cadre de l'extrait et poignées
            var sel = new Rect(xs - HandleW, 0, xe - xs + 2 * HandleW, track.Height);
            var frame = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using (var g = frame.Open())
            {
                AddRounded(g, sel, Radius + 2);
                AddRounded(g, new Rect(xs, 3, Math.Max(0, xe - xs), track.Height - 6), 4);
            }
            frame.Freeze();
            dc.DrawGeometry(accent, null, frame);
            var chevron = new Pen((Brush)FindResource("KadrOnAccent"), 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            double my = track.Height / 2;
            dc.DrawGeometry(null, chevron, Geometry.Parse(FormattableString.Invariant($"M{xs - 5},{my - 6} L{xs - 9},{my} L{xs - 5},{my + 6}")));
            dc.DrawGeometry(null, chevron, Geometry.Parse(FormattableString.Invariant($"M{xe + 5},{my - 6} L{xe + 9},{my} L{xe + 5},{my + 6}")));

            // Tête de lecture
            double xp = X(_pos);
            var head = new Pen(Brushes.White, 2);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), null, new Rect(xp - 2, -3, 4, track.Height + 6));
            dc.DrawLine(head, new Point(xp, -2), new Point(xp, track.Height + 2));
            dc.DrawEllipse(Brushes.White, null, new Point(xp, -2), 4, 4);
        }

        static void AddRounded(StreamGeometryContext g, Rect r, double rad)
        {
            rad = Math.Min(rad, Math.Min(r.Width, r.Height) / 2);
            g.BeginFigure(new Point(r.Left + rad, r.Top), true, true);
            g.LineTo(new Point(r.Right - rad, r.Top), false, false);
            g.ArcTo(new Point(r.Right, r.Top + rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
            g.LineTo(new Point(r.Right, r.Bottom - rad), false, false);
            g.ArcTo(new Point(r.Right - rad, r.Bottom), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
            g.LineTo(new Point(r.Left + rad, r.Bottom), false, false);
            g.ArcTo(new Point(r.Left, r.Bottom - rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
            g.LineTo(new Point(r.Left, r.Top + rad), false, false);
            g.ArcTo(new Point(r.Left + rad, r.Top), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            double x = e.GetPosition(this).X, xs = X(_start), xe = X(_end);
            if (x <= xs + 2 && x >= xs - HandleW - 4) _drag = Drag.Start;
            else if (x >= xe - 2 && x <= xe + HandleW + 4) _drag = Drag.End;
            else { _drag = Drag.Head; Position = T(x); }
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            double x = e.GetPosition(this).X, xs = X(_start), xe = X(_end);
            if (_drag == Drag.None)
            {
                Cursor = (x <= xs + 2 && x >= xs - HandleW - 4) || (x >= xe - 2 && x <= xe + HandleW + 4) ? Cursors.SizeWE : Cursors.IBeam;
                return;
            }
            long t = Math.Clamp(T(x), 0, _clip.DurationMs);
            if (_drag == Drag.Start) { SetRange(Math.Min(t, _end - MinLength), _end); Position = _start; }
            else if (_drag == Drag.End) { SetRange(_start, Math.Max(t, _start + MinLength)); Position = _end; }
            else Position = t;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag == Drag.End) Position = _start; // on revoit l'extrait depuis son début
            _drag = Drag.None;
            ReleaseMouseCapture();
        }
    }
}
