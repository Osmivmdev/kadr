using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kadr
{
    public sealed class HistoryItem : INotifyPropertyChanged
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public string FilePath { get; init; }
        public DateTime Time { get; init; }
        public string Title => Time.ToString("d MMM yyyy · HH:mm:ss", Fr);
        /// <summary>A capture (Images\Kadr), or a video or a GIF kept from the editor (Vidéos\Kadr).</summary>
        public MediaKind Kind { get; init; } = MediaKind.Photo;
        public bool IsPhoto => Kind == MediaKind.Photo;
        /// <summary>What it is, for the search, the buttons and the notifications.</summary>
        public string Noun => Kind switch { MediaKind.Video => "vidéo", MediaKind.Gif => "GIF", _ => "capture" };

        string _badge = "";
        /// <summary>On the thumbnail of a video or a GIF: its kind and its length.</summary>
        public string Badge { get => _badge; set { _badge = value ?? ""; Changed(); Changed(nameof(HasBadge)); } }
        public bool HasBadge => _badge.Length > 0;

        /// <summary>Size in pixels (0 until the details are read).</summary>
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }

        string _meta = "";
        public string Meta { get => _meta; set { _meta = value; Changed(); } }

        string _ocr = "";
        public string OcrText { get => _ocr; set { _ocr = value ?? ""; Changed(); Changed(nameof(Snippet)); } }

        public string Snippet
        {
            get
            {
                var flat = string.Join(" ", _ocr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
                return flat.Length > 110 ? flat.Substring(0, 110) + "…" : flat;
            }
        }

        ImageSource _thumb;
        public ImageSource Thumb { get => _thumb; set { _thumb = value; Changed(); } }

        public event PropertyChangedEventHandler PropertyChanged;
        void Changed([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public partial class HistoryWindow : MacWindow
    {
        readonly ObservableCollection<HistoryItem> _items = new ObservableCollection<HistoryItem>();
        readonly ICollectionView _view;

        public HistoryWindow()
        {
            InitializeComponent();
            List.ItemsSource = _items;
            _view = CollectionViewSource.GetDefaultView(_items);
            _view.Filter = Matches;
            FilterHost.Content = Ui.Segmented(new[] { "Tout", "Captures", "Vidéos et GIF" }, 0, SetFilter);
            Loaded += (s, e) => { Reload(); SearchBox.Focus(); };
            Action<HistoryItem> ready = item => { if (item == Selected) UpdateButtons(); };
            ItemReady += ready;
            Closed += (s, e) => ItemReady -= ready;
            UpdateButtons();
        }

        public void Reload()
        {
            string selected = (List.SelectedItem as HistoryItem)?.FilePath;
            _items.Clear();
            // Captures, then the videos and GIFs kept from the editor, newest first
            var files = new List<(FileInfo File, MediaKind Kind)>();
            if (Directory.Exists(Paths.HistoryDir))
                files.AddRange(new DirectoryInfo(Paths.HistoryDir).EnumerateFiles().Where(f => HasExtension(f, ".png", ".jpg")).Select(f => (f, MediaKind.Photo)));
            if (Directory.Exists(Paths.RecordDir))
                files.AddRange(new DirectoryInfo(Paths.RecordDir).EnumerateFiles().Where(f => HasExtension(f, ".mp4", ".gif"))
                                                                .Select(f => (f, HasExtension(f, ".mp4") ? MediaKind.Video : MediaKind.Gif)));
            foreach (var (f, kind) in files.Select(x => (x.File, x.Kind, Time: CaptureTime(x.File))).OrderByDescending(x => x.Time).Take(500).Select(x => (x.File, x.Kind)))
                _items.Add(new HistoryItem { FilePath = f.FullName, Time = CaptureTime(f), Kind = kind });
            foreach (var item in _items) _ = LoadDetailsAsync(item);
            if (selected != null) List.SelectedItem = _items.FirstOrDefault(i => i.FilePath == selected);
            UpdateCount();
        }

        static bool HasExtension(FileInfo f, params string[] extensions) => extensions.Any(x => f.Extension.Equals(x, StringComparison.OrdinalIgnoreCase));

        /// <summary>Capture time, read from a legacy "Kadr_yyyy-mm-dd_hh-mm-ss" name (otherwise the file date).</summary>
        static DateTime CaptureTime(FileInfo f)
        {
            string name = Path.GetFileNameWithoutExtension(f.Name);
            if (name.StartsWith("Kadr_") && name.Length >= 24 &&
                DateTime.TryParseExact(name.Substring(5, 19), "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                return t;
            return f.LastWriteTime;
        }

        static async Task LoadDetailsAsync(HistoryItem item)
        {
            if (!item.IsPhoto)
            {
                var media = await Task.Run(() => MediaDetails(item));
                item.Thumb = media.Thumb;
                item.Meta = media.Meta;
                item.Badge = media.Badge;
                return;
            }
            var details = await Task.Run(() =>
            {
                try
                {
                    var thumb = new BitmapImage();
                    thumb.BeginInit();
                    thumb.UriSource = new Uri(item.FilePath);
                    thumb.DecodePixelWidth = 480;
                    thumb.CacheOption = BitmapCacheOption.OnLoad;
                    thumb.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    thumb.EndInit();
                    thumb.Freeze();

                    int w, h;
                    using (var fs = File.OpenRead(item.FilePath))
                    {
                        var frame = BitmapFrame.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                        w = frame.PixelWidth;
                        h = frame.PixelHeight;
                    }
                    long size = new FileInfo(item.FilePath).Length;
                    string ocrFile = Paths.OcrFileFor(item.FilePath);
                    string text = File.Exists(ocrFile) ? File.ReadAllText(ocrFile) : "";
                    string meta = $"{w} × {h} px · {FormatSize(size)}";
                    return (thumb, meta, text, w, h);
                }
                catch (Exception ex)
                {
                    Log.Write("Historique, lecture de " + item.FilePath + " : " + ex.Message);
                    return ((BitmapImage)null, "Fichier illisible", "", 0, 0);
                }
            });
            item.Thumb = details.Item1;
            item.Meta = details.Item2;
            item.OcrText = details.Item3;
            item.PixelWidth = details.Item4;
            item.PixelHeight = details.Item5;
            ItemReady?.Invoke(item);
        }

        /// <summary>The details of an item are read (its size decides whether it can be annotated again).</summary>
        static event Action<HistoryItem> ItemReady;

        /// <summary>Video or GIF: first frame, length, size (the file is only partly read).</summary>
        static (ImageSource Thumb, string Meta, string Badge) MediaDetails(HistoryItem item)
        {
            try
            {
                BitmapSource thumb;
                int w, h;
                long ms;
                if (item.Kind == MediaKind.Video)
                {
                    using var video = new VideoReader(item.FilePath);
                    w = video.Width;
                    h = video.Height;
                    ms = (long)video.Duration.TotalMilliseconds;
                    var px = video.ReadFrame(out _);
                    thumb = px == null ? null : Thumbnail(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4));
                }
                else
                {
                    (w, h, ms) = GifReader.Probe(item.FilePath);
                    var first = new BitmapImage();
                    first.BeginInit();
                    first.UriSource = new Uri(item.FilePath);
                    first.DecodePixelWidth = Math.Min(480, Math.Max(1, w));
                    first.CacheOption = BitmapCacheOption.OnLoad;
                    first.EndInit();
                    first.Freeze();
                    thumb = first;
                }
                string length = FormatDuration(ms);
                string meta = $"{(item.Kind == MediaKind.Video ? "Vidéo" : "GIF")} · {length} · {w} × {h} px · {FormatSize(new FileInfo(item.FilePath).Length)}";
                return (thumb, meta, (item.Kind == MediaKind.Video ? "▶ " : "GIF · ") + length);
            }
            catch (Exception ex)
            {
                Log.Write("Historique, lecture de " + item.FilePath + " : " + ex.Message);
                return (null, "Fichier illisible", item.Kind == MediaKind.Video ? "▶" : "GIF");
            }
        }

        /// <summary>Downscaled copy (480 px wide at most), ready to be shown from another thread.</summary>
        static BitmapSource Thumbnail(BitmapSource full)
        {
            double k = Math.Min(1.0, 480.0 / Math.Max(1, full.PixelWidth));
            var small = new WriteableBitmap(new TransformedBitmap(full, new ScaleTransform(k, k)));
            small.Freeze();
            return small;
        }

        /// <summary>0:07, 1:24, 1:02:05.</summary>
        internal static string FormatDuration(long ms)
        {
            var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }

        static string FormatSize(long bytes) =>
            bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} Mo" : $"{Math.Max(1, bytes / 1024)} Ko";

        /// <summary>0: everything, 1: captures only, 2: videos and GIFs only.</summary>
        int _filter;

        void SetFilter(int filter)
        {
            _filter = filter;
            _view.Refresh();
            UpdateCount();
            UpdateButtons();
        }

        bool Matches(object o)
        {
            var item = (HistoryItem)o;
            if ((_filter == 1 && !item.IsPhoto) || (_filter == 2 && item.IsPhoto)) return false;
            string q = SearchBox.Text.Trim();
            if (q.Length == 0) return true;
            var cmp = CultureInfo.InvariantCulture.CompareInfo;
            const CompareOptions opts = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return cmp.IndexOf(item.OcrText, q, opts) >= 0
                || cmp.IndexOf(Path.GetFileName(item.FilePath), q, opts) >= 0
                || cmp.IndexOf(item.Title, q, opts) >= 0
                || cmp.IndexOf(item.Noun, q, opts) >= 0;
        }

        void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _view.Refresh();
            UpdateCount();
        }

        void UpdateCount()
        {
            int shown = _items.Count(Matches);
            int photos = _items.Count(i => i.IsPhoto), media = _items.Count - photos;
            string q = SearchBox.Text.Trim();
            string Captures(int n) => $"{n} capture{(n > 1 ? "s" : "")}";
            string Media(int n) => n == 1 ? "1 vidéo ou GIF" : $"{n} vidéos et GIF";
            CountText.Text = q.Length > 0 ? $"{shown} résultat{(shown > 1 ? "s" : "")} pour « {q} »"
                           : _filter == 1 ? Captures(photos) + " · Images\\Kadr"
                           : _filter == 2 ? Media(media) + " · Vidéos\\Kadr"
                           : Captures(photos) + (media > 0 ? " · " + Media(media) : " · Images\\Kadr");
            EmptyText.Text = _filter == 2
                ? "Aucune vidéo ni aucun GIF gardé pour l'instant.\nAprès un enregistrement, « Enregistrer » les range ici."
                : "Aucune capture pour l'instant.\nAppuyez sur Impr. écran, tracez une zone, puis Entrée.";
            EmptyText.Visibility = shown == 0 && q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        HistoryItem Selected => List.SelectedItem as HistoryItem;

        void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateButtons();

        void UpdateButtons()
        {
            bool any = Selected != null;
            CopyButton.IsEnabled = TextButton.IsEnabled = PinButton.IsEnabled = OpenButton.IsEnabled = ShowButton.IsEnabled = DeleteButton.IsEnabled = any;
            AnnotateButton.IsEnabled = any;
            AnnotateButton.ToolTip = "Rouvrir la capture dans l'écran de capture pour l'annoter (l'originale reste)";
            if (any)
            {
                TextButton.IsEnabled = Selected.IsPhoto && !string.IsNullOrWhiteSpace(Selected.OcrText);
                PinButton.IsEnabled = Selected.IsPhoto;
                bool fits = Selected.PixelWidth > 0 && ScreenCapture.FitsOnAMonitor(Selected.PixelWidth, Selected.PixelHeight);
                AnnotateButton.IsEnabled = Selected.IsPhoto && fits;
                if (Selected.IsPhoto && Selected.PixelWidth > 0 && !fits)
                    AnnotateButton.ToolTip = $"Trop grande pour être annotée à l'écran ({Selected.PixelWidth} × {Selected.PixelHeight} px)";
            }
            CopyButton.Content = Selected?.Kind switch { MediaKind.Video => "Copier la vidéo", MediaKind.Gif => "Copier le GIF", _ => "Copier l'image" };
        }

        void OnCopy(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            if (!Selected.IsPhoto)
            {
                // The file itself: it pastes into Discord, a conversation, an e-mail or a folder
                ImageActions.CopyFile(Selected.FilePath);
                Toast.Show(Selected.Kind == MediaKind.Video ? "Vidéo copiée" : "GIF copié", "Collez-la dans une conversation, un e-mail ou un dossier.");
                return;
            }
            ImageActions.CopyImage(ImageActions.LoadFile(Selected.FilePath));
            Toast.Show("Image copiée", Selected.Title);
        }

        void OnAnnotate(object sender, RoutedEventArgs e)
        {
            if (Selected == null || !Selected.IsPhoto) return;
            (Application.Current as App)?.Annotate(Selected.FilePath);
        }

        void OnCopyText(object sender, RoutedEventArgs e)
        {
            if (Selected == null || string.IsNullOrWhiteSpace(Selected.OcrText)) return;
            ImageActions.CopyText(Selected.OcrText);
            Toast.Show("Texte copié", Selected.Title);
        }

        void OnPin(object sender, RoutedEventArgs e)
        {
            if (Selected == null || !Selected.IsPhoto) return;
            var img = ImageActions.LoadFile(Selected.FilePath);
            Native.GetCursorPos(out var p);
            new PinWindow(img, p.X - img.PixelWidth / 2, p.Y - img.PixelHeight / 2).Show();
        }

        void OnOpen(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            Process.Start(new ProcessStartInfo(Selected.FilePath) { UseShellExecute = true });
        }

        void OnShowInFolder(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Selected.FilePath}\"") { UseShellExecute = true });
        }

        void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            string dir = _filter == 2 ? Paths.RecordDir : Paths.HistoryDir;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }

        void OnDelete(object sender, RoutedEventArgs e)
        {
            var item = Selected;
            if (item == null) return;
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.FilePath,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                string ocr = Paths.OcrFileFor(item.FilePath);
                if (File.Exists(ocr)) File.Delete(ocr);
                int index = List.SelectedIndex;
                _items.Remove(item);
                if (_items.Count > 0) List.SelectedIndex = Math.Min(index, _items.Count - 1);
                UpdateCount();
                Toast.Show(item.Kind switch { MediaKind.Video => "Vidéo mise à la corbeille", MediaKind.Gif => "GIF mis à la corbeille", _ => "Capture mise à la corbeille" },
                           "Vous pouvez la restaurer depuis la Corbeille de Windows.");
            }
            catch (Exception ex)
            {
                Log.Write("Suppression : " + ex.Message);
                Toast.Show("Suppression impossible", ex.Message);
            }
        }

        void OnListKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete) OnDelete(sender, e);
            else if (e.Key == Key.Enter) OnOpen(sender, e);
            else if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0) OnCopy(sender, e);
        }

        /// <summary>For the self-test: fills the window without showing it.</summary>
        internal void TestSearch(string q) => SearchBox.Text = q;
        internal IReadOnlyList<HistoryItem> TestItems => _items;
        internal IReadOnlyList<HistoryItem> TestShown => _items.Where(Matches).ToList();
        internal void TestFilter(int filter) => SetFilter(filter);
        internal void TestSelect(HistoryItem item) => List.SelectedItem = item;
        internal (string Copy, bool Text, bool Pin) TestButtons => (CopyButton.Content as string, TextButton.IsEnabled, PinButton.IsEnabled);
        internal bool TestAnnotateEnabled => AnnotateButton.IsEnabled;
        internal string TestCount => CountText.Text;

        internal FrameworkElement PreviewRoot => Root;
    }
}
