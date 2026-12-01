using Microsoft.Win32;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// The "start with Windows" switch.
    ///
    /// The classic Run registry key of the current user is used: no
    /// admin rights are needed, and the value is a single string that
    /// can be flipped from the tray menu and the config panel alike.
    /// </summary>
    public static class AutoStart
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "Now";

        /// <summary>
        /// True when the Run value exists and points at an executable
        /// (any executable - a stale path still signals "enabled"; the
        /// value is rewritten whenever the switch is turned on again).
        /// </summary>
        public static bool IsEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
                return key?.GetValue(AppName) is string value && value.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Turns the auto start on or off.
        ///
        /// The executable path is quoted: the program often lives under
        /// "C:\Program Files" or a folder with spaces.
        /// </summary>
        public static void SetEnabled(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
                if (key == null)
                    return;

                if (enabled)
                {
                    string exe = Environment.ProcessPath ?? string.Empty;
                    if (exe.Length == 0)
                        return;
                    key.SetValue(AppName, $"\"{exe}\"");
                }
                else
                {
                    if (key.GetValue(AppName) != null)
                        key.DeleteValue(AppName, throwOnMissingValue: false);
                }
            }
            catch
            {
                // A locked registry or a policy that forbids Run entries
                // must not take the application down; the switch simply
                // does not stick.
            }
        }
    }
}
