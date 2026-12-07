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
    /// Raccourcis globaux. RegisterHotKey pour tous, plus un crochet clavier bas niveau :
    /// <list type="bullet">
    /// <item>Impr. écran, sous toutes ses formes (seule, avec Ctrl, Maj, Alt ou Win) : la touche n'arrive plus
    /// à Windows ni aux autres applis (ShareX, Lightshot, Outil Capture), Kadr est le seul à s'en servir ;</item>
    /// <item>Win+Maj+S : ouvre Kadr au lieu de l'Outil Capture de Windows.</item>
    /// </list>
    /// Le crochet voit les touches avant les raccourcis des autres applis. Il tourne sur son propre fil
    /// pour ne jamais ralentir le clavier.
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

        /// <summary>Ce que le crochet fait d'une touche (testable sans clavier).</summary>
        public enum HookDecision { PassThrough, Binding, RegionFallback, FullScreenFallback, WinShiftS }

        readonly HwndSource _source;
        readonly Dispatcher _dispatcher;
        readonly List<Binding> _bindings = new List<Binding>();
        KeyboardHook _hook;
        bool _force, _winShiftS, _suspended;
        int _nextId = 1;

        /// <summary>Impr. écran sans raccourci propre (Alt+Impr. écran…) : capture de zone.</summary>
        public Action RegionFallback;
        /// <summary>Win+Impr. écran : écran entier.</summary>
        public Action FullScreenFallback;
        /// <summary>Win+Maj+S.</summary>
        public Action WinShiftSAction;

        public HotkeyManager()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            var p = new HwndSourceParameters("KadrHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = Native.HWND_MESSAGE };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        public IReadOnlyList<Binding> Bindings => _bindings;

        /// <summary>Raccourcis inactifs : refusés par Windows et non couverts par le crochet.</summary>
        public IEnumerable<Binding> Failed => _bindings.Where(b => !b.Key.IsEmpty && !IsActive(b));

        public bool HookActive => _hook != null;

        public bool IsActive(Binding b) => b.Registered || (b.Key.IsPrintScreen && _hook != null && _force);

        public bool IsActive(string id) => _bindings.Any(b => b.Id == id && IsActive(b));

        /// <summary>Remplace tous les raccourcis.</summary>
        public void SetBindings(IEnumerable<Binding> bindings, bool forcePrintScreen, bool replaceWinShiftS)
        {
            UnregisterAll();
            _bindings.Clear();
            _bindings.AddRange(bindings.Where(b => !b.Key.IsEmpty));
            _force = forcePrintScreen;
            _winShiftS = replaceWinShiftS;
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
            foreach (var b in _bindings)
            {
                b.NativeId = _nextId++;
                // Avec le crochet, Impr. écran est gérée par lui seul (sinon la capture partirait deux fois).
                if (b.Key.IsPrintScreen && _force) { b.Registered = false; continue; }
                b.Registered = Native.RegisterHotKey(_source.Handle, b.NativeId, b.Key.NativeMods | Native.MOD_NOREPEAT, (uint)b.Key.Vk);
            }
            if ((_force || _winShiftS) && _hook == null) StartHook();
        }

        void StartHook()
        {
            _hook = new KeyboardHook(OnHookKey);
            if (!_hook.Start())
            {
                _hook.Dispose();
                _hook = null;
                Log.Write("Crochet clavier impossible : Impr. écran passe par RegisterHotKey.");
                foreach (var b in _bindings.Where(x => x.Key.IsPrintScreen && !x.Registered))
                    b.Registered = Native.RegisterHotKey(_source.Handle, b.NativeId, b.Key.NativeMods | Native.MOD_NOREPEAT, (uint)b.Key.Vk);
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
            foreach (var b in _bindings.Where(x => !x.Registered && !(x.Key.IsPrintScreen && _hook != null && _force)))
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
            _hook = null;
            StartHook();
        }

        /// <summary>Décision du crochet pour une touche enfoncée.</summary>
        public static HookDecision Decide(int vk, ModifierKeys mods, IEnumerable<Hotkey> printScreenBindings, bool force, bool winShiftS)
        {
            if (vk == Native.VK_SNAPSHOT)
            {
                if (!force) return HookDecision.PassThrough;
                if (printScreenBindings.Any(h => h.IsPrintScreen && h.Mods == mods)) return HookDecision.Binding;
                return (mods & ModifierKeys.Windows) != 0 ? HookDecision.FullScreenFallback : HookDecision.RegionFallback;
            }
            if (vk == 0x53 && winShiftS && mods == (ModifierKeys.Windows | ModifierKeys.Shift)) return HookDecision.WinShiftS;
            return HookDecision.PassThrough;
        }

        /// <summary>Appelé sur le fil du crochet : doit répondre très vite. Vrai = la touche est avalée.</summary>
        bool OnHookKey(int vk, ModifierKeys mods)
        {
            if (_suspended) return false;
            var decision = Decide(vk, mods, _bindings.Select(b => b.Key), _force, _winShiftS);
            Action action = decision switch
            {
                HookDecision.Binding => _bindings.First(b => b.Key.IsPrintScreen && b.Key.Mods == mods).Action,
                HookDecision.RegionFallback => RegionFallback,
                HookDecision.FullScreenFallback => FullScreenFallback ?? RegionFallback,
                HookDecision.WinShiftS => WinShiftSAction ?? RegionFallback,
                _ => null
            };
            if (decision == HookDecision.PassThrough) return false;
            if (action != null) _dispatcher.BeginInvoke(action);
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

    /// <summary>
    /// Crochet clavier bas niveau sur un fil dédié avec sa propre boucle de messages. Il ne regarde que
    /// Impr. écran et la lettre S (pour Win+Maj+S). Quand il avale une touche pendant que Win est enfoncée,
    /// il envoie une touche neutre pour que Windows n'ouvre pas le menu Démarrer au relâchement de Win.
    /// </summary>
    sealed class KeyboardHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_QUIT = 0x12;
        const int WM_APP_MASK = 0x8001;
        const int LLKHF_INJECTED = 0x10;
        const int VK_S = 0x53, VK_MASK = 0xE8; // 0xE8 : code non attribué, sans effet

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public int vkCode, scanCode, flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public int time, x, y; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public short wVk, wScan; public int dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct INPUT { [FieldOffset(0)] public int type; [FieldOffset(8)] public KEYBDINPUT ki; }

        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        readonly Func<int, ModifierKeys, bool> _onKey;
        readonly HookProc _proc;
        Thread _thread;
        uint _threadId;
        IntPtr _hook;
        readonly HashSet<int> _swallowed = new HashSet<int>();
        readonly HashSet<int> _down = new HashSet<int>();

        public KeyboardHook(Func<int, ModifierKeys, bool> onKey)
        {
            _onKey = onKey;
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
                while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
                    if (msg.message == WM_APP_MASK) SendMask();
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }) { IsBackground = true, Name = "Kadr clavier", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            ready.Wait(2000);
            return _hook != IntPtr.Zero;
        }

        static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        /// <summary>Touche neutre : Windows ne prend plus le relâchement de Win pour « ouvrir Démarrer ».</summary>
        static void SendMask()
        {
            var inputs = new[]
            {
                new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_MASK } },
                new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_MASK, dwFlags = 2 } }
            };
            SendInput(2, inputs, Marshal.SizeOf<INPUT>());
        }

        IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                var k = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if ((k.vkCode == Native.VK_SNAPSHOT || k.vkCode == VK_S) && (k.flags & LLKHF_INJECTED) == 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (_down.Contains(k.vkCode)) // répétition automatique
                            return _swallowed.Contains(k.vkCode) ? (IntPtr)1 : CallNextHookEx(_hook, code, wParam, lParam);
                        _down.Add(k.vkCode);
                        var mods = ModifierKeys.None;
                        if (Down(0x11)) mods |= ModifierKeys.Control;
                        if (Down(0x10)) mods |= ModifierKeys.Shift;
                        if (Down(0x12)) mods |= ModifierKeys.Alt;
                        if (Down(0x5B) || Down(0x5C)) mods |= ModifierKeys.Windows;
                        if (_onKey(k.vkCode, mods))
                        {
                            _swallowed.Add(k.vkCode);
                            if ((mods & ModifierKeys.Windows) != 0) PostThreadMessage(_threadId, WM_APP_MASK, IntPtr.Zero, IntPtr.Zero);
                            return (IntPtr)1;
                        }
                    }
                    else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                    {
                        _down.Remove(k.vkCode);
                        if (_swallowed.Remove(k.vkCode)) return (IntPtr)1;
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
