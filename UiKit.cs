using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace Kadr
{
    /// <summary>
    /// Fenêtre « style Mac » : feux tricolores en haut à gauche, fond Mica (Windows 11), coins arrondis,
    /// couleurs du thème. Le contenu occupe toute la fenêtre ; les 44 premiers pixels servent à la déplacer.
    /// </summary>
    public class MacWindow : Window
    {
        const string TemplateXaml = @"
<ControlTemplate TargetType='Window' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Border x:Name='Frame' Background='{TemplateBinding Background}'>
    <Grid>
      <AdornerDecorator><ContentPresenter/></AdornerDecorator>
      <StackPanel x:Name='Lights' Orientation='Horizontal' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='18,17,0,0' Background='Transparent'
                  WindowChrome.IsHitTestVisibleInChrome='True'>
        <Button Style='{DynamicResource TrafficLight}' Background='#FF5F57' Command='{x:Static SystemCommands.CloseWindowCommand}' ToolTip='Fermer'>
          <Button.Content><PathGeometry Figures='M3.8,3.8 L8.2,8.2 M8.2,3.8 L3.8,8.2'/></Button.Content>
        </Button>
        <Button x:Name='MinLight' Style='{DynamicResource TrafficLight}' Background='#FEBC2E' Command='{x:Static SystemCommands.MinimizeWindowCommand}' ToolTip='Réduire'>
          <Button.Content><PathGeometry Figures='M3.2,6 H8.8'/></Button.Content>
        </Button>
        <Button x:Name='ZoomLight' Style='{DynamicResource TrafficLight}' Background='#28C840' Command='{x:Static SystemCommands.MaximizeWindowCommand}' ToolTip='Agrandir'>
          <Button.Content><PathGeometry Figures='M4,4 H8 V8 Z M4,4 V8 H8'/></Button.Content>
        </Button>
      </StackPanel>
    </Grid>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='WindowState' Value='Maximized'><Setter TargetName='Frame' Property='Margin' Value='7'/></Trigger>
    <Trigger Property='ResizeMode' Value='NoResize'><Setter TargetName='ZoomLight' Property='IsEnabled' Value='False'/><Setter TargetName='MinLight' Property='IsEnabled' Value='False'/></Trigger>
    <Trigger Property='ResizeMode' Value='CanMinimize'><Setter TargetName='ZoomLight' Property='IsEnabled' Value='False'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";

        static ControlTemplate _template;

        public MacWindow()
        {
            _template ??= (ControlTemplate)XamlReader.Parse(TemplateXaml);
            Template = _template;
            WindowStyle = WindowStyle.SingleBorderWindow;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 44,
                GlassFrameThickness = new Thickness(-1),
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false
            });
            if (Theme.BackdropSupported) Background = Brushes.Transparent;
            else SetResourceReference(BackgroundProperty, "KadrWindowSolid");
            SetResourceReference(ForegroundProperty, "KadrText");
            SetResourceReference(FontFamilyProperty, "KadrFont");
            FontSize = 13;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (s, e) => SystemCommands.CloseWindow(this)));
            CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (s, e) => SystemCommands.MinimizeWindow(this)));
            CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (s, e) =>
            {
                if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this);
            }));
            Theme.StyleWindow(this);
            try { Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(TrayIcon.AppIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()); }
            catch { }
        }

        /// <summary>Pour l'autotest : un fond plein à la place de Mica (le rendu hors écran ne voit pas Mica).</summary>
        public void UseSolidBackground() => SetResourceReference(BackgroundProperty, "KadrWindowSolid");

        /// <summary>
        /// Pour l'autotest : le contenu d'une fenêtre dans un cadre identique à celui de l'écran
        /// (coins arrondis, feux tricolores, fond plein), rendu hors écran.
        /// </summary>
        internal static FrameworkElement PreviewFrame(Window w, double width, double height)
        {
            var content = (UIElement)w.Content;
            w.Content = null;
            var lights = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, 17, 0, 0) };
            foreach (var (color, glyph) in new[] { ("#FF5F57", "M3.8,3.8 L8.2,8.2 M8.2,3.8 L3.8,8.2"), ("#FEBC2E", "M3.2,6 H8.8"), ("#28C840", "M4,4 H8 V8 Z M4,4 V8 H8") })
            {
                var b = new Button { Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)), Content = Geometry.Parse(glyph) };
                b.SetResourceReference(StyleProperty, "TrafficLight");
                lights.Children.Add(b);
            }
            var grid = new Grid();
            grid.Children.Add(content);
            grid.Children.Add(lights);
            var frame = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Child = grid,
                ClipToBounds = true
            };
            frame.SetResourceReference(Border.BackgroundProperty, "KadrWindowSolid");
            frame.SetResourceReference(Border.BorderBrushProperty, "KadrControlBorder");
            frame.SetResourceReference(TextElement.FontFamilyProperty, "KadrFont");
            frame.SetResourceReference(TextElement.ForegroundProperty, "KadrText");
            TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Ideal);
            grid.Clip = new RectangleGeometry(new Rect(0, 0, width - 2, height - 2), 9, 9);
            return frame;
        }
    }

    /// <summary>Petits constructeurs d'interface « style Mac » (réglages, fenêtres secondaires).</summary>
    public static class Ui
    {
        public static T Res<T>(T el, DependencyProperty p, string key) where T : FrameworkElement
        {
            el.SetResourceReference(p, key);
            return el;
        }

        public static TextBlock Text(string s, double size = 13, FontWeight? weight = null, string brushKey = "KadrText", bool wrap = false)
        {
            var t = new TextBlock { Text = s, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            if (!wrap) t.TextTrimming = TextTrimming.CharacterEllipsis;
            return t;
        }

        public static TextBlock Title(string s, double size = 22)
        {
            var t = Text(s, size, FontWeights.SemiBold);
            t.SetResourceReference(TextBlock.FontFamilyProperty, "KadrDisplayFont");
            return t;
        }

        /// <summary>Petit titre de section au-dessus d'un groupe (comme dans les Réglages de macOS).</summary>
        public static TextBlock Caption(string s)
        {
            var t = Text(s, 12.5, FontWeights.SemiBold, "KadrMuted");
            t.Margin = new Thickness(10, 18, 0, 6);
            return t;
        }

        public static TextBlock Note(string s, double top = 6)
        {
            var t = Text(s, 12, null, "KadrMuted", wrap: true);
            t.Margin = new Thickness(10, top, 10, 0);
            t.LineHeight = 17;
            return t;
        }

        /// <summary>Carte arrondie qui regroupe des lignes séparées par un filet.</summary>
        public static Border Group(params UIElement[] rows) => Group((IEnumerable<UIElement>)rows);

        public static Border Group(IEnumerable<UIElement> rows)
        {
            var stack = new StackPanel();
            bool first = true;
            foreach (var r in rows.Where(x => x != null))
            {
                if (!first)
                {
                    var sep = new Border { Height = 1, Margin = new Thickness(14, 0, 0, 0) };
                    sep.SetResourceReference(Border.BackgroundProperty, "KadrSeparator");
                    stack.Children.Add(sep);
                }
                stack.Children.Add(r);
                first = false;
            }
            var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Child = stack, Padding = new Thickness(0, 1, 0, 1) };
            card.SetResourceReference(Border.BackgroundProperty, "KadrCard");
            card.SetResourceReference(Border.BorderBrushProperty, "KadrCardBorder");
            return card;
        }

        /// <summary>Ligne : titre (et sous-titre) à gauche, réglage à droite.</summary>
        public static Grid Row(string title, string subtitle, UIElement control, UIElement leading = null)
        {
            var g = new Grid { MinHeight = 44, Margin = new Thickness(14, 7, 12, 7) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (leading != null)
            {
                if (leading is FrameworkElement fe) { fe.Margin = new Thickness(0, 0, 11, 0); fe.VerticalAlignment = VerticalAlignment.Center; }
                g.Children.Add(leading);
            }
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            texts.Children.Add(Text(title, 13));
            if (!string.IsNullOrEmpty(subtitle))
            {
                var sub = Text(subtitle, 11.5, null, "KadrMuted", wrap: true);
                sub.Margin = new Thickness(0, 2, 0, 0);
                texts.Children.Add(sub);
            }
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);
            if (control != null)
            {
                if (control is FrameworkElement c) c.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(control, 2);
                g.Children.Add(control);
            }
            return g;
        }

        public static CheckBox Switch(bool value, Action<bool> changed)
        {
            var c = new CheckBox { IsChecked = value };
            c.SetResourceReference(FrameworkElement.StyleProperty, "MacSwitch");
            c.Checked += (s, e) => changed(true);
            c.Unchecked += (s, e) => changed(false);
            return c;
        }

        public static CheckBox Check(string label, bool value, Action<bool> changed)
        {
            var c = new CheckBox { IsChecked = value, Content = label };
            c.SetResourceReference(FrameworkElement.StyleProperty, "MacCheck");
            c.Checked += (s, e) => changed(true);
            c.Unchecked += (s, e) => changed(false);
            return c;
        }

        /// <summary>Contrôle segmenté (choix exclusif).</summary>
        public static Border Segmented(IList<string> labels, int selected, Action<int> changed)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            string group = "seg" + Guid.NewGuid().ToString("N");
            for (int i = 0; i < labels.Count; i++)
            {
                int index = i;
                var rb = new RadioButton { Content = labels[i], GroupName = group, IsChecked = i == selected };
                rb.SetResourceReference(FrameworkElement.StyleProperty, "MacSegment");
                rb.Checked += (s, e) => changed(index);
                row.Children.Add(rb);
            }
            var b = new Border { CornerRadius = new CornerRadius(8), Child = row, Padding = new Thickness(0) };
            b.SetResourceReference(Border.BackgroundProperty, "KadrSwitchOff");
            return b;
        }

        public static ComboBox Combo(IEnumerable<(string Value, string Label)> items, string selected, Action<string> changed, double width = 190)
        {
            var c = new ComboBox { Width = width };
            c.SetResourceReference(FrameworkElement.StyleProperty, "MacCombo");
            foreach (var (value, label) in items)
            {
                var item = new ComboBoxItem { Content = label, Tag = value };
                c.Items.Add(item);
                if (value == selected) c.SelectedItem = item;
            }
            if (c.SelectedItem == null && c.Items.Count > 0) c.SelectedIndex = 0;
            c.SelectionChanged += (s, e) => { if (c.SelectedItem is ComboBoxItem ci) changed((string)ci.Tag); };
            return c;
        }

        public static Button Button(string label, Action click, string style = "MacButton", string icon = null)
        {
            object content = label;
            if (icon != null)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(Icons.Make(icon, 15));
                if (!string.IsNullOrEmpty(label)) sp.Children.Add(new TextBlock { Text = label, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                content = sp;
            }
            var b = new Button { Content = content };
            b.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (click != null) b.Click += (s, e) => click();
            return b;
        }

        public static TextBox TextBox(string value, Action<string> changed, double width = 260, string placeholder = null)
        {
            var t = new TextBox { Text = value ?? "", Width = width };
            t.SetResourceReference(FrameworkElement.StyleProperty, "MacTextBox");
            if (changed != null) t.TextChanged += (s, e) => changed(t.Text);
            if (placeholder != null) t.ToolTip = placeholder;
            return t;
        }

        /// <summary>Pastille de couleur arrondie avec un pictogramme blanc (icônes des Réglages de macOS).</summary>
        public static Border IconTile(string data, Color color, double size = 22)
        {
            var top = Theme.Mix(color, Colors.White, 0.12);
            var tile = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size * 0.26),
                Background = new LinearGradientBrush(top, color, 90),
                Child = Icons.Colored(data, Brushes.White, size * 0.72, 1.7)
            };
            return tile;
        }

        public static Border Banner(string text, bool warning = false, string icon = Icons.Info)
        {
            var dock = new DockPanel();
            var ic = Icons.Themed(icon, warning ? "KadrWarning" : "KadrAccentText", 17);
            ic.Margin = new Thickness(0, 0, 10, 0);
            ic.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(ic, Dock.Left);
            dock.Children.Add(ic);
            var t = Text(text, 12.5, null, "KadrText", wrap: true);
            t.LineHeight = 18;
            dock.Children.Add(t);
            var b = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(12, 10, 12, 10), Child = dock, Margin = new Thickness(0, 10, 0, 0) };
            b.SetResourceReference(Border.BackgroundProperty, warning ? "KadrWarningSoft" : "KadrAccentSoft");
            return b;
        }

        public static Border Separator(double margin = 8)
        {
            var b = new Border { Height = 1, Margin = new Thickness(0, margin, 0, margin) };
            b.SetResourceReference(Border.BackgroundProperty, "KadrSeparator");
            return b;
        }

        /// <summary>Ombre douce des panneaux flottants.</summary>
        public static DropShadowEffect Shadow(double blur = 24, double depth = 6, double opacity = 0.4) =>
            new DropShadowEffect { BlurRadius = blur, ShadowDepth = depth, Direction = 270, Opacity = opacity, Color = Colors.Black, RenderingBias = RenderingBias.Performance };

        /// <summary>Pastille de raccourci clavier (touche).</summary>
        public static Border Keycap(string text)
        {
            var t = Text(text, 11.5, FontWeights.SemiBold, "KadrText");
            var b = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 3), BorderThickness = new Thickness(1), Child = t };
            b.SetResourceReference(Border.BackgroundProperty, "KadrControl");
            b.SetResourceReference(Border.BorderBrushProperty, "KadrControlBorder");
            return b;
        }
    }

    /// <summary>
    /// Champ de saisie d'un raccourci : un clic, puis la combinaison voulue. Échap annule,
    /// Retour arrière efface. Les raccourcis globaux de Kadr sont suspendus pendant la saisie.
    /// </summary>
    public sealed class HotkeyBox : Border
    {
        readonly TextBlock _text;
        bool _recording;
        public Hotkey Value { get; private set; }
        public event Action<Hotkey> Changed;

        public HotkeyBox(Hotkey value)
        {
            Value = value;
            Focusable = true;
            Cursor = Cursors.Hand;
            MinWidth = 150;
            Height = 28;
            CornerRadius = new CornerRadius(7);
            BorderThickness = new Thickness(1);
            Padding = new Thickness(10, 0, 10, 0);
            SetResourceReference(BackgroundProperty, "KadrField");
            SetResourceReference(BorderBrushProperty, "KadrControlBorder");
            _text = Ui.Text(value.Display, 12.5, FontWeights.SemiBold);
            _text.HorizontalAlignment = HorizontalAlignment.Center;
            _text.VerticalAlignment = VerticalAlignment.Center;
            Child = _text;
            MouseLeftButtonDown += (s, e) => { Focus(); Start(); e.Handled = true; };
            LostKeyboardFocus += (s, e) => Stop();
            PreviewKeyDown += OnKey;
            PreviewKeyUp += (s, e) => { if (_recording && (e.Key == Key.Snapshot || e.SystemKey == Key.Snapshot)) Commit(new Hotkey(Keyboard.Modifiers, Native.VK_SNAPSHOT)); };
        }

        void Start()
        {
            if (_recording) return;
            _recording = true;
            if (Application.Current is App app) app.SuspendHotkeys(true);
            _text.Text = "Tapez le raccourci…";
            SetResourceReference(BorderBrushProperty, "KadrAccent");
        }

        void Stop()
        {
            if (!_recording) return;
            _recording = false;
            if (Application.Current is App app) app.SuspendHotkeys(false);
            _text.Text = Value.Display;
            SetResourceReference(BorderBrushProperty, "KadrControlBorder");
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (!_recording) return;
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { Stop(); return; }
            if (key == Key.Back || key == Key.Delete) { Commit(default); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                var m = Keyboard.Modifiers;
                _text.Text = (m == ModifierKeys.None ? "" : new Hotkey(m, 0x41).Display.Replace("+A", "+…").Replace("A", "…"));
                return;
            }
            var mods = Keyboard.Modifiers;
            bool isFunction = key >= Key.F1 && key <= Key.F24;
            if (key == Key.Snapshot || key == Key.Pause || isFunction || mods != ModifierKeys.None && mods != ModifierKeys.Shift)
                Commit(Hotkey.FromKey(mods, key));
            else
                _text.Text = "Ajoutez Ctrl, Alt ou Win";
        }

        void Commit(Hotkey h)
        {
            Value = h;
            Stop();
            Changed?.Invoke(h);
            Keyboard.ClearFocus();
        }

        public void SetError(bool error) => SetResourceReference(BorderBrushProperty, error ? "KadrDanger" : "KadrControlBorder");
    }
}
