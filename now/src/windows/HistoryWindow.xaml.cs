using System.Windows;
using System.Windows.Controls;

using Wpf.Ui.Controls;

namespace LiveCaptionsTranslator
{
    public partial class HistoryWindow : Window
    {
        // HistoryPage hosts its delete-confirmation ContentDialog here when
        // the main window is the floating ball (which has no dialog host).
        public static ContentPresenter? SharedDialogHost;

        public HistoryWindow()
        {
            InitializeComponent();

            SharedDialogHost ??= DialogHostContainer;
            PageFrame.Navigated += (s, e) => PageFrame.NavigationService.RemoveBackEntry();
            PageFrame.Navigate(new HistoryPage());

            Closed += (s, e) =>
            {
                if (SharedDialogHost == DialogHostContainer)
                    SharedDialogHost = null;
            };
        }
    }
}
