using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ShapePath = System.Windows.Shapes.Path;
using IOPath = System.IO.Path;

namespace KadrSetup
{
    public enum SetupMode { Install, Uninstall }
    public enum SetupPage { Welcome, Location, Options, Apps, Progress, Done, Error, Uninstall }

    /// <summary>
    /// Assistant « style Mac » (comme le Programme d'installation de macOS) : étapes à gauche, page dans un panneau,
    /// boutons Revenir / Continuer. Si Kadr est déjà installé, il est mis à jour au même endroit (jamais une seconde installation).
    /// </summary>
    public partial class MainWindow : Window
    {
        // Icônes (carré de 20)
        const string IconPerson = "M6.5,6.5 A3.5,3.5 0 1 0 13.5,6.5 A3.5,3.5 0 1 0 6.5,6.5 Z M3.5,17 C4.2,13.6 6.8,12 10,12 C13.2,12 15.8,13.6 16.5,17";
        const string IconShield = "M10,2.5 L16,4.8 V9.6 C16,13.2 13.4,15.9 10,17.4 C6.6,15.9 4,13.2 4,9.6 V4.8 Z";
        const string IconInfo = "M3,10 A7,7 0 1 0 17,10 A7,7 0 1 0 3,10 Z M10,9 V14 M10,6.3 V6.4";
        const string IconWarning = "M10,3 L17.5,16.5 H2.5 Z M10,8 V11.8 M10,14 V14.1";
        const string IconUsers = "M4.5,7 A3,3 0 1 0 10.5,7 A3,3 0 1 0 4.5,7 Z M2,16.5 C2.6,13.6 4.6,12.2 7.5,12.2 C10.4,12.2 12.4,13.6 13,16.5 M12.6,4.2 A2.8,2.8 0 1 1 13.4,9.7 M14.8,12.4 C16.5,12.9 17.6,14.3 18,16.5";

        readonly SetupMode _mode;
        readonly Target _target;
        readonly Payload _payload;
        readonly ExistingInstall _existing;
        readonly string _uninstallDir;
        readonly bool _uninstallAllUsers;
        readonly string _conflict;
        readonly List<Competitor> _competitors = new List<Competitor>();
        readonly HashSet<Competitor> _toRemove = new HashSet<Competitor>();
        readonly List<string> _runningCopies = new List<string>();
        readonly DispatcherTimer _validateTimer;
        readonly int _versionOrder; // < 0 : version installée plus ancienne

        List<SetupPage> _flow = new List<SetupPage>();
        SetupPage _page;
        bool _busy, _dirValid, _needsAdmin, _customized, _needsRuntime;
        string _dir, _installedDir, _themeMode = "auto", _accent = "kadr";

