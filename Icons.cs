using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Kadr
{
    /// <summary>Thin-stroke icons (SF Symbols style), drawn on a 20 × 20 grid.</summary>
    public static class Icons
    {
        public const string Select = "M5,3 L16,9 L11,10.5 L9,16 Z";
        public const string Pen = "M3,17 L4,13 L14,3 L17,6 L7,16 Z";
        public const string Line = "M4,16 L16,4";
        public const string Arrow = "M4,16 L16,4 M8,4 H16 V12";
        public const string Rectangle = "M3,5 H17 V15 H3 Z";
        public const string Ellipse = "M3,10 A7,5 0 1 0 17,10 A7,5 0 1 0 3,10 Z";
        public const string Highlighter = "M4,17 H16 M6,12 L12,4 L15,6 L9,14 H6 Z";
        public const string Text = "M4,5 H16 M10,5 V16";
        public const string Step = "M3,10 A7,7 0 1 0 17,10 A7,7 0 1 0 3,10 Z M9,7.5 L10.5,6.5 V13.5";
        public const string Pixelate = "M4,4 H8 V8 H4 Z M12,4 H16 V8 H12 Z M8,8 H12 V12 H8 Z M4,12 H8 V16 H4 Z M12,12 H16 V16 H12 Z";
        public const string Spotlight = "M3,3 H17 V17 H3 Z M7.5,7.5 H12.5 V12.5 H7.5 Z M3,7.5 L7.5,3 M12.5,17 L17,12.5";
        public const string Loupe = "M2.5,15.5 A2,2 0 1 0 6.5,15.5 A2,2 0 1 0 2.5,15.5 Z M5.9,14 L9.4,10.3 M8,7 A4.5,4.5 0 1 0 17,7 A4.5,4.5 0 1 0 8,7 Z";
        public const string Download = "M10,3 V12.5 M6,8.8 L10,12.8 L14,8.8 M4,16.5 H16";
        public const string Undo = "M7,5 L3,9 L7,13 M3,9 H12 A4,4 0 0 1 12,17 H9";
        public const string Redo = "M13,5 L17,9 L13,13 M17,9 H8 A4,4 0 0 0 8,17 H11";
        public const string Copy = "M7,7 H17 V17 H7 Z M13,7 V3 H3 V13 H7";
        public const string Save = "M4,3 H14 L17,6 V17 H4 Z M7,3 V8 H13 V3 M7,17 V12 H14 V17";
        public const string Ocr = "M3,6 V3 H6 M14,3 H17 V6 M17,14 V17 H14 M6,17 H3 V14 M7,8 H13 M10,8 V13";
        public const string Pin = "M8,3 H12 L11,8 L14,11 H6 L9,8 Z M10,11 V17";
        public const string Close = "M5,5 L15,15 M15,5 L5,15";
        public const string Search = "M3.5,9 A5.5,5.5 0 1 0 14.5,9 A5.5,5.5 0 1 0 3.5,9 Z M13,13 L17,17";
        public const string Folder = "M3,6 V16 H17 V8 H10 L8,6 Z";
        public const string Trash = "M4,6 H16 M8,6 V4 H12 V6 M6,6 L7,17 H13 L14,6";
        public const string Open = "M11,3 H17 V9 M17,3 L9,11 M14,12 V17 H3 V6 H8";

        public const string Scroll = "M5.5,2.5 H14.5 V9.5 M5.5,2.5 V17.5 H9.5 M11,12 L13.5,14.5 L16,12 M11,15 L13.5,17.5 L16,15";
        public const string Video = "M2.5,6 H13 V14 H2.5 Z M13,8.5 L17.5,6 V14 L13,11.5";
        public const string Film = "M3,4 H17 V16 H3 Z M6,4 V16 M14,4 V16 M3,7.5 H6 M3,12.5 H6 M14,7.5 H17 M14,12.5 H17";
        /// <summary>A real gear: 8 trapezoidal teeth around a hollow hub.</summary>
        public static readonly string Gear = BuildGear(8, 8.7, 6.4, 10.5, 17, 2.6);
        /// <summary>Eyedropper: pick a color from the capture.</summary>
        public const string Picker = "M13.2,3.3 A2.2,2.2 0 0 1 16.7,6.8 L14.6,8.9 L11.1,5.4 Z M12.3,6.6 L5,13.9 L4.2,16.8 L7.1,16 L14.4,8.7 M10,8.9 L12.1,11";
        /// <summary>Automatic window selection: a window and the pointer.</summary>
        public const string WindowAuto = "M2.5,4 H15 V10 M2.5,4 V14 H8.5 M2.5,7 H15 M11,10.5 L17.2,13 L14.4,14 L13.4,16.8 Z";
        public const string Wand = "M4,16 L13,7 M11.5,5.5 L14.5,8.5 M15,2.5 V5.5 M13.5,4 H16.5 M6,3 V5 M5,4 H7 M16,11 V13 M15,12 H17";
        public const string EyeSlash = "M2.5,10 C4.5,6.5 7,5 10,5 C13,5 15.5,6.5 17.5,10 C15.5,13.5 13,15 10,15 C7,15 4.5,13.5 2.5,10 Z M8,10 A2,2 0 1 0 12,10 A2,2 0 1 0 8,10 Z M3.5,16.5 L16.5,3.5";
        public const string Link = "M8.5,11.5 L11.5,8.5 M7,9.5 L5.5,11 A2.8,2.8 0 0 0 9.5,15 L11,13.5 M13,10.5 L14.5,9 A2.8,2.8 0 0 0 10.5,5 L9,6.5";
        public const string Sparkles = "M9,2.5 L10.4,7.1 L15,8.5 L10.4,9.9 L9,14.5 L7.6,9.9 L3,8.5 L7.6,7.1 Z M15,12.5 L15.7,14.3 L17.5,15 L15.7,15.7 L15,17.5 L14.3,15.7 L12.5,15 L14.3,14.3 Z";
        public const string Keyboard = "M2.5,5.5 H17.5 V14.5 H2.5 Z M5.5,8.5 H6 M8.5,8.5 H9 M11.5,8.5 H12 M14.5,8.5 H15 M6,11.5 H14";
        public const string Appearance = "M10,3 A7,7 0 1 0 10,17 A7,7 0 1 0 10,3 Z M10,3 V17 M10,6 H15.3 M10,9 H16.9 M10,12 H16.5 M10,15 H14";
        public const string Lock = "M5.5,9.5 H14.5 V16.5 H5.5 Z M7.5,9.5 V7 A2.5,2.5 0 0 1 12.5,7 V9.5";
        public const string Info = "M3,10 A7,7 0 1 0 17,10 A7,7 0 1 0 3,10 Z M10,9 V14 M10,6.3 V6.4";
        public const string Viewfinder = "M3,7 V3 H7 M13,3 H17 V7 M17,13 V17 H13 M7,17 H3 V13 M9.2,10 H10.8";
        public const string Clock = "M10,3 A7,7 0 1 0 10,17 A7,7 0 1 0 10,3 Z M10,6.5 V10 L12.5,11.5";
        public const string Plus = "M10,4 V16 M4,10 H16";
        public const string Minus = "M4,10 H16";
        public const string ChevronDown = "M5,8 L10,13 L15,8";
        public const string ChevronUp = "M5,12 L10,7 L15,12";
        public const string Check = "M4.5,10.5 L8,14 L15.5,6";
        public const string Power = "M10,2.5 V9 M6,5 A6.5,6.5 0 1 0 14,5";
        public const string Screen = "M2.5,4 H17.5 V14 H2.5 Z M7,17 H13 M10,14 V17";
        public const string Window = "M3,4 H17 V16 H3 Z M3,7 H17";
        public const string Timer = "M10,5 A6,6 0 1 0 10,17 A6,6 0 1 0 10,5 Z M10,8 V11 L12,12 M8,2.5 H12";
        public const string Record = "M10,5 A5,5 0 1 0 10,15 A5,5 0 1 0 10,5 Z";
        public const string Play = "M7,4.8 L15.2,10 L7,15.2 Z";
        public const string Pause = "M7.5,4.5 V15.5 M12.5,4.5 V15.5";

        static string BuildGear(int teeth, double rOut, double rIn, double halfOut, double halfIn, double hole)
        {
            static string P(double r, double deg)
            {
                double a = (deg - 90) * Math.PI / 180;
                return (10 + r * Math.Cos(a)).ToString("0.##", CultureInfo.InvariantCulture) + "," + (10 + r * Math.Sin(a)).ToString("0.##", CultureInfo.InvariantCulture);
            }
            var sb = new StringBuilder();
            double step = 360.0 / teeth;
            string rin = rIn.ToString("0.##", CultureInfo.InvariantCulture);
            for (int i = 0; i < teeth; i++)
            {
                double c = i * step;
                sb.Append(i == 0 ? "M" : " L").Append(P(rIn, c - halfIn));
                sb.Append(" L").Append(P(rOut, c - halfOut)).Append(" L").Append(P(rOut, c + halfOut)).Append(" L").Append(P(rIn, c + halfIn));
                sb.Append(" A").Append(rin).Append(',').Append(rin).Append(" 0 0 1 ").Append(P(rIn, c + step - halfIn));
            }
            sb.Append(" Z");
            string h = hole.ToString("0.##", CultureInfo.InvariantCulture);
            sb.Append($" M{P(hole, 0)} A{h},{h} 0 1 1 {P(hole, 180)} A{h},{h} 0 1 1 {P(hole, 0)} Z");
            return sb.ToString();
        }

        /// <summary>Creates an icon that takes the text color of the button holding it.</summary>
        public static FrameworkElement Make(string data, double size = 18, double stroke = 1.6)
        {
            var path = MakePath(data, stroke);
            path.SetBinding(Shape.StrokeProperty, new Binding("Foreground")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1)
            });
            return Wrap(path, size);
        }

        /// <summary>Icon of a given color (dynamic "Kadr…" resource or brush).</summary>
        public static FrameworkElement Colored(string data, Brush brush, double size = 18, double stroke = 1.6)
        {
            var path = MakePath(data, stroke);
            path.Stroke = brush;
            return Wrap(path, size);
        }

        public static FrameworkElement Themed(string data, string resourceKey, double size = 18, double stroke = 1.6)
        {
            var path = MakePath(data, stroke);
            path.SetResourceReference(Shape.StrokeProperty, resourceKey);
            return Wrap(path, size);
        }

        static Path MakePath(string data, double stroke) => new Path
        {
            Data = Geometry.Parse(data),
            StrokeThickness = stroke,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };

        static FrameworkElement Wrap(Path path, double size)
        {
            var canvas = new Canvas { Width = 20, Height = 20 };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
        }
    }
}
