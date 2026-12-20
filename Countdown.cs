using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>
    /// Timer before a capture (3, 5 or 10 s): a countdown pill at the bottom of the monitor holding the mouse,
    /// with "Maintenant" and cancel. It never takes the keyboard (an open menu stays open) and is absent from captures.
    /// </summary>
    public sealed class Countdown
    {
        readonly DateTime _end;
        readonly Action _done;
        readonly DispatcherTimer _timer;
        FloatingPill _pill;
        int _shown = -1;

        public int Seconds { get; }
        public bool Running { get; private set; }
        /// <summary>Whole seconds left (rounded up).</summary>
        public int Remaining => Math.Max(0, (int)Math.Ceiling((_end - DateTime.UtcNow).TotalSeconds));

        /// <param name="done">Called once at the end (or by "Maintenant"), never after Cancel.</param>
        /// <param name="showPill">False for the self-test: the countdown alone, without a window.</param>
        public Countdown(int seconds, Action done, bool showPill = true)
        {
            Seconds = Math.Max(1, seconds);
            _done = done;
            _end = DateTime.UtcNow.AddSeconds(Seconds);
            Running = true;
            if (showPill)
            {
                _pill = BuildPill(Seconds, Now, Cancel);
                _pill.Show();
            }
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
        }

        public static string Title(int left) => $"Capture dans {left} s";

        /// <summary>The pill: placed at the bottom of the working area of the monitor holding the mouse.</summary>
        internal static FloatingPill BuildPill(int seconds, Action now, Action cancel)
        {
            Native.GetCursorPos(out var p);
            var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(p.X, p.Y)).WorkingArea;
            var pill = new FloatingPill(new Int32Rect(area.X, area.Y, area.Width, area.Height), Title(seconds),
                                        "Ouvrez le menu ou survolez ce qu'il faut montrer", Icons.Timer);
            var go = new Button { Content = "Maintenant", ToolTip = "Capturer tout de suite", Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(4, 0, 4, 0) };
            go.SetResourceReference(FrameworkElement.StyleProperty, "KadrActionButton");
            go.Click += (s, e) => now();
            var stop = new Button { Content = Icons.Make(Icons.Close, 16), ToolTip = "Annuler (ou de nouveau le raccourci)", Width = 32, Height = 32 };
            stop.SetResourceReference(FrameworkElement.StyleProperty, "KadrIconButton");
            stop.Click += (s, e) => cancel();
            pill.Buttons.Children.Add(go);
            pill.Buttons.Children.Add(stop);
            return pill;
        }

        void Tick()
        {
            if (!Running) return;
            int left = Remaining;
            if (left != _shown)
            {
                _shown = left;
                _pill?.SetTitle(Title(left));
            }
            if (left <= 0) Finish(true);
        }

        /// <summary>Stops without capturing.</summary>
        public void Cancel() => Finish(false);

        /// <summary>Captures right away.</summary>
        public void Now() => Finish(true);

        void Finish(bool capture)
        {
            if (!Running) return;
            Running = false;
            _timer.Stop();
            _pill?.Close();
            _pill = null;
            if (capture) _done?.Invoke();
        }
    }
}
