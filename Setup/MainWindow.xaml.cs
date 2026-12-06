using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;
using System.Windows.Threading;

namespace KadrSetup
{
    public enum SetupMode { Install, Uninstall }
    public enum SetupPage { Welcome, Location, Options, Progress, Done, Error, Uninstall }

    public partial class MainWindow : Window
    {
        // Icônes (carré de 20)
        const string IconPerson = "M6.5,6.5 A3.5,3.5 0 1 0 13.5,6.5 A3.5,3.5 0 1 0 6.5,6.5 Z M3.5,17 C4.2,13.6 6.8,12 10,12 C13.2,12 15.8,13.6 16.5,17";
        const string IconShield = "M10,2.5 L16,4.8 V9.6 C16,13.2 13.4,15.9 10,17.4 C6.6,15.9 4,13.2 4,9.6 V4.8 Z";
        const string IconInfo = "M3,10 A7,7 0 1 0 17,10 A7,7 0 1 0 3,10 Z M10,9 V14 M10,6.3 V6.4";
        const string IconWarning = "M10,3 L17.5,16.5 H2.5 Z M10,8 V11.8 M10,14 V14.1";
        const string IconUsers = "M4.5,7 A3,3 0 1 0 10.5,7 A3,3 0 1 0 4.5,7 Z M2,16.5 C2.6,13.6 4.6,12.2 7.5,12.2 C10.4,12.2 12.4,13.6 13,16.5 M12.6,4.2 A2.8,2.8 0 1 1 13.4,9.7 M14.8,12.4 C16.5,12.9 17.6,14.3 18,16.5";

        static readonly string[] InstallSteps = { "Bienvenue", "Emplacement", "Options", "Installation", "Terminé" };
        static readonly string[] UninstallSteps = { "Confirmation", "Désinstallation", "Terminé" };

        readonly SetupMode _mode;
        readonly Target _target;
        readonly Payload _payload;
        readonly ExistingInstall _existing;
        readonly string _uninstallDir;
        readonly bool _uninstallAllUsers;
        readonly string _conflict;
        readonly DispatcherTimer _validateTimer;

        SetupPage _page;
        bool _busy, _dirValid, _needsAdmin;
        string _dir, _installedDir;

        public MainWindow(SetupMode mode, Target target, Payload payload, string uninstallDir = null, bool uninstallAllUsers = false)
        {
            InitializeComponent();
            _mode = mode;
            _target = target;
            _payload = payload;
            _uninstallDir = uninstallDir;
            _uninstallAllUsers = uninstallAllUsers;
            VersionText.Text = "Version " + Engine.Version;

            _validateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _validateTimer.Tick += (s, e) => { _validateTimer.Stop(); ValidateDir(); };

            MinButton.Click += (s, e) => WindowState = WindowState.Minimized;
            CloseButton.Click += (s, e) => Close();
            CancelButton.Click += (s, e) => Close();
            BackButton.Click += (s, e) => GoBack();
            NextButton.Click += async (s, e) => await GoNext();
            BrowseButton.Click += (s, e) => Browse();
            OptDefault.Checked += (s, e) => SyncStartup();
            OptDefault.Unchecked += (s, e) => SyncStartup();
            Closing += (s, e) => { if (_busy) e.Cancel = true; };
            SourceInitialized += (s, e) => StyleFrame();

            if (mode == SetupMode.Install)
            {
                Title = "Installation de Kadr";
                _existing = Engine.FindExisting(target);
                var choices = Engine.ReadChoices(target, _existing);
                OptDefault.IsChecked = choices.MakeDefault;
                OptStartup.IsChecked = choices.StartWithWindows;
                OptDesktop.IsChecked = choices.DesktopShortcut;
                SyncStartup();

                _conflict = Engine.FindConflictingApp();
                if (_conflict != null)
                {
                    ConflictText.Text = $"{_conflict} est ouvert et garde sûrement Impr. écran : retirez-lui ce raccourci, "
                                      + "Kadr prendra la touche dès qu'elle sera libre.";
                    ConflictText.Visibility = Visibility.Visible;
                }

                SpaceNeeded.Text = Engine.FormatSize(payload.UncompressedSize);
                DirBox.Text = _existing?.Dir ?? Engine.DefaultDir;
                if (_existing != null)
                {
                    bool same = _existing.Version == Engine.Version;
                    WelcomeTitle.Text = same ? "Réinstaller Kadr" : "Mettre à jour Kadr";
                    UpgradeText.Text = same
                        ? $"Kadr {_existing.Version} est déjà installé : il sera réinstallé. Vos réglages et vos captures sont conservés."
                        : $"Kadr {_existing.Version} est installé sur ce PC : il passera en version {Engine.Version}. Vos réglages et vos captures sont conservés.";
                    UpgradeBanner.Visibility = Visibility.Visible;
                    DirBox.IsReadOnly = true;
                    BrowseButton.IsEnabled = false;
                }
                DirBox.TextChanged += (s, e) =>
                {
                    _validateTimer.Stop();
                    _validateTimer.Start();
                    if (_page == SetupPage.Location) NextButton.IsEnabled = false;
                };
                ValidateDir();
                ShowPage(SetupPage.Welcome);
            }
            else
            {
                Title = "Désinstallation de Kadr";
                string version = Engine.FindExisting(target)?.Version ?? Engine.Version;
                UninstallLead.Text = $"Kadr {version} sera retiré de {uninstallDir}.";
                ShowPage(SetupPage.Uninstall);
            }
        }

