using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;
using ShapePath = System.Windows.Shapes.Path;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Kadr settings, in the style of the macOS Settings: sidebar with colored icons, rounded groups,
    /// toggles. Each change applies right away (no "OK" button).
    /// </summary>
    public sealed class SettingsWindow : MacWindow
    {
        public static readonly (string Id, string Label, string Icon, Color Color)[] Sections =
        {
            ("general", "Général", Icons.Gear, Color.FromRgb(0x8E, 0x8E, 0x93)),
            ("apparence", "Apparence", Icons.Appearance, Color.FromRgb(0x5E, 0x5C, 0xE6)),
            ("raccourcis", "Raccourcis", Icons.Keyboard, Color.FromRgb(0x63, 0x63, 0x66)),
            ("capture", "Capture et vidéo", Icons.Video, Color.FromRgb(0xFF, 0x45, 0x3A)),
            ("recettes", "Recettes", Icons.Wand, Color.FromRgb(0xFF, 0x9F, 0x0A)),
            ("confidentialite", "Confidentialité", Icons.EyeSlash, Color.FromRgb(0x0A, 0x84, 0xFF)),
            ("apropos", "À propos", Icons.Info, Color.FromRgb(0x8E, 0x8E, 0x93)),
        };

        readonly App _app;
        readonly AppSettings _s;
        readonly StackPanel _nav = new StackPanel { Margin = new Thickness(10, 52, 10, 10) };
        readonly TextBlock _title;
        readonly ScrollViewer _scroll;
        readonly StackPanel _page = new StackPanel { MaxWidth = 640, Margin = new Thickness(28, 6, 28, 30) };
        readonly DispatcherTimer _saveTimer;
        string _section = "general";
        Recipe _editing;

        public string Section => _section;

        public SettingsWindow(App app, string section = null)
        {
            _app = app;
            _s = app.Settings;
            Title = "Réglages de Kadr";
            Width = 900;
            Height = 640;
            MinWidth = 760;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); _s.Save(); };

            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var side = new Border { Child = _nav, BorderThickness = new Thickness(0, 0, 1, 0) };
            side.SetResourceReference(Border.BackgroundProperty, "KadrSidebar");
            side.SetResourceReference(Border.BorderBrushProperty, "KadrSeparator");
            root.Children.Add(side);

            var content = new Grid();
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(56) });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.SetResourceReference(Panel.BackgroundProperty, "KadrContent");
            _title = Ui.Title("Général", 17);
            _title.VerticalAlignment = VerticalAlignment.Center;
            _title.Margin = new Thickness(28, 4, 0, 0);
            content.Children.Add(_title);
            _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _page, Focusable = false };
            Grid.SetRow(_scroll, 1);
            content.Children.Add(_scroll);
            Grid.SetColumn(content, 1);
            root.Children.Add(content);
            Content = root;

            BuildNav();
            ShowSection(section ?? "general");
            Closed += (s, e) => { _app.SetHotkeyTest(null); if (_saveTimer.IsEnabled) { _saveTimer.Stop(); _s.Save(); } };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape && !(Keyboard.FocusedElement is HotkeyBox)) Close(); };
        }

        // ------------------------------------------------------------------ navigation

        void BuildNav()
        {
            _nav.Children.Clear();
            foreach (var (id, label, icon, color) in Sections)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(Ui.IconTile(icon, color, 22));
                var t = new TextBlock { Text = label, FontSize = 13, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(t);
                var b = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 1, 0, 1), Child = row, Cursor = Cursors.Hand, Tag = id };
                bool selected = id == _section;
                if (selected) { b.SetResourceReference(Border.BackgroundProperty, "KadrAccent"); t.SetResourceReference(TextBlock.ForegroundProperty, "KadrOnAccent"); }
                else { b.Background = Brushes.Transparent; t.SetResourceReference(TextBlock.ForegroundProperty, "KadrText"); }
                b.MouseEnter += (s, e) => { if (id != _section) b.SetResourceReference(Border.BackgroundProperty, "KadrHover"); };
                b.MouseLeave += (s, e) => { if (id != _section) b.Background = Brushes.Transparent; };
                b.MouseLeftButtonUp += (s, e) => ShowSection(id);
                _nav.Children.Add(b);
            }
        }

        public void ShowSection(string id)
        {
            if (!Sections.Any(x => x.Id == id)) id = "general";
            if (id != "raccourcis" && _hotkeyTest) { _hotkeyTest = false; _app.SetHotkeyTest(null); }
            _section = id;
            _editing = null;
            BuildNav();
            Rebuild();
            _scroll.ScrollToTop();
        }

        void Rebuild()
        {
            _title.Text = Sections.First(x => x.Id == _section).Label;
            _page.Children.Clear();
            switch (_section)
            {
                case "general": General(); break;
                case "apparence": Appearance(); break;
                case "raccourcis": Shortcuts(); break;
                case "capture": CaptureAndVideo(); break;
                case "recettes": if (_editing != null) RecipeEditor(_editing); else Recipes(); break;
                case "confidentialite": Privacy(); break;
                default: About(); break;
            }
        }

        void Changed(bool hotkeys = false, bool theme = false)
        {
            _saveTimer.Stop();
            _saveTimer.Start();
            _app.OnSettingsChanged(hotkeys, theme);
        }

        void Add(UIElement e) => _page.Children.Add(e);

        // ------------------------------------------------------------------ pages

        void General()
        {
            string conflict = HotkeyManager.FindConflictingApp();
            string forceStatus = conflict == null
                ? "Kadr est le seul à utiliser la touche, avec ou sans Ctrl, Maj, Alt ou Win : ni Windows ni ShareX, Lightshot… ne la reçoivent."
                : (_s.ForcePrintScreen ? $"{conflict} est ouvert : il ne reçoit plus la touche, Kadr est le seul à l'utiliser." : $"{conflict} est ouvert et garde sûrement Impr. écran.");
            Add(Ui.Group(
                Ui.Row("Ouvrir Kadr au démarrage de Windows", "Kadr attend discrètement dans la zone de notification.",
                       Ui.Switch(TrayIcon.IsStartupEnabled(), on => { TrayIcon.SetStartup(on); })),
                Ui.Row("Impr. écran est réservée à Kadr", forceStatus,
                       Ui.Switch(_s.ForcePrintScreen, on => { _s.ForcePrintScreen = on; Changed(hotkeys: true); Dispatcher.BeginInvoke(new Action(Rebuild)); })),
                Ui.Row("Win+Maj+S ouvre Kadr", "L'Outil Capture de Windows ne s'ouvre plus avec ce raccourci, tant que Kadr tourne.",
                       Ui.Switch(_s.ReplaceWinShiftS, on => { _s.ReplaceWinShiftS = on; Changed(hotkeys: true); }))));
            Add(Ui.Note("Exception imposée par Windows : quand une fenêtre lancée en administrateur est au premier plan, ces touches lui reviennent."));

            Add(Ui.Caption("Après la capture"));
            Add(Ui.Group(
                Ui.Row("Touche Entrée", "La recette lancée quand vous validez la zone.",
                       Ui.Combo(_s.Recipes.Select(r => (r.Id, r.Name)), _s.EnterRecipe, v => { _s.EnterRecipe = v; Changed(); })),
                Ui.Row("Garder l'historique des captures", "Avec le texte de chaque capture, pour la recherche.",
                       Ui.Switch(_s.KeepHistory, on => { _s.KeepHistory = on; Changed(); })),
                Ui.Row("Dossier des captures", Paths.HistoryDir, Ui.Button("Ouvrir", TrayIcon.OpenFolder))));

            FileNamesSection();
        }

        /// <summary>File names: a free template (elements in braces), ready-made templates and a preview.</summary>
        void FileNamesSection()
        {
            Add(Ui.Caption("Noms des fichiers"));
            var preview = Ui.Text("", 12, null, "KadrMuted", wrap: true);
            preview.Margin = new Thickness(14, 10, 14, 12);
            TextBox template = null;
            ComboBox presets = null;
            bool syncing = false;

            void Refresh()
            {
                var now = DateTime.Now;
                string Ext(MediaKind k) => k == MediaKind.Video ? ".mp4" : k == MediaKind.Gif ? ".gif" : ".png";
                var unknown = FileNames.Unknown(_s.FileNameTemplate);
                preview.Text = "Aperçu :  " + string.Join("     ", new[] { MediaKind.Photo, MediaKind.Video, MediaKind.Gif }.Select(k => FileNames.For(_s, k, now) + Ext(k)))
                             + (unknown.Length > 0 ? "\nNon reconnu, laissé tel quel : {" + string.Join("}, {", unknown) + "}" : "");
                if (presets != null)
                {
                    syncing = true;
                    string key = FileNames.Presets.Any(x => x.Template == _s.FileNameTemplate) ? _s.FileNameTemplate : "custom";
                    presets.SelectedItem = presets.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == key);
                    syncing = false;
                }
            }

            template = Ui.TextBox(_s.FileNameTemplate, v => { _s.FileNameTemplate = v; Changed(); Refresh(); }, 360);
            presets = Ui.Combo(FileNames.Presets.Select(x => (x.Template, x.Label)).Append(("custom", "Personnalisé")),
                               FileNames.Presets.Any(x => x.Template == _s.FileNameTemplate) ? _s.FileNameTemplate : "custom",
                               v => { if (!syncing && v != "custom") template.Text = v; }, 280);

            var chips = new WrapPanel { Margin = new Thickness(14, 10, 10, 4) };
            foreach (var (token, help) in FileNames.Tokens)
            {
                var b = Ui.Button(token, () =>
                {
                    int at = Math.Clamp(template.CaretIndex, 0, template.Text.Length);
                    template.Text = template.Text.Insert(at, token);
                    template.CaretIndex = at + token.Length;
                    template.Focus();
                });
                b.ToolTip = "Ajoute " + token + " (" + help + ")";
                b.Margin = new Thickness(0, 0, 6, 6);
                chips.Children.Add(b);
            }

            var words = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (value, tip, set) in new (string, string, Action<string>)[]
            {
                (_s.NamePhoto, "Pour une capture (photo)", v => _s.NamePhoto = v),
                (_s.NameVideo, "Pour une vidéo", v => _s.NameVideo = v),
                (_s.NameGif, "Pour un GIF", v => _s.NameGif = v),
            })
            {
                var tb = Ui.TextBox(value, v => { set(v); Changed(); Refresh(); }, 86);
                tb.ToolTip = tip;
                tb.Margin = new Thickness(6, 0, 0, 0);
                words.Children.Add(tb);
            }

            Add(Ui.Group(
                Ui.Row("Modèle tout prêt", null, presets),
                Ui.Row("Modèle", "Cliquez sur un élément ci-dessous pour l'ajouter là où se trouve le curseur.", template),
                chips,
                Ui.Row("Mot pour {type}", "Photo, vidéo, GIF. Vide : rien n'est ajouté.", words),
                preview));
            Add(Ui.Note("Si le nom existe déjà, Kadr ajoute (2), (3)… Ce que Windows refuse dans un nom (\\ / : * ? \" < > |) devient un tiret. "
                      + "Les vidéos et GIF prennent leur nom au début de l'enregistrement."));
            Refresh();
        }

        void Appearance()
        {
            int mode = _s.ThemeMode == "light" ? 1 : _s.ThemeMode == "dark" ? 2 : 0;
            Add(Ui.Group(
                Ui.Row("Apparence", "Auto suit le mode clair ou sombre de Windows.",
                       Ui.Segmented(new[] { "Auto", "Clair", "Sombre" }, mode, i => { _s.ThemeMode = i == 1 ? "light" : i == 2 ? "dark" : "auto"; Changed(theme: true); }))));

            Add(Ui.Caption("Couleur d'accent"));
            var swatches = new WrapPanel { Margin = new Thickness(14, 12, 14, 4) };
            swatches.Children.Add(Swatch("windows", null, "Comme Windows"));
            foreach (var (name, hex) in Theme.AccentChoices)
                swatches.Children.Add(Swatch(hex == "#3D7BFF" ? "kadr" : hex, hex, name));
            string current = _s.Accent;
            string label = current == "windows" ? "Comme Windows" : current == "kadr" ? "Bleu Kadr"
                         : Theme.AccentChoices.FirstOrDefault(a => a.Hex.Equals(current, StringComparison.OrdinalIgnoreCase)).Name ?? "Personnalisée";
            var chosen = Ui.Text(label, 12, null, "KadrMuted");
            chosen.Margin = new Thickness(14, 0, 14, 12);

            var hexBox = Ui.TextBox(current.StartsWith("#") ? current : Theme.Hex(Theme.AccentColor), null, 110);
            var apply = Ui.Button("Appliquer", () =>
            {
                if (Theme.TryParseHex(hexBox.Text, out var c)) { _s.Accent = Theme.Hex(c); Changed(theme: true); Rebuild(); }
                else hexBox.SetResourceReference(Control.BorderBrushProperty, "KadrDanger");
            });
            var custom = new StackPanel { Orientation = Orientation.Horizontal };
            custom.Children.Add(hexBox);
            apply.Margin = new Thickness(8, 0, 0, 0);
            custom.Children.Add(apply);
            var stack = new StackPanel();
            stack.Children.Add(swatches);
            stack.Children.Add(chosen);
            Add(Ui.Group(stack, Ui.Row("Couleur personnalisée", "Code hexadécimal, par exemple #FF2D55.", custom)));

            Add(Ui.Caption("Aperçu"));
            Add(Preview());
            Add(Ui.Note("Les barres d'outils de l'écran de capture sont en verre dépoli : elles laissent deviner l'image floutée en dessous."));
        }

        FrameworkElement Swatch(string value, string hex, string tip)
        {
            bool selected = _s.Accent.Equals(value, StringComparison.OrdinalIgnoreCase);
            var grid = new Grid { Width = 30, Height = 30, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand, ToolTip = tip, Background = Brushes.Transparent };
            if (selected)
            {
                var ring = new Ellipse { Width = 28, Height = 28, StrokeThickness = 2 };
                ring.SetResourceReference(Shape.StrokeProperty, "KadrMuted");
                grid.Children.Add(ring);
            }
            Brush fill;
            if (hex == null)
            {
                var wc = Theme.WindowsAccent() ?? Theme.KadrBlue;
                fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(0xF2, 0x48, 0x4B), 0), new GradientStop(Color.FromRgb(0xF5, 0xBD, 0x02), 0.35),
                    new GradientStop(Color.FromRgb(0x30, 0xB4, 0x55), 0.65), new GradientStop(wc, 1)
                }, 45);
            }
            else fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            var dot = new Ellipse { Width = 20, Height = 20, Fill = fill, Stroke = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), StrokeThickness = 1 };
            grid.Children.Add(dot);
            if (selected)
                grid.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Brushes.White });
            grid.MouseLeftButtonUp += (s, e) => { _s.Accent = value; Changed(theme: true); Rebuild(); };
            return grid;
        }

        /// <summary>Small scene: a selected area and the capture screen bars, in the chosen colors.</summary>
        FrameworkElement Preview()
        {
            const double W = 584, H = 210;
            var bg = PreviewBackdrop((int)W, (int)H);
            var canvas = new Canvas { Width = W, Height = H, ClipToBounds = true };
            canvas.Children.Add(new Image { Source = bg, Width = W, Height = H });
            var dim = new ShapePath
            {
                Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, W, H)), new RectangleGeometry(new Rect(70, 34, 300, 130))),
                Fill = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0))
            };
            canvas.Children.Add(dim);
            var sel = new Rectangle { Width = 300, Height = 130, Stroke = Theme.Accent, StrokeThickness = 1.5 };
            Canvas.SetLeft(sel, 70);
            Canvas.SetTop(sel, 34);
            canvas.Children.Add(sel);

            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var (icon, active) in new[] { (Icons.Pen, false), (Icons.Arrow, true), (Icons.Rectangle, false), (Icons.Text, false), (Icons.Pixelate, false) })
            {
                var b = new Button { Content = Icons.Make(icon, 16), Tag = active ? "active" : null };
                b.SetResourceReference(StyleProperty, "KadrIconButton");
                b.Width = b.Height = 30;
                tools.Children.Add(b);
            }
            var glass = new GlassPanel(bg, tools, 11, new Thickness(3));
            Canvas.SetLeft(glass, 388);
            Canvas.SetTop(glass, 34);
            canvas.Children.Add(glass);
            glass.SetBackdropOrigin(388, 34, new Size(5 * 32 + 8, 38), 1);

            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var copy = new Button { Content = "Copier", Tag = "primary", Height = 30 };
            copy.SetResourceReference(StyleProperty, "KadrActionButton");
            actions.Children.Add(copy);
            foreach (var icon in new[] { Icons.Save, Icons.Ocr, Icons.Scroll, Icons.Video })
            {
                var b = new Button { Content = Icons.Make(icon, 16) };
                b.SetResourceReference(StyleProperty, "KadrIconButton");
                b.Width = b.Height = 30;
                actions.Children.Add(b);
            }
            var glass2 = new GlassPanel(bg, actions, 11, new Thickness(3));
            Canvas.SetLeft(glass2, 150);
            Canvas.SetTop(glass2, 172);
            canvas.Children.Add(glass2);
            glass2.SetBackdropOrigin(150, 172, new Size(220, 38), 1);

            var frame = new Border { CornerRadius = new CornerRadius(10), Child = canvas, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
            canvas.Clip = new RectangleGeometry(new Rect(0, 0, W, H), 10, 10);
            return frame;
        }

        static BitmapSource _previewBg;

        static BitmapSource PreviewBackdrop(int w, int h)
        {
            if (_previewBg != null) return _previewBg;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x2B, 0x4C, 0x7E), Color.FromRgb(0x8E, 0x4B, 0xA8), 30), null, new Rect(0, 0, w, h));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(160, 0xFF, 0x9F, 0x0A)), null, new Point(480, 60), 90, 70);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(140, 0x30, 0xB0, 0xC7)), null, new Point(120, 170), 110, 60);
                dc.DrawRoundedRectangle(Brushes.White, null, new Rect(40, 20, 360, 170), 8, 8);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xE9, 0xEC, 0xF1)), null, new Rect(40, 20, 360, 22));
                var tf = new Typeface("Segoe UI");
                var ft = new FormattedText("Facture F-2026-0412", System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, 18, Brushes.Black, 1);
                dc.DrawText(ft, new Point(84, 60));
                for (int i = 0; i < 4; i++) dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xDD, 0xE1, 0xE8)), null, new Rect(84, 98 + i * 18, 240 - i * 30, 8));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return _previewBg = rtb;
        }

        bool _hotkeyTest;
        Action<string, Hotkey> _testSink;

        // For the self-test: shortcut test without a real keyboard, bottom of the page
        internal void TestHotkeyTest(bool on) { _hotkeyTest = on; Rebuild(); }
        internal void TestReceive(string id, Hotkey key) => _testSink?.Invoke(id, key);
        internal void TestScrollToEnd() => _scroll.ScrollToEnd();
        static readonly Color LightOn = Color.FromRgb(0x30, 0xD1, 0x58), LightShared = Color.FromRgb(0xFF, 0x9F, 0x0A),
                              LightOff = Color.FromRgb(0xFF, 0x45, 0x3A), LightNone = Color.FromRgb(0x8E, 0x8E, 0x93);

        /// <summary>Shortcut light: green if Kadr owns it, orange if another app also reserved it, red if it does not work, gray if there is none.</summary>
        Ellipse Light(Color c, string tip)
        {
            var e = new Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(c), ToolTip = tip };
            return e;
        }

        void Shortcuts()
        {
            var failed = new HashSet<string>(_app.FailedHotkeys());
            var lights = new Dictionary<string, (Ellipse Light, Color Normal, TextBlock Got)>();

            // Test: each received shortcut makes its light blink, without running anything
            var last = Ui.Text(_hotkeyTest ? "Appuyez sur un raccourci…" : "", 12, null, "KadrMuted", wrap: true);
            last.Margin = new Thickness(14, 0, 14, 10);
            Add(Ui.Group(
                Ui.Row("Tester les raccourcis", "Appuyez sur un raccourci : son voyant clignote et la combinaison reçue s'affiche. Rien n'est lancé pendant l'essai. Si rien ne s'allume, une autre appli garde ce raccourci.",
                       Ui.Switch(_hotkeyTest, on => { _hotkeyTest = on; if (!on) _app.SetHotkeyTest(null); Rebuild(); })),
                last));

            var rows = new List<UIElement>();
            foreach (var (id, label, def) in HotkeyIds.All)
            {
                var hk = Hotkey.Parse(_s.HotkeyFor(id));
                var box = new HotkeyBox(hk);
                box.SetError(failed.Contains(id));
                box.Changed += h => { _s.Hotkeys[id] = h.ToString(); Changed(hotkeys: true); Dispatcher.BeginInvoke(new Action(Rebuild), DispatcherPriority.Background); };
                var reset = new Button { Content = Icons.Make(Icons.Undo, 14), ToolTip = "Remettre " + Hotkey.Parse(def).Display, Margin = new Thickness(6, 0, 0, 0) };
                reset.SetResourceReference(StyleProperty, "KadrIconButton");
                reset.Width = reset.Height = 28;
                reset.Click += (s, e) => { _s.Hotkeys[id] = def; Changed(hotkeys: true); Rebuild(); };
                var got = Ui.Text("", 11.5, FontWeights.SemiBold, "KadrAccent");
                got.VerticalAlignment = VerticalAlignment.Center;
                got.Margin = new Thickness(0, 0, 10, 0);
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                right.Children.Add(got);
                right.Children.Add(box);
                right.Children.Add(reset);
                string sub = failed.Contains(id) ? "Déjà pris par une autre appli : choisissez-en un autre." : null;
                if (hk.IsPrintScreen && _s.ForcePrintScreen) sub ??= "Kadr passe devant les autres applis pour cette touche.";
                var (color, tip) = hk.IsEmpty ? (LightNone, "Aucun raccourci")
                                 : !_app.HotkeyActive(id) ? (LightOff, "Indisponible : une autre appli le garde")
                                 : _app.HotkeyShared(id) ? (LightShared, "Marche, mais une autre appli l'a aussi réservé : Kadr passe devant elle")
                                 : (LightOn, "Disponible : ce raccourci est à Kadr");
                var light = Light(color, tip);
                lights[id] = (light, color, got);
                rows.Add(Ui.Row(label, sub, right, light));
            }
            Add(Ui.Group(rows));
            Add(Ui.Note("Voyant vert : le raccourci est à Kadr. Orange : une autre appli l'a aussi réservé, Kadr passe devant elle. "
                      + "Rouge : il ne marche pas, choisissez-en un autre. Gris : aucun raccourci."));

            if (_hotkeyTest)
            {
                string Name(string id) => id switch
                {
                    HotkeyManager.FallbackRegion => "capture de zone (Impr. écran avec une autre touche)",
                    HotkeyManager.FallbackFullScreen => "écran entier (Win+Impr. écran)",
                    HotkeyManager.WinShiftSId => "capture de zone (Win+Maj+S)",
                    _ => HotkeyIds.All.FirstOrDefault(a => a.Id == id).Label?.ToLowerInvariant() ?? id
                };
                _testSink = (id, received) =>
                {
                    last.Text = $"Reçu : {received.Display} → {Name(id)}";
                    if (!lights.TryGetValue(id, out var l)) return;
                    l.Light.Fill = new SolidColorBrush(Theme.AccentColor);
                    l.Light.Width = l.Light.Height = 14;
                    l.Got.Text = "Reçu";
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                    t.Tick += (o, e) => { t.Stop(); l.Light.Fill = new SolidColorBrush(l.Normal); l.Light.Width = l.Light.Height = 10; l.Got.Text = ""; };
                    t.Start();
                };
                _app.SetHotkeyTest(_testSink);
            }
            else _testSink = null;
            Add(Ui.Note("Cliquez sur un raccourci, puis tapez la nouvelle combinaison. Retour arrière : aucun raccourci. Échap : annuler."));
            Add(Ui.Caption("Dans l'écran de capture"));
            Add(Ui.Group(
                Ui.Row("Lancer une recette", null, Ui.Keycap("1 à 9")),
                Ui.Row("Masquer les infos sensibles", null, Ui.Keycap("M")),
                Ui.Row("Déplacer une flèche, un trait, un texte…", "Glissez-le, quel que soit l'outil choisi.", Ui.Keycap("Glisser")),
                Ui.Row("Supprimer l'élément choisi", null, Ui.Keycap("Suppr")),
                Ui.Row("Pipette (prendre une couleur sur la capture)", null, Ui.Keycap("I")),
                Ui.Row("Sélection automatique des fenêtres", "Avant de tracer la zone.", Ui.Keycap("W")),
                Ui.Row("Écran entier (celui sous la souris)", null, Ui.Keycap("Ctrl+A")),
                Ui.Row("Capture avec défilement de la zone", null, Ui.Keycap("Ctrl+D")),
                Ui.Row("Enregistrer la zone en vidéo, en GIF", null, Ui.Keycap("Ctrl+R · Ctrl+G")),
                Ui.Row("Réglages", null, Ui.Keycap("Ctrl+,"))));
        }

        void CaptureAndVideo()
        {
            Add(Ui.Group(
                Ui.Row("Sélection automatique des fenêtres", "Au survol, la fenêtre sous la souris est proposée ; un clic la capture. Touche W dans l'écran de capture.",
                       Ui.Switch(_s.AutoDetectWindows, on => { _s.AutoDetectWindows = on; Changed(); })),
                Ui.Row("Trait autour de la zone", "Désactivé, la zone reste marquée par ses poignées (les points aux coins et au milieu des bords).",
                       Ui.Switch(_s.ShowSelectionBorder, on => { _s.ShowSelectionBorder = on; Changed(); })),
                Ui.Row("Lignes qui suivent la souris", "Les deux grands traits, horizontal et vertical, pendant le tracé de la zone. La loupe reste.",
                       Ui.Switch(_s.ShowCrosshair, on => { _s.ShowCrosshair = on; Changed(); })),
                Ui.Row("Retardateur", "Le temps d'ouvrir un menu avant que l'écran se fige : menu de l'icône de Kadr et raccourci « Capture avec retardateur ». "
                       + "En bas de l'écran de capture, les boutons 3 s, 5 s et 10 s le changent aussi.",
                       Ui.Segmented(new[] { "3 s", "5 s", "10 s" }, _s.CaptureDelay switch { <= 3 => 0, <= 5 => 1, _ => 2 },
                                    i => { _s.CaptureDelay = new[] { 3, 5, 10 }[i]; Changed(); }))));
            Add(Ui.Caption("Vidéo et GIF"));
            Add(Ui.Group(
                Ui.Row("Après un enregistrement", "Le montage permet de ne garder qu'un extrait, de copier sans enregistrer, ou de tout supprimer.",
                       Ui.Combo(new[] { ("edit", "Ouvrir le montage"), ("save", "Enregistrer directement"), ("copy", "Copier sans enregistrer") },
                                _s.AfterRecording, v => { _s.AfterRecording = v; Changed(); }, 220)),
                Ui.Row("Vidéo : images par seconde", "60 est plus fluide, 30 donne des fichiers plus légers.",
                       Ui.Segmented(new[] { "30", "60" }, _s.VideoFps >= 50 ? 1 : 0, i => { _s.VideoFps = i == 1 ? 60 : 30; Changed(); })),
                Ui.Row("GIF : images par seconde", "Un GIF reste léger à 10 ou 15 images par seconde.",
                       Ui.Segmented(new[] { "10", "15", "20", "25" }, _s.GifFps switch { <= 10 => 0, <= 15 => 1, <= 20 => 2, _ => 3 },
                                    i => { _s.GifFps = new[] { 10, 15, 20, 25 }[i]; Changed(); })),
                Ui.Row("Montrer le curseur", "Dans les vidéos et les GIF.", Ui.Switch(_s.RecordCursor, on => { _s.RecordCursor = on; Changed(); })),
                Ui.Row("Montrer les clics", "Un cercle à chaque clic (jaune à gauche, rouge à droite), un point tant que le bouton reste enfoncé.",
                       Ui.Switch(_s.RecordClicks, on => { _s.RecordClicks = on; Changed(); })),
                Ui.Row("Montrer les raccourcis clavier", "En bas de la vidéo : Ctrl+C, Entrée, Échap… Les lettres tapées seules ne s'affichent jamais (mots de passe).",
                       Ui.Switch(_s.RecordKeys, on => { _s.RecordKeys = on; Changed(); })),
                Ui.Row("Dossier des vidéos", Paths.RecordDir, Ui.Button("Ouvrir", () =>
                {
                    Directory.CreateDirectory(Paths.RecordDir);
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.RecordDir}\"") { UseShellExecute = true });
                }))));
            Add(Ui.Caption("Capture avec défilement"));
            int speed = _s.ScrollSpeed == "lent" ? 0 : _s.ScrollSpeed == "rapide" ? 2 : 1;
            Add(Ui.Group(
                Ui.Row("Vitesse de défilement", "Plus lent : plus fiable sur les pages qui chargent au fur et à mesure.",
                       Ui.Segmented(new[] { "Lente", "Normale", "Rapide" }, speed, i => { _s.ScrollSpeed = new[] { "lent", "normal", "rapide" }[i]; Changed(); }))));
            Add(Ui.Note("Kadr fait défiler la zone tout seul et assemble une seule grande image. Bougez la souris ou appuyez sur Échap pour arrêter plus tôt."));
        }

        void Recipes()
        {
            Add(Ui.Note("Une recette enchaîne des actions sur une capture : masquer, embellir, copier, enregistrer, lire le texte… "
                      + "Lancez-la avec les touches 1 à 9 dans l'écran de capture, avec Entrée, ou avec son propre raccourci.", 0));
            var rows = new List<UIElement>();
            var colors = new[] { Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0x30, 0xB4, 0x55), Color.FromRgb(0x5E, 0x5C, 0xE6), Color.FromRgb(0xF2, 0x56, 0x8C), Color.FromRgb(0x0A, 0x84, 0xFF) };
            for (int i = 0; i < _s.Recipes.Count; i++)
            {
                var r = _s.Recipes[i];
                string sub = r.Summary;
                var hk = Hotkey.Parse(r.Hotkey);
                if (!hk.IsEmpty) sub += " · " + hk.Display;
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                if (r.Id == _s.EnterRecipe)
                {
                    var enter = Ui.Keycap("Entrée");
                    enter.Margin = new Thickness(0, 0, 8, 0);
                    enter.VerticalAlignment = VerticalAlignment.Center;
                    right.Children.Add(enter);
                }
                if (i < 9)
                {
                    var num = Ui.Keycap((i + 1).ToString());
                    num.Margin = new Thickness(0, 0, 10, 0);
                    num.VerticalAlignment = VerticalAlignment.Center;
                    right.Children.Add(num);
                }
                var recipe = r;
                right.Children.Add(Ui.Button("Modifier", () => { _editing = recipe; Rebuild(); _scroll.ScrollToTop(); }));
                rows.Add(Ui.Row(r.Name, sub, right, Ui.IconTile(RecipeSteps.Icon(r.Steps.FirstOrDefault() ?? ""), colors[i % colors.Length], 26)));
            }
            Add(Ui.Group(rows));
            var add = Ui.Button("Nouvelle recette", () =>
            {
                var r = new Recipe { Id = "r" + DateTime.Now.Ticks.ToString("x"), Name = "Nouvelle recette", Steps = { RecipeSteps.Copy } };
                _s.Recipes.Add(r);
                Changed();
                _editing = r;
                Rebuild();
            }, "MacButton", Icons.Plus);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(0, 12, 0, 0);
            Add(add);
        }

        void RecipeEditor(Recipe r)
        {
            _title.Text = "Recettes › " + r.Name;
            var name = Ui.TextBox(r.Name, v => { r.Name = string.IsNullOrWhiteSpace(v) ? "Recette" : v.Trim(); Changed(); }, 260);
            Add(Ui.Group(Ui.Row("Nom", null, name)));

            Add(Ui.Caption("Étapes, dans l'ordre"));
            var steps = new List<UIElement>();
            for (int i = 0; i < r.Steps.Count; i++)
            {
                int index = i;
                var step = r.Steps[i];
                var tools = new StackPanel { Orientation = Orientation.Horizontal };
                tools.Children.Add(SmallIcon(Icons.ChevronUp, "Monter", index > 0, () => { (r.Steps[index - 1], r.Steps[index]) = (r.Steps[index], r.Steps[index - 1]); Changed(); Rebuild(); }));
                tools.Children.Add(SmallIcon(Icons.ChevronDown, "Descendre", index < r.Steps.Count - 1, () => { (r.Steps[index + 1], r.Steps[index]) = (r.Steps[index], r.Steps[index + 1]); Changed(); Rebuild(); }));
                tools.Children.Add(SmallIcon(Icons.Close, "Retirer", true, () => { r.Steps.RemoveAt(index); Changed(); Rebuild(); }));
                var info = RecipeSteps.All.First(a => a.Id == step);
                steps.Add(Ui.Row($"{index + 1}. {info.Label}", info.Description, tools, Icons.Themed(info.Icon, "KadrAccentText", 18)));
            }
            if (steps.Count == 0) steps.Add(Ui.Row("Aucune étape", "Ajoutez-en une ci-dessous.", null));
            Add(Ui.Group(steps));
            var remaining = RecipeSteps.All.Where(a => !r.Steps.Contains(a.Id)).ToList();
            if (remaining.Count > 0)
            {
                var combo = Ui.Combo(remaining.Select(a => (a.Id, a.Label)), remaining[0].Id, _ => { }, 260);
                var addStep = Ui.Button("Ajouter", () =>
                {
                    if (combo.SelectedItem is ComboBoxItem ci) { r.Steps.Add((string)ci.Tag); Changed(); Rebuild(); }
                }, "MacButton", Icons.Plus);
                addStep.Margin = new Thickness(8, 0, 0, 0);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
                row.Children.Add(combo);
                row.Children.Add(addStep);
                Add(row);
            }

            Add(Ui.Caption("Lancement"));
            var hkBox = new HotkeyBox(Hotkey.Parse(r.Hotkey));
            hkBox.Changed += h => { r.Hotkey = h.ToString(); Changed(hotkeys: true); };
            var rows = new List<UIElement>
            {
                Ui.Row("Raccourci global", "Capture une zone puis lance la recette.", hkBox),
                Ui.Row("Lancer dès que la zone est tracée", "Avec le raccourci : pas d'étape d'annotation.", Ui.Switch(r.Instant, on => { r.Instant = on; Changed(); })),
                Ui.Row("Avec la touche Entrée", "Remplace la copie simple.", Ui.Switch(_s.EnterRecipe == r.Id, on => { _s.EnterRecipe = on ? r.Id : "copier"; Changed(); }))
            };
            if (r.Steps.Contains(RecipeSteps.Save))
            {
                string folder = string.IsNullOrWhiteSpace(r.Folder) ? Path.Combine(Paths.HistoryDir, "Recettes") : r.Folder;
                rows.Add(Ui.Row("Dossier d'enregistrement", folder, Ui.Button("Choisir…", () =>
                {
                    var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Dossier de la recette « " + r.Name + " »", InitialDirectory = folder };
                    if (dlg.ShowDialog(this) == true) { r.Folder = dlg.FolderName; Changed(); Rebuild(); }
                })));
            }
            Add(Ui.Group(rows));

            var buttons = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
            var done = Ui.Button("Terminé", () => { _editing = null; Rebuild(); }, "MacPrimaryButton");
            DockPanel.SetDock(done, Dock.Right);
            buttons.Children.Add(done);
            if (_s.Recipes.Count > 1)
            {
                var del = Ui.Button("Supprimer la recette", () =>
                {
                    _s.Recipes.Remove(r);
                    if (_s.EnterRecipe == r.Id) _s.EnterRecipe = _s.Recipes[0].Id;
                    _editing = null;
                    Changed(hotkeys: true);
                    Rebuild();
                }, "MacDangerButton");
                DockPanel.SetDock(del, Dock.Left);
                buttons.Children.Add(del);
            }
            Add(buttons);
        }

        Button SmallIcon(string icon, string tip, bool enabled, Action click)
        {
            var b = new Button { Content = Icons.Make(icon, 14), ToolTip = tip, IsEnabled = enabled, Width = 28, Height = 28 };
            b.SetResourceReference(StyleProperty, "KadrIconButton");
            b.Click += (s, e) => click();
            return b;
        }

        void Privacy()
        {
            Add(Ui.Group(
                Ui.Row("Masquer automatiquement avant de copier", "Entrée et Ctrl+C donnent une image où les infos sensibles sont déjà pixellisées.",
                       Ui.Switch(_s.RedactOnCopy, on => { _s.RedactOnCopy = on; Changed(); }))));
            Add(Ui.Caption("À masquer"));
            Add(Ui.Group(
                Ui.Row("Adresses e-mail", null, Ui.Switch(_s.RedactEmails, on => { _s.RedactEmails = on; Changed(); })),
                Ui.Row("Clés d'API, jetons et mots de passe", "sk-…, ghp_…, AKIA…, « mot de passe : … »", Ui.Switch(_s.RedactKeys, on => { _s.RedactKeys = on; Changed(); })),
                Ui.Row("Numéros de carte bancaire", "Vérifiés par leur clé de contrôle.", Ui.Switch(_s.RedactCards, on => { _s.RedactCards = on; Changed(); })),
                Ui.Row("IBAN", null, Ui.Switch(_s.RedactIban, on => { _s.RedactIban = on; Changed(); })),
                Ui.Row("Numéros de téléphone", "+33 6…, 06 12…, « Tél. : … », numéros internationaux", Ui.Switch(_s.RedactPhones, on => { _s.RedactPhones = on; Changed(); })),
                Ui.Row("Identité et connexion", "N° de sécurité sociale, date de naissance, adresse, identifiant, adresse IP", Ui.Switch(_s.RedactIdentity, on => { _s.RedactIdentity = on; Changed(); }))));
            Add(Ui.Note("La détection se fait sur ce PC, avec la reconnaissance de texte de Windows : rien n'est envoyé pour l'analyse. "
                      + "Dans l'écran de capture, la touche M masque tout de suite, et vous pouvez annuler avec Ctrl+Z."));
        }

        void About()
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 18) };
            head.Children.Add(Toast.AppMark(64));
            var texts = new StackPanel { Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Ui.Title("Kadr", 24));
            texts.Children.Add(Ui.Text("Version " + App.Version, 13, null, "KadrMuted"));
            texts.Children.Add(Ui.Text("Capture d'écran style Lightshot, en mieux.", 13, null, "KadrMuted"));
            head.Children.Add(texts);
            Add(head);
            var status = Ui.Text(Updater.LastStatus ?? "Pas encore vérifié depuis le lancement de Kadr.", 12, null, "KadrMuted", wrap: true);
            status.Margin = new Thickness(14, 0, 14, 12);
            Button check = null;
            check = Ui.Button("Vérifier maintenant", async () =>
            {
                check.IsEnabled = false;
                status.Text = "Vérification…";
                await _app.CheckUpdatesNow();
                status.Text = Updater.LastStatus;
                check.IsEnabled = true;
            });
            Add(Ui.Group(
                Ui.Row("Vérifier les mises à jour", "Une seule fois, quand Kadr démarre avec le PC : il regarde sur GitHub s'il existe une version plus récente, et vous la propose.",
                       Ui.Switch(_s.CheckUpdates, on => { _s.CheckUpdates = on; Changed(); })),
                Ui.Row("Dernière version", null, check),
                status));
            Add(Ui.Group(
                Ui.Row("Journal", Paths.LogFile, Ui.Button("Afficher", () => ImageActions.ShowInFolder(Paths.LogFile))),
                Ui.Row("Fichier des réglages", Paths.SettingsFile, Ui.Button("Afficher", () => { _s.Save(); ImageActions.ShowInFolder(Paths.SettingsFile); }))));
            Add(Ui.Note("Captures, texte lu et réglages restent sur ce PC. La seule connexion de Kadr à Internet est la vérification des mises à jour sur GitHub (rien n'est envoyé, sauf la version de Kadr) ; elle se coupe ci-dessus."));
        }

        // ------------------------------------------------------------------ autotest

        internal FrameworkElement PreviewRoot => (FrameworkElement)Content;

        internal void TestEditRecipe(Recipe r)
        {
            _editing = r;
            Rebuild();
        }
    }

}