        public MainWindow(SetupMode mode, Target target, Payload payload, string uninstallDir = null, bool uninstallAllUsers = false)
        {
            InitializeComponent();
            _mode = mode;
            _target = target;
            _payload = payload;
            _uninstallDir = uninstallDir;
            _uninstallAllUsers = uninstallAllUsers;
            VersionText.Text = "Version " + Engine.Version;
            if (!SetupTheme.BackdropSupported) Root.SetResourceReference(Panel.BackgroundProperty, "KadrWindowSolid");

            _validateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _validateTimer.Tick += (s, e) => { _validateTimer.Stop(); ValidateDir(); };

            MinButton.Click += (s, e) => WindowState = WindowState.Minimized;
            CloseButton.Click += (s, e) => Close();
            CancelButton.Click += (s, e) => Close();
            BackButton.Click += (s, e) => GoBack();
            NextButton.Click += async (s, e) => await GoNext();
            CustomizeButton.Click += (s, e) => Customize();
            BrowseButton.Click += (s, e) => Browse();
            OptDefault.Checked += (s, e) => SyncStartup();
            OptDefault.Unchecked += (s, e) => SyncStartup();
            ThemeAuto.Checked += (s, e) => SetTheme("auto");
            ThemeLight.Checked += (s, e) => SetTheme("light");
            ThemeDark.Checked += (s, e) => SetTheme("dark");
            Closing += (s, e) => { if (_busy) e.Cancel = true; };
            SourceInitialized += (s, e) => SetupTheme.StyleWindow(this);
            SetupTheme.Changed += () => { if (IsLoaded) SetupTheme.StyleWindow(this); RenderSteps(); };

            if (mode == SetupMode.Install)
            {
                Title = "Installer Kadr";
                _existing = Engine.FindExisting(target);
                var choices = Engine.ReadChoices(target, _existing);
                OptDefault.IsChecked = choices.MakeDefault;
                OptStartup.IsChecked = choices.StartWithWindows;
                OptDesktop.IsChecked = choices.DesktopShortcut;
                _themeMode = choices.ThemeMode == "light" || choices.ThemeMode == "dark" ? choices.ThemeMode : "auto";
                _accent = string.IsNullOrEmpty(choices.Accent) ? "kadr" : choices.Accent;
                SetupTheme.Apply(_themeMode, _accent);
                (_themeMode == "light" ? ThemeLight : _themeMode == "dark" ? ThemeDark : ThemeAuto).IsChecked = true;
                BuildSwatches();
                SyncStartup();

                _needsRuntime = !Runtime.IsInstalled;
                _conflict = Engine.FindConflictingApp();
                if (_conflict != null)
                {
                    ConflictText.Text = $"{_conflict} est ouvert en ce moment : avec ce réglage, Kadr passe devant lui pour Impr. écran.";
                    ConflictText.Visibility = Visibility.Visible;
                }
                _competitors.AddRange(Engine.FindCompetitors(target));
                BuildAppsList();
                if (_existing == null && target.IsReal) _runningCopies.AddRange(Engine.FindRunningKadr());

                SpaceNeeded.Text = Engine.FormatSize(payload.UncompressedSize);
                DirBox.Text = _existing?.Dir ?? Engine.DefaultDir;
                if (_existing != null)
                {
                    _versionOrder = Engine.CompareVersions(_existing.Version, Engine.Version);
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
                FillWelcome();
                BuildFlow();
                ShowPage(SetupPage.Welcome);
            }
            else
            {
                Title = "Désinstaller Kadr";
                SetupTheme.Apply("auto", "kadr");
                string version = Engine.FindExisting(target)?.Version ?? Engine.Version;
                UninstallLead.Text = $"Kadr {version} sera retiré de {uninstallDir}.";
                _flow = new List<SetupPage> { SetupPage.Uninstall, SetupPage.Progress, SetupPage.Done };
                ShowPage(SetupPage.Uninstall);
            }
            WindowTitle.Text = Title;
        }

        // =====================================================================
        // Introduction : installation, mise à jour ou réinstallation
        // =====================================================================

        void FillWelcome()
        {
            if (_needsRuntime)
            {
                RuntimeText.Text = $"Kadr s'appuie sur {Runtime.Name}, le composant de Microsoft pour les applis Windows modernes, "
                                 + "absent de ce PC. L'installateur le télécharge chez Microsoft (environ 60 Mo, une seule fois), "
                                 + "vérifie sa signature puis l'installe : Windows demandera les droits administrateur.";
                RuntimeBanner.Visibility = Visibility.Visible;
            }
            if (_existing == null)
            {
                WelcomeTitle.Text = "Bienvenue dans l'installation de Kadr";
                WelcomeLead.Text = _needsRuntime ? "Capture d'écran style Lightshot, en mieux." : "Capture d'écran style Lightshot, en mieux. Quelques secondes suffisent, rien n'est téléchargé.";
                if (_runningCopies.Count > 0)
                {
                    UpgradeBanner.Style = (Style)FindResource("WarnBanner");
                    UpgradeVersions.Text = "Copie ouverte";
                    UpgradeText.Text = $"Kadr est ouvert depuis {_runningCopies[0]}, sans être installé. Cette copie sera fermée pendant l'installation ; ensuite, seul le Kadr installé se lancera.";
                    UpgradeBanner.Visibility = Visibility.Visible;
                }
                return;
            }
            UpgradeBanner.Visibility = Visibility.Visible;
            if (_versionOrder < 0)
            {
                WelcomeTitle.Text = "Mettre à jour Kadr";
                WelcomeLead.Text = "Kadr est déjà installé sur ce PC : il est mis à jour au même endroit, sans seconde installation.";
                UpgradeVersions.Text = $"{_existing.Version} → {Engine.Version}";
                UpgradeText.Text = $"Dans {_existing.Dir}. Vos réglages, raccourcis, recettes et captures sont gardés.";
            }
            else if (_versionOrder == 0)
            {
                WelcomeTitle.Text = "Kadr est déjà installé";
                WelcomeLead.Text = "Continuer le réinstalle au même endroit, par exemple pour réparer des fichiers.";
                UpgradeVersions.Text = Engine.Version;
                UpgradeText.Text = $"Dans {_existing.Dir}. Vos réglages, raccourcis, recettes et captures sont gardés.";
            }
            else
            {
                WelcomeTitle.Text = "Une version plus récente est installée";
                WelcomeLead.Text = $"Kadr {_existing.Version} est déjà sur ce PC. Continuer le remplace par la version {Engine.Version}.";
                UpgradeBanner.Style = (Style)FindResource("WarnBanner");
                UpgradeVersions.Text = $"{_existing.Version} → {Engine.Version}";
                UpgradeText.Text = $"Dans {_existing.Dir}. Vos réglages et vos captures sont gardés.";
            }
        }

        /// <summary>Étapes : complètes pour une première installation, express pour une mise à jour.</summary>
        void BuildFlow()
        {
            _flow = new List<SetupPage> { SetupPage.Welcome };
            if (_existing == null) { _flow.Add(SetupPage.Location); _flow.Add(SetupPage.Options); }
            else if (_customized) _flow.Add(SetupPage.Options);
            if (_competitors.Count > 0) _flow.Add(SetupPage.Apps);
            _flow.Add(SetupPage.Progress);
            _flow.Add(SetupPage.Done);
        }

        void Customize()
        {
            _customized = true;
            BuildFlow();
            ShowPage(SetupPage.Options);
        }

        string InstallLabel => _existing == null ? "Installer" : _versionOrder < 0 ? "Mettre à jour" : _versionOrder == 0 ? "Réinstaller" : "Remplacer";

        // =====================================================================
        // Navigation
        // =====================================================================

        SetupPage? NextOf(SetupPage p)
        {
            int i = _flow.IndexOf(p);
            return i >= 0 && i + 1 < _flow.Count ? _flow[i + 1] : (SetupPage?)null;
        }

        public void ShowPage(SetupPage page)
        {
            _page = page;
            foreach (UIElement child in Pages.Children) child.Visibility = Visibility.Collapsed;
            PageElement(page).Visibility = Visibility.Visible;

            CancelButton.Visibility = BackButton.Visibility = NextButton.Visibility = Visibility.Visible;
            CustomizeButton.Visibility = Visibility.Collapsed;
            CancelButton.Content = "Annuler";
            NextButton.IsEnabled = true;
            NextButton.Style = (Style)FindResource("MacPrimaryButton");
            BackButton.Visibility = _flow.IndexOf(page) > 0 && page != SetupPage.Progress && page != SetupPage.Done ? Visibility.Visible : Visibility.Collapsed;
            bool beforeInstall = NextOf(page) == SetupPage.Progress && _mode == SetupMode.Install;
            NextButton.Content = beforeInstall ? InstallButtonContent() : (object)"Continuer";
            switch (page)
            {
                case SetupPage.Welcome:
                    if (_existing != null && !_customized) CustomizeButton.Visibility = Visibility.Visible;
                    break;
                case SetupPage.Location:
                    NextButton.IsEnabled = _dirValid;
                    break;
                case SetupPage.Progress:
                    CancelButton.Visibility = BackButton.Visibility = NextButton.Visibility = Visibility.Collapsed;
                    break;
                case SetupPage.Done:
                    CancelButton.Visibility = Visibility.Collapsed;
                    NextButton.Content = "Fermer";
                    break;
                case SetupPage.Error:
                    CancelButton.Visibility = Visibility.Collapsed;
                    BackButton.Visibility = _mode == SetupMode.Install ? Visibility.Visible : Visibility.Collapsed;
                    NextButton.Content = "Fermer";
                    NextButton.Style = (Style)FindResource("MacButton");
                    break;
                case SetupPage.Uninstall:
                    NextButton.Content = "Désinstaller";
                    NextButton.Style = (Style)FindResource("MacDangerButton");
                    break;
            }
            CloseButton.IsEnabled = MinButton.IsEnabled = page != SetupPage.Progress;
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
                case SetupPage.Apps: return PageApps;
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
                case SetupPage.Done:
                    if (_mode == SetupMode.Install && OptLaunch.IsChecked == true) TryLaunch();
                    Close();
                    return;
                case SetupPage.Error:
                    Close();
                    return;
                case SetupPage.Uninstall:
                    await RunUninstall();
                    return;
                case SetupPage.Location:
                    _validateTimer.Stop();
                    ValidateDir();
                    if (!_dirValid) return;
                    break;
            }
            var next = NextOf(_page);
            if (next == SetupPage.Progress) await RunInstall();
            else if (next != null) ShowPage(next.Value);
        }

