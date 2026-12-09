using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    public enum ToolKind { None, Pen, Line, Arrow, Rectangle, Ellipse, Highlighter, Text, Step, Pixelate, Spotlight, Loupe, Picker }

    /// <summary>Un dessin posé sur la capture. Toutes les coordonnées sont en pixels de l'image.</summary>
    public abstract class Annotation
    {
        public Color Color { get; protected set; }
        public double Thickness { get; protected set; }

        public abstract void Render(DrawingContext dc);
        public virtual void Update(Point p, bool shift) { }

        /// <summary>Couche de dessin : 0 flous et masques, 1 projecteur, 2 dessins, 3 loupes (au-dessus de tout).</summary>
        public virtual int Layer => 2;

        /// <summary>Ce que déplace un glisser commencé en p (tout l'élément, sauf pour la loupe : bulle ou détail).</summary>
        public virtual Action<Vector> MoverAt(Point p, double tol) => Offset;
        public virtual bool IsValid => true;

        /// <summary>Rectangle qui englobe le dessin (pixels de l'image).</summary>
        public abstract Rect Bounds { get; }
        /// <summary>Le point (pixels) touche-t-il le dessin, à tol pixels près ?</summary>
        public abstract bool HitTest(Point p, double tol);
        /// <summary>Déplace le dessin.</summary>
        public abstract void Offset(Vector d);

        protected static double DistToSegment(Point p, Point a, Point b)
        {
            var ab = b - a;
            double len2 = ab.LengthSquared;
            if (len2 < 1e-9) return (p - a).Length;
            double t = Math.Clamp(Vector.Multiply(p - a, ab) / len2, 0, 1);
            return (p - (a + t * ab)).Length;
        }

        protected SolidColorBrush Brush(byte alpha = 255)
        {
            var b = new SolidColorBrush(Color.FromArgb(alpha, Color.R, Color.G, Color.B));
            b.Freeze();
            return b;
        }

        protected Pen MakePen(double thickness, byte alpha = 255)
        {
            var p = new Pen(Brush(alpha), thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            p.Freeze();
            return p;
        }

        protected static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 170;
    }

    /// <summary>Crayon et surligneur.</summary>
    public sealed class StrokeAnnotation : Annotation
    {
        readonly List<Point> _points = new List<Point>();
        readonly bool _highlighter;
        readonly Pen _pen;
        readonly Brush _dot;

        public StrokeAnnotation(Color color, double thickness, bool highlighter, Point start)
        {
            Color = color;
            _highlighter = highlighter;
            Thickness = highlighter ? thickness * 4 : thickness;
            _pen = MakePen(Thickness, highlighter ? (byte)105 : (byte)255);
            _dot = _pen.Brush;
            _points.Add(start);
        }

        public override void Update(Point p, bool shift)
        {
            if (shift)
            {
                // Maj : trait droit horizontal ou vertical
                var start = _points[0];
                var end = Math.Abs(p.X - start.X) >= Math.Abs(p.Y - start.Y) ? new Point(p.X, start.Y) : new Point(start.X, p.Y);
                _points.Clear();
                _points.Add(start);
                _points.Add(end);
                return;
            }
            if ((p - _points[_points.Count - 1]).Length >= 1.0) _points.Add(p);
        }

        public override Rect Bounds
        {
            get
            {
                var r = new Rect(_points[0], _points[0]);
                foreach (var p in _points) r.Union(p);
                r.Inflate(Thickness / 2, Thickness / 2);
                return r;
            }
        }

        public override bool HitTest(Point p, double tol)
        {
            double limit = tol + Thickness / 2;
            if (_points.Count == 1) return (p - _points[0]).Length <= limit;
            for (int i = 1; i < _points.Count; i++)
                if (DistToSegment(p, _points[i - 1], _points[i]) <= limit) return true;
            return false;
        }

        public override void Offset(Vector d)
        {
            for (int i = 0; i < _points.Count; i++) _points[i] += d;
        }

        public override void Render(DrawingContext dc)
        {
            if (_points.Count == 1)
            {
                dc.DrawEllipse(_dot, null, _points[0], Thickness / 2, Thickness / 2);
                return;
            }
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(_points[0], false, false);
                c.PolyLineTo(_points.Skip(1).ToList(), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, _pen, g);
        }
    }

    /// <summary>Ligne, flèche, rectangle, ellipse.</summary>
    public sealed class ShapeAnnotation : Annotation
    {
        public readonly ToolKind Kind;
        Point _start, _end;
        readonly Pen _pen;
        readonly Brush _fill;

        public ShapeAnnotation(ToolKind kind, Color color, double thickness, Point start)
        {
            Kind = kind;
            Color = color;
            Thickness = thickness;
            _start = _end = start;
            _pen = MakePen(thickness);
            _fill = Brush();
        }

        public override bool IsValid => (_end - _start).Length >= 3;

        public override Rect Bounds
        {
            get
            {
                var r = new Rect(_start, _end);
                double pad = Kind == ToolKind.Arrow ? Math.Max(14, Thickness * 4.5) * 0.6 : Thickness / 2;
                r.Inflate(pad, pad);
                return r;
            }
        }

        public override bool HitTest(Point p, double tol)
        {
            double limit = tol + Thickness / 2;
            var r = new Rect(_start, _end);
            switch (Kind)
            {
                case ToolKind.Line:
                case ToolKind.Arrow:
                    return DistToSegment(p, _start, _end) <= limit + (Kind == ToolKind.Arrow && (p - _end).Length < 20 ? 6 : 0);
                case ToolKind.Rectangle:
                    var outer = r; outer.Inflate(limit, limit);
                    var inner = r; inner.Inflate(-limit, -limit);
                    return outer.Contains(p) && (inner.IsEmpty || !inner.Contains(p));
                default: // ellipse : près du contour
                    double rx = Math.Max(1, r.Width / 2), ry = Math.Max(1, r.Height / 2);
                    var c = new Point(r.X + rx, r.Y + ry);
                    double nx = (p.X - c.X) / rx, ny = (p.Y - c.Y) / ry;
                    double d = Math.Sqrt(nx * nx + ny * ny);
                    return Math.Abs(d - 1) * Math.Min(rx, ry) <= limit;
            }
        }

        public override void Offset(Vector d)
        {
            _start += d;
            _end += d;
        }

        public override void Update(Point p, bool shift)
        {
            _end = p;
            if (!shift) return;
            var d = p - _start;
            if (Kind == ToolKind.Rectangle || Kind == ToolKind.Ellipse)
            {
                double m = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
                _end = new Point(_start.X + (d.X < 0 ? -m : m), _start.Y + (d.Y < 0 ? -m : m));
            }
            else
            {
                // Maj : angle arrondi à 45°
                double angle = Math.Atan2(d.Y, d.X);
                double snapped = Math.Round(angle / (Math.PI / 4)) * (Math.PI / 4);
                double len = d.Length;
                _end = new Point(_start.X + Math.Cos(snapped) * len, _start.Y + Math.Sin(snapped) * len);
            }
        }

        public override void Render(DrawingContext dc)
        {
            switch (Kind)
            {
                case ToolKind.Rectangle:
                    dc.DrawRectangle(null, _pen, new Rect(_start, _end));
                    break;
                case ToolKind.Ellipse:
                    var r = new Rect(_start, _end);
                    dc.DrawEllipse(null, _pen, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
                    break;
                case ToolKind.Line:
                    dc.DrawLine(_pen, _start, _end);
                    break;
                case ToolKind.Arrow:
                    DrawArrow(dc);
                    break;
            }
        }

        void DrawArrow(DrawingContext dc)
        {
            var d = _end - _start;
            double len = d.Length;
            if (len < 1) return;
            d.Normalize();
            double head = Math.Min(Math.Max(14, Thickness * 4.5), len * 0.6);
            double half = head * 0.55;
            var n = new Vector(-d.Y, d.X);
            var basePoint = _end - d * head;
            dc.DrawLine(_pen, _start, _end - d * (head * 0.6));

            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(_end, true, true);
                c.LineTo(basePoint + n * half, true, true);
                c.LineTo(basePoint - n * half, true, true);
            }
            g.Freeze();
            var joinPen = new Pen(_fill, Math.Max(1, Thickness * 0.5)) { LineJoin = PenLineJoin.Round };
            joinPen.Freeze();
            dc.DrawGeometry(_fill, joinPen, g);
        }
    }

    /// <summary>Texte, avec un léger contour pour rester lisible sur tous les fonds.</summary>
    public sealed class TextAnnotation : Annotation
    {
        readonly Point _position;
        readonly string _text;
        readonly double _fontSize;
        Geometry _geometry;
        Pen _halo;
        Brush _fill;

        public TextAnnotation(Color color, Point position, string text, double fontSize)
        {
            Color = color;
            _position = position;
            _text = text;
            _fontSize = fontSize;
        }

        public override bool IsValid => !string.IsNullOrWhiteSpace(_text);

        public override Rect Bounds
        {
            get
            {
                EnsureGeometry();
                var b = _geometry.Bounds;
                b.Offset(_offset);
                b.Inflate(_fontSize * 0.15, _fontSize * 0.15);
                return b;
            }
        }

        Vector _offset;

        public override bool HitTest(Point p, double tol)
        {
            var b = Bounds;
            b.Inflate(tol, tol);
            return b.Contains(p);
        }

        public override void Offset(Vector d) => _offset += d;

        void EnsureGeometry()
        {
            if (_geometry == null)
            {
                var ft = new FormattedText(_text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                    _fontSize, Brushes.Black, 1.0);
                _geometry = ft.BuildGeometry(_position);
                _geometry.Freeze();
                var haloColor = IsLight(Color) ? Color.FromArgb(170, 0, 0, 0) : Color.FromArgb(200, 255, 255, 255);
                _halo = new Pen(Theme.Frozen(haloColor), Math.Max(2, _fontSize * 0.14)) { LineJoin = PenLineJoin.Round };
                _halo.Freeze();
                _fill = Brush();
            }
        }

        public override void Render(DrawingContext dc)
        {
            EnsureGeometry();
            dc.PushTransform(new TranslateTransform(_offset.X, _offset.Y));
            dc.DrawGeometry(null, _halo, _geometry);
            dc.DrawGeometry(_fill, null, _geometry);
            dc.Pop();
        }
    }

    /// <summary>Pastille numérotée (1, 2, 3…) pour les tutos.</summary>
    public sealed class StepAnnotation : Annotation
    {
        Point _center;
        readonly int _number;
        readonly double _radius;

        public StepAnnotation(Color color, Point center, int number, double radius)
        {
            Color = color;
            _center = center;
            _number = number;
            _radius = radius;
        }

        public override Rect Bounds => new Rect(_center.X - _radius, _center.Y - _radius, 2 * _radius, 2 * _radius);
        public override bool HitTest(Point p, double tol) => (p - _center).Length <= _radius + tol;
        public override void Offset(Vector d) => _center += d;

        public override void Render(DrawingContext dc)
        {
            var ring = new Pen(Theme.Frozen(Color.FromArgb(230, 255, 255, 255)), Math.Max(1.5, _radius * 0.12));
            ring.Freeze();
            dc.DrawEllipse(Brush(), ring, _center, _radius, _radius);
            var ft = new FormattedText(_number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                _radius * 1.15, IsLight(Color) ? Brushes.Black : Brushes.White, 1.0);
            dc.DrawText(ft, new Point(_center.X - ft.Width / 2, _center.Y - ft.Height / 2));
        }
    }

    /// <summary>Pixellisation d'une zone de la capture (floutage).</summary>
    public sealed class PixelateAnnotation : Annotation
    {
        readonly CaptureResult _cap;
        readonly double _block;
        Point _start, _end;
        BitmapSource _cache;
        Rect _cacheRect;

        public PixelateAnnotation(CaptureResult cap, Point start, double block)
        {
            _cap = cap;
            _block = Math.Max(4, block);
            _start = _end = start;
        }

        /// <summary>Crée directement une zone pixellisée (utilisé par les tests).</summary>
        public PixelateAnnotation(CaptureResult cap, Rect area, double block) : this(cap, area.TopLeft, block)
        {
            _end = area.BottomRight;
        }

        Rect Area
        {
            get
            {
                var r = new Rect(_start, _end);
                r.Intersect(_cap.Bounds);
                if (r.IsEmpty) return Rect.Empty;
                double x = Math.Floor(r.X), y = Math.Floor(r.Y);
                return new Rect(x, y, Math.Floor(r.Right) - x, Math.Floor(r.Bottom) - y);
            }
        }

        public override bool IsValid { get { var a = Area; return !a.IsEmpty && a.Width >= 3 && a.Height >= 3; } }

        /// <summary>Sous les dessins : une flèche posée sur un flou reste visible.</summary>
        public override int Layer => 0;

        public override Rect Bounds => Area;

        public override bool HitTest(Point p, double tol)
        {
            var a = Area;
            if (a.IsEmpty) return false;
            a.Inflate(tol / 2, tol / 2);
            return a.Contains(p);
        }

        /// <summary>Le flou suit la zone : la partie de l'image floutée change avec elle.</summary>
        public override void Offset(Vector d)
        {
            _start += d;
            _end += d;
            _cache = null;
        }

        public override void Update(Point p, bool shift) => _end = p;

        public override void Render(DrawingContext dc)
        {
            var a = Area;
            if (a.IsEmpty || a.Width < 1 || a.Height < 1) return;
            if (_cache == null || _cacheRect != a)
            {
                var crop = new CroppedBitmap(_cap.Image, new Int32Rect((int)a.X, (int)a.Y, (int)a.Width, (int)a.Height));
                double f = Math.Max(1.0 / _block, 1.0 / Math.Min(a.Width, a.Height));
                var small = new TransformedBitmap(crop, new ScaleTransform(f, f));
                small.Freeze();
                _cache = small;
                _cacheRect = a;
            }
            dc.DrawImage(_cache, a);
        }
    }

    /// <summary>
    /// Projecteur : tout s'assombrit autour de la zone choisie. Plusieurs projecteurs éclairent
    /// leurs zones ensemble (un seul voile percé de plusieurs trous).
    /// </summary>
    public sealed class SpotlightAnnotation : Annotation
    {
        static readonly Brush Veil = Theme.Frozen(Color.FromArgb(150, 0, 0, 0));
        readonly Rect _area;
        readonly double _corner;
        Point _start, _end;

        /// <param name="area">Toute la capture : le voile la couvre, sauf la zone éclairée.</param>
        public SpotlightAnnotation(Rect area, Point start, double corner)
        {
            _area = area;
            _corner = corner;
            _start = _end = start;
        }

        public SpotlightAnnotation(Rect area, Rect hole, double corner) : this(area, hole.TopLeft, corner)
        {
            _end = hole.BottomRight;
        }

        public override int Layer => 1;
        public Rect Hole => new Rect(_start, _end);
        public override bool IsValid => Hole.Width >= 4 && Hole.Height >= 4;
        public override Rect Bounds => Hole;

        /// <summary>Seul le bord de la zone éclairée se saisit : on peut dessiner dedans et autour.</summary>
        public override bool HitTest(Point p, double tol)
        {
            double limit = tol + 2;
            var outer = Hole; outer.Inflate(limit, limit);
            var inner = Hole; inner.Inflate(-limit, -limit);
            return outer.Contains(p) && (inner.IsEmpty || !inner.Contains(p));
        }

        public override void Offset(Vector d)
        {
            _start += d;
            _end += d;
        }

        public override void Update(Point p, bool shift)
        {
            _end = p;
            if (!shift) return;
            var d = p - _start;
            double m = Math.Max(Math.Abs(d.X), Math.Abs(d.Y));
            _end = new Point(_start.X + (d.X < 0 ? -m : m), _start.Y + (d.Y < 0 ? -m : m));
        }

        public override void Render(DrawingContext dc) => RenderGroup(dc, new[] { this });

        public static void RenderGroup(DrawingContext dc, IReadOnlyList<SpotlightAnnotation> spots)
        {
            if (spots.Count == 0) return;
            Geometry holes = null;
            foreach (var s in spots)
            {
                var r = s.Hole;
                double c = Math.Min(s._corner, Math.Min(r.Width, r.Height) / 2);
                Geometry g = new RectangleGeometry(r, c, c);
                holes = holes == null ? g : Geometry.Combine(holes, g, GeometryCombineMode.Union, null);
            }
            var veil = Geometry.Combine(new RectangleGeometry(spots[0]._area), holes, GeometryCombineMode.Exclude, null);
            veil.Freeze();
            dc.DrawGeometry(Veil, null, veil);
        }
    }

    /// <summary>
    /// Loupe-bulle : un détail agrandi trois fois dans une bulle, reliée par un trait à l'endroit d'origine.
    /// La bulle montre aussi les flous, masques et dessins posés sur le détail : rien de masqué n'y réapparaît.
    /// </summary>
    public sealed class LoupeAnnotation : Annotation
    {
        public const double Zoom = 3;
        readonly CaptureResult _cap;
        readonly IReadOnlyList<Annotation> _world;
        readonly double _radius;
        Point _source, _center;
        BitmapSource _crop;
        Int32Rect _cropRect;
        Point _cropFor = new Point(double.NaN, double.NaN);

        /// <param name="world">Les éléments posés : ceux qui touchent le détail sont redessinés dans la bulle.</param>
        public LoupeAnnotation(Color color, double thickness, CaptureResult cap, IReadOnlyList<Annotation> world, Point source, double radius)
        {
            Color = color;
            Thickness = thickness;
            _cap = cap;
            _world = world;
            _radius = radius;
            _source = _center = source;
        }

        public LoupeAnnotation(Color color, double thickness, CaptureResult cap, IReadOnlyList<Annotation> world, Point source, Point center, double radius)
            : this(color, thickness, cap, world, source, radius)
        {
            _center = center;
        }

        public override int Layer => 3;
        public Point Source => _source;
        public Point Center => _center;
        public double Radius => _radius;
        double SourceRadius => _radius / Zoom;

        /// <summary>Pendant le tracé : on part du détail et on tire la bulle où on la veut.</summary>
        public override void Update(Point p, bool shift) => _center = p;

        /// <summary>Clic sans glisser : la bulle se place d'elle-même en diagonale, dans la zone si possible.</summary>
        public void Settle(Rect area)
        {
            if ((_center - _source).Length >= _radius * 0.75) return;
            double d = _radius * 1.35 + SourceRadius;
            var dirs = new[] { new Vector(1, -1), new Vector(-1, -1), new Vector(1, 1), new Vector(-1, 1) };
            foreach (var v in dirs)
            {
                var c = _source + v / v.Length * d;
                if (area.Contains(new Rect(c.X - _radius, c.Y - _radius, 2 * _radius, 2 * _radius))) { _center = c; return; }
            }
            var first = _source + dirs[0] / dirs[0].Length * d;
            _center = new Point(
                Math.Clamp(first.X, area.Left + _radius, Math.Max(area.Left + _radius, area.Right - _radius)),
                Math.Clamp(first.Y, area.Top + _radius, Math.Max(area.Top + _radius, area.Bottom - _radius)));
        }

        public override Rect Bounds
        {
            get
            {
                var r = new Rect(_center.X - _radius, _center.Y - _radius, 2 * _radius, 2 * _radius);
                r.Union(new Rect(_source.X - SourceRadius, _source.Y - SourceRadius, 2 * SourceRadius, 2 * SourceRadius));
                r.Inflate(Thickness, Thickness);
                return r;
            }
        }

        /// <summary>1 : la bulle, 2 : le détail, 3 : le trait qui les relie, 0 : rien.</summary>
        int PartAt(Point p, double tol)
        {
            double w = Thickness / 2 + tol;
            if ((p - _center).Length <= _radius + w) return 1;
            if ((p - _source).Length <= SourceRadius + w) return 2;
            var link = Link();
            if (link is (Point a, Point b) && DistToSegment(p, a, b) <= w) return 3;
            return 0;
        }

        public override bool HitTest(Point p, double tol) => PartAt(p, tol) != 0;

        /// <summary>Glisser la bulle la déplace seule, glisser le détail change ce qui est agrandi, le trait déplace tout.</summary>
        public override Action<Vector> MoverAt(Point p, double tol) => PartAt(p, tol) switch
        {
            1 => d => _center += d,
            2 => d => _source += d,
            _ => Offset
        };

        public override void Offset(Vector d)
        {
            _source += d;
            _center += d;
        }

        (Point, Point)? Link()
        {
            var v = _center - _source;
            double len = v.Length;
            if (len <= _radius + SourceRadius + 1) return null;
            v /= len;
            return (_source + v * SourceRadius, _center - v * _radius);
        }

        Rect SourceRect
        {
            get
            {
                double r = SourceRadius + 2;
                return new Rect(_source.X - r, _source.Y - r, 2 * r, 2 * r);
            }
        }

        void EnsureCrop()
        {
            if (_cropFor == _source) return;
            _cropFor = _source;
            var r = SourceRect;
            r.Intersect(_cap.Bounds);
            _crop = null;
            if (r.IsEmpty) return;
            int x = (int)Math.Floor(r.X), y = (int)Math.Floor(r.Y);
            int w = Math.Min(_cap.Width - x, (int)Math.Ceiling(r.Right) - x), h = Math.Min(_cap.Height - y, (int)Math.Ceiling(r.Bottom) - y);
            if (w < 1 || h < 1) return;
            _cropRect = new Int32Rect(x, y, w, h);
            var crop = new CroppedBitmap(_cap.Image, _cropRect);
            crop.Freeze();
            _crop = crop;
        }

        public override void Render(DrawingContext dc)
        {
            double w = Math.Max(1.5, Thickness);
            var ring = MakePen(w);
            var halo = new Pen(Theme.Frozen(IsLight(Color) ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(210, 255, 255, 255)), w + 2 * Math.Max(1, w * 0.4));
            halo.Freeze();

            // Le trait et le cercle du détail
            if (Link() is (Point a, Point b))
            {
                dc.DrawLine(halo, a, b);
                dc.DrawLine(ring, a, b);
            }
            dc.DrawEllipse(null, halo, _source, SourceRadius, SourceRadius);
            dc.DrawEllipse(null, ring, _source, SourceRadius, SourceRadius);

            // Ombre légère sous la bulle
            dc.DrawEllipse(Theme.Frozen(Color.FromArgb(45, 0, 0, 0)), null, new Point(_center.X, _center.Y + Math.Max(1.5, _radius * 0.025)), _radius + w, _radius + w);

            // Le détail agrandi, avec les flous et dessins qui le touchent
            dc.PushClip(new EllipseGeometry(_center, _radius, _radius));
            dc.DrawEllipse(Brushes.White, null, _center, _radius, _radius);
            var m = Matrix.Identity;
            m.Translate(-_source.X, -_source.Y);
            m.Scale(Zoom, Zoom);
            m.Translate(_center.X, _center.Y);
            dc.PushTransform(new MatrixTransform(m));
            EnsureCrop();
            if (_crop != null) dc.DrawImage(_crop, new Rect(_cropRect.X, _cropRect.Y, _cropRect.Width, _cropRect.Height));
            var src = SourceRect;
            foreach (var x in AnnotationRenderer.InOrder(_world))
                if ((x.Layer == 0 || x.Layer == 2) && x.Bounds.IntersectsWith(src)) x.Render(dc);
            dc.Pop();
            dc.Pop();

            dc.DrawEllipse(null, halo, _center, _radius, _radius);
            dc.DrawEllipse(null, ring, _center, _radius, _radius);
        }
    }

    /// <summary>Dessine les éléments par couches : flous, projecteur, dessins, puis loupes au-dessus.</summary>
    public static class AnnotationRenderer
    {
        public static IEnumerable<Annotation> InOrder(IEnumerable<Annotation> list) =>
            list.Select((a, i) => (a, i)).OrderBy(t => t.a.Layer).ThenBy(t => t.i).Select(t => t.a);

        public static void RenderAll(DrawingContext dc, IEnumerable<Annotation> list, Annotation current = null)
        {
            var all = (current == null ? list : list.Append(current)).ToList();
            bool veilDone = false;
            foreach (var a in InOrder(all))
            {
                if (a is SpotlightAnnotation)
                {
                    if (veilDone) continue;
                    veilDone = true;
                    SpotlightAnnotation.RenderGroup(dc, all.OfType<SpotlightAnnotation>().Where(s => s.IsValid).ToList());
                    continue;
                }
                a.Render(dc);
            }
        }
    }
}
