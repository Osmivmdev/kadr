using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Kadr
{
    /// <summary>
    /// macOS-like "frosted glass" panel laid over the frozen screen: the part of the capture under it
    /// is blurred, then tinted. Since the image is frozen, the effect is exact and costs a single GPU blur.
    /// </summary>
    public sealed class GlassPanel : Border
    {
        const double Pad = 36; // blurred margin around the panel (avoids the dark edges of the blur)
        readonly Grid _clip;
        readonly ImageBrush _brush;
        readonly Border _tint;
        readonly double _radius;

        public GlassPanel(ImageSource backdrop, UIElement child, double radius = 12, Thickness? padding = null)
        {
            _radius = radius;
            _brush = new ImageBrush(backdrop) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
            var blur = new Rectangle
            {
                Fill = _brush,
                Margin = new Thickness(-Pad),
                Effect = new BlurEffect { Radius = 30, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance }
            };
            _tint = new Border { CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1) };
            _tint.Background = Theme.GlassTint;
            _tint.BorderBrush = Theme.GlassBorder;
            var content = new Border { Padding = padding ?? new Thickness(4), Child = child };
            _clip = new Grid();
            _clip.Children.Add(blur);
            _clip.Children.Add(_tint);
            _clip.Children.Add(content);
            _clip.SizeChanged += (s, e) => _clip.Clip = new RectangleGeometry(new Rect(e.NewSize), _radius, _radius);
            Child = _clip;
            Effect = Ui.Shadow(22, 5, Theme.IsDark ? 0.45 : 0.22);
            TextElement.SetForeground(this, Theme.Text);
            MouseDown += (s, e) => e.Handled = true;
        }

        /// <summary>The panel is at (x, y) in WPF units; the capture is in physical pixels (scale k).</summary>
        public void SetBackdropOrigin(double x, double y, Size size, double k)
        {
            _brush.Viewbox = new Rect((x - Pad) * k, (y - Pad) * k, (size.Width + 2 * Pad) * k, (size.Height + 2 * Pad) * k);
        }
    }
}