        void GoBack()
        {
            if (_page == SetupPage.Error) { ShowPage(_existing == null ? SetupPage.Location : SetupPage.Welcome); ValidateDir(); return; }
            int i = _flow.IndexOf(_page);
            if (i > 0) ShowPage(_flow[i - 1]);
        }

        object InstallButtonContent()
        {
            string label = InstallLabel;
            if (!_needsAdmin) return label;
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var shield = new ShapePath { Style = (Style)FindResource("Icon"), Data = Geometry.Parse(IconShield), Margin = new Thickness(-4, 0, 6, 0) };
            shield.SetResourceReference(Shape.StrokeProperty, "KadrOnAccent");
            panel.Children.Add(shield);
            panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }

        static string StepName(SetupPage p, SetupMode mode)
        {
            switch (p)
            {
                case SetupPage.Welcome: return "Introduction";
                case SetupPage.Location: return "Destination";
                case SetupPage.Options: return "Réglages";
                case SetupPage.Apps: return "Autres applis";
                case SetupPage.Progress: return mode == SetupMode.Install ? "Installation" : "Désinstallation";
                case SetupPage.Done: return "Résumé";
                default: return "Confirmation";
            }
        }

        /// <summary>Liste des étapes, comme le Programme d'installation de macOS : une pastille par étape.</summary>
        void RenderSteps()
        {
            Steps.Children.Clear();
            var current = _page == SetupPage.Error ? SetupPage.Progress : _page;
            int ci = _flow.IndexOf(current);
            for (int i = 0; i < _flow.Count; i++)
            {
                bool active = i == ci, done = i < ci;
                var dot = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
                dot.SetResourceReference(Shape.FillProperty, active ? (_page == SetupPage.Error ? "KadrDanger" : "KadrAccent") : done ? "KadrMuted" : "KadrSwitchOff");
                var t = new TextBlock { Text = StepName(_flow[i], _mode), FontSize = 13, FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
                t.SetResourceReference(TextBlock.ForegroundProperty, active ? "KadrText" : done ? "KadrMuted" : "KadrFaint");
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 13) };
                row.Children.Add(dot);
                row.Children.Add(t);
                Steps.Children.Add(row);
            }
        }

