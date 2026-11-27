using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Reads the text the user currently has selected in the foreground
    /// application.
    ///
    /// Windows has no API that returns "the selection" directly. The
    /// classic workaround - used by pot, CopyTranslator and every
    /// selection-translation tool - is to send Ctrl+C to the foreground
    /// window and read the clipboard.
    ///
    /// The original clipboard content is restored afterwards, so the user
    /// never notices the round trip.
    /// </summary>
    public static class SelectionReader
    {
        private const byte VK_CONTROL = 0x11;
        private const byte VK_C = 0x43;
        private const byte VK_SHIFT = 0x10;

        /// <summary>
        /// Returns the selected text of the foreground window, or an empty
        /// string when nothing is selected or the copy failed.
        /// </summary>
        /// <param name="timeoutMs">
        /// How long to wait for the clipboard to be filled after sending
        /// Ctrl+C.
        /// </param>
        public static async Task<string> ReadAsync(int timeoutMs = 400)
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
                return string.Empty;

            // Remember the clipboard so it can be restored.
            string original = ClipboardWatcher.GetClipboardText();
            uint originalSequence = ClipboardWatcher.GetClipboardSequenceNumber();

            // Hide our own clipboard round trip from the clipboard watcher,
            // otherwise the restored content would be translated a second
            // time. The suppression is short: it must expire before the
            // user copies anything on purpose.
            ClipboardWatcher.SuppressChanges(timeoutMs + 200);

            SendCtrlC(hwnd);

            string selected = string.Empty;
            int waited = 0;
            while (waited < timeoutMs)
            {
                await Task.Delay(40);
                waited += 40;

                // The sequence number tells us that the clipboard was
                // actually replaced, even when the copied text happens to
                // be identical to what was there before.
                if (ClipboardWatcher.GetClipboardSequenceNumber() == originalSequence)
                    continue;

                string current = ClipboardWatcher.GetClipboardText();
                if (!string.IsNullOrWhiteSpace(current))
                {
                    selected = current;
                    break;
                }
            }

            // Restore the clipboard the user had before.
            if (!string.IsNullOrEmpty(original))
            {
                try
                {
                    // Suppress again: the restore itself fires a clipboard
                    // change notification.
                    ClipboardWatcher.SuppressChanges();
                    ClipboardWatcher.SetClipboardText(original);
                }
                catch
                {
                    // Restoring is best-effort.
                }
            }

            return selected;
        }

        /// <summary>
        /// Sends Ctrl+C to the given window using the keyboard input
        /// queue.
        /// </summary>
        private static void SendCtrlC(IntPtr hwnd)
        {
            // Attach to the target thread so the key events are delivered
            // to the right input queue.
            uint targetThread = GetWindowThreadProcessId(hwnd, out _);
            uint currentThread = GetCurrentThreadId();

            bool attached = false;
            if (targetThread != 0 && targetThread != currentThread)
                attached = AttachThreadInput(currentThread, targetThread, true);

            try
            {
                // Clear the modifier state: a stuck shift would turn Ctrl+C
                // into Ctrl+Shift+C.
                bool shiftDown = (GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0;
                bool ctrlDown = (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

                if (shiftDown)
                    keybd_event(VK_SHIFT, 0, 0x0002, UIntPtr.Zero);
                if (!ctrlDown)
                    keybd_event(VK_CONTROL, 0, 0x0000, UIntPtr.Zero);

                keybd_event(VK_CONTROL, 0, 0x0000, UIntPtr.Zero);
                keybd_event(VK_C, 0, 0x0000, UIntPtr.Zero);
                keybd_event(VK_C, 0, 0x0002, UIntPtr.Zero);
                keybd_event(VK_CONTROL, 0, 0x0002, UIntPtr.Zero);

                if (!ctrlDown)
                    keybd_event(VK_CONTROL, 0, 0x0002, UIntPtr.Zero);
                if (shiftDown)
                    keybd_event(VK_SHIFT, 0, 0x0002, UIntPtr.Zero);
            }
            finally
            {
                if (attached)
                    AttachThreadInput(currentThread, targetThread, false);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
    }
}
