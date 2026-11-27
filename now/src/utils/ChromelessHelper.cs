using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Workaround for a rendering issue in some RDP sessions where WPF windows
    /// created with WindowStyle=None (including WPF-UI FluentWindow) fail to
    /// composite and appear black or invisible. Creating the window with a
    /// standard frame and stripping WS_CAPTION / WS_THICKFRAME after the
    /// handle is created renders correctly everywhere.
    /// </summary>
    public static class ChromelessHelper
    {
        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(nint hWnd, nint after, int x, int y,
            int cx, int cy, uint flags);

        /// <summary>
        /// Attach to a window created with WindowStyle=SingleBorderWindow to
        /// remove its title bar after the handle exists.
        /// </summary>
        public static void StripChrome(Window window)
        {
            window.SourceInitialized += (s, e) =>
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                int style = apis.WindowsAPI.GetWindowLong(hwnd, GWL_STYLE);
                style &= ~WS_CAPTION;
                style &= ~WS_THICKFRAME;
                apis.WindowsAPI.SetWindowLong(hwnd, GWL_STYLE, style);
                SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
            };
        }
    }
}
