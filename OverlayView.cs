using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Kadr
{
    public enum CaptureMode { Region, LastRegion, FullScreen, Scroll, Video, Gif, Recipe }
    public enum OverlayAction { Enter, Copy, Save, Pin, Ocr, Cancel, Scroll, Video, Gif, Recipe, Settings }
    enum DragKind { None, NewSelection, Move, Resize, Draw }

    /// <summary>
    /// L'écran figé : sélection de zone, annotation sur place et barres d'outils accrochées à la zone.
    /// Les zones, annotations et curseurs sont en pixels physiques ; l'interface est en unités WPF (DIP).
    /// </summary>
    public sealed class OverlayView : Grid
    {
        public readonly CaptureResult Cap;
        readonly AppSettings _settings;

        public double Scale { get; private set; } = 1.0;
        public Rect? Selection { get; private set; }
        public Int32Rect? Hover { get; private set; }
        public Point CursorPx { get; private set; }
        public ToolKind Tool { get; private set; } = ToolKind.None;
        public Color CurrentColor { get; private set; }
        public int ThicknessLevel { get; private set; }
        public string FlashMessage { get; private set; }

        public readonly List<Annotation> Annotations = new List<Annotation>();
        readonly Stack<Annotation> _redo = new Stack<Annotation>();
        internal Annotation Current;

        DragKind _drag;
        int _handle;
        Point _dragStart;
        Rect _selStart;
        bool _dragMoved;
        TextBox _textBox;
        Point _textPos;
        DispatcherTimer _flashTimer;

        readonly Image _image;
        readonly AnnotationLayer _annLayer;
        readonly ChromeLayer _chrome;
        readonly Border _surface;
        readonly Canvas _ui;
        readonly GlassPanel _toolBar, _actionBar, _palette, _recipeMenu;
        public readonly CaptureMode Mode;
        /// <summary>Recette lancée dès que la zone est tracée (mode Recipe), ou choisie dans le menu.</summary>
        public Recipe PendingRecipe { get; private set; }
        public bool Redacting { get; private set; }
        readonly Dictionary<ToolKind, Button> _toolButtons = new Dictionary<ToolKind, Button>();
        Button _colorButton, _undoButton, _redoButton;
        Ellipse _colorDot;
        Rectangle _thicknessBar;

        public event Action<OverlayAction> ActionRequested;

        /// <summary>Le mode demande une action dès que la zone est tracée (défilement, vidéo, GIF, recette).</summary>
        public bool InstantMode => Mode == CaptureMode.Scroll || Mode == CaptureMode.Video || Mode == CaptureMode.Gif || Mode == CaptureMode.Recipe;

        public bool IsDragging => _drag != DragKind.None;
        public bool IsEditing => Selection != null && _drag != DragKind.NewSelection;
        public bool ShowMagnifier => Selection == null || _drag == DragKind.NewSelection || _drag == DragKind.Resize;
        public bool ShowCrosshair => Selection == null || _drag == DragKind.NewSelection;

        double StrokePx => new[] { 2.0, 4.0, 7.0 }[ThicknessLevel] * Scale;
        double FontPx => new[] { 16.0, 22.0, 30.0 }[ThicknessLevel] * Scale;
        double StepRadiusPx => new[] { 11.0, 14.0, 18.0 }[ThicknessLevel] * Scale;
        double BlockPx => new[] { 8.0, 12.0, 18.0 }[ThicknessLevel] * Scale;

        public OverlayView(CaptureResult cap, AppSettings settings, CaptureMode mode, Recipe recipe = null)
        {
            Cap = cap;
            _settings = settings;
            Mode = mode;
            PendingRecipe = recipe;
            CurrentColor = settings.GetColor();
            ThicknessLevel = Math.Clamp(settings.Thickness, 0, 2);
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;
            UseLayoutRounding = true;

            _image = new Image
            {
                Source = cap.Image,
                Stretch = Stretch.Fill,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.NearestNeighbor);
            _annLayer = new AnnotationLayer(this);
            _chrome = new ChromeLayer(this);
            _surface = new Border { Background = Brushes.Transparent, Cursor = Cursors.Cross };
            _ui = new Canvas();
            Children.Add(_image);
            Children.Add(_annLayer);
            Children.Add(_chrome);
            Children.Add(_surface);
            Children.Add(_ui);

            _toolBar = BuildToolBar();
            _actionBar = BuildActionBar();
            _palette = BuildPalette();
            _recipeMenu = BuildRecipeMenu();
            _ui.Children.Add(_toolBar);
            _ui.Children.Add(_actionBar);
            _ui.Children.Add(_palette);
            _ui.Children.Add(_recipeMenu);
            SetBarsVisible(false);

            _surface.MouseLeftButtonDown += OnMouseDown;
            _surface.MouseMove += OnMouseMove;
            _surface.MouseLeftButtonUp += OnMouseUp;
            _surface.MouseRightButtonDown += OnRightDown;
            _surface.LostMouseCapture += (s, e) => { if (_drag != DragKind.None) FinishDrag(); };

            if (Native.GetCursorPos(out var p)) CursorPx = new Point(p.X - cap.OriginX, p.Y - cap.OriginY);
            Hover = FindWindow(CursorPx);

            if (mode == CaptureMode.FullScreen)
            {
                var m = cap.MonitorAt(CursorPx);
                Selection = new Rect(m.X, m.Y, m.Width, m.Height);
            }
            else if (mode == CaptureMode.LastRegion && settings.LastW > 1 && settings.LastH > 1)
            {
                var r = new Rect(settings.LastX - cap.OriginX, settings.LastY - cap.OriginY, settings.LastW, settings.LastH);
                r.Intersect(cap.Bounds);
                if (!r.IsEmpty && r.Width > 1 && r.Height > 1) Selection = r;
            }
            if (Selection != null) EnterEditing();
            UpdateToolButtons();
            SetScale(1.0);
        }

        // ------------------------------------------------------------------ échelle et repères

        public void SetScale(double scale)
        {
            Scale = scale > 0 ? scale : 1.0;
            _image.Width = Cap.Width / Scale;
            _image.Height = Cap.Height / Scale;
            Reposition();
            _annLayer.InvalidateVisual();
            _chrome.InvalidateVisual();
        }

        Point ToPx(Point dip) => new Point(dip.X * Scale, dip.Y * Scale);

        public Rect MonitorDip(Point px)
        {
            var m = Cap.MonitorAt(px);
            return new Rect(m.X / Scale, m.Y / Scale, m.Width / Scale, m.Height / Scale);
        }

        public IEnumerable<Point> HandlePointsDip()
        {
            if (Selection is not Rect s) yield break;
            double l = s.Left / Scale, t = s.Top / Scale, r = s.Right / Scale, b = s.Bottom / Scale;
            double cx = (l + r) / 2, cy = (t + b) / 2;
            yield return new Point(l, t);
            yield return new Point(cx, t);
            yield return new Point(r, t);
            yield return new Point(r, cy);
            yield return new Point(r, b);
            yield return new Point(cx, b);
            yield return new Point(l, b);
            yield return new Point(l, cy);
        }

        int HitHandle(Point dip)
        {
            int i = 0;
            foreach (var h in HandlePointsDip())
            {
                if (Math.Abs(h.X - dip.X) <= 7 && Math.Abs(h.Y - dip.Y) <= 7) return i;
                i++;
            }
            return -1;
        }

        Int32Rect? FindWindow(Point px)
        {
            foreach (var w in Cap.Windows)
            {
                if (px.X < w.X || px.X >= w.X + w.Width || px.Y < w.Y || px.Y >= w.Y + w.Height) continue;
                if (w.Width >= Cap.Width && w.Height >= Cap.Height) break; // le bureau : on préfère l'écran
                return w;
            }
            return Cap.MonitorAt(px);
        }

        public Int32Rect SelectionPixels
        {
            get
            {
                var s = Selection ?? Rect.Empty;
                int x = (int)Math.Round(s.X), y = (int)Math.Round(s.Y);
                return new Int32Rect(x, y, Math.Max(1, (int)Math.Round(s.Width)), Math.Max(1, (int)Math.Round(s.Height)));
            }
        }

        public BitmapSource Compose() => ImageActions.Compose(Cap, SelectionPixels, Annotations);

        // ------------------------------------------------------------------ souris

        void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            Focus();
            if (_textBox != null) { CommitText(); e.Handled = true; return; }
            SetPaletteVisible(false);

            var dip = e.GetPosition(_surface);
            var px = ToPx(dip);
            CursorPx = px;
            _dragStart = px;
            _dragMoved = false;

            if (Selection is Rect sel)
            {
                int h = HitHandle(dip);
                if (h >= 0) { _handle = h; _selStart = sel; Begin(DragKind.Resize); return; }
                if (Tool != ToolKind.None) { BeginAnnotation(px); return; }
                if (sel.Contains(px)) { _selStart = sel; Begin(DragKind.Move); return; }
                if (Annotations.Count > 0) return;
                Selection = null;
                SetBarsVisible(false);
            }
            Hover = FindWindow(px);
            Begin(DragKind.NewSelection);
            _chrome.InvalidateVisual();
        }

        void Begin(DragKind kind)
        {
            _drag = kind;
            _surface.CaptureMouse();
        }

        void BeginAnnotation(Point px)
        {
            switch (Tool)
            {
                case ToolKind.Text:
                    StartText(px);
                    return;
                case ToolKind.Step:
                    int n = Annotations.OfType<StepAnnotation>().Count() + 1;
                    AddAnnotation(new StepAnnotation(CurrentColor, px, n, StepRadiusPx));
                    return;
                case ToolKind.Pen:
                    Current = new StrokeAnnotation(CurrentColor, StrokePx, false, px);
                    break;
                case ToolKind.Highlighter:
                    Current = new StrokeAnnotation(CurrentColor, StrokePx, true, px);
                    break;
                case ToolKind.Pixelate:
                    Current = new PixelateAnnotation(Cap, px, BlockPx);
                    break;
                default:
                    Current = new ShapeAnnotation(Tool, CurrentColor, StrokePx, px);
                    break;
            }
            Begin(DragKind.Draw);
            _annLayer.InvalidateVisual();
        }

        void OnMouseMove(object sender, MouseEventArgs e)
        {
            var dip = e.GetPosition(_surface);
            var px = ToPx(dip);
            CursorPx = px;
            var mods = Keyboard.Modifiers;
            bool shift = (mods & ModifierKeys.Shift) != 0, alt = (mods & ModifierKeys.Alt) != 0;

            switch (_drag)
            {
                case DragKind.NewSelection:
                    if (!_dragMoved && (px - _dragStart).Length < 4) break;
                    _dragMoved = true;
                    Hover = null;
                    Selection = MakeRect(_dragStart, px, shift, alt);
                    break;
                case DragKind.Move:
                    Selection = MoveRect(_selStart, px - _dragStart);
                    Reposition();
                    break;
                case DragKind.Resize:
                    Selection = ResizeRect(_selStart, _handle, px - _dragStart);
                    Reposition();
                    break;
                case DragKind.Draw:
                    Current?.Update(px, shift);
                    _annLayer.InvalidateVisual();
                    break;
                default:
                    if (Selection == null) Hover = FindWindow(px);
                    UpdateCursor(dip);
                    break;
            }
            _chrome.InvalidateVisual();
        }

        void OnMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_drag != DragKind.None) FinishDrag();
        }

        void FinishDrag()
        {
            var kind = _drag;
            _drag = DragKind.None;
            if (_surface.IsMouseCaptured) _surface.ReleaseMouseCapture();

            switch (kind)
            {
                case DragKind.NewSelection:
                    if (!_dragMoved && Hover is Int32Rect h) Selection = new Rect(h.X, h.Y, h.Width, h.Height);
                    if (Selection is Rect r && r.Width >= 2 && r.Height >= 2)
                    {
                        if (InstantMode) { _chrome.InvalidateVisual(); Request(InstantAction()); return; }
                        EnterEditing();
                    }
                    else Selection = null;
                    break;
                case DragKind.Move:
                case DragKind.Resize:
                    Reposition();
                    break;
                case DragKind.Draw:
                    if (Current != null && Current.IsValid) AddAnnotation(Current);
                    Current = null;
                    _annLayer.InvalidateVisual();
                    break;
            }
            _chrome.InvalidateVisual();
        }

        OverlayAction InstantAction() => Mode switch
        {
            CaptureMode.Scroll => OverlayAction.Scroll,
            CaptureMode.Video => OverlayAction.Video,
            CaptureMode.Gif => OverlayAction.Gif,
            _ => OverlayAction.Recipe
        };

        void CancelDrag()
        {
            var kind = _drag;
            _drag = DragKind.None;
            if (_surface.IsMouseCaptured) _surface.ReleaseMouseCapture();
            if (kind == DragKind.Draw) { Current = null; _annLayer.InvalidateVisual(); }
            else if (kind == DragKind.NewSelection) Selection = null;
            else if (kind == DragKind.Move || kind == DragKind.Resize) { Selection = _selStart; Reposition(); }
            _chrome.InvalidateVisual();
        }

        void OnRightDown(object sender, MouseButtonEventArgs e)
        {
            if (_drag != DragKind.None) { CancelDrag(); return; }
            if (Tool != ToolKind.None) { SetTool(ToolKind.None); return; }
            if (Selection == null) Request(OverlayAction.Cancel);
        }

        void UpdateCursor(Point dip)
        {
            Cursor c = Cursors.Cross;
            if (Selection is Rect sel)
            {
                int h = HitHandle(dip);
                if (h >= 0) c = h == 0 || h == 4 ? Cursors.SizeNWSE : h == 2 || h == 6 ? Cursors.SizeNESW : h == 1 || h == 5 ? Cursors.SizeNS : Cursors.SizeWE;
                else if (Tool == ToolKind.Text) c = Cursors.IBeam;
                else if (Tool != ToolKind.None) c = Cursors.Cross;
                else if (sel.Contains(ToPx(dip))) c = Cursors.SizeAll;
                else c = Annotations.Count == 0 ? Cursors.Cross : Cursors.Arrow;
            }
            if (_surface.Cursor != c) _surface.Cursor = c;
        }

        // ------------------------------------------------------------------ géométrie de la zone

        Rect ClipRect(Rect r)
        {
            r = new Rect(new Point(Math.Round(r.Left), Math.Round(r.Top)), new Point(Math.Round(r.Right), Math.Round(r.Bottom)));
            r.Intersect(Cap.Bounds);
            return r.IsEmpty ? new Rect(0, 0, 0, 0) : r;
        }

        Rect MakeRect(Point a, Point b, bool square, bool fromCenter)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            if (square)
            {
                double m = Math.Max(Math.Abs(dx), Math.Abs(dy));
                dx = dx < 0 ? -m : m;
                dy = dy < 0 ? -m : m;
            }
            var p1 = fromCenter ? new Point(a.X - dx, a.Y - dy) : a;
            return ClipRect(new Rect(p1, new Point(a.X + dx, a.Y + dy)));
        }

        Rect MoveRect(Rect s, Vector d)
        {
            double x = Math.Clamp(Math.Round(s.X + d.X), 0, Math.Max(0, Cap.Width - s.Width));
            double y = Math.Clamp(Math.Round(s.Y + d.Y), 0, Math.Max(0, Cap.Height - s.Height));
            return new Rect(x, y, s.Width, s.Height);
        }

        Rect ResizeRect(Rect s, int h, Vector d)
        {
            double l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
            if (h == 0 || h == 6 || h == 7) l += d.X;
            if (h == 0 || h == 1 || h == 2) t += d.Y;
            if (h == 2 || h == 3 || h == 4) r += d.X;
            if (h == 4 || h == 5 || h == 6) b += d.Y;
            var res = ClipRect(new Rect(new Point(l, t), new Point(r, b)));
            return res.Width < 1 || res.Height < 1 ? s : res;
        }

        void EnterEditing()
        {
            Hover = null;
            SetBarsVisible(true);
            Reposition();
            UpdateToolButtons();
            _chrome.InvalidateVisual();
        }

        // ------------------------------------------------------------------ clavier

        public void HandleKey(KeyEventArgs e)
        {
            if (_textBox != null) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Keyboard.Modifiers;
            bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
            bool handled = true;

            switch (key)
            {
                case Key.Escape:
                    if (_drag != DragKind.None) CancelDrag();
                    else if (_palette.Visibility == Visibility.Visible) SetPaletteVisible(false);
                    else if (_recipeMenu.Visibility == Visibility.Visible) SetRecipeMenuVisible(false);
                    else Request(OverlayAction.Cancel);
                    break;
                case Key.Enter:
                    if (IsEditing) Request(OverlayAction.Enter);
                    break;
                case Key.D when ctrl:
                    if (IsEditing) Request(OverlayAction.Scroll);
                    break;
                case Key.R when ctrl:
                    if (IsEditing) Request(OverlayAction.Video);
                    break;
                case Key.G when ctrl:
                    if (IsEditing) Request(OverlayAction.Gif);
                    break;
                case Key.OemComma when ctrl:
                    Request(OverlayAction.Settings);
                    break;
                case Key.M when !ctrl && IsEditing:
                    RedactNow();
                    break;
                case >= Key.D1 and <= Key.D9 when !ctrl && IsEditing:
                    RunRecipe(key - Key.D1);
                    break;
                case >= Key.NumPad1 and <= Key.NumPad9 when !ctrl && IsEditing:
                    RunRecipe(key - Key.NumPad1);
                    break;
                case Key.C when ctrl:
                    if (IsEditing) Request(OverlayAction.Copy);
                    break;
                case Key.S when ctrl:
                    if (IsEditing) Request(OverlayAction.Save);
                    break;
                case Key.P when ctrl:
                    if (IsEditing) Request(OverlayAction.Pin);
                    break;
                case Key.T when ctrl:
                    if (IsEditing) Request(OverlayAction.Ocr);
                    break;
                case Key.Z when ctrl:
                    if (shift) Redo(); else Undo();
                    break;
                case Key.Y when ctrl:
                    Redo();
                    break;
                case Key.A when ctrl:
                    SelectMonitor();
                    break;
                case Key.C when Selection == null:
                    CopyColor();
                    break;
                case Key.Left: Nudge(-1, 0, shift); break;
                case Key.Right: Nudge(1, 0, shift); break;
                case Key.Up: Nudge(0, -1, shift); break;
                case Key.Down: Nudge(0, 1, shift); break;
                default:
                    var tool = ctrl || !IsEditing ? null : ToolForKey(key);
                    if (tool is ToolKind t) SetTool(t == Tool && t != ToolKind.None ? ToolKind.None : t);
                    else handled = false;
                    break;
            }
            if (handled) e.Handled = true;
        }

        static ToolKind? ToolForKey(Key key) => key switch
        {
            Key.V => ToolKind.None,
            Key.P => ToolKind.Pen,
            Key.L => ToolKind.Line,
            Key.A => ToolKind.Arrow,
            Key.F => ToolKind.Arrow,
            Key.R => ToolKind.Rectangle,
            Key.E => ToolKind.Ellipse,
            Key.H => ToolKind.Highlighter,
            Key.T => ToolKind.Text,
            Key.N => ToolKind.Step,
            Key.B => ToolKind.Pixelate,
            _ => null
        };

        void Nudge(int dx, int dy, bool fast)
        {
            if (Selection is not Rect s || _drag != DragKind.None) return;
            int step = fast ? 10 : 1;
            Selection = MoveRect(s, new Vector(dx * step, dy * step));
            Reposition();
            _chrome.InvalidateVisual();
        }

        void SelectMonitor()
        {
            if (_drag != DragKind.None || Annotations.Count > 0) return;
            var m = Cap.MonitorAt(CursorPx);
            Selection = new Rect(m.X, m.Y, m.Width, m.Height);
            EnterEditing();
        }

        void CopyColor()
        {
            var c = Cap.GetPixel((int)CursorPx.X, (int)CursorPx.Y);
            string hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            try { ImageActions.CopyText(hex); Flash($"Couleur {hex} copiée"); }
            catch (Exception ex) { Log.Write("Couleur : " + ex.Message); }
        }

        void Flash(string message, int ms = 1800)
        {
            FlashMessage = message;
            _chrome.InvalidateVisual();
            _flashTimer?.Stop();
            _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            _flashTimer.Tick += (s, e) => { _flashTimer.Stop(); FlashMessage = null; _chrome.InvalidateVisual(); };
            _flashTimer.Start();
        }

        void Request(OverlayAction action)
        {
            if (_textBox != null) CommitText();
            SetRecipeMenuVisible(false);
            ActionRequested?.Invoke(action);
        }

        void RunRecipe(int index)
        {
            if (index < 0 || index >= _settings.Recipes.Count) return;
            PendingRecipe = _settings.Recipes[index];
            Request(OverlayAction.Recipe);
        }

        /// <summary>Masque tout de suite les infos sensibles de la zone (pixellisation annulable avec Ctrl+Z).</summary>
        public async void RedactNow()
        {
            if (Redacting || Selection is not Rect) return;
            Redacting = true;
            Flash("Recherche des infos sensibles…", 8000);
            try
            {
                var sel = SelectionPixels;
                var crop = new CroppedBitmap(Cap.Image, sel);
                crop.Freeze();
                var hits = await Redactor.DetectAsync(crop, _settings);
                foreach (var h in hits)
                {
                    var r = new Rect(h.Rect.X + sel.X, h.Rect.Y + sel.Y, h.Rect.Width, h.Rect.Height);
                    AddAnnotation(new PixelateAnnotation(Cap, r, Math.Max(6, r.Height / 2.2)));
                }
                Flash(Redactor.Describe(hits));
            }
            catch (Exception ex) { Log.Write("Masquage : " + ex); Flash("Masquage impossible"); }
            finally { Redacting = false; }
        }

        /// <summary>Pour l'autotest : masque et attend la fin.</summary>
        internal async System.Threading.Tasks.Task<int> TestRedactAsync()
        {
            int before = Annotations.Count;
            RedactNow();
            while (Redacting) await System.Threading.Tasks.Task.Delay(20);
            return Annotations.Count - before;
        }

        // ------------------------------------------------------------------ annotations

        public void AddAnnotation(Annotation a)
        {
            Annotations.Add(a);
            _redo.Clear();
            _annLayer.InvalidateVisual();
            UpdateToolButtons();
        }

        public void Undo()
        {
            if (Annotations.Count == 0) return;
            var last = Annotations[Annotations.Count - 1];
            Annotations.RemoveAt(Annotations.Count - 1);
            _redo.Push(last);
            _annLayer.InvalidateVisual();
            UpdateToolButtons();
        }

        public void Redo()
        {
            if (_redo.Count == 0) return;
            Annotations.Add(_redo.Pop());
            _annLayer.InvalidateVisual();
            UpdateToolButtons();
        }

        void StartText(Point px)
        {
            _textPos = px;
            var brush = new SolidColorBrush(CurrentColor);
            _textBox = new TextBox
            {
                MinWidth = 60,
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.SemiBold,
                FontSize = FontPx / Scale,
                Foreground = brush,
                CaretBrush = brush,
                Background = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)),
                BorderBrush = Theme.Accent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0),
                AcceptsReturn = true
            };
            Canvas.SetLeft(_textBox, px.X / Scale - 3);
            Canvas.SetTop(_textBox, px.Y / Scale - 1);
            _textBox.PreviewKeyDown += OnTextKey;
            _ui.Children.Add(_textBox);
            Dispatcher.BeginInvoke(new Action(() => { if (_textBox != null) Keyboard.Focus(_textBox); }), DispatcherPriority.Input);
        }

        void OnTextKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { RemoveTextBox(); e.Handled = true; }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { CommitText(); e.Handled = true; }
        }

        void CommitText()
        {
            if (_textBox == null) return;
            string text = _textBox.Text.TrimEnd();
            RemoveTextBox();
            if (text.Length > 0) AddAnnotation(new TextAnnotation(CurrentColor, _textPos, text, FontPx));
        }

        void RemoveTextBox()
        {
            if (_textBox == null) return;
            _ui.Children.Remove(_textBox);
            _textBox = null;
            Focus();
        }

        public void SetTool(ToolKind tool)
        {
            if (_textBox != null) CommitText();
            Tool = tool;
            UpdateToolButtons();
            UpdateCursor(Mouse.GetPosition(_surface));
        }

        void SetColor(Color c)
        {
            CurrentColor = c;
            _colorDot.Fill = new SolidColorBrush(c);
            _settings.Color = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            if (Tool == ToolKind.None || Tool == ToolKind.Pixelate) SetTool(ToolKind.Arrow);
        }

        void CycleThickness()
        {
            ThicknessLevel = (ThicknessLevel + 1) % 3;
            _settings.Thickness = ThicknessLevel;
            UpdateThicknessIcon();
        }

        void UpdateThicknessIcon() => _thicknessBar.Height = new[] { 2.0, 4.0, 7.0 }[ThicknessLevel];

        void UpdateToolButtons()
        {
            foreach (var kv in _toolButtons) kv.Value.Tag = kv.Key == Tool ? "active" : null;
            if (_undoButton != null) _undoButton.IsEnabled = Annotations.Count > 0;
            if (_redoButton != null) _redoButton.IsEnabled = _redo.Count > 0;
        }

        // ------------------------------------------------------------------ barres d'outils (verre dépoli)

        static Style FindStyle(string key) => (Style)Application.Current.FindResource(key);

        Button IconButton(object content, string tip) => new Button { Style = FindStyle("KadrIconButton"), Content = content, ToolTip = tip };

        GlassPanel MakePanel(UIElement child) => new GlassPanel(Cap.Image, child, 12, new Thickness(4));

        static Border Divider(bool vertical)
        {
            var b = new Border { Background = Theme.Separator };
            if (vertical) { b.Width = 1; b.Margin = new Thickness(5, 7, 5, 7); }
            else { b.Height = 1; b.Margin = new Thickness(7, 4, 7, 4); }
            return b;
        }

        GlassPanel BuildToolBar()
        {
            var stack = new StackPanel();
            AddTool(stack, ToolKind.None, Icons.Select, "Déplacer la zone (V)");
            AddTool(stack, ToolKind.Pen, Icons.Pen, "Crayon (P)");
            AddTool(stack, ToolKind.Line, Icons.Line, "Ligne (L)");
            AddTool(stack, ToolKind.Arrow, Icons.Arrow, "Flèche (A)");
            AddTool(stack, ToolKind.Rectangle, Icons.Rectangle, "Rectangle (R)");
            AddTool(stack, ToolKind.Ellipse, Icons.Ellipse, "Ellipse (E)");
            AddTool(stack, ToolKind.Highlighter, Icons.Highlighter, "Surligneur (H)");
            AddTool(stack, ToolKind.Text, Icons.Text, "Texte (T)");
            AddTool(stack, ToolKind.Step, Icons.Step, "Étape numérotée (N)");
            AddTool(stack, ToolKind.Pixelate, Icons.Pixelate, "Flouter (B)");
            var redact = IconButton(Icons.Make(Icons.EyeSlash), "Masquer les infos sensibles (M)");
            redact.Click += (s, e) => RedactNow();
            stack.Children.Add(redact);
            stack.Children.Add(Divider(false));

            _colorDot = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(CurrentColor), Stroke = Brushes.White, StrokeThickness = 2 };
            _colorButton = IconButton(_colorDot, "Couleur");
            _colorButton.Click += (s, e) => SetPaletteVisible(_palette.Visibility != Visibility.Visible);
            stack.Children.Add(_colorButton);

            _thicknessBar = new Rectangle { Width = 18, Fill = Theme.Text, RadiusX = 1, RadiusY = 1 };
            var thickness = IconButton(_thicknessBar, "Épaisseur (clic pour changer)");
            thickness.Click += (s, e) => CycleThickness();
            UpdateThicknessIcon();
            stack.Children.Add(thickness);

            _undoButton = IconButton(Icons.Make(Icons.Undo), "Annuler (Ctrl+Z)");
            _undoButton.Click += (s, e) => Undo();
            _redoButton = IconButton(Icons.Make(Icons.Redo), "Rétablir (Ctrl+Y)");
            _redoButton.Click += (s, e) => Redo();
            stack.Children.Add(_undoButton);
            stack.Children.Add(_redoButton);
            return MakePanel(stack);
        }

        void AddTool(Panel panel, ToolKind kind, string icon, string tip)
        {
            var b = IconButton(Icons.Make(icon), tip);
            b.Click += (s, e) => SetTool(kind == Tool && kind != ToolKind.None ? ToolKind.None : kind);
            _toolButtons[kind] = b;
            panel.Children.Add(b);
        }

        GlassPanel BuildActionBar()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var enter = _settings.FindRecipe(_settings.EnterRecipe);
            string enterLabel = enter == null || enter.Id == "copier" ? "Copier" : enter.Name;
            row.Children.Add(LabeledButton(Icons.Copy, enterLabel, "⏎", OverlayAction.Enter, true));
            row.Children.Add(ActionIcon(Icons.Save, "Enregistrer sous… (Ctrl+S)", OverlayAction.Save));
            row.Children.Add(ActionIcon(Icons.Ocr, "Copier le texte (Ctrl+T)", OverlayAction.Ocr));
            row.Children.Add(ActionIcon(Icons.Pin, "Épingler (Ctrl+P)", OverlayAction.Pin));
            row.Children.Add(Divider(true));
            row.Children.Add(ActionIcon(Icons.Scroll, "Capture avec défilement (Ctrl+D)", OverlayAction.Scroll));
            row.Children.Add(ActionIcon(Icons.Video, "Enregistrer une vidéo (Ctrl+R)", OverlayAction.Video));
            var gif = new Button { Style = FindStyle("KadrIconButton"), ToolTip = "Enregistrer un GIF (Ctrl+G)", Content = new TextBlock { Text = "GIF", FontSize = 10.5, FontWeight = FontWeights.Bold } };
            gif.Click += (s, e) => Request(OverlayAction.Gif);
            row.Children.Add(gif);
            row.Children.Add(Divider(true));
            var recipes = IconButton(Icons.Make(Icons.Wand), "Recettes (1 à 9)");
            recipes.Click += (s, e) => SetRecipeMenuVisible(_recipeMenu.Visibility != Visibility.Visible);
            row.Children.Add(recipes);
            row.Children.Add(ActionIcon(Icons.Gear, "Réglages (Ctrl+,)", OverlayAction.Settings));
            row.Children.Add(ActionIcon(Icons.Close, "Fermer (Échap)", OverlayAction.Cancel));
            return MakePanel(row);
        }

        Button ActionIcon(string icon, string tip, OverlayAction action)
        {
            var b = IconButton(Icons.Make(icon), tip);
            b.Click += (s, e) => Request(action);
            return b;
        }

        Button LabeledButton(string icon, string label, string shortcut, OverlayAction action, bool primary = false)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(Icons.Make(icon, 16));
            sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock { Text = shortcut, Margin = new Thickness(7, 0, 0, 0), FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Style = FindStyle("KadrActionButton"), Content = sp, Tag = primary ? "primary" : null, ToolTip = $"{label} (Entrée)" };
            b.Click += (s, e) => Request(action);
            return b;
        }

        GlassPanel BuildRecipeMenu()
        {
            var stack = new StackPanel { MinWidth = 250 };
            var title = new TextBlock { Text = "Recettes", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Opacity = 0.6, Margin = new Thickness(10, 4, 10, 4) };
            stack.Children.Add(title);
            for (int i = 0; i < _settings.Recipes.Count && i < 9; i++)
            {
                var r = _settings.Recipes[i];
                int index = i;
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var texts = new StackPanel();
                texts.Children.Add(new TextBlock { Text = r.Name, FontSize = 13 });
                texts.Children.Add(new TextBlock { Text = r.Summary, FontSize = 11, Opacity = 0.62, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 });
                g.Children.Add(texts);
                var key = new TextBlock { Text = (i + 1).ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Opacity = 0.6, Margin = new Thickness(18, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(key, 1);
                g.Children.Add(key);
                var b = new Button { Style = FindStyle("KadrActionButton"), Content = g, Height = double.NaN, Padding = new Thickness(10, 5, 10, 5), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                b.Click += (s, e) => RunRecipe(index);
                stack.Children.Add(b);
            }
            stack.Children.Add(Divider(false));
            var manage = new Button { Style = FindStyle("KadrActionButton"), Content = new TextBlock { Text = "Gérer les recettes…", FontSize = 12.5 }, Height = 30, HorizontalContentAlignment = HorizontalAlignment.Left };
            manage.Click += (s, e) => { (Application.Current as App)?.ShowSettingsLater("recettes"); Request(OverlayAction.Cancel); };
            stack.Children.Add(manage);
            var panel = MakePanel(stack);
            panel.Visibility = Visibility.Collapsed;
            return panel;
        }

        GlassPanel BuildPalette()
        {
            var grid = new UniformGrid { Columns = 4 };
            foreach (var hex in Theme.Palette)
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var dot = new Ellipse
                {
                    Width = 18,
                    Height = 18,
                    Fill = new SolidColorBrush(c),
                    Stroke = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                    StrokeThickness = 1
                };
                var b = IconButton(dot, hex);
                b.Width = 32;
                b.Height = 32;
                b.Click += (s, e) => { SetColor(c); SetPaletteVisible(false); };
                grid.Children.Add(b);
            }
            return MakePanel(grid);
        }

        void SetBarsVisible(bool visible)
        {
            var v = visible ? Visibility.Visible : Visibility.Collapsed;
            _toolBar.Visibility = v;
            _actionBar.Visibility = v;
            if (!visible) { _palette.Visibility = Visibility.Collapsed; _recipeMenu.Visibility = Visibility.Collapsed; }
        }

        void SetPaletteVisible(bool visible)
        {
            _palette.Visibility = visible && Selection != null ? Visibility.Visible : Visibility.Collapsed;
            if (visible) _recipeMenu.Visibility = Visibility.Collapsed;
            Reposition();
        }

        void SetRecipeMenuVisible(bool visible)
        {
            if (_recipeMenu == null) return;
            _recipeMenu.Visibility = visible && Selection != null ? Visibility.Visible : Visibility.Collapsed;
            if (visible) _palette.Visibility = Visibility.Collapsed;
            Reposition();
        }

        static void Place(GlassPanel p, double x, double y, Size size, double k)
        {
            Canvas.SetLeft(p, x);
            Canvas.SetTop(p, y);
            p.SetBackdropOrigin(x, y, size, k);
        }

        void Reposition()
        {
            if (Selection is not Rect s || _toolBar.Visibility != Visibility.Visible) return;
            double k = Scale;
            var mon = MonitorDip(new Point(s.X + s.Width / 2, s.Y + s.Height / 2));
            double L = s.Left / k, T = s.Top / k, R = s.Right / k, B = s.Bottom / k;
            const double gap = 10, pad = 8;
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            _toolBar.Measure(inf);
            _actionBar.Measure(inf);
            var tb = _toolBar.DesiredSize;
            var ab = _actionBar.DesiredSize;

            double tx = R + gap;
            if (tx + tb.Width > mon.Right - pad) tx = L - gap - tb.Width;
            if (tx < mon.Left + pad) tx = R - gap - tb.Width;
            double ty = Math.Clamp(T, mon.Top + pad, Math.Max(mon.Top + pad, mon.Bottom - pad - tb.Height));
            Place(_toolBar, tx, ty, tb, k);

            double ax = Math.Clamp(R - ab.Width, mon.Left + pad, Math.Max(mon.Left + pad, mon.Right - pad - ab.Width));
            double ay = B + gap;
            if (ay + ab.Height > mon.Bottom - pad) ay = T - gap - ab.Height;
            if (ay < mon.Top + pad) ay = B - gap - ab.Height;
            var toolRect = new Rect(tx, ty, tb.Width, tb.Height);
            if (new Rect(ax, ay, ab.Width, ab.Height).IntersectsWith(toolRect))
                ax = Math.Max(mon.Left + pad, tx - gap - ab.Width);
            Place(_actionBar, ax, ay, ab, k);

            if (_palette.Visibility == Visibility.Visible)
            {
                _palette.Measure(inf);
                var ps = _palette.DesiredSize;
                // à hauteur du bouton couleur (11 outils de 36 px + séparateur)
                double py = Math.Clamp(ty + 4 + 11 * 36 + 9 - 4, mon.Top + pad, Math.Max(mon.Top + pad, mon.Bottom - pad - ps.Height));
                double px = tx > L ? tx + tb.Width + gap : tx - gap - ps.Width;
                if (px + ps.Width > mon.Right - pad || px < mon.Left + pad) px = tx - gap - ps.Width;
                Place(_palette, px, py, ps, k);
            }
            if (_recipeMenu.Visibility == Visibility.Visible)
            {
                _recipeMenu.Measure(inf);
                var rs = _recipeMenu.DesiredSize;
                // au-dessus (ou au-dessous) de la barre d'actions, aligné à droite
                double rx = Math.Clamp(ax + ab.Width - rs.Width, mon.Left + pad, Math.Max(mon.Left + pad, mon.Right - pad - rs.Width));
                double ry = ay > B ? ay + ab.Height + 6 : ay - 6 - rs.Height;
                if (ry + rs.Height > mon.Bottom - pad) ry = ay - 6 - rs.Height;
                if (ry < mon.Top + pad) ry = ay + ab.Height + 6;
                Place(_recipeMenu, rx, ry, rs, k);
            }
        }

        // ------------------------------------------------------------------ points d'entrée pour l'autotest

        internal void TestSetCursor(Point px)
        {
            CursorPx = px;
            if (Selection == null) Hover = FindWindow(px);
            _chrome.InvalidateVisual();
        }

        internal void TestSetSelection(Rect r)
        {
            Selection = ClipRect(r);
            EnterEditing();
        }

        internal Rect TestTextBoxRect => _textBox == null ? Rect.Empty : new Rect(Canvas.GetLeft(_textBox), Canvas.GetTop(_textBox), _textBox.ActualWidth, _textBox.ActualHeight);
    }

    /// <summary>Dessine les annotations (dans la zone choisie).</summary>
    sealed class AnnotationLayer : FrameworkElement
    {
        readonly OverlayView _v;

        public AnnotationLayer(OverlayView v)
        {
            _v = v;
            IsHitTestVisible = false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_v.Annotations.Count == 0 && _v.Current == null) return;
            dc.PushTransform(new ScaleTransform(1 / _v.Scale, 1 / _v.Scale));
            bool clip = _v.Selection is Rect;
            if (_v.Selection is Rect s) dc.PushClip(new RectangleGeometry(s));
            foreach (var a in _v.Annotations) a.Render(dc);
            _v.Current?.Render(dc);
            if (clip) dc.Pop();
            dc.Pop();
        }
    }
}