        // =====================================================================
        // Navigation
        // =====================================================================

        public void ShowPage(SetupPage page)
        {
            _page = page;
            foreach (UIElement child in Pages.Children) child.Visibility = Visibility.Collapsed;
            PageElement(page).Visibility = Visibility.Visible;

            CancelButton.Visibility = BackButton.Visibility = NextButton.Visibility = Visibility.Visible;
            CancelButton.Content = "Annuler";
            BackButton.Content = "Retour";
            NextButton.IsEnabled = true;
            NextButton.Style = (Style)FindResource("Primary");
            switch (page)
            {
                case SetupPage.Welcome:
                    BackButton.Visibility = Visibility.Collapsed;
                    NextButton.Content = "Suivant";
                    break;
                case SetupPage.Location:
                    NextButton.Content = "Suivant";
                    NextButton.IsEnabled = _dirValid;
                    break;
                case SetupPage.Options:
                    NextButton.Content = InstallButtonContent();
                    break;
                case SetupPage.Progress:
                    CancelButton.Visibility = BackButton.Visibility = NextButton.Visibility = Visibility.Collapsed;
                    break;
                case SetupPage.Done:
                    CancelButton.Visibility = BackButton.Visibility = Visibility.Collapsed;
                    NextButton.Content = _mode == SetupMode.Install ? "Terminer" : "Fermer";
                    break;
                case SetupPage.Error:
                    CancelButton.Visibility = Visibility.Collapsed;
                    BackButton.Visibility = _mode == SetupMode.Install ? Visibility.Visible : Visibility.Collapsed;
                    NextButton.Content = "Fermer";
                    NextButton.Style = (Style)FindResource("Secondary");
                    break;
                case SetupPage.Uninstall:
                    BackButton.Visibility = Visibility.Collapsed;
                    NextButton.Content = "Désinstaller";
                    NextButton.Style = (Style)FindResource("DangerButton");
                    break;
            }
            CloseButton.IsEnabled = page != SetupPage.Progress;
            RenderSteps();
            if (page == SetupPage.Location && IsVisible && !DirBox.IsReadOnly)
                Dispatcher.BeginInvoke(new Action(() => { DirBox.Focus(); DirBox.CaretIndex = DirBox.Text.Length; }), DispatcherPriority.Input);
        }

        FrameworkElement PageElement(SetupPage page)
        {
            switch (page)
            {
                case SetupPage.Welcome: return PageWelcome;
                case SetupPage.Location: return PageLocation;
                case SetupPage.Options: return PageOptions;
                case SetupPage.Progress: return PageProgress;
                case SetupPage.Done: return PageDone;
                case SetupPage.Error: return PageError;
                default: return PageUninstall;
            }
        }

        async Task GoNext()
        {
            switch (_page)
            {
                case SetupPage.Welcome:
                    ShowPage(SetupPage.Location);
                    break;
                case SetupPage.Location:
                    _validateTimer.Stop();
                    ValidateDir();
                    if (_dirValid) ShowPage(SetupPage.Options);
                    break;
                case SetupPage.Options:
                    await RunInstall();
                    break;
                case SetupPage.Done:
                    if (_mode == SetupMode.Install && OptLaunch.IsChecked == true) TryLaunch();
                    Close();
                    break;
                case SetupPage.Error:
                    Close();
                    break;
                case SetupPage.Uninstall:
                    await RunUninstall();
                    break;
            }
        }

