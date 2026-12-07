using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    public enum ToolKind { None, Pen, Line, Arrow, Rectangle, Ellipse, Highlighter, Text, Step, Pixelate, Picker }

    /// <summary>Un dessin posé sur la capture. Toutes les coordonnées sont en pixels de l'image.</summary>
    public abstract class Annotation
    {
        public Color Color { get; protected set; }
        public double Thickness { get; protected set; }

        public abstract void Render(DrawingContext dc);
        public virtual void Update(Point p, bool shift) { }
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
}
