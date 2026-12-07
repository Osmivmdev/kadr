using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Kadr
{
    /// <summary>Un raccourci clavier : modificateurs + touche (code virtuel Windows).</summary>
    public readonly struct Hotkey : IEquatable<Hotkey>
    {
        public readonly ModifierKeys Mods;
        public readonly int Vk;

        public Hotkey(ModifierKeys mods, int vk) { Mods = mods; Vk = vk; }

        public bool IsEmpty => Vk == 0;
        public bool IsPrintScreen => Vk == Native.VK_SNAPSHOT;

        public uint NativeMods =>
            ((Mods & ModifierKeys.Alt) != 0 ? Native.MOD_ALT : 0) | ((Mods & ModifierKeys.Control) != 0 ? Native.MOD_CONTROL : 0) |
            ((Mods & ModifierKeys.Shift) != 0 ? Native.MOD_SHIFT : 0) | ((Mods & ModifierKeys.Windows) != 0 ? Native.MOD_WIN : 0);

        public static Hotkey FromKey(ModifierKeys mods, Key key) => new Hotkey(mods, KeyInterop.VirtualKeyFromKey(key));

        /// <summary>Lit « Ctrl+Alt+K », « Shift+PrintScreen »… (forme enregistrée dans les réglages).</summary>
        public static Hotkey Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return default;
            var mods = ModifierKeys.None;
            int vk = 0;
            foreach (var raw in s.Split('+'))
            {
                string p = raw.Trim();
                switch (p.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= ModifierKeys.Control; break;
                    case "alt": mods |= ModifierKeys.Alt; break;
                    case "shift": case "maj": mods |= ModifierKeys.Shift; break;
                    case "win": mods |= ModifierKeys.Windows; break;
                    case "printscreen": case "prtsc": case "snapshot": vk = Native.VK_SNAPSHOT; break;
                    default:
                        if (Enum.TryParse(p, true, out Key k)) vk = KeyInterop.VirtualKeyFromKey(k);
                        else if (p.Length == 1 && char.IsLetterOrDigit(p[0])) vk = char.ToUpperInvariant(p[0]);
                        break;
                }
            }
            return new Hotkey(mods, vk);
        }

        /// <summary>Forme enregistrée (stable, en anglais).</summary>
        public override string ToString()
        {
            if (IsEmpty) return "";
            var parts = new List<string>();
            if ((Mods & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((Mods & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((Mods & ModifierKeys.Shift) != 0) parts.Add("Shift");
            if ((Mods & ModifierKeys.Windows) != 0) parts.Add("Win");
            parts.Add(Vk == Native.VK_SNAPSHOT ? "PrintScreen" : KeyInterop.KeyFromVirtualKey(Vk).ToString());
            return string.Join("+", parts);
        }

        /// <summary>Forme affichée (en français).</summary>
        public string Display
        {
            get
            {
                if (IsEmpty) return "Aucun";
                var parts = new List<string>();
                if ((Mods & ModifierKeys.Control) != 0) parts.Add("Ctrl");
                if ((Mods & ModifierKeys.Alt) != 0) parts.Add("Alt");
                if ((Mods & ModifierKeys.Shift) != 0) parts.Add("Maj");
                if ((Mods & ModifierKeys.Windows) != 0) parts.Add("Win");
                parts.Add(KeyName(Vk));
                return string.Join("+", parts);
            }
        }

        static string KeyName(int vk)
        {
            if (vk == Native.VK_SNAPSHOT) return "Impr. écran";
            var key = KeyInterop.KeyFromVirtualKey(vk);
            if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Pavé " + (key - Key.NumPad0);
            return key switch
            {
                Key.Space => "Espace",
                Key.Enter => "Entrée",
                Key.Escape => "Échap",
                Key.Back => "Retour arrière",
                Key.Delete => "Suppr",
                Key.Insert => "Inser",
                Key.Home => "Début",
                Key.End => "Fin",
                Key.PageUp => "Page préc.",
                Key.PageDown => "Page suiv.",
                Key.Pause => "Pause",
                Key.Scroll => "Arrêt défil.",
                Key.OemComma => ",",
                Key.OemPeriod => ".",
                Key.OemMinus => "-",
                Key.OemPlus => "=",
                _ => key.ToString()
            };
        }

        public bool Equals(Hotkey o) => Mods == o.Mods && Vk == o.Vk;
        public override bool Equals(object obj) => obj is Hotkey h && Equals(h);
        public override int GetHashCode() => ((int)Mods << 16) ^ Vk;
    }

    /// <summary>
    /// Raccourcis globaux. RegisterHotKey pour tous, plus un crochet clavier bas niveau pour Impr. écran :
    /// il voit la touche avant les autres applis (ShareX, Lightshot…), donc Kadr passe devant elles
    /// même si elles l'ont réservée. Le crochet tourne sur son propre fil pour ne jamais ralentir le clavier.
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        public sealed class Binding
        {
            public string Id, Label;
            public Hotkey Key;
            public Action Action;
            internal int NativeId;
            internal bool Registered;
        }

        readonly HwndSource _source;
        readonly Dispatcher _dispatcher;
        readonly List<Binding> _bindings = new List<Binding>();
        KeyboardHook _hook;
        bool _force, _suspended;
        int _nextId = 1;

        public HotkeyManager()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            var p = new HwndSourceParameters("KadrHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = Native.HWND_MESSAGE };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        public IReadOnlyList<Binding> Bindings => _bindings;

        /// <summary>Raccourcis inactifs : refusés par Windows et non couverts par le crochet Impr. écran.</summary>
        public IEnumerable<Binding> Failed => _bindings.Where(b => !b.Key.IsEmpty && !IsActive(b));

        public bool HookActive => _hook != null;

        public bool IsActive(Binding b) => b.Registered || (b.Key.IsPrintScreen && _hook != null);

        public bool IsActive(string id) => _bindings.Any(b => b.Id == id && IsActive(b));

        /// <summary>Remplace tous les raccourcis.</summary>
        public void SetBindings(IEnumerable<Binding> bindings, bool forcePrintScreen)
        {
            UnregisterAll();
            _bindings.Clear();
            _bindings.AddRange(bindings.Where(b => !b.Key.IsEmpty));
            _force = forcePrintScreen;
            if (!_suspended) RegisterAll();
        }

        /// <summary>Pendant la saisie d'un raccourci dans les réglages : plus rien n'est intercepté.</summary>
        public bool Suspended
        {
            get => _suspended;
            set
            {
                if (_suspended == value) return;
                _suspended = value;
                if (value) UnregisterAll(); else RegisterAll();
            }
        }

        void RegisterAll()
        {
            bool needHook = _force && _bindings.Any(b => b.Key.IsPrintScreen);
            foreach (var b in _bindings)
            {
                b.NativeId = _nextId++;
                b.Registered = Native.RegisterHotKey(_source.Handle, b.NativeId, b.Key.NativeMods | Native.MOD_NOREPEAT, (uint)b.Key.Vk);
            }
            if (needHook && _hook == null)
            {
                _hook = new KeyboardHook(OnPrintScreen);
                if (!_hook.Start()) { _hook.Dispose(); _hook = null; Log.Write("Crochet clavier impossible : Impr. écran reste partagée."); }
            }
        }

        void UnregisterAll()
        {
            foreach (var b in _bindings.Where(x => x.Registered)) Native.UnregisterHotKey(_source.Handle, b.NativeId);
            foreach (var b in _bindings) b.Registered = false;
            _hook?.Dispose();
            _hook = null;
        }

        /// <summary>Retente les raccourcis refusés ; renvoie ceux qui viennent d'être obtenus.</summary>
        public List<Binding> RetryFailed()
        {
            var obtained = new List<Binding>();
            if (_suspended) return obtained;
            foreach (var b in _bindings.Where(x => !x.Registered))
            {
                if (Native.RegisterHotKey(_source.Handle, b.NativeId, b.Key.NativeMods | Native.MOD_NOREPEAT, (uint)b.Key.Vk))
                {
                    b.Registered = true;
                    obtained.Add(b);
                }
            }
            return obtained;
        }

        /// <summary>
        /// Une autre appli a pu poser son propre crochet après Kadr (le dernier posé passe en premier) :
        /// on repose le nôtre pour repasser devant.
        /// </summary>
        public void RefreshHook()
        {
            if (_hook == null || _suspended) return;
            _hook.Dispose();
            _hook = new KeyboardHook(OnPrintScreen);
            if (!_hook.Start()) { _hook.Dispose(); _hook = null; }
        }

        /// <summary>Appelé sur le fil du crochet : doit répondre très vite.</summary>
        bool OnPrintScreen(ModifierKeys mods)
        {
            if (_suspended) return false;
            var b = _bindings.FirstOrDefault(x => x.Key.IsPrintScreen && x.Key.Mods == mods);
            if (b == null) return false;
            _dispatcher.BeginInvoke(b.Action);
            return true;
        }

        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_HOTKEY && !_suspended)
            {
                int id = wParam.ToInt32();
                var b = _bindings.FirstOrDefault(x => x.NativeId == id && x.Registered);
                if (b != null)
                {
                    handled = true;
                    b.Action();
                }
            }
            return IntPtr.Zero;
        }

        /// <summary>Appli de capture connue qui tourne et réserve souvent Impr. écran.</summary>
        public static string FindConflictingApp()
        {
            foreach (var (process, label) in KnownCaptureApps)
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

        public static readonly (string Process, string Label)[] KnownCaptureApps =
        {
            ("ShareX", "ShareX"), ("Lightshot", "Lightshot"), ("Greenshot", "Greenshot"), ("Snagit32", "Snagit"),
            ("SnagitCapture", "Snagit"), ("PicPick", "PicPick"), ("flameshot", "Flameshot"), ("Gyazo", "Gyazo"),
            ("Monosnap", "Monosnap"), ("Screenpresso", "Screenpresso"), ("Snipaste", "Snipaste"), ("FSCapture", "FastStone Capture")
        };

        public void Dispose()
        {
            UnregisterAll();
            _bindings.Clear();
            _source.Dispose();
        }
    }

    /// <summary>Crochet clavier bas niveau limité à Impr. écran, sur un fil dédié avec sa propre boucle de messages.</summary>
    sealed class KeyboardHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_QUIT = 0x12;
        const int LLKHF_INJECTED = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public int vkCode, scanCode, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, x, y; }

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        readonly Func<ModifierKeys, bool> _onPrintScreen;
        readonly HookProc _proc;
        Thread _thread;
        uint _threadId;
        IntPtr _hook;
        bool _swallowedDown, _down;

        public KeyboardHook(Func<ModifierKeys, bool> onPrintScreen)
        {
            _onPrintScreen = onPrintScreen;
            _proc = Proc;
        }

        public bool Start()
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
                ready.Set();
                if (_hook == IntPtr.Zero) return;
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0) { }
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }) { IsBackground = true, Name = "Kadr Impr. écran", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            ready.Wait(2000);
            return _hook != IntPtr.Zero;
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (k.vkCode == Native.VK_SNAPSHOT && (k.flags & LLKHF_INJECTED) == 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (_down) return _swallowedDown ? (IntPtr)1 : CallNextHookEx(_hook, code, wParam, lParam); // répétition
                        _down = true;
                        var mods = ModifierKeys.None;
                        if (Down(0x11)) mods |= ModifierKeys.Control;
                        if (Down(0x10)) mods |= ModifierKeys.Shift;
                        if (Down(0x12)) mods |= ModifierKeys.Alt;
                        if (Down(0x5B) || Down(0x5C)) mods |= ModifierKeys.Windows;
                        _swallowedDown = _onPrintScreen(mods);
                        if (_swallowedDown) return (IntPtr)1;
                    }
                    else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                    {
                        bool swallow = _swallowedDown;
                        _down = _swallowedDown = false;
                        if (swallow) return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(1000);
            _threadId = 0;
        }
    }
}
