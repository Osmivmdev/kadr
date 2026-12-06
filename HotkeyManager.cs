using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Interop;

namespace Kadr
{
    /// <summary>
    /// Raccourcis clavier globaux (RegisterHotKey), reçus par une fenêtre invisible.
    /// Un raccourci déjà pris par une autre appli est retenté plus tard (RetryFailed).
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        sealed class Entry
        {
            public int Id;
            public string Name;
            public uint Modifiers, Key;
            public Action Action;
            public bool Registered;
        }

        readonly HwndSource _source;
        readonly List<Entry> _entries = new List<Entry>();
        int _nextId = 1;

        public HotkeyManager()
        {
            var p = new HwndSourceParameters("KadrHotkeys")
            {
                Width = 0,
                Height = 0,
                WindowStyle = 0,
                ParentWindow = Native.HWND_MESSAGE
            };
            _source = new HwndSource(p);
            _source.AddHook(Hook);
        }

        public bool Register(string name, uint modifiers, uint key, Action action)
        {
            var e = new Entry { Id = _nextId++, Name = name, Modifiers = modifiers, Key = key, Action = action };
            e.Registered = Native.RegisterHotKey(_source.Handle, e.Id, modifiers | Native.MOD_NOREPEAT, key);
            _entries.Add(e);
            return e.Registered;
        }

        public IEnumerable<string> Failed => _entries.Where(e => !e.Registered).Select(e => e.Name);

        public bool IsRegistered(string name) => _entries.Any(e => e.Name == name && e.Registered);

        /// <summary>Retente les raccourcis refusés ; renvoie ceux qui viennent d'être obtenus.</summary>
        public List<string> RetryFailed()
        {
            var obtained = new List<string>();
            foreach (var e in _entries.Where(x => !x.Registered))
            {
                if (Native.RegisterHotKey(_source.Handle, e.Id, e.Modifiers | Native.MOD_NOREPEAT, e.Key))
                {
                    e.Registered = true;
                    obtained.Add(e.Name);
                }
            }
            return obtained;
        }

        /// <summary>Nom d'une appli de capture connue qui tourne et réserve souvent Impr. écran.</summary>
        public static string FindConflictingApp()
        {
            var known = new[] { ("ShareX", "ShareX"), ("Lightshot", "Lightshot"), ("Greenshot", "Greenshot"), ("Snagit32", "Snagit"),
                                ("SnagitCapture", "Snagit"), ("PicPick", "PicPick"), ("flameshot", "Flameshot"), ("Gyazo", "Gyazo"),
                                ("Monosnap", "Monosnap"), ("Screenpresso", "Screenpresso") };
            foreach (var (process, label) in known)
            {
                try
                {
                    var found = Process.GetProcessesByName(process);
                    bool any = found.Length > 0;
                    foreach (var p in found) p.Dispose();
                    if (any) return label;
                }
                catch { }
            }
            return null;
        }

        IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                var e = _entries.FirstOrDefault(x => x.Id == id && x.Registered);
                if (e != null)
                {
                    handled = true;
                    e.Action();
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            foreach (var e in _entries.Where(x => x.Registered)) Native.UnregisterHotKey(_source.Handle, e.Id);
            _entries.Clear();
            _source.Dispose();
        }
    }
}
