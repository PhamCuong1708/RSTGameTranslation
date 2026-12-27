using System;
using System.Runtime.InteropServices;

namespace RSTGameTranslation
{
    public class MouseManager
    {
        private static MouseManager? _instance;

        [DllImport("user32.dll")]
        private static extern int ShowCursor(bool bShow);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private const int WH_MOUSE_LL = 14;
        private const int WM_MBUTTONDOWN = 0x0207;
        private const int WM_MBUTTONUP = 0x0208;
        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;
        private const int XBUTTON1 = 0x0001;
        private const int XBUTTON2 = 0x0002;

        private const int VK_CONTROL = 0x11;
        private const int VK_MENU = 0x12; // Alt
        private const int VK_SHIFT = 0x10;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        private LowLevelMouseProc? _mouseProc;
        private IntPtr _mouseHookHandle = IntPtr.Zero;

        private string? _activeMouseButton; // "MOUSE_MIDDLE", "MOUSE_X1", "MOUSE_X2", or null if keyboard trigger
        private bool _reqCtrl;
        private bool _reqAlt;
        private bool _reqShift;

        private string? _swallowPendingUpButton;
        private long _lastTriggerTick;
        private bool _forceMouseCursorToAlwaysBeVisibleSystemWide = true;

        /// <summary>
        /// When true, the next Middle / Mouse4 / Mouse5 click is captured for Settings instead of triggering region select.
        /// </summary>
        public volatile bool IsCapturingTrigger;

        /// <summary>
        /// Fired when a mouse button (+ optional modifiers) is captured while IsCapturingTrigger is true.
        /// </summary>
        public event Action<string>? TriggerCaptured;

        /// <summary>
        /// Fired globally when the configured mouse trigger is clicked.
        /// Consumers MUST dispatch UI work asynchronously so the low-level mouse hook never blocks.
        /// </summary>
        public event EventHandler? MiddleButtonRegionTriggerRequested;

        public static MouseManager Instance
        {
            get
            {
                _instance ??= new MouseManager();
                return _instance;
            }
        }

        private MouseManager()
        {
            string forceCursorValue = ConfigManager.Instance.GetValue(
                ConfigManager.FORCE_CURSOR_VISIBLE, "true");
            _forceMouseCursorToAlwaysBeVisibleSystemWide = forceCursorValue.ToLower() == "true";
            ApplyRegionTriggerBinding(ConfigManager.Instance.GetRegionTriggerBinding());
        }

        public void Initialize()
        {
            ApplyRegionTriggerBinding(ConfigManager.Instance.GetRegionTriggerBinding());
            if (_mouseHookHandle == IntPtr.Zero)
            {
                InstallMouseHook();
            }
        }

        public void ApplyRegionTriggerBinding(string? binding)
        {
            _activeMouseButton = null;
            _reqCtrl = false;
            _reqAlt = false;
            _reqShift = false;

            if (!ConfigManager.IsMouseTriggerBinding(binding))
                return;

            string[] parts = (binding ?? string.Empty).Trim().ToUpperInvariant()
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            foreach (string part in parts)
            {
                switch (part)
                {
                    case "CTRL": _reqCtrl = true; break;
                    case "ALT": _reqAlt = true; break;
                    case "SHIFT": _reqShift = true; break;
                    case "MOUSE_MIDDLE":
                    case "MOUSE_X1":
                    case "MOUSE_X2":
                        _activeMouseButton = part;
                        break;
                }
            }
        }

        public void Cleanup()
        {
            if (_mouseHookHandle != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
            }
        }

        private void InstallMouseHook()
        {
            try
            {
                _mouseProc = new LowLevelMouseProc(MouseHookCallback);
                IntPtr moduleHandle = GetModuleHandle(null);
                _mouseHookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
                if (_mouseHookHandle == IntPtr.Zero)
                {
                    Console.WriteLine("Failed to install mouse hook: " + Marshal.GetLastWin32Error());
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error installing mouse hook: {ex.Message}");
            }
        }

        private static bool IsKeyDown(int vKey) => (GetAsyncKeyState(vKey) & 0x8000) != 0;

        private static string BuildBindingWithCurrentModifiers(string mouseButton)
        {
            var parts = new System.Collections.Generic.List<string>(4);
            if (IsKeyDown(VK_CONTROL)) parts.Add("CTRL");
            if (IsKeyDown(VK_MENU)) parts.Add("ALT");
            if (IsKeyDown(VK_SHIFT)) parts.Add("SHIFT");
            parts.Add(mouseButton);
            return string.Join("+", parts);
        }

        private static string? IdentifyMouseButton(int msg, IntPtr lParam, out bool isDown)
        {
            isDown = false;
            if (msg == WM_MBUTTONDOWN)
            {
                isDown = true;
                return "MOUSE_MIDDLE";
            }
            if (msg == WM_MBUTTONUP)
            {
                return "MOUSE_MIDDLE";
            }
            if (msg == WM_XBUTTONDOWN || msg == WM_XBUTTONUP)
            {
                isDown = msg == WM_XBUTTONDOWN;
                var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                int xBtn = (int)((info.mouseData >> 16) & 0xFFFF);
                if (xBtn == XBUTTON1) return "MOUSE_X1";
                if (xBtn == XBUTTON2) return "MOUSE_X2";
            }
            return null;
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    string? btn = IdentifyMouseButton(msg, lParam, out bool isDown);
                    if (btn != null)
                    {
                        // 1) Settings capture mode: capture any Middle / Mouse4 / Mouse5 (+ modifiers)
                        if (IsCapturingTrigger)
                        {
                            if (isDown)
                            {
                                _swallowPendingUpButton = btn;
                                IsCapturingTrigger = false;
                                string captured = BuildBindingWithCurrentModifiers(btn);
                                TriggerCaptured?.Invoke(captured);
                                return (IntPtr)1;
                            }
                            if (_swallowPendingUpButton == btn)
                            {
                                _swallowPendingUpButton = null;
                                return (IntPtr)1;
                            }
                        }

                        // 2) Normal active trigger mode
                        if (_activeMouseButton != null && btn == _activeMouseButton)
                        {
                            if (isDown)
                            {
                                bool modsMatch =
                                    (!_reqCtrl || IsKeyDown(VK_CONTROL)) &&
                                    (!_reqAlt || IsKeyDown(VK_MENU)) &&
                                    (!_reqShift || IsKeyDown(VK_SHIFT));

                                if (modsMatch)
                                {
                                    _swallowPendingUpButton = btn;
                                    long now = Environment.TickCount64;
                                    if (now - _lastTriggerTick >= 200)
                                    {
                                        _lastTriggerTick = now;
                                        MiddleButtonRegionTriggerRequested?.Invoke(this, EventArgs.Empty);
                                    }
                                    return (IntPtr)1;
                                }
                            }
                            else if (_swallowPendingUpButton == btn)
                            {
                                _swallowPendingUpButton = null;
                                return (IntPtr)1;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in mouse hook callback: {ex.Message}");
            }

            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        public void ShowMouseCursor()
        {
            ShowCursor(true);
        }

        public bool ForceVisibilityEnabled => _forceMouseCursorToAlwaysBeVisibleSystemWide;
    }
}
