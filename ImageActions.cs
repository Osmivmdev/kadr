using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    public static class ImageActions
    {
        /// <summary>Assemble la zone choisie et ses annotations en une image.</summary>
        public static BitmapSource Compose(CaptureResult cap, Int32Rect sel, IReadOnlyCollection<Annotation> annotations)
        {
            var crop = new CroppedBitmap(cap.Image, sel);
            crop.Freeze();
            if (annotations.Count == 0) return crop;

            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
            using (var dc = dv.RenderOpen())
            {
                dc.PushTransform(new TranslateTransform(-sel.X, -sel.Y));
                dc.DrawImage(crop, new Rect(sel.X, sel.Y, sel.Width, sel.Height));
                foreach (var a in annotations) a.Render(dc);
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(sel.Width, sel.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static byte[] EncodePng(BitmapSource img)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        static void Encode(BitmapSource img, string path)
        {
            BitmapEncoder enc;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".jpg" || ext == ".jpeg")
            {
                enc = new JpegBitmapEncoder { QualityLevel = 92 };
                img = new FormatConvertedBitmap(img, PixelFormats.Bgr24, null, 0);
            }
            else enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(img));
            using var fs = File.Create(path);
            enc.Save(fs);
        }

        /// <summary>Copie l'image (formats bitmap et PNG, pour garder la qualité dans les applis récentes).</summary>
        public static void CopyImage(BitmapSource img)
        {
            var data = new DataObject();
            data.SetImage(img);
            data.SetData("PNG", new MemoryStream(EncodePng(img)), false);
            Retry(() => Clipboard.SetDataObject(data, true));
        }

        public static void CopyText(string text) => Retry(() => Clipboard.SetText(text));

        static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (System.Runtime.InteropServices.COMException) when (i < 6) { Thread.Sleep(40); }
            }
        }

        public static string DefaultName(DateTime t) => $"Kadr_{t:yyyy-MM-dd_HH-mm-ss}";

        public static string SaveAs(BitmapSource img, DateTime time)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Enregistrer la capture",
                FileName = DefaultName(time),
                DefaultExt = ".png",
                Filter = "Image PNG (*.png)|*.png|Image JPEG (*.jpg)|*.jpg",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };
            if (dlg.ShowDialog() != true) return null;
            Encode(img, dlg.FileName);
            return dlg.FileName;
        }

        static string UniquePath(string dir, string name, string ext)
        {
            string path = Path.Combine(dir, name + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, $"{name}_{i}{ext}");
            return path;
        }

        public static event Action<string> HistoryChanged;

        /// <summary>Range la capture dans l'historique, puis lit son texte (OCR local) pour la recherche.</summary>
        public static Task SaveToHistoryAsync(BitmapSource img, DateTime time, string knownText = null)
        {
            return Task.Run(async () =>
            {
                try
                {
                    Directory.CreateDirectory(Paths.HistoryDir);
                    string path = UniquePath(Paths.HistoryDir, DefaultName(time), ".png");
                    Encode(img, path);
                    string text = knownText ?? await Ocr.RecognizeAsync(img);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        Directory.CreateDirectory(Paths.OcrDir);
                        File.WriteAllText(Paths.OcrFileFor(path), text);
                    }
                    HistoryChanged?.Invoke(path);
                }
                catch (Exception ex) { Log.Write("Historique : " + ex.Message); }
            });
        }

        public static BitmapSource LoadFile(string path)
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(path);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
    }
}
