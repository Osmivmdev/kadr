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
    public enum CaptureMode { Region, LastRegion, FullScreen, Scroll, Video, Gif, Recipe, Reopen }
    public enum OverlayAction { Enter, Copy, Save, Pin, Ocr, Cancel, Scroll, Video, Gif, Recipe, Settings, Delay }
    enum DragKind { None, NewSelection, Move, Resize, Draw, MoveAnnotation }

    /// <summary>
    /// The frozen screen: area selection, in-place annotation and toolbars attached to the area.
    /// Areas, annotations and cursors are in physical pixels; the UI is in WPF units (DIP).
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
        readonly Stack<Edit> _undo = new Stack<Edit>(), _redo = new Stack<Edit>();
        internal Annotation Current;
        /// <summary>Selected element (the last one moved): Delete removes it.</summary>
        public Annotation SelectedAnnotation { get; private set; }
        /// <summary>Element under the mouse (it can be moved by dragging it).</summary>
        internal Annotation HoverAnnotation { get; private set; }
        Vector _moveTotal;
        /// <summary>What the current drag moves (the whole element, or only a loupe's bubble).</summary>
        Action<Vector> _mover;
        Point _lastPx;
        ToolKind _toolBeforePicker = ToolKind.Arrow;

        /// <summary>An undoable change (Ctrl+Z): adding, moving or deleting an element.</summary>
        sealed class Edit { public Action Undo, Redo; }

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
        readonly GlassPanel _toolBar, _actionBar, _palette, _recipeMenu, _startBar;
        public CaptureMode Mode { get; private set; }
        public bool AutoWindows => _settings.AutoDetectWindows;
        /// <summary>Border around the area (option): without it, only the handles mark it.</summary>
        public bool ShowBorder => _settings.ShowSelectionBorder;
        readonly Dictionary<CaptureMode, Button> _modeButtons = new Dictionary<CaptureMode, Button>();
        Button _autoWinButton;
        Int32Rect _startMonitor;
        // Palette: color wheel (hue, saturation), brightness, hex code
        Ellipse _wheelMarker;
        Border _valueBar, _valueMarker;
        TextBox _hexBox;
        WrapPanel _recentRow;
        double _hue, _sat, _val = 1;
        bool _syncingHex;
        /// <summary>Recipe run as soon as the area is drawn (Recipe mode), or picked from the menu.</summary>
        public Recipe PendingRecipe { get; private set; }
        /// <summary>Seconds of the timer picked in the bar before the capture (Delay action).</summary>
        public int PendingDelay { get; private set; }
        public bool Redacting { get; private set; }
        readonly Dictionary<ToolKind, Button> _toolButtons = new Dictionary<ToolKind, Button>();
        Button _colorButton, _undoButton, _redoButton;
        Ellipse _colorDot;
        Rectangle _thicknessBar;

        public event Action<OverlayAction> ActionRequested;

        /// <summary>The mode asks for an action as soon as the area is drawn (scroll, video, GIF, recipe).</summary>
        public bool InstantMode => Mode == CaptureMode.Scroll || Mode == CaptureMode.Video || Mode == CaptureMode.Gif || Mode == CaptureMode.Recipe;

        public bool IsDragging => _drag != DragKind.None;
        public bool IsEditing => Selection != null && _drag != DragKind.NewSelection;
        public bool ShowMagnifier => Selection == null || _drag == DragKind.NewSelection || _drag == DragKind.Resize || Tool == ToolKind.Picker;
        public bool ShowCrosshair => _settings.ShowCrosshair && (Selection == null || _drag == DragKind.NewSelection);

        double StrokePx => SizeAt(SizeKind.Stroke, ThicknessLevel);
        double FontPx => SizeAt(SizeKind.Font, ThicknessLevel);
        double StepRadiusPx => SizeAt(SizeKind.Step, ThicknessLevel);
        double BlockPx => SizeAt(SizeKind.Block, ThicknessLevel);
        double LoupeRadiusPx => SizeAt(SizeKind.Loupe, ThicknessLevel);
        double LoupeRingPx => LoupeRingAt(ThicknessLevel);

        /// <summary>Size in pixels of an element of this kind at thickness level 0, 1 or 2.</summary>
        double SizeAt(SizeKind kind, int level) => kind switch
        {
            SizeKind.Stroke => new[] { 2.0, 4.0, 7.0 }[level],
            SizeKind.Highlighter => new[] { 2.0, 4.0, 7.0 }[level] * 4,
            SizeKind.Font => new[] { 16.0, 22.0, 30.0 }[level],
            SizeKind.Step => new[] { 11.0, 14.0, 18.0 }[level],
            SizeKind.Block => new[] { 8.0, 12.0, 18.0 }[level],
            SizeKind.Loupe => new[] { 60.0, 80.0, 110.0 }[level],
            _ => 0
        } * Scale;

        double LoupeRingAt(int level) => Math.Max(2.0 * Scale, SizeAt(SizeKind.Stroke, level) * 0.75);

        /// <summary>Thickness level (0 to 2) closest to the size of a placed element.</summary>
        int LevelOf(Annotation a)
        {
            double size = a.Style.Size;
            int best = 0;
            for (int l = 1; l < 3; l++)
                if (Math.Abs(SizeAt(a.SizeKind, l) - size) < Math.Abs(SizeAt(a.SizeKind, best) - size)) best = l;
            return best;
        }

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
            _startBar = BuildStartBar();
            _ui.Children.Add(_startBar);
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
            else if (mode == CaptureMode.Reopen && cap.Reopened is Int32Rect again)
                Selection = new Rect(again.X, again.Y, again.Width, again.Height); // a capture of the history, to annotate again
            else if (mode == CaptureMode.LastRegion && settings.LastW > 1 && settings.LastH > 1)
            {
                var r = new Rect(settings.LastX - cap.OriginX, settings.LastY - cap.OriginY, settings.LastW, settings.LastH);
                r.Intersect(cap.Bounds);
                if (!r.IsEmpty && r.Width > 1 && r.Height > 1) Selection = r;
            }
            if (Selection != null) EnterEditing();
            UpdateToolButtons();
            SetScale(1.0);
            UpdateStartBar();
        }

        // ------------------------------------------------------------------ scale and markers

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
            if (!_settings.AutoDetectWindows) return null; // automatic selection off
            foreach (var w in Cap.Windows)
            {
                if (px.X < w.X || px.X >= w.X + w.Width || px.Y < w.Y || px.Y >= w.Y + w.Height) continue;
                if (w.Width >= Cap.Width && w.Height >= Cap.Height) break; // the desktop: prefer the monitor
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
                // A handle of the selected (or hovered) element reshapes it: it goes before the area's handles.
                if (Tool != ToolKind.Picker && HandleAt(px) is (Annotation owner, int index))
                {
                    SelectedAnnotation = owner;
                    _mover = d => owner.MoveHandle(index, d);
                    _lastPx = px;
                    _moveTotal = new Vector();
                    Begin(DragKind.MoveAnnotation);
                    _annLayer.InvalidateVisual();
                    return;
                }
                int h = HitHandle(dip);
                if (h >= 0) { _handle = h; _selStart = sel; Begin(DragKind.Resize); return; }
                if (Tool == ToolKind.Picker) { PickColor(px); return; }
                var hit = HitAnnotation(px);
                if (hit is TextAnnotation typed && e.ClickCount >= 2) { EditText(typed); return; }
                if (hit != null)
                {
                    // Dragging an element already placed moves it, whatever the chosen tool.
                    SelectedAnnotation = hit;
                    _mover = hit.MoverAt(px, 6 * Scale);
                    _lastPx = px;
                    _moveTotal = new Vector();
                    Begin(DragKind.MoveAnnotation);
                    _annLayer.InvalidateVisual();
                    return;
                }
                if (SelectedAnnotation != null) { SelectedAnnotation = null; _annLayer.InvalidateVisual(); }
                if (Tool != ToolKind.None) { BeginAnnotation(px); return; }
                if (sel.Contains(px)) { _selStart = sel; Begin(DragKind.Move); return; }
                if (Annotations.Count > 0 || Mode == CaptureMode.Reopen) return;
                Selection = null;
                SetBarsVisible(false);
            }
            Hover = FindWindow(px);
            Begin(DragKind.NewSelection);
            UpdateStartBar();
            _chrome.InvalidateVisual();
        }

        /// <summary>The topmost placed element under this point, inside the area.</summary>
        Annotation HitAnnotation(Point px)
        {
            if (Selection is not Rect sel || !sel.Contains(px)) return null;
            double tol = 6 * Scale;
            // From top to bottom: loupes first, the spotlight and blurs last.
            foreach (var a in AnnotationRenderer.InOrder(Annotations).Reverse())
                if (a.HitTest(px, tol)) return a;
            return null;
        }

        /// <summary>Reshaping handle of the selected (or else hovered) element under this point.</summary>
        (Annotation, int)? HandleAt(Point px)
        {
            double tol = 7 * Scale;
            foreach (var a in new[] { SelectedAnnotation, HoverAnnotation })
            {
                if (a == null || !Annotations.Contains(a)) continue;
                var hs = a.Handles;
                for (int i = 0; i < hs.Count; i++)
                    if (Math.Abs(hs[i].X - px.X) <= tol && Math.Abs(hs[i].Y - px.Y) <= tol) return (a, i);
            }
            return null;
        }

        /// <summary>Resize cursor matching the diagonal of a corner (the ends of a line simply move).</summary>
        static Cursor HandleCursor(Annotation a, int i)
        {
            var hs = a.Handles;
            if (hs.Count != 4) return Cursors.SizeAll;
            var p = hs[i];
            var opposite = hs[(i + 2) % 4];
            return (p.X - opposite.X) * (p.Y - opposite.Y) >= 0 ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }

        /// <summary>Eyedropper: the color of the clicked pixel becomes the current color.</summary>
        void PickColor(Point px)
        {
            var c = Cap.GetPixel((int)px.X, (int)px.Y);
            bool applied = SetColor(c, remember: true, switchTool: false);
            SetTool(_toolBeforePicker);
            Flash(applied ? $"Couleur {Theme.Hex(c)} appliquée à l'élément choisi" : $"Couleur {Theme.Hex(c)} choisie");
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
                case ToolKind.Spotlight:
                    Current = new SpotlightAnnotation(Cap.Bounds, px, 6 * Scale);
                    break;
                case ToolKind.Loupe:
                    Current = new LoupeAnnotation(CurrentColor, LoupeRingPx, Cap, Annotations, px, LoupeRadiusPx);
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
                case DragKind.MoveAnnotation:
                    var d = px - _lastPx;
                    if (SelectedAnnotation != null && d.Length > 0)
                    {
                        _mover(d);
                        _moveTotal += d;
                        _lastPx = px;
                        _annLayer.InvalidateVisual();
                    }
                    break;
                default:
                    if (Selection == null)
                    {
                        Hover = FindWindow(px);
                        if (!Cap.MonitorAt(px).Equals(_startMonitor)) UpdateStartBar(); // the bar follows the monitor of the mouse
                    }
                    else
                    {
                        // On a handle of the hovered element (an ellipse's corner is off its outline), it stays hovered.
                        var hov = Tool == ToolKind.Picker ? null : HandleAt(px)?.Item1 ?? HitAnnotation(px);
                        if (hov != HoverAnnotation) { HoverAnnotation = hov; _annLayer.InvalidateVisual(); }
                    }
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
                    if (!_dragMoved && Hover is Int32Rect h) Selection = ClipRect(new Rect(h.X, h.Y, h.Width, h.Height));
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
                    if (Current is LoupeAnnotation loupe && Selection is Rect area) loupe.Settle(area);
                    if (Current != null && Current.IsValid) AddAnnotation(Current);
                    Current = null;
                    _annLayer.InvalidateVisual();
                    break;
                case DragKind.MoveAnnotation:
                    if (SelectedAnnotation != null && _moveTotal.Length > 0.5)
                    {
                        var mover = _mover;
                        var total = _moveTotal;
                        PushEdit(() => mover(-total), () => mover(total));
                    }
                    _annLayer.InvalidateVisual();
                    break;
            }
            UpdateStartBar();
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
            else if (kind == DragKind.MoveAnnotation) { if (SelectedAnnotation != null) _mover?.Invoke(-_moveTotal); _annLayer.InvalidateVisual(); }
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
                var grip = Tool == ToolKind.Picker ? null : HandleAt(ToPx(dip));
                if (grip is (Annotation owner, int index)) c = HandleCursor(owner, index);
                else if (h >= 0) c = h == 0 || h == 4 ? Cursors.SizeNWSE : h == 2 || h == 6 ? Cursors.SizeNESW : h == 1 || h == 5 ? Cursors.SizeNS : Cursors.SizeWE;
                else if (Tool == ToolKind.Picker) c = Cursors.Cross;
                else if (HoverAnnotation != null) c = Cursors.SizeAll;
                else if (Tool == ToolKind.Text) c = Cursors.IBeam;
                else if (Tool != ToolKind.None) c = Cursors.Cross;
                else if (sel.Contains(ToPx(dip))) c = Cursors.SizeAll;
                else c = Annotations.Count == 0 ? Cursors.Cross : Cursors.Arrow;
            }
            if (_surface.Cursor != c) _surface.Cursor = c;
        }

        // ------------------------------------------------------------------ area geometry

        /// <summary>Where the area can go: the whole frozen screen, or the image of the history opened again (it can be cropped, not enlarged).</summary>
        Rect Limit => Cap.Reopened is Int32Rect r ? new Rect(r.X, r.Y, r.Width, r.Height) : Cap.Bounds;

        Rect ClipRect(Rect r)
        {
            r = new Rect(new Point(Math.Round(r.Left), Math.Round(r.Top)), new Point(Math.Round(r.Right), Math.Round(r.Bottom)));
            r.Intersect(Limit);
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
            var lim = Limit;
            double x = Math.Clamp(Math.Round(s.X + d.X), lim.Left, Math.Max(lim.Left, lim.Right - s.Width));
            double y = Math.Clamp(Math.Round(s.Y + d.Y), lim.Top, Math.Max(lim.Top, lim.Bottom - s.Height));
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
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (HandleKey(key, Keyboard.Modifiers)) e.Handled = true;
        }

        /// <summary>A key of the capture screen, with its modifiers; true if it was used.</summary>
        internal bool HandleKey(Key key, ModifierKeys mods)
        {
            if (_textBox != null) return false;
            if (Keyboard.FocusedElement is TextBox) return false; // hex code being typed
            bool ctrl = (mods & ModifierKeys.Control) != 0, shift = (mods & ModifierKeys.Shift) != 0;
            bool handled = true;

            switch (key)
            {
                case Key.Escape:
                    if (_drag != DragKind.None) CancelDrag();
                    else if (Tool == ToolKind.Picker) SetTool(_toolBeforePicker);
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
                case Key.OemPeriod when ctrl:
                case Key.OemSemicolon when ctrl:
                    Request(OverlayAction.Settings);
                    break;
                case Key.Delete:
                case Key.Back:
                    if (SelectedAnnotation != null) DeleteSelected(); else handled = false;
                    break;
                case Key.I when !ctrl && IsEditing:
                    SetTool(Tool == ToolKind.Picker ? _toolBeforePicker : ToolKind.Picker);
                    break;
                case Key.W when !ctrl && Selection == null:
                    ToggleAutoWindows();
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
            return handled;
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
            Key.S => ToolKind.Spotlight,
            Key.G => ToolKind.Loupe,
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
            Selection = ClipRect(new Rect(m.X, m.Y, m.Width, m.Height));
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
            if (Mode == CaptureMode.Reopen && action is OverlayAction.Scroll or OverlayAction.Video or OverlayAction.Gif)
            {
                // They work on the real screen, not on an image opened again
                Flash("Défilement, vidéo et GIF : pas sur une capture rouverte");
                return;
            }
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

        /// <summary>Masks the sensitive info of the area right away (pixelation, undoable with Ctrl+Z).</summary>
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

        /// <summary>For the self-test: masks and waits for the end.</summary>
        internal async System.Threading.Tasks.Task<int> TestRedactAsync()
        {
            int before = Annotations.Count;
            RedactNow();
            while (Redacting) await System.Threading.Tasks.Task.Delay(20);
            return Annotations.Count - before;
        }

        // ------------------------------------------------------------------ annotations

        void PushEdit(Action undo, Action redo)
        {
            _undo.Push(new Edit { Undo = undo, Redo = redo });
            _redo.Clear();
            UpdateToolButtons();
        }

        public void AddAnnotation(Annotation a)
        {
            Annotations.Add(a);
            PushEdit(() => { Annotations.Remove(a); if (SelectedAnnotation == a) SelectedAnnotation = null; }, () => Annotations.Add(a));
            _annLayer.InvalidateVisual();
        }

        void DeleteSelected()
        {
            var a = SelectedAnnotation;
            int i = Annotations.IndexOf(a);
            if (i < 0) return;
            Annotations.RemoveAt(i);
            SelectedAnnotation = null;
            HoverAnnotation = null;
            PushEdit(() => Annotations.Insert(Math.Min(i, Annotations.Count), a), () => Annotations.Remove(a));
            _annLayer.InvalidateVisual();
        }

        /// <summary>
        /// Applies the chosen color or thickness to the selected element, undoable. While the wheel or the
        /// brightness bar is being dragged, the changes add up into a single undo step.
        /// Returns false when no selected element takes this change (the choice is then for the next drawings only).
        /// </summary>
        bool RestyleSelected(Color? color, int? level)
        {
            var a = SelectedAnnotation;
            if (a == null || !Annotations.Contains(a)) return false;
            bool takesColor = color.HasValue && a.HasColor, takesSize = level.HasValue && a.SizeKind != SizeKind.None;
            if (!takesColor && !takesSize) return false;
            var before = a.Style;
            var after = before;
            if (takesColor) after = after with { Color = color.Value };
            if (takesSize) after = after with { Size = SizeAt(a.SizeKind, level.Value), Extra = a.SizeKind == SizeKind.Loupe ? LoupeRingAt(level.Value) : before.Extra };
            if (after == before) return true;
            a.Style = after;
            if (_liveColor && _liveEdit is (Annotation target, Edit edit) && target == a && _undo.Count > 0 && _undo.Peek() == edit)
                edit.Redo = () => a.Style = after;
            else
            {
                PushEdit(() => a.Style = before, () => a.Style = after);
                _liveEdit = _liveColor ? (a, _undo.Peek()) : null;
            }
            _annLayer.InvalidateVisual();
            return true;
        }

        /// <summary>The wheel or the brightness bar is being dragged (its color changes make one undo step).</summary>
        bool _liveColor;
        (Annotation, Edit)? _liveEdit;

        void SetLiveColor(bool on)
        {
            _liveColor = on;
            if (!on) _liveEdit = null;
        }

        /// <summary>Double-click on a text: it can be typed again, in place, with its color and size.</summary>
        void EditText(TextAnnotation t)
        {
            if (_textBox != null) CommitText();
            int i = Annotations.IndexOf(t);
            if (i < 0) return;
            if (_drag != DragKind.None) CancelDrag();
            Annotations.RemoveAt(i); // hidden while it is edited; put back by CommitText or CancelText
            _editing = t;
            _editingIndex = i;
            SelectedAnnotation = null;
            HoverAnnotation = null;
            _annLayer.InvalidateVisual();
            StartText(t.Origin, t.Color, t.FontSize, t.Text);
        }

        TextAnnotation _editing;
        int _editingIndex;

        public void Undo()
        {
            if (_textBox != null) CommitText();
            if (_undo.Count == 0) return;
            var e = _undo.Pop();
            e.Undo();
            _redo.Push(e);
            HoverAnnotation = null;
            _annLayer.InvalidateVisual();
            UpdateToolButtons();
        }

        public void Redo()
        {
            if (_textBox != null) CommitText();
            if (_redo.Count == 0) return;
            var e = _redo.Pop();
            e.Redo();
            _undo.Push(e);
            _annLayer.InvalidateVisual();
            UpdateToolButtons();
        }

        /// <summary>Opens the text box at px: a new text, or (with text) a placed text typed again.</summary>
        void StartText(Point px, Color? color = null, double? fontPx = null, string text = null)
        {
            _textPos = px;
            var brush = new SolidColorBrush(color ?? CurrentColor);
            _textBox = new TextBox
            {
                MinWidth = 60,
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.SemiBold,
                FontSize = (fontPx ?? FontPx) / Scale,
                Foreground = brush,
                CaretBrush = brush,
                Background = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)),
                BorderBrush = Theme.Accent,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(0),
                AcceptsReturn = true
            };
            if (text != null)
            {
                _textBox.Text = text;
                _textBox.CaretIndex = text.Length;
            }
            Canvas.SetLeft(_textBox, px.X / Scale - 3);
            Canvas.SetTop(_textBox, px.Y / Scale - 1);
            _textBox.PreviewKeyDown += OnTextKey;
            _ui.Children.Add(_textBox);
            Dispatcher.BeginInvoke(new Action(() => { if (_textBox != null) Keyboard.Focus(_textBox); }), DispatcherPriority.Input);
        }

        void OnTextKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { CancelText(); e.Handled = true; }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { CommitText(); e.Handled = true; }
        }

        void CommitText()
        {
            if (_textBox == null) return;
            string text = _textBox.Text.TrimEnd();
            RemoveTextBox();
            if (_editing is TextAnnotation t)
            {
                // A placed text typed again: same element, so Ctrl+Z puts the previous words back.
                int i = Math.Min(_editingIndex, Annotations.Count);
                _editing = null;
                string old = t.Text;
                if (text.Length == 0) PushEdit(() => Annotations.Insert(Math.Min(i, Annotations.Count), t), () => Annotations.Remove(t));
                else
                {
                    Annotations.Insert(i, t);
                    if (text != old)
                    {
                        t.SetText(text);
                        PushEdit(() => t.SetText(old), () => t.SetText(text));
                    }
                }
                _annLayer.InvalidateVisual();
                return;
            }
            if (text.Length > 0) AddAnnotation(new TextAnnotation(CurrentColor, _textPos, text, FontPx));
        }

        /// <summary>Esc in the text box: a new text is dropped, a text being typed again stays as it was.</summary>
        void CancelText()
        {
            var t = _editing;
            int i = _editingIndex;
            _editing = null;
            RemoveTextBox();
            if (t == null) return;
            Annotations.Insert(Math.Min(i, Annotations.Count), t);
            _annLayer.InvalidateVisual();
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
            if (tool == ToolKind.Picker && Tool != ToolKind.Picker) _toolBeforePicker = Tool == ToolKind.None ? ToolKind.Arrow : Tool;
            // Taking a drawing tool means drawing something new: the selected element no longer follows the color.
            // (Back from the eyedropper, it stays selected: the picked color may have gone to it.)
            if (tool != Tool && tool != ToolKind.None && tool != ToolKind.Picker && Tool != ToolKind.Picker && SelectedAnnotation != null)
            {
                SelectedAnnotation = null;
                _annLayer.InvalidateVisual();
            }
            Tool = tool;
            UpdateToolButtons();
            UpdateCursor(Mouse.GetPosition(_surface));
        }

        /// <param name="remember">Free color (wheel, code, eyedropper): kept among the recent colors.</param>
        /// <returns>True if the color went to the selected element too.</returns>
        bool SetColor(Color c, bool remember = false, bool switchTool = true)
        {
            CurrentColor = c;
            _colorDot.Fill = new SolidColorBrush(c);
            _settings.Color = Theme.Hex(c);
            if (remember)
            {
                string hex = Theme.Hex(c);
                _settings.CustomColors.RemoveAll(x => x.Equals(hex, StringComparison.OrdinalIgnoreCase));
                _settings.CustomColors.Insert(0, hex);
                if (_settings.CustomColors.Count > 6) _settings.CustomColors.RemoveRange(6, _settings.CustomColors.Count - 6);
            }
            SyncPicker();
            if (RestyleSelected(c, null))
            {
                if (!_liveColor) Flash("Couleur appliquée à l'élément choisi");
                return true;
            }
            if (switchTool && (Tool == ToolKind.None || Tool == ToolKind.Pixelate || Tool == ToolKind.Spotlight)) SetTool(ToolKind.Arrow);
            return false;
        }

        /// <summary>Next thickness; with an element selected, it goes from that element's own thickness and applies to it.</summary>
        void CycleThickness()
        {
            var a = SelectedAnnotation;
            bool own = a != null && Annotations.Contains(a) && a.SizeKind != SizeKind.None;
            ThicknessLevel = ((own ? LevelOf(a) : ThicknessLevel) + 1) % 3;
            _settings.Thickness = ThicknessLevel;
            UpdateThicknessIcon();
            if (RestyleSelected(null, ThicknessLevel))
                Flash(a is PixelateAnnotation ? "Flou de l'élément choisi changé" : "Taille de l'élément choisi changée");
        }

        void UpdateThicknessIcon() => _thicknessBar.Height = new[] { 2.0, 4.0, 7.0 }[ThicknessLevel];

        void UpdateToolButtons()
        {
            foreach (var kv in _toolButtons) kv.Value.Tag = kv.Key == Tool ? "active" : null;
            if (_undoButton != null) _undoButton.IsEnabled = _undo.Count > 0;
            if (_redoButton != null) _redoButton.IsEnabled = _redo.Count > 0;
        }

        // ------------------------------------------------------------------ toolbars (frosted glass)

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
            AddTool(stack, ToolKind.Text, Icons.Text, "Texte (T) · double-clic sur un texte posé pour le réécrire");
            AddTool(stack, ToolKind.Step, Icons.Step, "Étape numérotée (N)");
            AddTool(stack, ToolKind.Spotlight, Icons.Spotlight, "Projecteur : éclaire une zone, assombrit le reste (S)");
            AddTool(stack, ToolKind.Loupe, Icons.Loupe, "Loupe : agrandit un détail dans une bulle (G)");
            AddTool(stack, ToolKind.Pixelate, Icons.Pixelate, "Flouter (B)");
            var redact = IconButton(Icons.Make(Icons.EyeSlash), "Masquer les infos sensibles (M)");
            redact.Click += (s, e) => RedactNow();
            stack.Children.Add(redact);
            stack.Children.Add(Divider(false));

            _colorDot = new Ellipse { Width = 18, Height = 18, Fill = new SolidColorBrush(CurrentColor), Stroke = Brushes.White, StrokeThickness = 2 };
            _colorButton = IconButton(_colorDot, "Couleur (va aussi à l'élément choisi)");
            _colorButton.Click += (s, e) => SetPaletteVisible(_palette.Visibility != Visibility.Visible);
            stack.Children.Add(_colorButton);
            var picker = IconButton(Icons.Make(Icons.Picker), "Pipette : prendre une couleur sur la capture (I)");
            picker.Click += (s, e) => SetTool(Tool == ToolKind.Picker ? _toolBeforePicker : ToolKind.Picker);
            _toolButtons[ToolKind.Picker] = picker;
            stack.Children.Add(picker);

            _thicknessBar = new Rectangle { Width = 18, Fill = Theme.Text, RadiusX = 1, RadiusY = 1 };
            var thickness = IconButton(_thicknessBar, "Épaisseur (clic pour changer ; va aussi à l'élément choisi)");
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

        // ------------------------------------------------------------------ palette : couleurs, roue, code, pipette

        const double WheelSize = 168;
        static BitmapSource _wheelBitmap;

        GlassPanel BuildPalette()
        {
            var stack = new StackPanel { Width = WheelSize + 12, Margin = new Thickness(2) };
            var swatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            foreach (var hex in Theme.Palette) swatches.Children.Add(Swatch((Color)ColorConverter.ConvertFromString(hex), false));
            stack.Children.Add(swatches);
            _recentRow = new WrapPanel();
            stack.Children.Add(_recentRow);
            stack.Children.Add(Divider(false));

            // Wheel: the hue turns, the saturation goes from the center (white) to the edge
            var wheel = new Grid { Width = WheelSize, Height = WheelSize, Margin = new Thickness(0, 4, 0, 6), HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            wheel.Children.Add(new Image { Source = WheelBitmap(), Width = WheelSize, Height = WheelSize });
            _wheelMarker = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2.5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Effect = Ui.Shadow(4, 0.5, 0.6) };
            wheel.Children.Add(_wheelMarker);
            void WheelAt(Point p)
            {
                double r = WheelSize / 2, dx = p.X - r, dy = p.Y - r;
                _hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                _sat = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / r);
                if (_val < 0.15) _val = 1;
                SetColor(Theme.FromHsv(_hue, _sat, _val));
            }
            wheel.MouseLeftButtonDown += (s, e) => { wheel.CaptureMouse(); SetLiveColor(true); WheelAt(e.GetPosition(wheel)); e.Handled = true; };
            wheel.MouseMove += (s, e) => { if (wheel.IsMouseCaptured) WheelAt(e.GetPosition(wheel)); };
            wheel.MouseLeftButtonUp += (s, e) => { if (wheel.IsMouseCaptured) { wheel.ReleaseMouseCapture(); SetLiveColor(false); SetColor(CurrentColor, remember: true); RefreshRecent(); } };
            wheel.LostMouseCapture += (s, e) => SetLiveColor(false);
            stack.Children.Add(wheel);

            // Brightness
            var value = new Grid { Height = 16, Margin = new Thickness(6, 0, 6, 8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            _valueBar = new Border { CornerRadius = new CornerRadius(6), Height = 12, BorderThickness = new Thickness(1), BorderBrush = Theme.GlassBorder };
            _valueMarker = new Border { Width = 8, Height = 16, CornerRadius = new CornerRadius(4), Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
            value.Children.Add(_valueBar);
            value.Children.Add(_valueMarker);
            void ValueAt(Point p)
            {
                _val = Math.Clamp(p.X / Math.Max(1, value.ActualWidth), 0, 1);
                SetColor(Theme.FromHsv(_hue, _sat, _val));
            }
            value.MouseLeftButtonDown += (s, e) => { value.CaptureMouse(); SetLiveColor(true); ValueAt(e.GetPosition(value)); e.Handled = true; };
            value.MouseMove += (s, e) => { if (value.IsMouseCaptured) ValueAt(e.GetPosition(value)); };
            value.MouseLeftButtonUp += (s, e) => { if (value.IsMouseCaptured) { value.ReleaseMouseCapture(); SetLiveColor(false); SetColor(CurrentColor, remember: true); RefreshRecent(); } };
            value.LostMouseCapture += (s, e) => SetLiveColor(false);
            stack.Children.Add(value);

            // Hex code and eyedropper
            var row = new DockPanel { Margin = new Thickness(2, 0, 2, 2) };
            var pick = IconButton(Icons.Make(Icons.Picker), "Pipette : prendre une couleur sur la capture (I)");
            pick.Width = pick.Height = 30;
            pick.Margin = new Thickness(6, 0, 0, 0);
            pick.Click += (s, e) => { SetPaletteVisible(false); SetTool(ToolKind.Picker); };
            DockPanel.SetDock(pick, Dock.Right);
            row.Children.Add(pick);
            _hexBox = new TextBox { Style = FindStyle("MacTextBox"), Height = 30, FontFamily = new FontFamily("Consolas, Segoe UI"), ToolTip = "Code hexadécimal, par exemple #FF2D55 (Entrée pour valider)" };
            _hexBox.TextChanged += (s, e) =>
            {
                if (_syncingHex) return;
                if (_hexBox.Text.Trim().TrimStart('#').Length == 6 && Theme.TryParseHex(_hexBox.Text, out var c)) SetColor(c);
            };
            _hexBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { if (Theme.TryParseHex(_hexBox.Text, out var c)) SetColor(c, remember: true); SetPaletteVisible(false); Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { SetPaletteVisible(false); Focus(); e.Handled = true; }
            };
            row.Children.Add(_hexBox);
            stack.Children.Add(row);
            SyncPicker();
            return MakePanel(stack);
        }

        Button Swatch(Color c, bool recent)
        {
            var dot = new Ellipse
            {
                Width = 18,
                Height = 18,
                Fill = new SolidColorBrush(c),
                Stroke = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
                StrokeThickness = 1
            };
            var b = IconButton(dot, Theme.Hex(c) + (recent ? " (récente)" : ""));
            b.Width = 30;
            b.Height = 30;
            b.Click += (s, e) => { SetColor(c); SetPaletteVisible(false); };
            return b;
        }

        void RefreshRecent()
        {
            if (_recentRow == null) return;
            _recentRow.Children.Clear();
            foreach (var hex in _settings.CustomColors.Take(6))
                if (Theme.TryParseHex(hex, out var c)) _recentRow.Children.Add(Swatch(c, true));
        }

        /// <summary>Syncs the wheel, the brightness and the code with the current color.</summary>
        void SyncPicker()
        {
            if (_wheelMarker == null) return;
            var (h, sat, v) = Theme.ToHsv(CurrentColor);
            if (sat > 0.01 && v > 0.01) _hue = h;
            _sat = sat;
            _val = v;
            double r = WheelSize / 2, a = _hue * Math.PI / 180;
            _wheelMarker.Margin = new Thickness(r + Math.Cos(a) * _sat * r - 7, r + Math.Sin(a) * _sat * r - 7, 0, 0);
            _wheelMarker.Fill = new SolidColorBrush(CurrentColor);
            _valueBar.Background = new LinearGradientBrush(Colors.Black, Theme.FromHsv(_hue, _sat, 1), 0);
            _valueMarker.Margin = new Thickness(Math.Max(0, _val * (WheelSize - 12 - 8)), 0, 0, 0);
            _syncingHex = true;
            if (!_hexBox.IsKeyboardFocused) _hexBox.Text = Theme.Hex(CurrentColor);
            _syncingHex = false;
        }

        static BitmapSource WheelBitmap()
        {
            if (_wheelBitmap != null) return _wheelBitmap;
            int n = (int)WheelSize * 2;
            var px = new byte[n * n * 4];
            double r = n / 2.0;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    double dx = x + 0.5 - r, dy = y + 0.5 - r, d = Math.Sqrt(dx * dx + dy * dy) / r;
                    if (d > 1.01) continue;
                    double hue = (Math.Atan2(dy, dx) * 180 / Math.PI + 360) % 360;
                    var c = Theme.FromHsv(hue, Math.Min(1, d), 1);
                    double alpha = Math.Clamp((1 - d) * r, 0, 1);
                    int i = (y * n + x) * 4;
                    px[i] = (byte)(c.B * alpha);
                    px[i + 1] = (byte)(c.G * alpha);
                    px[i + 2] = (byte)(c.R * alpha);
                    px[i + 3] = (byte)(255 * alpha);
                }
            var bmp = BitmapSource.Create(n, n, 192, 192, PixelFormats.Pbgra32, null, px, n * 4);
            bmp.Freeze();
            return _wheelBitmap = bmp;
        }

        // ------------------------------------------------------------------ bar before the capture (like Cmd+Shift+5 on a Mac)

        GlassPanel BuildStartBar()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (mode, icon, label, tip) in new[]
            {
                (CaptureMode.Region, Icons.Viewfinder, "Zone", "Capturer une zone, puis l'annoter"),
                (CaptureMode.Scroll, Icons.Scroll, "Défilement", "Capture avec défilement : tracez la zone qui défile"),
                (CaptureMode.Video, Icons.Video, "Vidéo", "Enregistrer une zone en vidéo MP4"),
                (CaptureMode.Gif, Icons.Film, "GIF", "Enregistrer une zone en GIF animé"),
            })
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(Icons.Make(icon, 16));
                sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                var b = new Button { Style = FindStyle("KadrActionButton"), Content = sp, ToolTip = tip, Padding = new Thickness(10, 0, 11, 0) };
                var m = mode;
                b.Click += (s, e) => SetMode(m);
                _modeButtons[mode] = b;
                row.Children.Add(b);
            }
            row.Children.Add(Divider(true));
            _autoWinButton = IconButton(Icons.Make(Icons.WindowAuto), "");
            _autoWinButton.Click += (s, e) => ToggleAutoWindows();
            row.Children.Add(_autoWinButton);
            var full = IconButton(Icons.Make(Icons.Screen), "Écran entier (Ctrl+A)");
            full.Click += (s, e) => SelectMonitor();
            row.Children.Add(full);
            row.Children.Add(Divider(true));
            // Timer: the screen unfreezes, a countdown leaves time to open a menu, then the capture screen comes back
            var timer = Icons.Themed(Icons.Timer, "KadrMuted", 16); // not in a button: Make would find no color to take
            timer.Margin = new Thickness(6, 0, 2, 0);
            timer.VerticalAlignment = VerticalAlignment.Center;
            timer.ToolTip = "Retardateur";
            row.Children.Add(timer);
            foreach (int seconds in new[] { 3, 5, 10 })
            {
                var b = new Button { Style = FindStyle("KadrActionButton"), Content = new TextBlock { Text = $"{seconds} s", VerticalAlignment = VerticalAlignment.Center }, Padding = new Thickness(8, 0, 8, 0),
                                     ToolTip = $"Capturer dans {seconds} secondes : le temps d'ouvrir un menu ou de survoler ce qu'il faut montrer" };
                b.Click += (s, e) => RequestDelay(seconds);
                row.Children.Add(b);
            }
            row.Children.Add(Divider(true));
            var gear = IconButton(Icons.Make(Icons.Gear), "Réglages (Ctrl+,)");
            gear.Click += (s, e) => Request(OverlayAction.Settings);
            row.Children.Add(gear);
            var close = IconButton(Icons.Make(Icons.Close), "Fermer (Échap)");
            close.Click += (s, e) => Request(OverlayAction.Cancel);
            row.Children.Add(close);
            var panel = MakePanel(row);
            panel.Visibility = Visibility.Collapsed;
            return panel;
        }

        /// <summary>Visible as long as no area is drawn, at the bottom of the monitor holding the mouse.</summary>
        void UpdateStartBar()
        {
            if (_startBar == null) return;
            bool show = Selection == null && _drag != DragKind.NewSelection;
            _startBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            CaptureMode? active = Mode switch
            {
                CaptureMode.Scroll => CaptureMode.Scroll,
                CaptureMode.Video => CaptureMode.Video,
                CaptureMode.Gif => CaptureMode.Gif,
                CaptureMode.Recipe => null,
                _ => CaptureMode.Region
            };
            foreach (var kv in _modeButtons) kv.Value.Tag = kv.Key == active ? "primary" : null;
            bool on = _settings.AutoDetectWindows;
            _autoWinButton.Tag = on ? "active" : null;
            _autoWinButton.ToolTip = "Sélection automatique des fenêtres : " + (on ? "activée" : "désactivée") + " (W)";
            _startMonitor = Cap.MonitorAt(CursorPx);
            var mon = MonitorDip(CursorPx);
            _startBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = _startBar.DesiredSize;
            Place(_startBar, Math.Round(mon.Left + (mon.Width - size.Width) / 2), Math.Round(mon.Bottom - size.Height - 34), size, Scale);
        }

        /// <summary>Timer from the bar before the capture: remembered for the tray menu and its shortcut.</summary>
        void RequestDelay(int seconds)
        {
            PendingDelay = seconds;
            _settings.CaptureDelay = seconds;
            Request(OverlayAction.Delay);
        }

        void SetMode(CaptureMode mode)
        {
            Mode = mode;
            PendingRecipe = null;
            UpdateStartBar();
            _chrome.InvalidateVisual();
        }

        void ToggleAutoWindows()
        {
            _settings.AutoDetectWindows = !_settings.AutoDetectWindows;
            _settings.Save();
            Hover = FindWindow(CursorPx);
            UpdateStartBar();
            Flash("Sélection automatique des fenêtres " + (_settings.AutoDetectWindows ? "activée" : "désactivée"));
            _chrome.InvalidateVisual();
        }

        void SetBarsVisible(bool visible)
        {
            var v = visible ? Visibility.Visible : Visibility.Collapsed;
            _toolBar.Visibility = v;
            _actionBar.Visibility = v;
            if (!visible) { _palette.Visibility = Visibility.Collapsed; _recipeMenu.Visibility = Visibility.Collapsed; }
            UpdateStartBar();
        }

        void SetPaletteVisible(bool visible)
        {
            _palette.Visibility = visible && Selection != null ? Visibility.Visible : Visibility.Collapsed;
            if (visible) { _recipeMenu.Visibility = Visibility.Collapsed; RefreshRecent(); SyncPicker(); }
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
                // aligned with the bottom of the toolbar: never covers the action bar
                double py = Math.Clamp(ty + tb.Height - ps.Height, mon.Top + pad, Math.Max(mon.Top + pad, mon.Bottom - pad - ps.Height));
                double px = tx > L ? tx + tb.Width + gap : tx - gap - ps.Width;
                if (px + ps.Width > mon.Right - pad || px < mon.Left + pad) px = tx - gap - ps.Width;
                Place(_palette, px, py, ps, k);
            }
            if (_recipeMenu.Visibility == Visibility.Visible)
            {
                _recipeMenu.Measure(inf);
                var rs = _recipeMenu.DesiredSize;
                // above (or below) the action bar, right-aligned
                double rx = Math.Clamp(ax + ab.Width - rs.Width, mon.Left + pad, Math.Max(mon.Left + pad, mon.Right - pad - rs.Width));
                double ry = ay > B ? ay + ab.Height + 6 : ay - 6 - rs.Height;
                if (ry + rs.Height > mon.Bottom - pad) ry = ay - 6 - rs.Height;
                if (ry < mon.Top + pad) ry = ay + ab.Height + 6;
                Place(_recipeMenu, rx, ry, rs, k);
            }
        }

        // ------------------------------------------------------------------ self-test entry points

        internal void TestMoveAnnotation(Annotation a, Vector d)
        {
            SelectedAnnotation = a;
            a.Offset(d);
            PushEdit(() => a.Offset(-d), () => a.Offset(d));
            _annLayer.InvalidateVisual();
        }

        internal Annotation TestHit(Point px) => HitAnnotation(px);

        /// <summary>Toolbar (true) or action bar (false), in WPF units.</summary>
        internal Rect TestBarRect(bool tools)
        {
            var bar = tools ? _toolBar : _actionBar;
            return new Rect(Canvas.GetLeft(bar), Canvas.GetTop(bar), bar.ActualWidth, bar.ActualHeight);
        }

        /// <summary>Like a mouse drag: grabs the element at px and moves it by d (undoable).</summary>
        internal bool TestDrag(Point px, Vector d)
        {
            var a = HitAnnotation(px);
            if (a == null) return false;
            var mover = a.MoverAt(px, 6 * Scale);
            SelectedAnnotation = a;
            mover(d);
            PushEdit(() => mover(-d), () => mover(d));
            _annLayer.InvalidateVisual();
            return true;
        }

        /// <summary>Like a mouse stroke with the chosen tool, from a to b.</summary>
        internal void TestDraw(ToolKind tool, Point a, Point b)
        {
            SetTool(tool);
            BeginAnnotation(a);
            Current?.Update(b, false);
            FinishDrag();
        }
        internal void TestDeleteSelected() => DeleteSelected();
        internal void TestSelect(Annotation a) { SelectedAnnotation = a; _annLayer.InvalidateVisual(); }
        internal bool TestSetColor(Color c) => SetColor(c);
        internal void TestCycleThickness() => CycleThickness();
        internal int TestUndoCount => _undo.Count;
        internal void TestDelay(int seconds) => RequestDelay(seconds);

        /// <summary>Like dragging the wheel through several colors, then letting go.</summary>
        internal void TestWheelDrag(params Color[] colors)
        {
            SetLiveColor(true);
            foreach (var c in colors) SetColor(c);
            SetLiveColor(false);
            SetColor(CurrentColor, remember: true);
        }

        /// <summary>Like a mouse drag starting on a handle of the selected or hovered element (undoable); false if none is there.</summary>
        internal bool TestDragHandle(Point px, Vector d)
        {
            if (HandleAt(px) is not (Annotation a, int i)) return false;
            SelectedAnnotation = a;
            a.MoveHandle(i, d);
            PushEdit(() => a.MoveHandle(i, -d), () => a.MoveHandle(i, d));
            _annLayer.InvalidateVisual();
            return true;
        }

        /// <summary>Like a double-click on the text at px, then typing (null: Esc instead of Enter).</summary>
        internal bool TestRetype(Point px, string text)
        {
            if (HitAnnotation(px) is not TextAnnotation t) return false;
            EditText(t);
            if (_textBox == null) return false;
            if (text == null) { CancelText(); return true; }
            _textBox.Text = text;
            CommitText();
            return true;
        }
        internal void TestPick(Point px) { SetTool(ToolKind.Arrow); SetTool(ToolKind.Picker); PickColor(px); }
        internal void TestShowPalette() => SetPaletteVisible(true);
        internal void TestToggleAutoWindows() => ToggleAutoWindows();
        internal bool StartBarVisible => _startBar.Visibility == Visibility.Visible;
        internal void TestSetHover(Annotation a) { HoverAnnotation = a; _annLayer.InvalidateVisual(); }

        internal void TestSetCursor(Point px)
        {
            CursorPx = px;
            if (Selection == null) { Hover = FindWindow(px); UpdateStartBar(); }
            _chrome.InvalidateVisual();
        }

        internal void TestSetSelection(Rect r)
        {
            Selection = ClipRect(r);
            EnterEditing();
        }

        internal Rect TestTextBoxRect => _textBox == null ? Rect.Empty : new Rect(Canvas.GetLeft(_textBox), Canvas.GetTop(_textBox), _textBox.ActualWidth, _textBox.ActualHeight);
    }

    /// <summary>Draws the annotations (inside the chosen area).</summary>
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
            AnnotationRenderer.RenderAll(dc, _v.Annotations, _v.Current);
            if (clip) dc.Pop();
            // Dashed outline of the hovered or selected element: shows what is about to move
            var mark = _v.HoverAnnotation ?? _v.SelectedAnnotation;
            if (mark != null && _v.Annotations.Contains(mark))
            {
                var b = mark.Bounds;
                b.Inflate(4 * _v.Scale, 4 * _v.Scale);
                var pen = new Pen(Theme.Accent, 1.5 * _v.Scale) { DashStyle = new DashStyle(new[] { 3.0, 2.0 }, 0) };
                dc.DrawRoundedRectangle(null, pen, b, 4 * _v.Scale, 4 * _v.Scale);
                // Handles that reshape it: ends of a line or an arrow, corners of a shape, a blur or a spotlight
                var ring = new Pen(Theme.Accent, 1.5 * _v.Scale);
                foreach (var h in mark.Handles)
                    dc.DrawEllipse(Brushes.White, ring, h, 4.5 * _v.Scale, 4.5 * _v.Scale);
            }
            dc.Pop();
        }
    }
}
