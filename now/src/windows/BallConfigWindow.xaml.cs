using System.Windows;
using System.Windows.Controls;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;
using Wpf.Ui.Controls;

namespace LiveCaptionsTranslator
{
    public partial class BallConfigWindow : Wpf.Ui.Controls.FluentWindow
    {
        private bool initializing = true;
        private SettingWindow? apiSettingWindow;

        /// <summary>
        /// The target languages offered in the combo box. The BCP 47 tag
        /// is stored in the item's tag, the tag itself is shown to the
        /// user so it stays consistent with the main settings page.
        /// </summary>
        private static readonly (string Tag, string Label)[] TargetLanguages =
        {
            ("zh-CN", "中文 (zh-CN)"),
            ("en", "English (en)"),
        };

        public BallConfigWindow()
        {
            InitializeComponent();
            Wpf.Ui.Appearance.ApplicationThemeManager.ApplySystemTheme();

            EngineBox.ItemsSource = Translator.Setting.Configs.Keys;
            EngineBox.SelectedItem = Translator.Setting.ApiName;

            foreach (var (tag, label) in TargetLanguages)
                LangBox.Items.Add(new ComboBoxItem { Content = label, Tag = tag });
            LangBox.Items.Add(new ComboBoxItem { Content = "自定义 (Custom)", Tag = "custom" });

            SyncLanguageUI(Translator.Setting.TargetLanguage);

            AsrSourcePanel.Visibility = Translator.Mode == AsrMode.LocalAsr
                ? Visibility.Visible : Visibility.Collapsed;
            AsrSourceBox.SelectedIndex = Translator.Setting.AsrSource == "Loopback" ? 1 : 0;

            LoadVoices();

            PauseCheck.IsChecked = Translator.LogOnlyFlag;
            OverlayCheck.IsChecked = FloatingBallWindow.Overlay != null;

            SpeechCheck.IsChecked = Translator.Setting.SpeechOutputEnabled;
            SpeechRateSlider.Value = Translator.Setting.SpeechRate;

            // Reflect the active translation mode.
            switch (Translator.Setting.TranslateMode)
            {
                case TranslateMode.Text:
                    ModeText.IsChecked = true;
                    break;
                case TranslateMode.Voice:
                    ModeVoice.IsChecked = true;
                    break;
                default:
                    ModeBoth.IsChecked = true;
                    break;
            }

            initializing = false;
        }

        /// <summary>
        /// Switches the translation mode.
        /// </summary>
        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;

            TranslateMode mode = ModeText.IsChecked == true ? TranslateMode.Text
                : ModeVoice.IsChecked == true ? TranslateMode.Voice
                : TranslateMode.Both;

            TranslationFeatures.ApplyMode(mode);
        }

        /// <summary>
        /// Fills the voice combo box with the installed speech voices.
        /// </summary>
        private void LoadVoices()
        {
            VoiceBox.Items.Clear();
            VoiceBox.Items.Add(new ComboBoxItem { Content = "自动匹配语言 (Auto)", Tag = string.Empty });

            foreach (string voice in SpeechService.GetVoices())
                VoiceBox.Items.Add(new ComboBoxItem { Content = voice, Tag = voice });

            string current = Translator.Setting.SpeechVoice;
            int index = 1;
            for (int i = 1; i < VoiceBox.Items.Count; i++)
            {
                if (VoiceBox.Items[i] is ComboBoxItem item && item.Tag?.ToString() == current)
                {
                    index = i;
                    break;
                }
            }
            VoiceBox.SelectedIndex = index;
        }

        /// <summary>
        /// Reflects the current target language in the combo box.
        ///
        /// A language that is not one of the built-in ones is shown as
        /// "custom" with the tag in the editable text field, which is the
        /// same behaviour as the main settings page.
        /// </summary>
        private void SyncLanguageUI(string targetLanguage)
        {
            int index = Array.FindIndex(TargetLanguages, l => l.Tag == targetLanguage);
            if (index >= 0)
            {
                LangBox.SelectedIndex = index;
                CustomLangBox.Text = string.Empty;
            }
            else
            {
                LangBox.SelectedIndex = TargetLanguages.Length;
                CustomLangBox.Text = targetLanguage;
            }
        }