        void GoBack()
        {
            switch (_page)
            {
                case SetupPage.Location: ShowPage(SetupPage.Welcome); break;
                case SetupPage.Options: ShowPage(SetupPage.Location); break;
                case SetupPage.Error: ShowPage(SetupPage.Location); ValidateDir(); break;
            }
        }

        object InstallButtonContent()
        {
            string label = _existing != null ? "Mettre à jour" : "Installer";
            if (!_needsAdmin) return label;
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new ShapePath
            {
                Style = (Style)FindResource("Icon"),
                Data = Geometry.Parse(IconShield),
                Stroke = Brushes.White,
                Margin = new Thickness(-4, 0, 6, 0)
            });
            panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }

        void RenderSteps()
        {
            string[] names = _mode == SetupMode.Install ? InstallSteps : UninstallSteps;
            int current = StepIndex(_page);
            bool error = _page == SetupPage.Error;
            bool finished = _page == SetupPage.Done;
            var accent = (Brush)FindResource("Accent");
            var faint = (Brush)FindResource("Faint");
            Steps.Children.Clear();
            for (int i = 0; i < names.Length; i++)
            {
                bool done = i < current || finished;
                bool active = i == current && !finished;
                var circle = new Border
                {
                    Width = 24,
                    Height = 24,
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1.5)
                };
                if (done)
                {
                    circle.Background = accent;
                    circle.BorderBrush = accent;
                    circle.Child = new ShapePath
                    {
                        Data = Geometry.Parse("M6.3,10.8 L9.3,13.8 L14.7,8.2"),
                        Stroke = Brushes.White,
                        StrokeThickness = 1.8,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round,
                        Margin = new Thickness(-1.5)
                    };
                }
                else
                {
                    var color = active ? (error ? (Brush)FindResource("Danger") : accent) : (Brush)new SolidColorBrush(Color.FromRgb(0x3A, 0x41, 0x50));
                    circle.BorderBrush = color;
                    circle.Background = active ? (error ? new SolidColorBrush(Color.FromRgb(0x34, 0x14, 0x16)) : (Brush)FindResource("AccentSoft")) : Brushes.Transparent;
                    circle.Child = new TextBlock
                    {
                        Text = active && error ? "!" : (i + 1).ToString(),
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = active ? Brushes.White : faint,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                }
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(circle);
                row.Children.Add(new TextBlock
                {
                    Text = names[i],
                    FontSize = 14,
                    Margin = new Thickness(12, 0, 0, 1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = active || done ? (Brush)FindResource("Text") : faint,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal
                });
                Steps.Children.Add(row);
                if (i < names.Length - 1)
                {
                    Steps.Children.Add(new Border
                    {
                        Width = 1.5,
                        Height = 18,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(11.25, 4, 0, 4),
                        Background = i < current || finished ? accent : (Brush)FindResource("Line")
                    });
                }
            }
        }

        int StepIndex(SetupPage page)
        {
            if (_mode == SetupMode.Uninstall)
                return page == SetupPage.Uninstall ? 0 : page == SetupPage.Done ? 2 : 1;
            switch (page)
            {
                case SetupPage.Welcome: return 0;
                case SetupPage.Location: return 1;
                case SetupPage.Options: return 2;
                case SetupPage.Done: return 4;
                default: return 3; // installation, erreur
            }
        }

        // =====================================================================
        // Emplacement
        // =====================================================================

        internal void ValidateDir()
        {
            if (_mode != SetupMode.Install) return;
            string error = Engine.ValidateDir(DirBox.Text, _payload.UncompressedSize, out string full, _payload.LongestPath);
            _dirValid = error == null;
            _dir = full;
            DirError.Text = error ?? "";
            DirError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;

            try
            {
                string root = Path.GetPathRoot(full ?? DirBox.Text.Trim());
                var drive = new DriveInfo(root);
                SpaceFreeLabel.Text = "Disponible sur " + root.TrimEnd('\\');
                SpaceFree.Text = drive.IsReady ? Engine.FormatSize(drive.AvailableFreeSpace) : "—";
            }
            catch
            {
                SpaceFreeLabel.Text = "Disponible";
                SpaceFree.Text = "—";
            }

            _needsAdmin = _dirValid && Engine.NeedsAdmin(full);
            bool machineWide = _dirValid && Engine.IsMachineWide(full);
            if (_existing != null)
                SetScope(false, IconInfo, "Kadr est déjà installé ici : ce dossier sera mis à jour. Pour changer d'emplacement, désinstallez d'abord Kadr."
                                          + (_needsAdmin ? " Windows demandera les droits administrateur." : ""));
            else if (_needsAdmin)
                SetScope(true, IconShield, "Ce dossier est protégé : Windows demandera les droits administrateur au moment d'installer. "
                                         + "Kadr sera installé pour tous les utilisateurs du PC.");
            else if (machineWide)
                SetScope(false, IconUsers, "Kadr sera installé pour tous les utilisateurs du PC.");
            else
                SetScope(false, IconPerson, "Pour vous seul, sans droits administrateur.");
            ScopeBanner.Visibility = _dirValid ? Visibility.Visible : Visibility.Collapsed;

            if (_page == SetupPage.Location) NextButton.IsEnabled = _dirValid;
        }

        void SetScope(bool warn, string icon, string text)
        {
            ScopeBanner.Style = (Style)FindResource(warn ? "WarnBanner" : "InfoBanner");
            ScopeIcon.Data = Geometry.Parse(icon);
            ScopeText.Text = text;
        }

        void Browse()
        {
            string start = _dirValid ? _dir : Engine.DefaultDir;
            string picked;
            try
            {
                picked = Native.PickFolder(new WindowInteropHelper(this).Handle, start, "Choisir le dossier d'installation de Kadr");
            }
            catch (Exception ex)
            {
                Log.Write("Choix du dossier impossible : " + ex.Message);
                return;
            }
            if (picked == null) return;
            // Comme la plupart des installateurs : on crée un sous-dossier Kadr dans le dossier choisi.
            if (!string.Equals(Path.GetFileName(picked.TrimEnd('\\')), "Kadr", StringComparison.OrdinalIgnoreCase))
                picked = Path.Combine(picked, "Kadr");
            DirBox.Text = picked;
            _validateTimer.Stop();
            ValidateDir();
        }

        void SyncStartup()
        {
            bool forced = OptDefault.IsChecked == true;
            if (forced) OptStartup.IsChecked = true;
            OptStartup.IsEnabled = !forced;
            StartupDesc.Text = forced
                ? "Nécessaire pour qu'Impr. écran ouvre Kadr dès l'ouverture de session."
                : "Kadr attend discrètement dans la zone de notification.";
        }

        // =====================================================================
        // Installation et désinstallation
        // =====================================================================

        async Task RunInstall()
        {
            var o = new InstallOptions
            {
                Dir = _dir,
                MakeDefault = OptDefault.IsChecked == true,
                StartWithWindows = OptStartup.IsChecked == true,
                DesktopShortcut = OptDesktop.IsChecked == true
            };
            ProgressTitle.Text = _existing != null ? "Mise à jour de Kadr…" : "Installation de Kadr…";
            ProgressLead.Text = "Quelques secondes suffisent.";
            SetProgress(new ProgressInfo(0, "Préparation…"));
            ShowPage(SetupPage.Progress);
            _busy = true;
            try
            {
                var result = await Task.Run(() => Engine.Install(o, _target, _payload, Report, App.ExePath, ChildMode.Auto));
                _installedDir = o.Dir;
                FillInstallDone(o, result);
                ShowPage(SetupPage.Done);
            }
            catch (Exception ex)
            {
                Log.Write("Installation en échec : " + ex);
                ShowError("L'installation n'a pas abouti", ex);
            }
            finally { _busy = false; }
        }

        async Task RunUninstall()
        {
            bool removeData = OptRemoveData.IsChecked == true;
            ProgressTitle.Text = "Désinstallation de Kadr…";
            ProgressLead.Text = "Quelques secondes suffisent.";
            SetProgress(new ProgressInfo(0, "Préparation…"));
            ShowPage(SetupPage.Progress);
            _busy = true;
            try
            {
                var result = await Task.Run(() => Engine.Uninstall(_uninstallDir, _uninstallAllUsers, removeData, _target, Report, App.ExePath, ChildMode.Auto));
                DoneTitle.Text = "Kadr est désinstallé";
                DoneLead.Text = "Vos captures restent dans le dossier Images\\Kadr.";
                Keycaps.Visibility = Visibility.Collapsed;
                OptLaunch.Visibility = Visibility.Collapsed;
                var notes = new List<string>();
                if (result.PrintScreenRestored) notes.Add("Impr. écran ouvre de nouveau l'Outil Capture de Windows, comme avant l'installation.");
                notes.Add(removeData ? "Vos réglages ont été supprimés." : "Vos réglages sont gardés, au cas où vous réinstalleriez Kadr.");
                SetDoneNote(false, IconInfo, string.Join("\n", notes));
                ShowPage(SetupPage.Done);
            }
            catch (Exception ex)
            {
                Log.Write("Désinstallation en échec : " + ex);
                ShowError("La désinstallation n'a pas abouti", ex);
            }
            finally { _busy = false; }
        }

        void Report(ProgressInfo info) => Dispatcher.BeginInvoke(new Action(() => SetProgress(info)));

        void SetProgress(ProgressInfo info)
        {
            if (info.Fraction < 0)
            {
                Bar.IsIndeterminate = true;
                ProgressPercent.Text = "";
            }
            else
            {
                Bar.IsIndeterminate = false;
                Bar.Value = Math.Min(100, info.Fraction * 100);
                ProgressPercent.Text = (int)Math.Round(Math.Min(1, info.Fraction) * 100) + " %";
            }
            ProgressText.Text = info.Text ?? "";
        }

        void FillInstallDone(InstallOptions o, InstallResult result)
        {
            DoneTitle.Text = _existing != null ? "Kadr est à jour" : "Kadr est installé";
            DoneLead.Text = "Kadr vous attend dans la zone de notification, à côté de l'horloge.";
            var notes = new List<string>();
            if (result.PrintScreenChanged)
                notes.Add("Impr. écran n'ouvre plus l'Outil Capture de Windows. Si elle l'ouvre encore, fermez puis rouvrez votre session Windows.");
            if (_conflict != null)
                notes.Add($"{_conflict} garde encore Impr. écran. En attendant, Ctrl+Alt+K lance une capture avec Kadr.");
            if (notes.Count > 0) SetDoneNote(_conflict != null, _conflict != null ? IconWarning : IconInfo, string.Join("\n", notes));
            else DoneNote.Visibility = Visibility.Collapsed;
        }

        void SetDoneNote(bool warn, string icon, string text)
        {
            DoneNote.Style = (Style)FindResource(warn ? "WarnBanner" : "InfoBanner");
            DoneNoteIcon.Data = Geometry.Parse(icon);
            DoneNoteText.Text = text;
            DoneNote.Visibility = Visibility.Visible;
        }

        void ShowError(string title, Exception ex)
        {
            ErrorTitle.Text = title;
            ErrorText.Text = ex is SetupException ? ex.Message : "Erreur inattendue : " + ex.Message;
            LogPathBox.Text = Log.FilePath;
            ShowPage(SetupPage.Error);
        }

        void TryLaunch()
        {
            try { Engine.LaunchKadr(_installedDir); }
            catch (Exception ex)
            {
                Log.Write("Lancement de Kadr impossible : " + ex);
                MessageBox.Show(this, "Kadr est installé mais n'a pas pu démarrer : " + ex.Message, "Kadr", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void StyleFrame()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1, round = 2, border = 0x0040342E; // COLORREF de #2E3440
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref border, 4);
        }

        // =====================================================================
        // Aperçus pour l'autotest (rendu hors écran)
        // =====================================================================

        internal FrameworkElement PreviewRoot => Root;

        internal void PreviewProgress(double fraction, string text)
        {
            ProgressTitle.Text = "Installation de Kadr…";
            SetProgress(new ProgressInfo(fraction, text));
            ShowPage(SetupPage.Progress);
        }

        internal void PreviewDone(bool printScreenChanged)
        {
            FillInstallDone(new InstallOptions(), new InstallResult { PrintScreenChanged = printScreenChanged });
            ShowPage(SetupPage.Done);
        }
    }
}
