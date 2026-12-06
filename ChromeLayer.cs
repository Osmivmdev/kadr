using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Kadr
{
    /// <summary>
    /// Tout ce qui entoure la zone : assombrissement, cadre, poignées, taille, réticule, loupe et aide.
    /// </summary>
    sealed class ChromeLayer : FrameworkElement
    {
        static readonly Brush Dim = Theme.Frozen(Color.FromArgb(150, 6, 8, 12));
        static readonly Brush DimLight = Theme.Frozen(Color.FromArgb(70, 6, 8, 12));
        static readonly Pen Border1 = Fz(new Pen(Theme.Accent, 1));
        static readonly Pen Border2 = Fz(new Pen(Theme.Accent, 2));
        static readonly Pen Cross = Fz(new Pen(Theme.Frozen(Color.FromArgb(120, 0x3D, 0x7B, 0xFF)), 1));
        static readonly Brush PanelBg = Theme.Frozen(Color.FromArgb(240, 0x0F, 0x11, 0x15));
        static readonly Pen PanelPen = Fz(new Pen(Theme.PanelBorder, 1));
        static readonly Pen GridPen = Fz(new Pen(Theme.Frozen(Color.FromArgb(50, 128, 128, 128)), 1));
        static readonly Pen CenterOuter = Fz(new Pen(Brushes.Black, 3));
        static readonly Pen CenterInner = Fz(new Pen(Brushes.White, 1.5));
        static readonly Pen HandlePen = Fz(new Pen(Theme.Accent, 1.5));
        static readonly Pen SwatchPen = Fz(new Pen(Theme.Frozen(Color.FromArgb(120, 255, 255, 255)), 1));
        static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        static readonly Typeface Regular = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        static T Fz<T>(T f) where T : Freezable { f.Freeze(); return f; }

        readonly OverlayView _v;

        public ChromeLayer(OverlayView v)
        {
            _v = v;
            IsHitTestVisible = false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        }

        FormattedText Text(string s, double size, Brush brush, bool bold = true) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold ? Bold : Regular, size, brush, _v.Scale);

        protected override void OnRender(DrawingContext dc)
        {
            var v = _v;
            double k = v.Scale, W = v.Cap.Width, H = v.Cap.Height;

            // En pixels physiques : assombrissement, cadre et réticule nets au pixel près.
            dc.PushTransform(new ScaleTransform(1 / k, 1 / k));
            if (v.Selection is Rect sel && sel.Width > 0 && sel.Height > 0)
            {
                dc.DrawGeometry(Dim, null, Hole(W, H, sel));
                dc.DrawRectangle(null, Border1, new Rect(sel.X + 0.5, sel.Y + 0.5, Math.Max(0, sel.Width - 1), Math.Max(0, sel.Height - 1)));
            }
            else if (v.Hover is Int32Rect hr && !v.IsDragging)
            {
                var r = new Rect(hr.X, hr.Y, hr.Width, hr.Height);
                dc.DrawGeometry(Dim, null, Hole(W, H, r));
                dc.DrawRectangle(null, Border2, new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2)));
            }
            else
            {
                dc.DrawRectangle(DimLight, null, new Rect(0, 0, W, H));
            }

            if (v.ShowCrosshair)
            {
                double cx = Math.Floor(v.CursorPx.X) + 0.5, cy = Math.Floor(v.CursorPx.Y) + 0.5;
                dc.DrawLine(Cross, new Point(0, cy), new Point(W, cy));
                dc.DrawLine(Cross, new Point(cx, 0), new Point(cx, H));
            }
            dc.Pop();

            // En unités d'interface : poignées, étiquettes, loupe.
            if (v.Selection is Rect s && s.Width > 0)
            {
                if (v.IsEditing)
                    foreach (var h in v.HandlePointsDip())
                        dc.DrawRectangle(Brushes.White, HandlePen, new Rect(h.X - 4, h.Y - 4, 8, 8));
                DrawLabel(dc, $"{(int)s.Width} × {(int)s.Height}", s);
            }
            else if (v.Hover is Int32Rect hr && !v.IsDragging)
            {
                DrawLabel(dc, $"{hr.Width} × {hr.Height}", new Rect(hr.X, hr.Y, hr.Width, hr.Height));
            }

            if (v.ShowMagnifier) DrawMagnifier(dc);
            if (v.Selection == null && !v.IsDragging) DrawHint(dc);
            if (v.FlashMessage != null) DrawFlash(dc, v.FlashMessage);
        }

        static Geometry Hole(double w, double h, Rect r)
        {
            var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(0, 0), true, true);
                c.LineTo(new Point(w, 0), false, false);
                c.LineTo(new Point(w, h), false, false);
                c.LineTo(new Point(0, h), false, false);
                c.BeginFigure(r.TopLeft, true, true);
                c.LineTo(r.TopRight, false, false);
                c.LineTo(r.BottomRight, false, false);
                c.LineTo(r.BottomLeft, false, false);
            }
            g.Freeze();
            return g;
        }

        void DrawLabel(DrawingContext dc, string text, Rect px)
        {
            double k = _v.Scale;
            var ft = Text(text, 12, Brushes.White);
            double w = ft.Width + 16, h = ft.Height + 8;
            var mon = _v.MonitorDip(new Point(px.X + 1, px.Y + 1));
            double x = Math.Clamp(px.X / k, mon.Left + 4, Math.Max(mon.Left + 4, mon.Right - w - 4));
            double y = px.Y / k - h - 6;
            if (y < mon.Top + 4) y = px.Y / k + 6;
            dc.DrawRoundedRectangle(PanelBg, null, new Rect(x, y, w, h), 6, 6);
            dc.DrawText(ft, new Point(x + 8, y + 4));
        }

        void DrawMagnifier(DrawingContext dc)
        {
            var v = _v;
            double k = v.Scale;
            const int n = 15;      // pixels affichés par côté
            const double cell = 8; // taille d'un pixel agrandi
            double box = n * cell;
            const double infoH = 50;
            int cx = (int)Math.Floor(v.CursorPx.X), cy = (int)Math.Floor(v.CursorPx.Y);
            var cursor = new Point(v.CursorPx.X / k, v.CursorPx.Y / k);
            var mon = v.MonitorDip(v.CursorPx);

            double x = cursor.X + 24, y = cursor.Y + 24;
            if (x + box > mon.Right - 4) x = cursor.X - 24 - box;
            if (y + box + infoH > mon.Bottom - 4) y = cursor.Y - 24 - box - infoH;

            var outer = new Rect(x, y, box, box + infoH);
            dc.DrawRoundedRectangle(PanelBg, PanelPen, outer, 10, 10);

            var zoom = new Rect(x + 1, y + 1, box - 2, box - 1);
            dc.PushClip(new RectangleGeometry(zoom, 9, 9));
            dc.DrawRectangle(Brushes.Black, null, zoom);
            int half = n / 2;
            dc.PushTransform(new TranslateTransform(x - (cx - half) * cell, y - (cy - half) * cell));
            dc.PushTransform(new ScaleTransform(cell, cell));
            dc.DrawImage(v.Cap.Image, new Rect(0, 0, v.Cap.Width, v.Cap.Height));
            dc.Pop();
            dc.Pop();
            for (int i = 1; i < n; i++)
            {
                dc.DrawLine(GridPen, new Point(x + i * cell, y), new Point(x + i * cell, y + box));
                dc.DrawLine(GridPen, new Point(x, y + i * cell), new Point(x + box, y + i * cell));
            }
            var center = new Rect(x + half * cell, y + half * cell, cell, cell);
            dc.DrawRectangle(null, CenterOuter, center);
            dc.DrawRectangle(null, CenterInner, center);
            dc.Pop();

            var c = v.Cap.GetPixel(cx, cy);
            var coords = Text($"x {cx + v.Cap.OriginX}   y {cy + v.Cap.OriginY}", 11, Theme.Muted, false);
            dc.DrawText(coords, new Point(x + 10, y + box + 6));
            var swatch = new Rect(x + 10, y + box + 28, 13, 13);
            dc.DrawRoundedRectangle(Theme.Frozen(c), SwatchPen, swatch, 3, 3);
            var hex = Text($"#{c.R:X2}{c.G:X2}{c.B:X2}", 12, Brushes.White);
            dc.DrawText(hex, new Point(x + 30, y + box + 26));
            var key = Text("C", 11, Brushes.White);
            var keyRect = new Rect(x + box - 26, y + box + 26, 16, 18);
            dc.DrawRoundedRectangle(Theme.Frozen(Color.FromRgb(0x2A, 0x30, 0x3B)), PanelPen, keyRect, 4, 4);
            dc.DrawText(key, new Point(keyRect.X + (keyRect.Width - key.Width) / 2, keyRect.Y + 1));
        }

        void DrawHint(DrawingContext dc)
        {
            var mon = _v.MonitorDip(_v.CursorPx);
            var ft = Text("Glissez pour sélectionner  ·  Clic : fenêtre  ·  Ctrl+A : écran entier  ·  C : copier la couleur  ·  Échap : quitter", 13, Theme.Text, false);
            double w = ft.Width + 32, h = ft.Height + 18;
            var r = new Rect(mon.Left + (mon.Width - w) / 2, mon.Top + 18, w, h);
            var cursor = new Point(_v.CursorPx.X / _v.Scale, _v.CursorPx.Y / _v.Scale);
            var zone = r;
            zone.Inflate(40, 60);
            if (zone.Contains(cursor)) r.Y = mon.Bottom - 18 - h - 48;
            dc.DrawRoundedRectangle(PanelBg, PanelPen, r, 10, 10);
            dc.DrawText(ft, new Point(r.X + 16, r.Y + 9));
        }

        void DrawFlash(DrawingContext dc, string message)
        {
            var mon = _v.MonitorDip(_v.CursorPx);
            var ft = Text(message, 14, Brushes.White);
            double w = ft.Width + 36, h = ft.Height + 20;
            var r = new Rect(mon.Left + (mon.Width - w) / 2, mon.Top + mon.Height * 0.42, w, h);
            dc.DrawRoundedRectangle(Theme.Frozen(Color.FromArgb(235, 0x16, 0xA3, 0x4A)), null, r, 10, 10);
            dc.DrawText(ft, new Point(r.X + 18, r.Y + 10));
        }
    }
}
