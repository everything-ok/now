using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    /// <summary>
    /// The system tray icon.
    ///
    /// A resident tool without a tray entry cannot be reached when the
    /// ball is hidden or covered, so this is the always-available
    /// control surface: pause, speech, clipboard watch, auto start, the
    /// config panel and the exit - every switch one or two clicks away.
    ///
    /// The native part is a plain Shell_NotifyIcon on a message-only
    /// window of its own thread (the same pattern as the clipboard
    /// watcher); the menu is a WPF ContextMenu shown on the UI thread at
    /// the cursor position. No WinForms dependency, which would drag its
    /// global using namespaces into every WPF file.
    /// </summary>
    public sealed class TrayIcon : IDisposable
    {
        /// <summary>Diagnostic sink, wired to the application trace.</summary>
        public static Action<string>? Trace { get; set; }

        // -----------------------------------------------------------------
        // Native tray plumbing
        // -----------------------------------------------------------------

        private const uint WM_APP_TRAY = 0x8001;   // the callback message
        private const uint NIM_ADD = 0;
        private const uint NIM_MODIFY = 1;
        private const uint NIM_DELETE = 2;
        private const uint NIF_MESSAGE = 0x1;
        private const uint NIF_ICON = 0x2;
        private const uint NIF_TIP = 0x4;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NOTIFYICONDATA
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szInfo;
            public uint uVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string szInfoTitle;
            public uint dwInfoFlags;

            // guidItem (16 bytes): the struct is defined up to the Vista
            // layout even though the GUID is unused; the service checks
            // the declared size against the full struct.
            public ulong guidItem1;
            public ulong guidItem2;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr ExtractAssociatedIcon(IntPtr hInst, string iconPath, ref ushort iconIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string name);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT point);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        private WndProcDelegate? callback;
        private IntPtr window;
        private IntPtr hIcon;
        private uint taskbarCreatedMessage;
        private Thread? messageThread;
        private uint threadId;
        private readonly NOTIFYICONDATA data = new()
        {
            cbSize = 0,   // set before use
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_APP_TRAY,
        };

        // -----------------------------------------------------------------
        // The menu (WPF, lives on the UI thread)
        // -----------------------------------------------------------------

        private readonly ContextMenu menu;
        private readonly Dispatcher uiDispatcher;

        public TrayIcon()
        {
            uiDispatcher = Dispatcher.CurrentDispatcher;

            menu = BuildMenu();

            messageThread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "TrayIconThread",
            };
            messageThread.SetApartmentState(ApartmentState.STA);
            messageThread.Start();
        }

        /// <summary>
        /// The tray menu. Every checkable entry syncs with the live state
        /// each time the menu opens (<see cref="RefreshChecks"/>), so a
        /// stale check mark is impossible.
        /// </summary>
        private ContextMenu BuildMenu()
        {
            var menu = new ContextMenu();

            menu.Items.Add(Checkable("暂停翻译", "pause"));
            menu.Items.Add(Checkable("朗读译文", "speech"));
            menu.Items.Add(Checkable("复制即翻译", "clipboard"));
            menu.Items.Add(Checkable("开机自启", "autostart"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Action("配置面板", () => FloatingBallWindow.ToggleConfig()));
            menu.Items.Add(Action("历史记录", () => new HistoryWindow().Show()));
            menu.Items.Add(new Separator());
            menu.Items.Add(Action("退出", () => System.Windows.Application.Current.Shutdown()));

            menu.Opened += (s, e) => RefreshChecks();
            return menu;
        }

        private static MenuItem Checkable(string header, string tag)
        {
            var item = new MenuItem
            {
                Header = header,
                Tag = tag,
                IsCheckable = true,
            };
            item.Click += (s, e) => OnMenuClick(tag);
            return item;
        }

        private static MenuItem Action(string header, Action onClick)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => onClick();
            return item;
        }

        /// <summary>
        /// The switch behind a checkable entry. The check mark itself is
        /// set by <see cref="RefreshChecks"/> when the menu reopens.
        /// </summary>
        private static void OnMenuClick(string tag)
        {
            switch (tag)
            {
                case "pause":
                    Translator.LogOnlyFlag = !Translator.LogOnlyFlag;
                    App.Tray?.UpdateTooltip();
                    TranslationFeatures.ShowMessage(
                        Translator.LogOnlyFlag ? "已暂停翻译" : "已恢复翻译", SnackbarType.Info);
                    break;

                case "speech":
                    if (Translator.Setting == null) return;
                    Translator.Setting.SpeechOutputEnabled = !Translator.Setting.SpeechOutputEnabled;
                    if (!Translator.Setting.SpeechOutputEnabled)
                        SpeechService.Stop();
                    TranslationFeatures.ShowMessage(
                        Translator.Setting.SpeechOutputEnabled ? "已开启朗读" : "已关闭朗读", SnackbarType.Info);
                    break;

                case "clipboard":
                    if (Translator.Setting == null) return;
                    Translator.Setting.ClipboardWatchEnabled = !Translator.Setting.ClipboardWatchEnabled;
                    TranslationFeatures.ShowMessage(
                        Translator.Setting.ClipboardWatchEnabled ? "已开启复制即翻译" : "已关闭复制即翻译",
                        SnackbarType.Info);
                    break;

                case "autostart":
                    if (Translator.Setting == null) return;
                    bool wanted = !Translator.Setting.AutoStart;
                    AutoStart.SetEnabled(wanted);
                    Translator.Setting.AutoStart = wanted;
                    TranslationFeatures.ShowMessage(
                        wanted ? "已开启开机自启" : "已关闭开机自启", SnackbarType.Info);
                    break;
            }
        }

        /// <summary>
        /// Syncs every check mark with the live state right before the
        /// menu is shown, so the menu never shows a stale switch.
        /// </summary>
        private void RefreshChecks()
        {
            SetCheck("pause", Translator.LogOnlyFlag);
            SetCheck("speech", Translator.Setting?.SpeechOutputEnabled == true);
            SetCheck("clipboard", Translator.Setting?.ClipboardWatchEnabled == true);
            SetCheck("autostart", Translator.Setting?.AutoStart == true);
        }

        private void SetCheck(string tag, bool check)
        {
            foreach (var item in menu.Items)
            {
                if (item is MenuItem { Tag: string t } menuItem && t == tag)
                {
                    menuItem.IsChecked = check;
                    return;
                }
            }
        }

        /// <summary>
        /// Updates the tray tooltip ("running" vs "paused") from any
        /// thread; called when the pause state changes and before the
        /// menu opens.
        /// </summary>
        public void UpdateTooltip()
        {
            if (window == IntPtr.Zero)
                return;

            var data = this.data;
            data.hWnd = window;
            data.cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>();
            data.uFlags = NIF_TIP;
            data.szTip = Translator.LogOnlyFlag ? "Now - 已暂停" : "Now - 翻译运行中";
            Shell_NotifyIcon(NIM_MODIFY, ref data);
        }

        // -----------------------------------------------------------------
        // The message-only window thread
        // -----------------------------------------------------------------

        private void MessageLoop()
        {
            threadId = GetCurrentThreadId();
            callback = WndProc;
            var cls = new WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(callback),
                hInstance = GetModuleHandle(null),
                lpszClassName = "NowTrayIcon_" + Guid.NewGuid().ToString("N"),
            };
            ushort classAtom = RegisterClassEx(ref cls);
            if (classAtom == 0)
                return;

            // HWND_MESSAGE (-3): a message-only window, visible nowhere.
            window = CreateWindowEx(0, classAtom, "", 0,
                0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
            if (window == IntPtr.Zero)
                return;

            taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

            // The icon: the executable's own, extracted once.
            ushort iconIndex = 0;
            string? exe = Environment.ProcessPath;
            if (exe != null)
                hIcon = ExtractAssociatedIcon(GetModuleHandle(null), exe, ref iconIndex);

            var data = this.data;
            data.hWnd = window;
            data.cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>();
            data.szTip = Translator.LogOnlyFlag ? "Now - 已暂停" : "Now - 翻译运行中";
            if (!Shell_NotifyIcon(NIM_ADD, ref data))
            {
                Trace?.Invoke("tray: Shell_NotifyIcon(NIM_ADD) failed, error " + Marshal.GetLastWin32Error());
                return;
            }
            Trace?.Invoke("tray: icon added");

            // Explorer restarts wipe every tray icon; the broadcast of
            // the "TaskbarCreated" message is the signal to re-add. The
            // loop ends when the quit message arrives (GetMessage -> 0).
            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (taskbarCreatedMessage != 0 && msg.message == taskbarCreatedMessage)
                {
                    Shell_NotifyIcon(NIM_ADD, ref data);
                    continue;
                }
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }

        private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_APP_TRAY)
            {
                switch ((long)lParam)
                {
                    case 0x202:   // WM_LBUTTONUP: single click opens the panel
                        uiDispatcher.BeginInvoke(() => FloatingBallWindow.ToggleConfig());
                        break;

                    case 0x205:   // WM_RBUTTONUP: the menu at the cursor
                        GetCursorPos(out POINT p);
                        uiDispatcher.BeginInvoke(() => ShowMenu(p.X, p.Y));
                        break;
                }
                return IntPtr.Zero;
            }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void ShowMenu(double x, double y)
        {
            RefreshChecks();
            menu.Placement = PlacementMode.AbsolutePoint;
            menu.HorizontalOffset = x;
            menu.VerticalOffset = y;
            menu.IsOpen = true;
        }

        public void Dispose()
        {
            if (window != IntPtr.Zero)
            {
                var data = this.data;
                data.hWnd = window;
                data.cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>();
                data.uFlags = 0;
                Shell_NotifyIcon(NIM_DELETE, ref data);
                PostThreadMessage(threadId, 0x0012 /* WM_QUIT */, IntPtr.Zero, IntPtr.Zero);
            }
        }

        // -----------------------------------------------------------------
        // Win32 scaffolding shared with the clipboard watcher
        // -----------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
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
            public uint cbSize;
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

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowEx(
            uint dwExStyle, ushort className, string? windowName,
            uint dwStyle, int x, int y, int w, int h,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool TranslateMessage(ref MSG msg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG msg);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? name);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
