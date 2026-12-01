using Wpf.Ui.Controls;

namespace LiveCaptionsTranslator
{
    class SnackbarHost
    {
        /// <summary>
        /// Shows a short status toast. The legacy snackbar presenter
        /// lived in the main window, which is gone; the toast window is
        /// the always-available replacement.
        /// </summary>
        public static void Show(string title = "", string message = "", SnackbarType type = SnackbarType.Info,
                                int width = 500, int timeout = 1, bool closeButton = false)
        {
            ToastWindow.Show(title, message, type, timeout);
        }
    }

    public enum SnackbarType
    {
        Warning,
        Error,
        Success,
        Info
    }
}
