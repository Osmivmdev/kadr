using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Kadr
{
    /// <summary>Icônes au trait, dessinées dans une grille de 20 × 20 (mêmes tracés que les maquettes).</summary>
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

        /// <summary>Crée une icône qui prend la couleur de texte du bouton qui la contient.</summary>
        public static FrameworkElement Make(string data, double size = 18, double stroke = 1.8)
        {
            var path = new Path
            {
                Data = Geometry.Parse(data),
                StrokeThickness = stroke,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            };
            path.SetBinding(Shape.StrokeProperty, new Binding("Foreground")
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1)
            });
            var canvas = new Canvas { Width = 20, Height = 20 };
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
        }
    }
}
