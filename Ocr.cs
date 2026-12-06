using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinImaging = Windows.Graphics.Imaging;
using WinOcr = Windows.Media.Ocr;

namespace Kadr
{
    /// <summary>Reconnaissance de texte 100 % locale, avec le moteur OCR intégré à Windows.</summary>
    public static class Ocr
    {
        /// <returns>Le texte lu, une chaîne vide s'il n'y en a pas, ou null si aucune langue OCR n'est installée.</returns>
        public static async Task<string> RecognizeAsync(BitmapSource image)
        {
            var engine = WinOcr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) return null;

            BitmapSource src = image;
            double max = WinOcr.OcrEngine.MaxImageDimension;
            double f = 1;
            if (src.PixelWidth > max || src.PixelHeight > max)
                f = Math.Min(max / src.PixelWidth, max / src.PixelHeight);
            else if (src.PixelHeight < 400 && src.PixelWidth * 2 <= max && src.PixelHeight * 2 <= max)
                f = 2; // les petits textes se lisent mieux agrandis
            if (f != 1)
            {
                var scaled = new TransformedBitmap(src, new ScaleTransform(f, f));
                scaled.Freeze();
                src = scaled;
            }

            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
            var pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);

            using var bitmap = new WinImaging.SoftwareBitmap(WinImaging.BitmapPixelFormat.Bgra8, w, h, WinImaging.BitmapAlphaMode.Premultiplied);
            bitmap.CopyFromBuffer(pixels.AsBuffer());
            var result = await engine.RecognizeAsync(bitmap);
            return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text));
        }
    }
}