        // =====================================================================
        // Réglages : apparence et accent (l'assistant change de couleur aussitôt)
        // =====================================================================

        void SetTheme(string mode)
        {
            _themeMode = mode;
            SetupTheme.Apply(_themeMode, _accent);
        }

        void BuildSwatches()
        {
            AccentSwatches.Children.Clear();
            var all = new List<(string Value, string Name, Brush Fill)>
            {
                ("windows", "Comme Windows", new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(0xF2, 0x48, 0x4B), 0), new GradientStop(Color.FromRgb(0xF5, 0xBD, 0x02), 0.35),
                    new GradientStop(Color.FromRgb(0x30, 0xB4, 0x55), 0.65), new GradientStop(SetupTheme.WindowsAccent() ?? SetupTheme.KadrBlue, 1)
                }, 45))
            };
            all.AddRange(SetupTheme.Accents.Select(a => (a.Value, a.Name, (Brush)new SolidColorBrush(a.Color))));
            foreach (var (value, name, fill) in all)
            {
                bool selected = string.Equals(_accent, value, StringComparison.OrdinalIgnoreCase);
                var g = new Grid { Width = 24, Height = 24, Margin = new Thickness(2, 0, 0, 0), Cursor = Cursors.Hand, ToolTip = name, Background = Brushes.Transparent };
                if (selected)
                {
                    var ring = new Ellipse { Width = 23, Height = 23, StrokeThickness = 2 };
                    ring.SetResourceReference(Shape.StrokeProperty, "KadrMuted");
                    g.Children.Add(ring);
                }
                g.Children.Add(new Ellipse { Width = 16, Height = 16, Fill = fill, Stroke = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), StrokeThickness = 1 });
                if (selected) g.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = Brushes.White });
                string v = value;
                g.MouseLeftButtonUp += (s, e) => { _accent = v; SetupTheme.Apply(_themeMode, _accent); BuildSwatches(); };
                AccentSwatches.Children.Add(g);
                if (selected) AccentName.Text = name;
            }
            if (!all.Any(a => string.Equals(a.Value, _accent, StringComparison.OrdinalIgnoreCase))) AccentName.Text = "Personnalisée (" + _accent + ")";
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
        // Autres applis de capture
        // =====================================================================

        void BuildAppsList()
        {
            AppsList.Children.Clear();
            for (int i = 0; i < _competitors.Count; i++)
            {
                var c = _competitors[i];
                if (i > 0) AppsList.Children.Add(new Border { Style = (Style)FindResource("RowSep") });
                var sw = new CheckBox { Style = (Style)FindResource("MacSwitch"), ToolTip = "Désinstaller " + c.Name, IsChecked = _toRemove.Contains(c) };
                sw.Checked += (s, e) => _toRemove.Add(c);
                sw.Unchecked += (s, e) => _toRemove.Remove(c);
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                var label = new TextBlock { Text = "Désinstaller", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                label.SetResourceReference(TextBlock.ForegroundProperty, "KadrMuted");
                right.Children.Add(label);
                right.Children.Add(sw);
                DockPanel.SetDock(right, Dock.Right);

                var icon = AppIcon(c);
                icon.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(icon, Dock.Left);
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(new TextBlock { Text = c.DisplayName + (string.IsNullOrEmpty(c.Version) || c.DisplayName.Contains(c.Version) ? "" : " " + c.Version), Style = (Style)FindResource("ItemTitle") });
                string detail = string.IsNullOrEmpty(c.Publisher) ? "" : c.Publisher;
                bool running = Process.GetProcessesByName(c.Name.Replace(" ", "")).Length > 0;
                if (running) detail += (detail.Length > 0 ? " · " : "") + "ouvert en ce moment";
                if (c.Machine) detail += (detail.Length > 0 ? " · " : "") + "pour tous les utilisateurs";
                if (detail.Length > 0) texts.Children.Add(new TextBlock { Text = detail, Style = (Style)FindResource("ItemDesc") });

                var row = new DockPanel { Margin = new Thickness(14, 10, 12, 10) };
                row.Children.Add(right);
                row.Children.Add(icon);
                row.Children.Add(texts);
                AppsList.Children.Add(row);
            }
        }

        static FrameworkElement AppIcon(Competitor c)
        {
            try
            {
                string path = (c.DisplayIcon ?? "").Split(',')[0].Trim().Trim('"');
                if (File.Exists(path))
                {
                    using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(path))
                    {
                        var src = Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                        src.Freeze();
                        return new Image { Source = src, Width = 28, Height = 28 };
                    }
                }
            }
            catch { }
            var tile = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7) };
            tile.SetResourceReference(Border.BackgroundProperty, "KadrSwitchOff");
            var letter = new TextBlock { Text = c.Name.Substring(0, 1), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            tile.Child = letter;
            return tile;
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
                string root = IOPath.GetPathRoot(full ?? DirBox.Text.Trim());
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
                SetScope(false, IconInfo, "Kadr est déjà installé ici : ce dossier sera mis à jour." + (_needsAdmin ? " Windows demandera les droits administrateur." : ""));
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
            if (!string.Equals(IOPath.GetFileName(picked.TrimEnd('\\')), "Kadr", StringComparison.OrdinalIgnoreCase))
                picked = IOPath.Combine(picked, "Kadr");
            DirBox.Text = picked;
            _validateTimer.Stop();
            ValidateDir();
        }

        // =====================================================================
        // Installation et désinstallation
        // =====================================================================

        async Task RunInstall()
        {
            ValidateDir();
            if (!_dirValid)
            {
                ShowError("L'installation n'a pas abouti", new SetupException(DirError.Text));
                return;
            }
            var o = new InstallOptions
            {
                Dir = _dir,
                MakeDefault = OptDefault.IsChecked == true,
                StartWithWindows = OptStartup.IsChecked == true,
                DesktopShortcut = OptDesktop.IsChecked == true,
                ThemeMode = _themeMode,
                Accent = _accent,
                // Mise à jour express : Kadr garde son apparence et ses réglages actuels.
                WriteChoices = _existing == null || _customized
            };
            var remove = _competitors.Where(_toRemove.Contains).ToList();
            ProgressTitle.Text = _existing == null ? "Installation de Kadr…" : _versionOrder < 0 ? "Mise à jour de Kadr…" : "Réinstallation de Kadr…";
            ProgressLead.Text = "Quelques secondes suffisent.";
            SetProgress(new ProgressInfo(0, "Préparation…"));
            ShowPage(SetupPage.Progress);
            _busy = true;
            try
            {
                if (_needsRuntime && _target.IsReal && !Runtime.IsInstalled) await InstallRuntime();
                ProgressTitle.Text = _existing == null ? "Installation de Kadr…" : _versionOrder < 0 ? "Mise à jour de Kadr…" : "Réinstallation de Kadr…";
                ProgressLead.Text = "Quelques secondes suffisent.";
                var result = await Task.Run(() => Engine.Install(o, _target, _payload, Report, App.ExePath, ChildMode.Auto));
                _installedDir = o.Dir;
                var removed = new List<(Competitor App, bool Ok)>();
                foreach (var c in remove)
                {
                    ProgressTitle.Text = $"Désinstallation de {c.Name}…";
                    ProgressLead.Text = "Suivez la fenêtre de son programme de désinstallation.";
                    SetProgress(new ProgressInfo(-1, c.DisplayName));
                    removed.Add((c, await Task.Run(() => Engine.UninstallCompetitor(c))));
                }
                FillInstallDone(o, result, removed);
                ShowPage(SetupPage.Done);
            }
            catch (Exception ex)
            {
                Log.Write("Installation en échec : " + ex);
                ShowError("L'installation n'a pas abouti", ex);
            }
            finally { _busy = false; }
        }

        /// <summary>Télécharge .NET 10 chez Microsoft, vérifie la signature, l'installe (droits administrateur).</summary>
        async Task InstallRuntime()
        {
            ProgressTitle.Text = "Téléchargement de .NET 10…";
            ProgressLead.Text = "Le composant de Microsoft dont Kadr a besoin, environ 60 Mo.";
            SetProgress(new ProgressInfo(0, "Connexion à Microsoft…"));
            string installer;
            try
            {
                installer = await Task.Run(() => Runtime.Download((done, total) =>
                    Report(new ProgressInfo((double)done / total, $"{Engine.FormatSize(done)} sur {Engine.FormatSize(total)}")), System.Threading.CancellationToken.None));
            }
            catch (Exception ex)
            {
                Log.Write("Téléchargement du runtime : " + ex);
                throw new SetupException($"Téléchargement de {Runtime.Name} impossible ({ex.Message}). Vérifiez la connexion à Internet et relancez l'installation, "
                                       + "ou installez-le depuis dotnet.microsoft.com puis relancez l'installation de Kadr.");
            }
            if (!Runtime.IsSignedByMicrosoft(installer))
            {
                Engine.TryDelete(installer);
                throw new SetupException("Le fichier téléchargé ne porte pas la signature de Microsoft : il n'a pas été lancé. Relancez l'installation plus tard.");
            }
            ProgressTitle.Text = "Installation de .NET 10…";
            ProgressLead.Text = "Acceptez la demande de Windows : l'installation de Microsoft se fait ensuite toute seule.";
            SetProgress(new ProgressInfo(-1, Runtime.Name));
            int code;
            try { code = await Task.Run(() => Runtime.Install(installer, quiet: true)); }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new SetupException($"{Runtime.Name} n'a pas été installé : la demande de droits administrateur a été refusée. Kadr en a besoin pour fonctionner.");
            }
            finally { Engine.TryDelete(installer); }
            if (!Runtime.Succeeded(code) || !Runtime.IsInstalled)
                throw new SetupException($"L'installation de {Runtime.Name} n'a pas abouti (code {code}).");
            _needsRuntime = false;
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
                DoneLead.Text = "Vos captures restent dans Images\\Kadr, vos vidéos dans Vidéos\\Kadr.";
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

        void FillInstallDone(InstallOptions o, InstallResult result, List<(Competitor App, bool Ok)> removed)
        {
            DoneTitle.Text = _existing == null ? "L'installation a réussi" : _versionOrder < 0 ? "Kadr est à jour" : "Kadr est réinstallé";
            DoneLead.Text = _existing != null && _versionOrder < 0
                ? $"Kadr est passé de la version {_existing.Version} à la {Engine.Version}, au même endroit. Vos réglages sont gardés."
                : "Kadr vous attend dans la zone de notification, à côté de l'horloge.";
            var notes = new List<string>();
            bool warn = false;
            if (o.MakeDefault)
                notes.Add(_conflict != null ? $"Impr. écran et Win+Maj+S ouvrent Kadr, même avec {_conflict} ouvert." : "Impr. écran et Win+Maj+S ouvrent Kadr : l'Outil Capture de Windows ne s'ouvre plus avec ces touches.");
            else if (_conflict != null)
            {
                notes.Add($"{_conflict} garde Impr. écran. En attendant, Ctrl+Alt+K lance une capture avec Kadr.");
                warn = true;
            }
            if (result.PrintScreenChanged)
                notes.Add("L'Outil Capture de Windows n'ouvre plus avec Impr. écran. S'il s'ouvre encore, fermez puis rouvrez votre session.");
            foreach (var (app, ok) in removed)
            {
                notes.Add(ok ? $"{app.Name} a été désinstallé." : $"{app.Name} est toujours installé (désinstallation annulée ou pas terminée).");
                if (!ok) warn = true;
            }
            if (notes.Count > 0) SetDoneNote(warn, warn ? IconWarning : IconInfo, string.Join("\n", notes));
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

        // =====================================================================
        // Aperçus pour l'autotest (rendu hors écran)
        // =====================================================================

        internal FrameworkElement PreviewRoot
        {
            get
            {
                Root.SetResourceReference(Panel.BackgroundProperty, "KadrWindowSolid"); // Mica n'existe pas hors écran
                return Root;
            }
        }

        internal bool HasAppsStep => _flow.Contains(SetupPage.Apps);
        internal IReadOnlyList<SetupPage> Flow => _flow;
        internal void PreviewCustomize() => Customize();
        internal void PreviewSelectApp(int index) { if (index < _competitors.Count) _toRemove.Add(_competitors[index]); BuildAppsList(); }
        internal void PreviewAccent(string accent, string theme) { _accent = accent; _themeMode = theme; SetupTheme.Apply(theme, accent); BuildSwatches(); }

        internal void PreviewProgress(double fraction, string text)
        {
            ProgressTitle.Text = "Installation de Kadr…";
            SetProgress(new ProgressInfo(fraction, text));
            ShowPage(SetupPage.Progress);
        }

        internal void PreviewRuntimeDownload(double fraction)
        {
            ProgressTitle.Text = "Téléchargement de .NET 10…";
            ProgressLead.Text = "Le composant de Microsoft dont Kadr a besoin, environ 60 Mo.";
            SetProgress(new ProgressInfo(fraction, $"{Engine.FormatSize((long)(Runtime.ApproxSize * fraction))} sur {Engine.FormatSize(Runtime.ApproxSize)}"));
            ShowPage(SetupPage.Progress);
        }

        internal void PreviewDone(bool printScreenChanged)
        {
            FillInstallDone(new InstallOptions { MakeDefault = true }, new InstallResult { PrintScreenChanged = printScreenChanged },
                            _competitors.Take(1).Select(c => (c, true)).ToList());
            ShowPage(SetupPage.Done);
        }
    }
}
