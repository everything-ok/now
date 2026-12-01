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
            UiTheme.ApplyDark();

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
            LoadSpeechEngine();

            PauseCheck.IsChecked = Translator.LogOnlyFlag;
            OverlayCheck.IsChecked = FloatingBallWindow.Overlay != null;
            ClipboardCheck.IsChecked = Translator.Setting.ClipboardWatchEnabled;
            AutoStartCheck.IsChecked = Translator.Setting.AutoStart;

            SpeechCheck.IsChecked = Translator.Setting.SpeechOutputEnabled;
            SpeechRateSlider.Value = Translator.Setting.SpeechRate;
            SpeechAccentBox.SelectedIndex = Translator.Setting.SpeechAccent == "GB" ? 1 : 0;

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
        /// Fills the voice combo box: the neural voices first (grouped
        /// by accent and language), then the installed Windows voices.
        /// </summary>
        private void LoadVoices()
        {
            VoiceBox.Items.Clear();
            VoiceBox.Items.Add(new ComboBoxItem { Content = "自动匹配语言 (Auto)", Tag = string.Empty });

            foreach (EdgeVoice voice in EdgeTts.Voices)
                VoiceBox.Items.Add(new ComboBoxItem { Content = voice.Label, Tag = voice.Id });

            foreach (string voice in SpeechService.GetVoices())
                VoiceBox.Items.Add(new ComboBoxItem { Content = "Windows: " + voice, Tag = voice });

            SelectVoiceInBox(Translator.Setting.SpeechVoice);
        }

        /// <summary>
        /// Marks the given voice in the combo box as selected, falling
        /// back to "Auto" when it is unknown.
        /// </summary>
        private void SelectVoiceInBox(string current)
        {
            int index = 0;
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
        /// Reflects the engine and accent settings in the combo boxes.
        /// The voice list is rebuilt when the engine changes, so the
        /// entries match what the engine can actually speak.
        /// </summary>
        private void LoadSpeechEngine()
        {
            SpeechEngineBox.Items.Clear();
            SpeechEngineBox.Items.Add(new ComboBoxItem { Content = "神经网络 (自然，需联网)", Tag = "Edge" });
            SpeechEngineBox.Items.Add(new ComboBoxItem { Content = "Windows 本地 (离线)", Tag = "Local" });
            SpeechEngineBox.SelectedIndex = Translator.Setting.SpeechEngine == "Edge" ? 0 : 1;
        }

        private void SpeechEngineBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (initializing || SpeechEngineBox.SelectedItem is not ComboBoxItem item)
                return;

            Translator.Setting.SpeechEngine = item.Tag?.ToString() ?? "Local";

            // An explicit voice of the other engine does not match the
            // new one, so the picker falls back to "Auto".
            string current = Translator.Setting.SpeechVoice;
            bool matches = current.Length == 0 ||
                (Translator.Setting.SpeechEngine == "Edge"
                    ? EdgeTts.IsEdgeVoice(current)
                    : !EdgeTts.IsEdgeVoice(current));
            if (!matches)
            {
                Translator.Setting.SpeechVoice = string.Empty;
                SelectVoiceInBox(string.Empty);
            }
        }

        private void SpeechAccentBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (initializing || SpeechAccentBox.SelectedItem is not ComboBoxItem item)
                return;
            Translator.Setting.SpeechAccent = item.Tag?.ToString() ?? "US";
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

        /// <summary>
        /// Reads a short sample with the current engine, voice, accent
        /// and rate, so the user can hear the difference before deciding.
        /// </summary>
        private void SpeechPreview_Click(object sender, RoutedEventArgs e)
        {
            var setting = Translator.Setting;
            if (setting == null)
                return;

            // The English sample exercises the accent choice; when the
            // target language is Chinese the Chinese sample is more
            // representative.
            bool chinese = setting.TargetLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string sample = chinese ? "这是一段试听语音，翻译会自动朗读。" : "This is a preview of the natural neural voice.";

            SpeechService.Speak(sample, setting.SpeechVoice, setting.SpeechRate);
        }

        private void ClipboardCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;
            // The property change is picked up by the application, which
            // starts and stops the clipboard watcher accordingly.
            Translator.Setting.ClipboardWatchEnabled = ClipboardCheck.IsChecked == true;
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

        /// <summary>
        /// The "start with Windows" switch: the Run key is the source of
        /// truth, the setting only remembers the decision.
        /// </summary>
        private void AutoStartCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (initializing)
                return;

            bool enabled = AutoStartCheck.IsChecked == true;
            AutoStart.SetEnabled(enabled);
            Translator.Setting.AutoStart = enabled;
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
