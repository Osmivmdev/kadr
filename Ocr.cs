using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinImaging = Windows.Graphics.Imaging;
using WinOcr = Windows.Media.Ocr;

namespace Kadr
{
    /// <summary>Un mot lu par l'OCR, avec sa position dans l'image (pixels).</summary>
    public sealed class OcrWord
    {
        public string Text;
        public Rect Rect;
    }

    public sealed class OcrLine
    {
        public readonly List<OcrWord> Words = new List<OcrWord>();
        public string Text => string.Join(" ", Words.Select(w => w.Text));
    }

    /// <summary>Reconnaissance de texte 100 % locale, avec le moteur OCR intégré à Windows.</summary>
    public static class Ocr
    {
        /// <returns>Le texte lu, une chaîne vide s'il n'y en a pas, ou null si aucune langue OCR n'est installée.</returns>
        public static async Task<string> RecognizeAsync(BitmapSource image)
        {
            var lines = await RecognizeLinesAsync(image);
            return lines == null ? null : string.Join(Environment.NewLine, lines.Select(l => l.Text));
        }

        /// <returns>Les lignes et leurs mots positionnés, ou null si aucune langue OCR n'est installée.</returns>
        /// <param name="zoom">Agrandissement imposé (le masquage relit l'image agrandie pour ne rien manquer).</param>
        public static async Task<List<OcrLine>> RecognizeLinesAsync(BitmapSource image, double zoom = 0)
        {
            var engine = WinOcr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine == null) return null;

            BitmapSource src = image;
            double max = WinOcr.OcrEngine.MaxImageDimension;
            double f = 1;
            if (src.PixelWidth > max || src.PixelHeight > max)
                f = Math.Min(max / src.PixelWidth, max / src.PixelHeight);
            else if (zoom > 0)
                f = Math.Min(zoom, Math.Min(max / src.PixelWidth, max / src.PixelHeight));
            else if (src.PixelHeight < 400 && src.PixelWidth * 2 <= max && src.PixelHeight * 2 <= max)
                f = 2; // les petits textes se lisent mieux agrandis
            if (f != 1)
            {
                var scaled = new TransformedBitmap(src, new ScaleTransform(f, f));
                scaled.Freeze();
                src = scaled;
            }

            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int sw = bgra.PixelWidth, sh = bgra.PixelHeight;
            var srcPixels = new byte[sw * sh * 4];
            bgra.CopyPixels(srcPixels, sw * 4, 0);

            // Marge autour de l'image, de la couleur du fond : l'OCR de Windows ignore souvent
            // une ligne de texte collée au bord de l'image.
            int m = (int)Math.Min(32, Math.Max(0, (max - Math.Max(sw, sh)) / 2));
            int w = sw + 2 * m, h = sh + 2 * m, stride = w * 4;
            var pixels = new byte[stride * h];
            uint bg = BackgroundColor(srcPixels, sw, sh);
            var fill = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            fill.Fill(bg);
            for (int y = 0; y < sh; y++)
                Buffer.BlockCopy(srcPixels, y * sw * 4, pixels, ((y + m) * w + m) * 4, sw * 4);

            using var bitmap = new WinImaging.SoftwareBitmap(WinImaging.BitmapPixelFormat.Bgra8, w, h, WinImaging.BitmapAlphaMode.Premultiplied);
            CopyInto(bitmap, pixels, w, h);
            var result = await AsTask(engine.RecognizeAsync(bitmap));
            var lines = new List<OcrLine>();
            foreach (var l in result.Lines)
            {
                var line = new OcrLine();
                foreach (var word in l.Words)
                {
                    var r = word.BoundingRect;
                    line.Words.Add(new OcrWord { Text = word.Text, Rect = new Rect((r.X - m) / f, (r.Y - m) / f, r.Width / f, r.Height / f) });
                }
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>Attend une opération WinRT (sans les extensions de la grosse projection du SDK Windows).</summary>
        static Task<T> AsTask<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            op.Completed = (o, status) =>
            {
                try
                {
                    if (status == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                    else if (status == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode ?? new InvalidOperationException("OCR en échec"));
                    else tcs.TrySetCanceled();
                }
                catch (Exception ex) { tcs.TrySetException(ex); }
            };
            return tcs.Task;
        }

        /// <summary>Copie des pixels BGRA dans l'image de Windows, par son tampon mémoire (IMemoryBufferByteAccess).</summary>
        static unsafe void CopyInto(WinImaging.SoftwareBitmap bitmap, byte[] px, int w, int h)
        {
            using var buffer = bitmap.LockBuffer(WinImaging.BitmapBufferAccessMode.Write);
            var plane = buffer.GetPlaneDescription(0);
            using var reference = buffer.CreateReference();
            IntPtr unknown = WinRT.MarshalInterface<Windows.Foundation.IMemoryBufferReference>.FromManaged(reference);
            try
            {
                var iid = new Guid("5b0d3235-4dba-4d44-865e-8f1d0e4fd04d");
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in iid, out IntPtr access));
                try
                {
                    byte* data;
                    uint capacity;
                    var getBuffer = (delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, int>)(*(IntPtr**)access)[3];
                    Marshal.ThrowExceptionForHR(getBuffer(access, &data, &capacity));
                    if (plane.StartIndex + (long)(h - 1) * plane.Stride + w * 4 > capacity) throw new InvalidOperationException("Tampon d'image trop petit");
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(px, y * w * 4, (IntPtr)(data + plane.StartIndex + y * plane.Stride), w * 4);
                }
                finally { Marshal.Release(access); }
            }
            finally { Marshal.Release(unknown); }
        }

        /// <summary>Couleur la plus fréquente parmi les pixels du bord (le fond, le plus souvent).</summary>
        static uint BackgroundColor(byte[] px, int w, int h)
        {
            var counts = new Dictionary<uint, int>();
            void Count(int x, int y)
            {
                int i = (y * w + x) * 4;
                uint c = 0xFF000000u | (uint)px[i + 2] << 16 | (uint)px[i + 1] << 8 | px[i];
                counts[c] = counts.TryGetValue(c, out int n) ? n + 1 : 1;
            }
            int stepX = Math.Max(1, w / 64), stepY = Math.Max(1, h / 64);
            for (int x = 0; x < w; x += stepX) { Count(x, 0); Count(x, h - 1); }
            for (int y = 0; y < h; y += stepY) { Count(0, y); Count(w - 1, y); }
            return counts.OrderByDescending(kv => kv.Value).First().Key;
        }
    }
}
