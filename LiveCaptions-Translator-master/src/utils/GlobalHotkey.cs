using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// A global hotkey that can be pressed while another application has
    /// the focus, so the user can translate the current selection without
    /// switching to Now first.
    ///
    /// This is the "selection translation" trigger of pot and
    /// CopyTranslator. RegisterHotKey is the only reliable way to receive
    /// a key combination system-wide without installing a keyboard hook.
    /// </summary>
    public sealed class GlobalHotkey : IDisposable
    {
        /// <summary>
        /// Diagnostic sink. The application points this at its crash log;
        /// tests and tools leave it unset.
        /// </summary>
        public static Action<string>? Trace { get; set; }

        private static void Log(string message) => Trace?.Invoke(message);

        private const int WM_HOTKEY = 0x0312;
        private const int WM_QUIT = 0x0012;

        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_NOREPEAT = 0x4000;

        /// <summary>Alt modifier flag for the global hotkey.</summary>
        public const uint ModAlt = MOD_ALT;

        /// <summary>Control modifier flag for the global hotkey.</summary>
        public const uint ModControl = MOD_CONTROL;

        /// <summary>Shift modifier flag for the global hotkey.</summary>
        public const uint ModShift = MOD_SHIFT;

        /// <summary>Virtual key code for the letter D.</summary>
        public const uint VK_D = 0x44;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private readonly WndProcDelegate callback;
        private readonly Thread messageThread;
        private volatile bool running;
        private volatile uint threadId;
        private readonly uint modifiers;
        private readonly uint virtualKey;
        private bool registered;

        /// <summary>Raised on a background thread when the hotkey fires.</summary>
        public event Action? Pressed;

        /// <param name="modifiers">Combination of MOD_* flags.</param>
        /// <param name="virtualKey">A virtual key code, e.g. VK_D.</param>
        public GlobalHotkey(uint modifiers, uint virtualKey)
        {
            this.modifiers = modifiers;
            this.virtualKey = virtualKey;
            callback = WndProc;
            messageThread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "GlobalHotkeyThread",
            };
        }

        public bool IsRunning => running;

        public bool Start()
        {
            if (running)
                return true;
            running = true;
            messageThread.Start();
            // Give the thread a moment to create the window and register.
            Thread.Sleep(200);
            return registered;
        }

        public void Stop()
        {
            if (!running)
                return;
            running = false;
            if (threadId != 0)
                PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }

        private void MessageLoop()
        {
            try
            {
                RunMessageLoop();
            }
            catch (Exception ex)
            {
                Log("GlobalHotkey: message loop crashed: " + ex);
            }
        }

        private void RunMessageLoop()
        {
            threadId = GetCurrentThreadId();
            IntPtr hwnd = CreateMessageOnlyWindow(callback);

            // ID_HOTKEY = 1: any id works as long as it is unique in the
            // process.
            registered = RegisterHotKey(hwnd, 1, modifiers | MOD_NOREPEAT, virtualKey);
            Log(registered
                ? "GlobalHotkey: registered Ctrl+Alt+D"
                : "GlobalHotkey: RegisterHotKey failed, error " + Marshal.GetLastWin32Error());

            while (running)
            {
                Msg msg = default;
                int result = GetMessage(ref msg, IntPtr.Zero, 0, 0);
                if (result <= 0)
                    break;
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            if (registered)
            {
                UnregisterHotKey(hwnd, 1);
                registered = false;
            }
            DestroyWindow(hwnd);
        }

        private IntPtr WndProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_HOTKEY)
            {
                try
                {
                    Log("GlobalHotkey: pressed");
                    Pressed?.Invoke();
                }
                catch
                {
                    // Never let an exception kill the message pump.
                }
                return IntPtr.Zero;
            }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        public void Dispose()
        {
            Stop();
            GC.SuppressFinalize(this);
        }

        // -----------------------------------------------------------------
        // Interop
        // -----------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct Msg
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public int cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetMessage(ref Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr DispatchMessage(ref Msg lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr TranslateMessage(ref Msg lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessage(uint idThread, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(
            uint dwExStyle, string lpClassName, string? lpWindowName,
            uint dwStyle, int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        private static IntPtr CreateMessageOnlyWindow(WndProcDelegate proc)
        {
            WNDCLASSEX wc = new();
            wc.cbSize = Marshal.SizeOf<WNDCLASSEX>();
            wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
            wc.hInstance = GetModuleHandle(null);
            wc.lpszClassName = "NowGlobalHotkey";

            if (RegisterClassEx(ref wc) == 0)
            {
                int err = Marshal.GetLastWin32Error();
                if (err != 1410)   // ERROR_CLASS_ALREADY_EXISTS
                    return IntPtr.Zero;
            }

            return CreateWindowEx(
                0, "NowGlobalHotkey", null, 0,
                0, 0, 0, 0,
                new IntPtr(-3),   // HWND_MESSAGE
                IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        }
    }
}
