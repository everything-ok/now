using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Watches the Windows clipboard and reports text that the user copied.
    ///
    /// This is the "copy = translate" feature of CopyTranslator, and the
    /// single most frequent way people translate text: select a paragraph
    /// in a browser or a PDF, press Ctrl+C, and see the translation.
    ///
    /// Windows exposes clipboard notifications through the clipboard
    /// viewer API (AddClipboardFormatListener / WM_CLIPBOARDUPDATE),
    /// which is far more reliable than polling GetClipboardData.
    /// </summary>
    public sealed class ClipboardWatcher : IDisposable
    {
        /// <summary>
        /// Diagnostic sink. The application points this at its crash log;
        /// tests leave it unset so the class stays independent of the UI.
        /// </summary>
        public static Action<string>? Trace { get; set; }

        private static void Log(string message) => Trace?.Invoke(message);

        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private const int WM_QUIT = 0x0012;
        private const int WM_APP = 0x8000;

        private const int CF_UNICODETEXT = 13;
        private const uint GMEM_MOVEABLE = 0x0002;

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>
        /// The window procedure of the message-only window.
        ///
        /// The delegate has to stay alive for as long as the window
        /// exists: Windows keeps the raw function pointer that
        /// Marshal.GetFunctionPointerForDelegate returned, and calling
        /// into a collected delegate terminates the process with
        /// "a callback was made on a garbage collected delegate".
        ///
        /// The field alone is not enough, because Stop() lets the message
        /// thread destroy the window while the instance is on its way out.
        /// The reference count below keeps the delegate alive until the
        /// window really is gone.
        /// </summary>
        private readonly WndProcDelegate callback;

        /// <summary>
        /// Roots the window procedure delegate while the window exists.
        ///
        /// A single static field would not do: several watchers can run
        /// side by side, and the last one to start would hide the root
        /// of the others. The delegates are therefore kept in a list
        /// that is guarded by a lock.
        /// </summary>
        private static readonly List<WndProcDelegate> rootedCallbacks = new();
        private static readonly object rootLock = new();

        private static void RootCallback(WndProcDelegate proc)
        {
            lock (rootLock)
                rootedCallbacks.Add(proc);
        }

        private static void UnrootCallback(WndProcDelegate proc)
        {
            lock (rootLock)
                rootedCallbacks.Remove(proc);
        }

        private readonly Thread messageThread;
        private volatile bool running;
        private volatile uint threadId;

        /// <summary>
        /// Signalled when the message thread has left its loop and the
        /// window has been destroyed. Stop() waits for it, so that the
        /// caller can release the instance without the window procedure
        /// being called on a collected delegate.
        /// </summary>
        private readonly ManualResetEventSlim stopped = new(false);

        /// <summary>
        /// The clipboard sequence number of the last change that was
        /// handled.
        /// </summary>
        private uint lastSequence;

        /// <summary>
        /// The time of the last handled change, used to debounce the
        /// bursts of notifications a single copy produces.
        /// </summary>
        private DateTime lastUpdate = DateTime.MinValue;

        /// <summary>
        /// Clipboard changes before this moment are ignored. Used by the
        /// selection reader to hide its own clipboard round trip.
        /// </summary>
        private static DateTime suppressUntilUtc = DateTime.MinValue;

        /// <summary>
        /// Ignores the next clipboard changes for the given number of
        /// milliseconds. The selection reader uses this so that restoring
        /// the original clipboard content is not translated again.
        /// </summary>
        public static void SuppressChanges(int milliseconds = 800)
        {
            suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(milliseconds);
        }

        /// <summary>Raised on a background thread when new clipboard text appears.</summary>
        public event Action<string>? TextCopied;

        public ClipboardWatcher()
        {
            callback = WndProc;
            messageThread = new Thread(MessageLoop)
            {
                IsBackground = true,
                Name = "ClipboardWatcherThread",
            };
        }

        public bool IsRunning => running;

        public void Start()
        {
            if (running)
                return;
            running = true;
            stopped.Reset();
            messageThread.Start();
        }

        /// <summary>
        /// Stops the watcher and waits until the message thread has left
        /// its loop and the window has been destroyed.
        ///
        /// Waiting is essential: the window procedure is a delegate that
        /// belongs to this instance, and Windows calls it while the
        /// window is destroyed. Returning before that happened would let
        /// the garbage collector take the delegate away and would kill
        /// the process.
        /// </summary>
        public void Stop()
        {
            if (!running)
                return;
            running = false;

            // Ask the message thread to leave its loop. The thread id is
            // captured when the loop starts, so this works from any thread.
            if (threadId != 0)
                PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);

            // Wait for the thread to finish, but never forever: a thread
            // that is stuck inside a clipboard read must not block the
            // application from shutting down.
            stopped.Wait(TimeSpan.FromSeconds(5));
        }

        private void MessageLoop()
        {
            threadId = GetCurrentThreadId();

            // Root the window procedure for as long as the window
            // exists. Without this reference the garbage collector is
            // free to take the delegate away, and the next message that
            // Windows delivers to the window would jump into freed
            // memory and terminate the process.
            RootCallback(callback);
            try
            {
                // The window must be created on the thread that pumps its
                // messages, so it is created here rather than in the constructor.
                IntPtr hwnd = CreateMessageOnlyWindow(callback);

                if (hwnd == IntPtr.Zero)
                {
                    Log("ClipboardWatcher: failed to create the message window");
                    return;
                }

                Log("ClipboardWatcher: listening for clipboard changes");

                try
                {
                    while (running)
                    {
                        Msg msg = default;
                        int result = GetMessage(ref msg, IntPtr.Zero, 0, 0);
                        if (result <= 0)
                            break;
                        TranslateMessage(ref msg);
                        DispatchMessage(ref msg);
                    }
                }
                finally
                {
                    // Destroying the window makes Windows call the
                    // window procedure one last time, so the delegate
                    // has to be rooted until this point.
                    DestroyWindow(hwnd);
                }
            }
            finally
            {
                UnrootCallback(callback);
                stopped.Set();
            }
        }

        private IntPtr WndProc(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_CLIPBOARDUPDATE)
            {
                OnClipboardChanged();
                return IntPtr.Zero;
            }
            if (msg == WM_APP)
                return IntPtr.Zero;
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private void OnClipboardChanged()
        {
            try
            {
                // The selection reader restores the clipboard after it has
                // read a selection. That restore must not be translated
                // again, so it is suppressed for a short moment.
                if (DateTime.UtcNow < suppressUntilUtc)
                {
                    Log("ClipboardWatcher: change suppressed");
                    return;
                }

                Log("ClipboardWatcher: clipboard changed");

                // Debounce: a single Ctrl+C can produce several clipboard
                // updates (e.g. HTML and plain text flavours).
                if ((DateTime.UtcNow - lastUpdate).TotalMilliseconds < 120)
                    return;
                lastUpdate = DateTime.UtcNow;

                // The notification can arrive before the clipboard content
                // is actually in place, so read it after a short delay.
                string text = string.Empty;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    Thread.Sleep(60);
                    text = GetClipboardTextOnce();
                    if (!string.IsNullOrWhiteSpace(text))
                        break;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    Log("ClipboardWatcher: clipboard empty or locked");
                    return;
                }

                // Skip duplicates: Windows re-posts the same content
                // several times for a single copy operation.
                //
                // The comparison is based on the clipboard sequence
                // number, not on the text: comparing the text would also
                // skip a deliberate second copy of the very same
                // content, which is a common thing to do (re-copying an
                // error message or a command).
                uint sequence = GetClipboardSequenceNumber();
                if (sequence != 0 && sequence == lastSequence)
                {
                    Log("ClipboardWatcher: duplicate content, ignored");
                    return;
                }
                lastSequence = sequence;

                Log("ClipboardWatcher: invoking TextCopied (" + text.Length + " chars)");
                TextCopied?.Invoke(text);
            }
            catch (Exception ex)
            {
                // The clipboard may be locked by another process.
                Log("ClipboardWatcher: error " + ex.Message);
            }
        }

        /// <summary>
        /// Returns the clipboard sequence number, which changes whenever
        /// the clipboard content is replaced. Used to detect a change even
        /// when the new content equals the old one.
        /// </summary>
        public static uint GetClipboardSequenceNumber()
        {
            try
            {
                return GetClipboardSequenceNumberNative();
            }
            catch (Exception ex)
            {
                Log("ClipboardWatcher: GetClipboardSequenceNumber failed: " + ex.Message);
                return 0;
            }
        }

        [DllImport("user32.dll", EntryPoint = "GetClipboardSequenceNumber")]
        private static extern uint GetClipboardSequenceNumberNative();

        /// <summary>
        /// Reads the plain-text flavour of the clipboard.
        /// </summary>
        public static string GetClipboardText()
        {
            // The clipboard is a shared resource: another process may hold
            // it open for a moment. Retrying briefly avoids missing the
            // content right after a copy.
            for (int attempt = 0; attempt < 5; attempt++)
            {
                string text = GetClipboardTextOnce();
                if (!string.IsNullOrEmpty(text))
                    return text;
                Thread.Sleep(20);
            }
            return string.Empty;
        }

        private static string GetClipboardTextOnce()
        {
            if (!OpenClipboard(IntPtr.Zero))
                return string.Empty;

            try
            {
                IntPtr handle = GetClipboardData(CF_UNICODETEXT);
                if (handle == IntPtr.Zero)
                    return string.Empty;

                IntPtr textPtr = GlobalLock(handle);
                if (textPtr == IntPtr.Zero)
                    return string.Empty;

                try
                {
                    string? text = Marshal.PtrToStringUni(textPtr);
                    return text ?? string.Empty;
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }

        /// <summary>
        /// Writes text back to the clipboard (used by the "copy result"
        /// action of CopyTranslator).
        /// </summary>
        public static bool SetClipboardText(string text)
        {
            if (!OpenClipboard(IntPtr.Zero))
                return false;

            IntPtr handle = IntPtr.Zero;
            try
            {
                int byteCount = (text.Length + 1) * 2;
                handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)byteCount);
                if (handle == IntPtr.Zero)
                    return false;

                // A moveable block must be locked before it is written to,
                // otherwise the write can corrupt the global heap.
                IntPtr target = GlobalLock(handle);
                if (target == IntPtr.Zero)
                    return false;

                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, target, text.Length);
                    // The terminating null.
                    Marshal.WriteInt16(target, text.Length * 2, 0);
                }
                finally
                {
                    GlobalUnlock(handle);
                }

                // Ownership of the memory passes to the clipboard on success.
                if (!SetClipboardData(CF_UNICODETEXT, handle))
                    return false;
                handle = IntPtr.Zero;
                return true;
            }
            finally
            {
                if (handle != IntPtr.Zero)
                    GlobalFree(handle);
                CloseClipboard();
            }
        }

        public void Dispose()
        {
            Stop();
            stopped.Dispose();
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
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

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

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        /// <summary>
        /// Creates a message-only window (HWND_MESSAGE parent) which never
        /// appears in the taskbar and receives clipboard notifications.
        ///
        /// The window class name has to be unique per instance.
        /// RegisterClassEx registers a class globally for the lifetime of
        /// the process, and it fails with ERROR_CLASS_ALREADY_EXISTS for
        /// a name that is in use. Silently accepting that failure means
        /// that the new window is created from the *old* class, whose
        /// window procedure belongs to a different instance - and when
        /// that instance is collected, Windows calls into freed memory
        /// and the process dies.
        /// </summary>
        private static IntPtr CreateMessageOnlyWindow(WndProcDelegate proc)
        {
            // A unique name per instance keeps the classes apart.
            string className = "NowClipboardListener_" +
                Guid.NewGuid().ToString("N");

            WNDCLASSEX wc = new();
            wc.cbSize = Marshal.SizeOf<WNDCLASSEX>();
            wc.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
            wc.hInstance = GetModuleHandle(null);
            wc.lpszClassName = className;

            if (RegisterClassEx(ref wc) == 0)
            {
                int err = Marshal.GetLastWin32Error();
                Log("ClipboardWatcher: RegisterClassEx failed, error " + err);
                return IntPtr.Zero;
            }

            IntPtr hwnd = CreateWindowEx(
                0, className, null, 0,
                0, 0, 0, 0,
                new IntPtr(-3),   // HWND_MESSAGE
                IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);

            if (hwnd == IntPtr.Zero)
                return IntPtr.Zero;

            // Subscribe to clipboard change notifications. This is what
            // turns the window into a clipboard viewer.
            if (!AddClipboardFormatListener(hwnd))
            {
                int err = Marshal.GetLastWin32Error();
                Log("ClipboardWatcher: AddClipboardFormatListener failed, error " + err);
            }
            else
            {
                Log("ClipboardWatcher: AddClipboardFormatListener succeeded");
            }

            return hwnd;
        }
    }
}
