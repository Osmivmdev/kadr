using System;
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

    public partial class HistoryWindow : Window
    {
        readonly ObservableCollection<HistoryItem> _items = new ObservableCollection<HistoryItem>();
        readonly ICollectionView _view;

        public HistoryWindow()
        {
            InitializeComponent();
            Icon = Imaging.CreateBitmapSourceFromHIcon(TrayIcon.AppIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            List.ItemsSource = _items;
            _view = CollectionViewSource.GetDefaultView(_items);
            _view.Filter = Matches;
            Loaded += (s, e) => { Reload(); SearchBox.Focus(); };
            UpdateButtons();
        }

        public void Reload()
        {
            string selected = (List.SelectedItem as HistoryItem)?.FilePath;
            _items.Clear();
            if (Directory.Exists(Paths.HistoryDir))
            {
                var files = new DirectoryInfo(Paths.HistoryDir).EnumerateFiles()
                    .Where(f => f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(500)
                    .ToList();
                foreach (var f in files) _items.Add(new HistoryItem { FilePath = f.FullName, Time = CaptureTime(f) });
                foreach (var item in _items) _ = LoadDetailsAsync(item);
            }
            if (selected != null) List.SelectedItem = _items.FirstOrDefault(i => i.FilePath == selected);
            UpdateCount();
        }

        /// <summary>L'heure de la capture, lue dans le nom « Kadr_aaaa-mm-jj_hh-mm-ss » (sinon la date du fichier).</summary>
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
                    return (thumb, meta, text);
                }
                catch (Exception ex)
                {
                    Log.Write("Historique, lecture de " + item.FilePath + " : " + ex.Message);
                    return ((BitmapImage)null, "Fichier illisible", "");
                }
            });
            item.Thumb = details.Item1;
            item.Meta = details.Item2;
            item.OcrText = details.Item3;
        }

        static string FormatSize(long bytes) =>
            bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.0} Mo" : $"{Math.Max(1, bytes / 1024)} Ko";

        bool Matches(object o)
        {
            string q = SearchBox.Text.Trim();
            if (q.Length == 0) return true;
            var item = (HistoryItem)o;
            var cmp = CultureInfo.InvariantCulture.CompareInfo;
            const CompareOptions opts = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
            return cmp.IndexOf(item.OcrText, q, opts) >= 0
                || cmp.IndexOf(Path.GetFileName(item.FilePath), q, opts) >= 0
                || cmp.IndexOf(item.Title, q, opts) >= 0;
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
            string q = SearchBox.Text.Trim();
            CountText.Text = q.Length == 0
                ? $"{_items.Count} capture{(_items.Count > 1 ? "s" : "")} · dossier {Paths.HistoryDir}"
                : $"{shown} capture{(shown > 1 ? "s" : "")} contien{(shown > 1 ? "nent" : "t")} « {q} »";
            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        HistoryItem Selected => List.SelectedItem as HistoryItem;

        void OnSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateButtons();

        void UpdateButtons()
        {
            bool any = Selected != null;
            CopyButton.IsEnabled = TextButton.IsEnabled = PinButton.IsEnabled = OpenButton.IsEnabled = ShowButton.IsEnabled = DeleteButton.IsEnabled = any;
            if (any) TextButton.IsEnabled = !string.IsNullOrWhiteSpace(Selected.OcrText);
        }

        void OnCopy(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
            ImageActions.CopyImage(ImageActions.LoadFile(Selected.FilePath));
            Toast.Show("Image copiée", Selected.Title);
        }

        void OnCopyText(object sender, RoutedEventArgs e)
        {
            if (Selected == null || string.IsNullOrWhiteSpace(Selected.OcrText)) return;
            ImageActions.CopyText(Selected.OcrText);
            Toast.Show("Texte copié", Selected.Title);
        }

        void OnPin(object sender, RoutedEventArgs e)
        {
            if (Selected == null) return;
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
            Directory.CreateDirectory(Paths.HistoryDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.HistoryDir}\"") { UseShellExecute = true });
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
                Toast.Show("Capture mise à la corbeille", "Vous pouvez la restaurer depuis la Corbeille de Windows.");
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

        /// <summary>Pour l'autotest : remplit la fenêtre sans l'afficher.</summary>
        internal void TestSearch(string q) => SearchBox.Text = q;
    }
}
