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
    /// <summary>A keyboard shortcut: modifiers + key (Windows virtual-key code).</summary>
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

        /// <summary>Reads "Ctrl+Alt+K", "Shift+PrintScreen"… (the form stored in the settings).</summary>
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

        /// <summary>Stored form (stable, in English).</summary>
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

        /// <summary>Displayed form (in French).</summary>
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
    /// Global shortcuts. RegisterHotKey for all of them, plus a low-level keyboard hook that runs first:
    /// <list type="bullet">
    /// <item>Print Screen, in every form (alone, with Ctrl, Shift, Alt or Win): the key no longer reaches
    /// Windows or other apps (ShareX, Lightshot, Snipping Tool), Kadr is the only one using it;</item>
    /// <item>Win+Shift+S: opens Kadr instead of the Windows Snipping Tool;</item>
    /// <item>every other Kadr shortcut (Ctrl+Alt+S…): an app listening to the keyboard (Discord, mouse or
    /// gaming software…) can swallow it before Windows hands it to Kadr.</item>
    /// </list>
    /// The hook sees keys before other apps as long as it is the last one installed: Kadr reinstalls it
    /// regularly. It runs on its own thread so it never slows the keyboard down.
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

        /// <summary>What the hook does with a key (testable without a keyboard).</summary>
        public enum HookDecision { PassThrough, Binding, RegionFallback, FullScreenFallback, WinShiftS }

        readonly HwndSource _source;
        readonly Dispatcher _dispatcher;
        readonly List<Binding> _bindings = new List<Binding>();
        KeyboardHook _hook;
        /// <summary>Copy of the shortcuts read by the hook thread (replaced as a whole, never mutated).</summary>
        volatile Hotkey[] _hookKeys = new Hotkey[0];
        bool _force, _winShiftS, _suspended;
        int _nextId = 1;

        /// <summary>Print Screen without a shortcut of its own (Alt+Print Screen…): area capture.</summary>
        public Action RegionFallback;
        /// <summary>Win+Print Screen: full screen.</summary>
        public Action FullScreenFallback;
        /// <summary>Win+Maj+S.</summary>
        public Action WinShiftSAction;

        /// <summary>Ids of the shortcuts without a setting of their own, for the test mode and the log.</summary>
        public const string FallbackRegion = "repli.zone", FallbackFullScreen = "repli.ecran", WinShiftSId = "win-maj-s";

        /// <summary>
        /// Settings test mode: each received shortcut is reported (id, keys received) instead of being run.
        /// </summary>
        public Action<string, Hotkey> TestSink;

        public HotkeyManager()
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            var p = new HwndSourceParameters("KadrHotkeys") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = Native.HWND_MESSAGE };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        public IReadOnlyList<Binding> Bindings => _bindings;

        /// <summary>Inactive shortcuts: refused by Windows and not covered by the hook.</summary>
        public IEnumerable<Binding> Failed => _bindings.Where(b => !b.Key.IsEmpty && !IsActive(b));

        public bool HookActive => _hook != null;

        /// <summary>Does Kadr's hook take this shortcut itself (before other apps)?</summary>
        bool Hooked(Binding b) => _hook != null && (!b.Key.IsPrintScreen || _force);

        public bool IsActive(Binding b) => b.Registered || Hooked(b);

        /// <summary>Shortcut that works, but that another app also reserved: Kadr goes first.</summary>
        public bool IsShared(Binding b) => !b.Registered && Hooked(b) && !b.Key.IsPrintScreen;

        public bool IsShared(string id) => _bindings.Any(b => b.Id == id && IsShared(b));

        public bool IsActive(string id) => _bindings.Any(b => b.Id == id && IsActive(b));

        /// <summary>Replaces all the shortcuts.</summary>
        public void SetBindings(IEnumerable<Binding> bindings, bool forcePrintScreen, bool replaceWinShiftS)
        {
            UnregisterAll();
            _bindings.Clear();
            _bindings.AddRange(bindings.Where(b => !b.Key.IsEmpty));
            _hookKeys = _bindings.Select(b => b.Key).ToArray();
            _force = forcePrintScreen;
            _winShiftS = replaceWinShiftS;
            if (!_suspended) RegisterAll();
        }

        /// <summary>While a shortcut is being typed in the settings: nothing is intercepted.</summary>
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
                // With the hook, Print Screen is handled by it alone (otherwise the capture would start twice).
                if (b.Key.IsPrintScreen && _force) { b.Registered = false; continue; }
                b.Registered = Native.RegisterHotKey(_source.Handle, b.NativeId, b.Key.NativeMods | Native.MOD_NOREPEAT, (uint)b.Key.Vk);
            }
            if (_hook == null) StartHook();
        }

        void StartHook()
        {
            _hook = NewHook();
            if (_hook == null)
            {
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

        /// <summary>Retries the refused shortcuts; returns the ones just obtained.</summary>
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
        /// Another app may have installed its own hook after Kadr (the last one installed runs first):
        /// ours is reinstalled to get back in front.
        /// </summary>
        public void RefreshHook()
        {
            if (_hook == null || _suspended || _hook.Busy) return; // a key is held: wait until it is released
            // The new one first, then the old one: no key slips through in between.
            var fresh = NewHook();
            if (fresh == null) return;
            var old = _hook;
            _hook = fresh;
            old.Dispose();
        }

        KeyboardHook NewHook()
        {
            var h = new KeyboardHook(OnHookKey, vk => vk == Native.VK_SNAPSHOT || vk == 0x53 || _hookKeys.Any(k => k.Vk == vk));
            if (h.Start()) return h;
            h.Dispose();
            return null;
        }

        /// <summary>Hook decision for a pressed key.</summary>
        public static HookDecision Decide(int vk, ModifierKeys mods, IEnumerable<Hotkey> bindings, bool force, bool winShiftS)
        {
            if (vk == Native.VK_SNAPSHOT)
            {
                if (!force) return HookDecision.PassThrough;
                if (bindings.Any(h => h.IsPrintScreen && h.Mods == mods)) return HookDecision.Binding;
                return (mods & ModifierKeys.Windows) != 0 ? HookDecision.FullScreenFallback : HookDecision.RegionFallback;
            }
            if (bindings.Any(h => h.Vk == vk && h.Mods == mods)) return HookDecision.Binding;
            if (vk == 0x53 && winShiftS && mods == (ModifierKeys.Windows | ModifierKeys.Shift)) return HookDecision.WinShiftS;
            return HookDecision.PassThrough;
        }

        /// <summary>Called on the hook thread: must answer very fast. True = the key is swallowed.</summary>
        bool OnHookKey(int vk, ModifierKeys mods)
        {
            if (_suspended) return false;
            var keys = _hookKeys;
            var decision = Decide(vk, mods, keys, _force, _winShiftS);
            if (decision == HookDecision.PassThrough) return false;
            var binding = decision == HookDecision.Binding ? _bindings.ToArray().FirstOrDefault(b => b.Key.Vk == vk && b.Key.Mods == mods) : null;
            if (decision == HookDecision.Binding && binding == null) return false;
            string id = binding?.Id ?? decision switch
            {
                HookDecision.RegionFallback => FallbackRegion,
                HookDecision.FullScreenFallback => FallbackFullScreen,
                _ => WinShiftSId
            };
            Action action = binding?.Action ?? decision switch
            {
                HookDecision.RegionFallback => RegionFallback,
                HookDecision.FullScreenFallback => FullScreenFallback ?? RegionFallback,
                _ => WinShiftSAction ?? RegionFallback
            };
            var received = new Hotkey(mods, vk);
            _dispatcher.BeginInvoke(new Action(() => Fire(id, received, action)));
            return true;
        }

        /// <summary>On the UI thread: runs the action (or reports it in test mode) and logs it.</summary>
        void Fire(string id, Hotkey received, Action action)
        {
            Log.Write($"Raccourci reçu : {received.Display} → {id}" + (TestSink != null ? " (mode test)" : ""));
            if (TestSink != null) { TestSink(id, received); return; }
            action?.Invoke();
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
                    Fire(b.Id, b.Key, b.Action);
                }
            }
            return IntPtr.Zero;
        }

        /// <summary>Known capture app that is running and often reserves Print Screen.</summary>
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
    /// Low-level keyboard hook on a dedicated thread with its own message loop. It only looks at the keys of
    /// Kadr's shortcuts, Print Screen and the letter S (for Win+Shift+S). When it swallows a key while Win is held,
    /// it sends a neutral key so that Windows does not open the Start menu when Win is released.
    /// </summary>
    sealed class KeyboardHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105, WM_QUIT = 0x12;
        const int WM_APP_MASK = 0x8001;
        const int LLKHF_INJECTED = 0x10, LLKHF_EXTENDED = 0x01;
        /// <summary>Marker of keys simulated by the shortcut test: handled like real keys.</summary>
        public static readonly IntPtr TestMarker = (IntPtr)0x4B414452;
        const int VK_S = 0x53, VK_MASK = 0xE8; // 0xE8: unassigned code, no effect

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
        readonly Func<int, bool> _watched;
        readonly HookProc _proc;
        Thread _thread;
        uint _threadId;
        IntPtr _hook;
        readonly HashSet<int> _swallowed = new HashSet<int>();
        readonly HashSet<int> _down = new HashSet<int>();
        // Shift as seen by Kadr. Many keyboards surround Print Screen with "fake" (extended) Shift events:
        // a fake release when Shift is held, a fake press when it is not.
        bool _shiftReal, _lastShiftFake;

        public KeyboardHook(Func<int, ModifierKeys, bool> onKey, Func<int, bool> watched = null)
        {
            _onKey = onKey;
            _watched = watched ?? (vk => vk == Native.VK_SNAPSHOT || vk == VK_S);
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

        /// <summary>A watched key is down (its release must come back to this hook).</summary>
        public bool Busy => _down.Count > 0;

        /// <summary>Neutral key: Windows no longer takes the release of Win as "open Start".</summary>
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
                bool injected = (k.flags & LLKHF_INJECTED) != 0 && k.extra != TestMarker;
                if (k.vkCode == 0x10 || k.vkCode == 0xA0 || k.vkCode == 0xA1) TrackShift(k, wParam.ToInt32());
                if (!injected && (_down.Contains(k.vkCode) || _watched(k.vkCode)))
                {
                    int msg = wParam.ToInt32();
                    if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        if (_down.Contains(k.vkCode)) // auto-repeat
                            return _swallowed.Contains(k.vkCode) ? (IntPtr)1 : CallNextHookEx(_hook, code, wParam, lParam);
                        _down.Add(k.vkCode);
                        var mods = ModifierKeys.None;
                        if (Down(0x11)) mods |= ModifierKeys.Control;
                        if (ShiftHeld()) mods |= ModifierKeys.Shift;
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

        void TrackShift(KBDLLHOOKSTRUCT k, int msg)
        {
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool fake = (k.flags & LLKHF_EXTENDED) != 0; // the real Shift is never "extended"
            _lastShiftFake = fake;
            if (!fake) _shiftReal = down;
        }

        bool ShiftHeld() => ShiftHeld(Down(0x10));

        /// <summary>Shift really held, despite the fake Shift events sent around Print Screen (async: state according to Windows).</summary>
        bool ShiftHeld(bool async)
        {
            // Missed release (locked session…): Windows says "released" with no fake Shift involved.
            if (_shiftReal && !async && !_lastShiftFake) _shiftReal = false;
            return _shiftReal || (async && !_lastShiftFake);
        }

        /// <summary>For the tests: the Shift decision, from the received events.</summary>
        internal static bool TestShift(bool asyncShift, params (bool Down, bool Fake)[] events)
        {
            var h = new KeyboardHook((_, _) => false);
            foreach (var (down, fake) in events)
                h.TrackShift(new KBDLLHOOKSTRUCT { vkCode = 0xA0, scanCode = 0x2A, flags = fake ? LLKHF_EXTENDED : 0 }, down ? WM_KEYDOWN : WM_KEYUP);
            return h.ShiftHeld(asyncShift);
        }

        public void Dispose()
        {
            if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread?.Join(1000);
            _threadId = 0;
        }
    }
}
