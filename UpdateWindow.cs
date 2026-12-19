using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Kadr
{
    /// <summary>
    /// "A new version of Kadr is available": what's new, then Update (verified download,
    /// installer in silent update mode, Kadr restarted), Later, or Skip this version.
    /// </summary>
    public sealed class UpdateWindow : MacWindow
    {
        readonly ReleaseInfo _release;
        readonly AppSettings _settings;
        readonly ProgressBar _progress;
        readonly TextBlock _status;
        readonly Button _update, _later, _skip;
        CancellationTokenSource _cts;

        public static UpdateWindow Current { get; private set; }

        UpdateWindow(ReleaseInfo release, AppSettings settings)
        {
            _release = release;
            _settings = settings;
            Title = "Kadr · Mise à jour";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;

            var root = new StackPanel { Margin = new Thickness(28, 52, 28, 22) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(Toast.AppMark(56));
            var texts = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Ui.Title("Nouvelle version de Kadr", 18));
            texts.Children.Add(Ui.Text($"Kadr {release.Version.ToString(3)} est disponible. Vous avez la {Updater.Current.ToString(3)}.", 13, null, "KadrMuted"));
            head.Children.Add(texts);
            root.Children.Add(head);

            if (release.Notes.Count > 0)
            {
                var notes = new StackPanel { Margin = new Thickness(14, 10, 14, 12) };
                foreach (var n in release.Notes)
                {
                    var line = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                    line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var dot = Ui.Text("•", 13, null, "KadrAccent");
                    line.Children.Add(dot);
                    var t = Ui.Text(n, 12.5, null, "KadrText", wrap: true);
                    Grid.SetColumn(t, 1);
                    line.Children.Add(t);
                    notes.Children.Add(line);
                }
                var scroll = new ScrollViewer { Content = notes, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var card = Ui.Group(scroll);
                card.Margin = new Thickness(0, 4, 0, 0);
                root.Children.Add(Ui.Caption("Nouveautés"));
                root.Children.Add(card);
            }

            _progress = new ProgressBar { Height = 4, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
            _progress.SetResourceReference(ForegroundProperty, "KadrAccent");
            root.Children.Add(_progress);
            _status = Ui.Text("Réglages, raccourcis et captures sont gardés. Kadr se ferme quelques secondes, puis se rouvre à jour.", 12, null, "KadrMuted", wrap: true);
            _status.Margin = new Thickness(0, 12, 0, 0);
            root.Children.Add(_status);

            var buttons = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _skip = Ui.Button("Ignorer cette version", Skip, "MacButton");
            _skip.HorizontalAlignment = HorizontalAlignment.Left;
            buttons.Children.Add(_skip);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            _later = Ui.Button("Plus tard", Close, "MacButton");
            _later.ToolTip = "Kadr la reproposera au prochain démarrage du PC";
            _later.Margin = new Thickness(0, 0, 8, 0);
            _update = Ui.Button("Mettre à jour", Update, "MacPrimaryButton", Icons.Download);
            _update.IsDefault = true;
            right.Children.Add(_later);
            right.Children.Add(_update);
            Grid.SetColumn(right, 1);
            buttons.Children.Add(right);
            root.Children.Add(buttons);

            Content = root;
            Closed += (s, e) => { _cts?.Cancel(); if (Current == this) Current = null; };
        }

        /// <summary>Opens (or brings back) the window for this version.</summary>
        public static void ShowFor(ReleaseInfo release, AppSettings settings, bool activate)
        {
            if (Current != null)
            {
                if (activate) Native.BringToFront(Current);
                return;
            }
            Current = new UpdateWindow(release, settings) { ShowActivated = activate };
            Current.Show();
            if (activate) Native.BringToFront(Current);
            Log.Write($"Mise à jour proposée : {Updater.Current.ToString(3)} → {release.Version.ToString(3)}");
        }

        void Skip()
        {
            _settings.SkippedVersion = _release.Version.ToString(3);
            _settings.Save();
            Close();
        }

        async void Update()
        {
            _update.IsEnabled = _later.IsEnabled = _skip.IsEnabled = false;
            _progress.Visibility = Visibility.Visible;
            _status.Text = "Téléchargement de l'installateur…";
            _cts = new CancellationTokenSource();
            try
            {
                var progress = new Progress<double>(f => { _progress.Value = f; _status.Text = $"Téléchargement de l'installateur… {f * 100:0} %"; });
                string installer = await Updater.DownloadAsync(_release, progress, _cts.Token);
                _status.Text = "Installateur vérifié. Installation : Kadr se ferme et se rouvre à jour…";
                _progress.IsIndeterminate = true;
                Updater.Install(installer, _settings);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Write("Mise à jour : " + ex.Message);
                _progress.Visibility = Visibility.Collapsed;
                _status.Text = "La mise à jour n'a pas pu se faire : " + ex.Message + " Vous pouvez la télécharger depuis la page des versions.";
                var page = Ui.Button("Ouvrir la page des versions", () => Updater.OpenPage(_release.PageUrl), "MacPrimaryButton");
                ((Panel)_update.Parent).Children.Remove(_update);
                ((Panel)_later.Parent).Children.Add(page);
                _later.IsEnabled = _skip.IsEnabled = true;
            }
        }

        // For the self-test
        internal static UpdateWindow TestCreate(ReleaseInfo r, AppSettings s) => new UpdateWindow(r, s);
    }
}