        private void EngineBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!initializing && EngineBox.SelectedItem is string apiName)
                Translator.Setting.ApiName = apiName;
        }

        private void LangBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (initializing)
                return;

            if (LangBox.SelectedItem is not ComboBoxItem item)
                return;

            string tag = item.Tag?.ToString() ?? "custom";
            if (tag == "custom")
            {
                // Wait for the user to type a tag; nothing is applied yet.
                CustomLangBox.Focus();
                return;
            }

            CustomLangBox.Text = string.Empty;
            Translator.Setting.TargetLanguage = tag;
        }

        private void CustomLang_LostFocus(object sender, RoutedEventArgs e)
        {
            string custom = CustomLangBox.Text.Trim();
            if (string.IsNullOrEmpty(custom) || custom == "zh-CN" || custom == "en")
            {
                SyncLanguageUI(Translator.Setting.TargetLanguage);
                return;
            }
            Translator.Setting.TargetLanguage = custom;
        }

        private void AsrSourceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (initializing || AsrSourceBox.SelectedItem is not ComboBoxItem item)
                return;
            Translator.Setting.AsrSource = item.Tag?.ToString() ?? "Mic";
        }

        /// <summary>
        /// Turns the spoken output on or off.
        /// </summary>
        private void SpeechCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;

            Translator.Setting.SpeechOutputEnabled = SpeechCheck.IsChecked == true;

            if (!Translator.Setting.SpeechOutputEnabled)
                SpeechService.Stop();
        }

        private void SpeechRateSlider_ValueChanged(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;
            Translator.Setting.SpeechRate = (int)SpeechRateSlider.Value;
        }

        private void VoiceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (initializing || VoiceBox.SelectedItem is not ComboBoxItem item)
                return;
            Translator.Setting.SpeechVoice = item.Tag?.ToString() ?? string.Empty;
        }

        private void PauseCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;
            Translator.LogOnlyFlag = PauseCheck.IsChecked == true;
        }

        private void OverlayCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;
            FloatingBallWindow.ShowOverlay(OverlayCheck.IsChecked == true);
        }

        private void ApiSetting_Click(object sender, RoutedEventArgs e)
        {
            if (apiSettingWindow != null && apiSettingWindow.IsLoaded)
            {
                apiSettingWindow.Activate();
                return;
            }
            apiSettingWindow = new SettingWindow
            {
                Owner = this,
            };
            apiSettingWindow.Closed += (s, args) => apiSettingWindow = null;
            apiSettingWindow.Show();
        }

        private void History_Click(object sender, RoutedEventArgs e)
        {
            var historyWindow = new HistoryWindow();
            historyWindow.Show();
        }

        private void Exit_Click(object sender, RoutedEventArgs e) =>
            Application.Current.Shutdown();

        // ----------------------------------------------------------------
        // The help flyouts. They are hidden until the pointer enters the
        // info button, exactly like on the main settings page.
        // ----------------------------------------------------------------

        private void ModeInfo_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
            ModeInfoFlyout.IsOpen = true;

        private void ModeInfo_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
            ModeInfoFlyout.IsOpen = false;

        private void EngineInfo_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
            EngineInfoFlyout.IsOpen = true;

        private void EngineInfo_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
            EngineInfoFlyout.IsOpen = false;

        private void LangInfo_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
            LangInfoFlyout.IsOpen = true;

        private void LangInfo_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
            LangInfoFlyout.IsOpen = false;

        private void AsrSourceInfo_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
            AsrSourceInfoFlyout.IsOpen = true;

        private void AsrSourceInfo_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
            AsrSourceInfoFlyout.IsOpen = false;

        private void CardInfo_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
            CardInfoFlyout.IsOpen = true;

        private void CardInfo_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
            CardInfoFlyout.IsOpen = false;

        private void SpeechInfo_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) =>
            SpeechInfoFlyout.IsOpen = true;

        private void SpeechInfo_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) =>
            SpeechInfoFlyout.IsOpen = false;
    }
}
