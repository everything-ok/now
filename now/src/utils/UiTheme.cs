using System.Windows;

using Wpf.Ui.Appearance;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// The application theme.
    ///
    /// The app's visual identity is dark: the floating ball card, the
    /// overlay and the ball itself are dark surfaces. The windows
    /// therefore follow the dark theme unconditionally - following the
    /// Windows system theme would give a white configuration panel next
    /// to a black caption card, and the mismatch looks broken.
    /// </summary>
    public static class UiTheme
    {
        /// <summary>
        /// Applies the dark theme. Called when every themed window and
        /// page is constructed; applying it more than once is harmless,
        /// and pages constructed later need their own call because the
        /// resource dictionaries are re-resolved per frame.
        /// </summary>
        public static void ApplyDark()
        {
            ApplicationThemeManager.Apply(ApplicationTheme.Dark);
        }
    }
}
