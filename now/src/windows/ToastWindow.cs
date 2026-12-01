using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiveCaptionsTranslator
{
    /// <summary>
    /// A small borderless toast for status feedback ("已暂停翻译",
    /// "已开启朗读").
    ///
    /// The old snackbar pipeline depended on a presenter inside the
    /// legacy main window, which no longer exists - every snack was a
    /// silent no-op since the app became ball-only. This window shows
    /// near the bottom center of the work area and hides itself after
    /// the timeout.
    /// </summary>
    public sealed class ToastWindow : Window
    {
        private readonly Border border;
        private readonly TextBlock text;
        private readonly DispatcherTimer timer;

        private static ToastWindow? instance;

        private ToastWindow()
        {
            text = new TextBlock
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 13,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
            };
            border = new Border
            {
                Child = text,
                Padding = new Thickness(16, 9, 16, 9),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
            };

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                Hide();
            };

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            Content = border;
            MaxWidth = 420;
        }

        public static void Show(string title, string message, SnackbarType type, int timeoutSeconds)
        {
            var window = instance ??= new ToastWindow();
            window.Display(title, message, type, timeoutSeconds);
        }

        private void Display(string title, string message, SnackbarType type, int timeoutSeconds)
        {
            string body = message.Length > 0 && title.Length > 0
                ? title + " " + message
                : title + message;
            text.Text = body;

            border.Background = type switch
            {
                SnackbarType.Error => new SolidColorBrush(Color.FromArgb(0xE0, 0x8C, 0x1D, 0x18)),
                SnackbarType.Warning => new SolidColorBrush(Color.FromArgb(0xE0, 0x8F, 0x62, 0x06)),
                SnackbarType.Success => new SolidColorBrush(Color.FromArgb(0xE0, 0x0B, 0x5D, 0x2A)),
                _ => new SolidColorBrush(Color.FromArgb(0xE0, 0x1C, 0x1C, 0x1E)),
            };

            // Bottom center of the work area, above the taskbar.
            double left = SystemParameters.WorkArea.Left +
                (SystemParameters.WorkArea.Width - ActualWidth) / 2;
            double top = SystemParameters.WorkArea.Bottom - ActualHeight - 48;
            Left = Math.Max(SystemParameters.WorkArea.Left, left);
            Top = top;

            Show();
            timer.Stop();
            timer.Interval = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds));
            timer.Start();
        }
    }
}
