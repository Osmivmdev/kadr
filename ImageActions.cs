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
        /// <summary>Combines the chosen area and its annotations into one image.</summary>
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
                AnnotationRenderer.RenderAll(dc, annotations);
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

        /// <summary>
        /// Copies the image: PNG format (transparency kept, for recent apps) and classic bitmap
        /// (laid on white if the image has transparency, otherwise it would turn black).
        /// </summary>
        public static void CopyImage(BitmapSource img)
        {
            var data = new DataObject();
            data.SetImage(HasTransparency(img) ? FlattenOnWhite(img) : img);
            data.SetData("PNG", new MemoryStream(EncodePng(img)), false);
            Retry(() => Clipboard.SetDataObject(data, true));
        }

        public static void CopyText(string text) => Retry(() => Clipboard.SetText(text));

        /// <summary>Copies a file (video, GIF): it pastes into File Explorer, Discord, Teams…</summary>
        public static void CopyFile(string path)
        {
            var list = new System.Collections.Specialized.StringCollection { path };
            Retry(() => Clipboard.SetFileDropList(list));
        }

        static bool HasTransparency(BitmapSource img)
        {
            if (img.Format != PixelFormats.Pbgra32 && img.Format != PixelFormats.Bgra32) return false;
            int stride = img.PixelWidth * 4;
            var px = new byte[stride * img.PixelHeight];
            img.CopyPixels(px, stride, 0);
            for (int i = 3; i < px.Length; i += 4) if (px[i] != 255) return true;
            return false;
        }

        static BitmapSource FlattenOnWhite(BitmapSource img)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, img.PixelWidth, img.PixelHeight));
                dc.DrawImage(img, new Rect(0, 0, img.PixelWidth, img.PixelHeight));
            }
            var rtb = new RenderTargetBitmap(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Saves without a dialog (recipes); returns the path.</summary>
        public static string SaveToFolder(BitmapSource img, string folder, DateTime time)
        {
            Directory.CreateDirectory(folder);
            string path = FileNames.Unique(folder, FileNames.For(MediaKind.Photo, time), ".png");
            Encode(img, path);
            Stamp(path, time);
            return path;
        }

        public static void ShowInFolder(string path)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write("Explorateur : " + ex.Message); }
        }

        static void Retry(Action action)
        {
            for (int i = 0; ; i++)
            {
                try { action(); return; }
                catch (System.Runtime.InteropServices.COMException) when (i < 6) { Thread.Sleep(40); }
            }
        }

        /// <summary>The file carries the capture time: the history finds it whatever name is chosen.</summary>
        static void Stamp(string path, DateTime time)
        {
            try { File.SetCreationTime(path, time); File.SetLastWriteTime(path, time); } catch { }
        }

        public static string SaveAs(BitmapSource img, DateTime time)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Enregistrer la capture",
                FileName = FileNames.For(MediaKind.Photo, time),
                DefaultExt = ".png",
                Filter = "Image PNG (*.png)|*.png|Image JPEG (*.jpg)|*.jpg",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };
            if (dlg.ShowDialog() != true) return null;
            Encode(img, dlg.FileName);
            return dlg.FileName;
        }


        public static event Action<string> HistoryChanged;

        /// <summary>A file joined the history from elsewhere (a video or a GIF kept from the editor).</summary>
        public static void RaiseHistoryChanged(string path) => HistoryChanged?.Invoke(path);

        /// <summary>Stores the capture in the history, then reads its text (local OCR) for search.</summary>
        public static Task SaveToHistoryAsync(BitmapSource img, DateTime time, string knownText = null)
        {
            return Task.Run(async () =>
            {
                try
                {
                    Directory.CreateDirectory(Paths.HistoryDir);
                    string path = FileNames.Unique(Paths.HistoryDir, FileNames.For(MediaKind.Photo, time), ".png");
                    Encode(img, path);
                    Stamp(path, time);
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
