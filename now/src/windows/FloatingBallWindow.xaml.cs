using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator
{
    /// <summary>
    /// Compact floating-ball UI: captions appear in a card above the ball and
    /// clicking the ball opens the configuration panel.
    /// </summary>
    public partial class FloatingBallWindow : Window
    {
        private static readonly string[] WATCHED_CAPTION_PROPERTIES =
            ["DisplayOriginalCaption", "DisplayTranslatedCaption", "TranslatedCaption",
             nameof(models.Caption.ShowOriginalCaption)];

        public static OverlayWindow? Overlay;
        public static BallConfigWindow? ConfigWindow;

        private readonly DispatcherTimer fadeTimer;
        private readonly DispatcherTimer singleClickTimer;
        private readonly DispatcherTimer stateTimer;

        private Point? pendingDragStart;
        private bool dragMoved;
        private DateTime lastClickUpTime = DateTime.MinValue;
        private bool skipNextClick;

        /// <summary>
        /// True while the translation card is pinned to the screen.
        ///
        /// A pinned card is not replaced by the next translation and does
        /// not fade away, so the user can read a long passage at their own
        /// pace.
        /// </summary>
        private bool isPinned;

        /// <summary>
        /// The text the pinned card shows. While the card is pinned the
        /// translation is copied into the card, so a new translation does
        /// not overwrite what the user is reading.
        /// </summary>
        private string pinnedText = string.Empty;
        private string pinnedOriginal = string.Empty;

        /// <summary>
        /// The translation the card currently shows. It is used to detect
        /// an actual change: the recogniser reports a partial result many
        /// times per second, and every one of them must not restart the
        /// fade-out.
        /// </summary>
        private string lastTranslation = string.Empty;

        public FloatingBallWindow()
        {
            InitializeComponent();
            DataContext = Translator.Caption;

            UpdateBallIcon();

            fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            fadeTimer.Tick += (s, e) =>
            {
                // A pinned card stays on screen until the user releases
                // it, so the fade-out is skipped in that case.
                if (isPinned)
                    return;

                CaptionCard.Visibility = Visibility.Collapsed;
                fadeTimer.Stop();
            };

            // Single/double click discrimination: the pause action is delayed
            // briefly so a fast second click can cancel it and open the panel.
            singleClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            singleClickTimer.Tick += (s, e) =>
            {
                singleClickTimer.Stop();
                TogglePause();
            };

            Translator.Caption.PropertyChanged += CaptionChanged;
            Translator.Setting.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == "AsrSource" || e.PropertyName == "ApiName" ||
                    e.PropertyName == "TranslateMode")
                {
                    Dispatcher.BeginInvoke(UpdateBallIcon);
                }
            };

            TranslationFeatures.ModeChanged += _ => Dispatcher.BeginInvoke(UpdateBallIcon);

            // The recognizer starts asynchronously, so the ball listens
            // for its state instead of guessing. The slow poll is only a
            // safety net for the case where the recognizer was already
            // running before the ball existed.
            LocalAsrEngine.RunningChanged += _ => Dispatcher.BeginInvoke(UpdateBallIcon);

            stateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            stateTimer.Tick += (s, e) => UpdateBallIcon();
            stateTimer.Start();

            RestoreBallPosition();

            // The window grows upwards when the caption card appears, so
            // the top has to move with it. Without this the ball would
            // jump down every time a translation is shown.
            double lastHeight = ActualHeight;
            SizeChanged += (s, e) =>
            {
                double delta = e.NewSize.Height - lastHeight;
                lastHeight = e.NewSize.Height;
                if (Math.Abs(delta) > 0.5)
                {
                    Top -= delta;
                    ClampToScreen();
                }
            };
        }

        private void CaptionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (Array.IndexOf(WATCHED_CAPTION_PROPERTIES, e.PropertyName) == -1)
                return;
            Dispatcher.BeginInvoke(() =>
            {
                UpdateBallIcon();

                // While paused there is no new translation to show, so the
                // card is hidden and the ball carries the state. The
                // "[Paused]" placeholder is never rendered as a caption.
                if (Translator.LogOnlyFlag ||
                    Translator.Caption.DisplayTranslatedCaption == "[Paused]" ||
                    Translator.Caption.TranslatedCaption == "[Paused]")
                {
                    fadeTimer.Stop();
                    CaptionCard.Visibility = Visibility.Collapsed;
                    return;
                }

                // A pinned card keeps the translation it already shows, so
                // a new translation does not overwrite it.
                if (isPinned)
                {
                    TranslatedText.Text = pinnedText;
                    OriginalText.Text = pinnedOriginal;
                    return;
                }

                CaptionCard.Visibility = Visibility.Visible;

                // The original text is only shown for speech. For copied
                // text the user already knows what it said, so the
                // translation gets the whole card.
                SetVisibility(OriginalText, Translator.Caption.ShowOriginalCaption);

                // The card shows its own text rather than a binding, so
                // that a pinned card can keep the translation it already
                // shows while the caption state moves on.
                string translation = Translator.Caption.FullTranslatedCaption;
                string original = Translator.Caption.FullOriginalCaption;

                // The recogniser reports a partial result many times per
                // second. Restarting the fade-out on every one of them
                // would keep the card on screen forever, so the timer is
                // only restarted when the translation itself changed.
                bool changed = translation != lastTranslation;

                TranslatedText.Text = translation;
                OriginalText.Text = original;
                lastTranslation = translation;

                if (!changed)
                    return;

                fadeTimer.Stop();
                ApplyDisplayDuration();
                fadeTimer.Start();
            });
        }

        /// <summary>
        /// Works out how long the card stays visible.
        ///
        /// The time is derived from the length of the translation: a short
        /// sentence is shown for a few seconds, a long passage for as long
        /// as it takes to read it. The user's per-line setting decides the
        /// rate, the minimum and maximum bound the result.
        /// </summary>
        private void ApplyDisplayDuration()
        {
            models.Setting? setting = Translator.Setting;
            if (setting == null)
                return;

            string text = Translator.Caption.FullTranslatedCaption;
            if (string.IsNullOrWhiteSpace(text))
                return;

            // Count the rendered lines. The card wraps the text, so the
            // number of lines is what the reader actually has to scan.
            int lines = EstimateLineCount(text);
            double seconds = lines * setting.CaptionSecondsPerLine;

            seconds = Math.Clamp(seconds,
                setting.CaptionMinimumSeconds,
                setting.CaptionMaximumSeconds);

            App.CaptureTrace(string.Format(
                "caption: duration {0:F1}s (lines={1}, perLine={2}, min={3}, max={4})",
                seconds, lines, setting.CaptionSecondsPerLine,
                setting.CaptionMinimumSeconds, setting.CaptionMaximumSeconds));

            fadeTimer.Interval = TimeSpan.FromSeconds(seconds);
        }

        /// <summary>
        /// Estimates how many lines the translation occupies in the card.
        ///
        /// The card is 460 px wide with a 20 px padding on each side, and
        /// the text is set at 21 px, so roughly 18 CJK characters (or 36
        /// latin ones) fit on a line.
        /// </summary>
        private static int EstimateLineCount(string text)
        {
            const double cardWidth = 420;
            const double fontSize = 21;
            // A CJK glyph is about as wide as the font size, a latin
            // character about half of it.
            const double cjkWidth = fontSize;
            const double latinWidth = fontSize * 0.5;

            double width = 0;
            int lines = 1;

            foreach (char c in text)
            {
                if (c == '\n')
                {
                    lines++;
                    width = 0;
                    continue;
                }

                double charWidth = c > 0x2E80 ? cjkWidth : latinWidth;
                width += charWidth;

                if (width > cardWidth)
                {
                    lines++;
                    width = charWidth;
                }
            }

            return lines;
        }

        /// <summary>
        /// Refreshes the ball: the icon, the wave animation and the status
        /// label.
        ///
        /// The wave is shown while the recognizer is actually running, so
        /// the user can tell at a glance that the microphone is open. In
        /// text mode there is no recognizer, and the ball shows the
        /// "text" indicator instead.
        /// </summary>
        private void UpdateBallIcon()
        {
            bool paused = Translator.LogOnlyFlag;
            bool voiceMode = Translator.Setting?.VoiceEnabled ?? true;
            bool asrRunning = LocalAsrEngine.IsRunning;
            bool listening = voiceMode && !paused && asrRunning;

            // The wave replaces the static icon while the recognizer is
            // listening.
            SetVisibility(BallWave, listening);
            SetVisibility(BallIconMic, !listening && !paused);
            SetVisibility(BallIconPause, paused);

            bool localAsr = Translator.Mode == AsrMode.LocalAsr;
            SetVisibility(BallIconCaption, !paused && !listening && !localAsr);

            if (paused)
            {
                SetVisibility(BallStateRing, true);
                SetOpacity(BallCircle, 0.55);
                SetStatusText("已暂停");
            }
            else
            {
                SetVisibility(BallStateRing, false);
                SetOpacity(BallCircle, 1.0);
                SetStatusText(listening ? "识别中" : "待命");
            }

            UpdateModeIcon();
        }

        /// <summary>
        /// Shows the active translation mode on the small button next to
        /// the ball.
        ///
        /// The mode is shown as an icon rather than a character, so it
        /// reads the same way in every language and does not depend on a
        /// font that happens to have the glyph.
        /// </summary>
        private void UpdateModeIcon()
        {
            models.TranslateMode mode = Translator.Setting?.TranslateMode
                ?? models.TranslateMode.Both;

            bool text = mode == models.TranslateMode.Text ||
                        mode == models.TranslateMode.Both;
            bool voice = mode == models.TranslateMode.Voice ||
                         mode == models.TranslateMode.Both;

            SetVisibility(ModeIconText, text && !voice);
            SetVisibility(ModeIconMic, voice && !text);
            SetVisibility(ModeIconBothText, text && voice);
            SetVisibility(ModeIconBothMic, voice && text);
        }

        /// <summary>
        /// Sets the visibility only when it actually changed, so the ball
        /// is not invalidated on every poll.
        /// </summary>
        private static void SetVisibility(UIElement element, bool visible)
        {
            Visibility target = visible ? Visibility.Visible : Visibility.Collapsed;
            if (element.Visibility != target)
                element.Visibility = target;
        }

        private static void SetOpacity(UIElement element, double opacity)
        {
            if (Math.Abs(element.Opacity - opacity) > 0.001)
                element.Opacity = opacity;
        }

        private void SetStatusText(string text)
        {
            if (BallStatusText.Text != text)
                BallStatusText.Text = text;

            if (BallStatusLabel.Visibility != Visibility.Visible)
                BallStatusLabel.Visibility = Visibility.Visible;
        }

        private void Ball_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            App.CaptureTrace("ball: MouseLeftButtonDown clickCount=" + e.ClickCount);
            // Second press of a double click: open the config panel instead.
            if (!skipNextClick && (e.ClickCount >= 2 ||
                (DateTime.Now - lastClickUpTime).TotalMilliseconds <= 450))
            {
                singleClickTimer.Stop();
                skipNextClick = true;
                ToggleConfig();
                return;
            }
            pendingDragStart = e.GetPosition(this);
            dragMoved = false;
            BallRoot.CaptureMouse();
        }

        private void BallRoot_MouseMove(object sender, MouseEventArgs e)
        {
            // Reveal the action buttons as soon as the pointer comes near
            // the ball.
            RevealActions();

            if (pendingDragStart == null || e.LeftButton != MouseButtonState.Pressed)
                return;
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - pendingDragStart.Value.X) +
                Math.Abs(pos.Y - pendingDragStart.Value.Y) <= 4)
                return;

            dragMoved = true;
            pendingDragStart = null;
            BallRoot.ReleaseMouseCapture();
            DragMove();
            ClampToScreen();
            WindowHandler.SaveState(this, Translator.Setting);
        }

        private void Ball_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool wasPending = pendingDragStart != null;
            pendingDragStart = null;
            BallRoot.ReleaseMouseCapture();
            if (wasPending && dragMoved)
            {
                skipNextClick = false;
                return;
            }
            if (skipNextClick)
            {
                // This release belongs to the second click of a double click
                // whose action already ran on press.
                skipNextClick = false;
                lastClickUpTime = DateTime.Now;
                return;
            }
            lastClickUpTime = DateTime.Now;
            singleClickTimer.Stop();
            singleClickTimer.Start();
        }

        // One-click control: instantly pause/resume translation.
        private void TogglePause()
        {
            App.CaptureTrace("ball: TogglePause, LogOnlyFlag " + Translator.LogOnlyFlag + " -> " + !Translator.LogOnlyFlag);
            Translator.LogOnlyFlag = !Translator.LogOnlyFlag;
            if (Translator.LogOnlyFlag)
            {
                fadeTimer.Stop();
                CaptionCard.Visibility = Visibility.Collapsed;
            }
            UpdateBallIcon();
        }

        /// <summary>
        /// The pointer entered the ball: show the action buttons so the
        /// user can discover them.
        /// </summary>
        private void BallRoot_MouseEnter(object sender, MouseEventArgs e) =>
            RevealActions();

        /// <summary>
        /// Shows the action buttons next to the ball.
        /// </summary>
        private void RevealActions()
        {
            if (BallActions.Opacity < 1.0)
                BallActions.Opacity = 1.0;
        }

        /// <summary>
        /// The pointer entered the action row: the buttons have to be
        /// visible for the user to aim at them.
        /// </summary>
        private void BallActions_MouseEnter(object sender, MouseEventArgs e) =>
            RevealActions();

        private void Ball_MouseRightButtonDown(object sender, MouseButtonEventArgs e) =>
            ToggleConfig();

        private void Ball_MouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
            ToggleConfig();

        /// <summary>
        /// Switches between the translation modes: text, voice and both.
        /// </summary>
        private void ModeButton_Click(object sender, RoutedEventArgs e)
        {
            models.TranslateMode mode = TranslationFeatures.CycleMode();
            App.CaptureTrace("ball: mode switched to " + mode);
            UpdateBallIcon();
            ShowSnack(mode switch
            {
                models.TranslateMode.Text => "已切换到文字翻译：复制或选中的文字将被翻译",
                models.TranslateMode.Voice => "已切换到语音翻译：麦克风与系统声音将被识别",
                _ => "已切换到全部翻译：文字与语音同时生效",
            });
        }

        /// <summary>
        /// Pins the translation card, or releases it when it is pinned
        /// already.
        ///
        /// A pinned card is not replaced by the next translation and does
        /// not fade away, so the user can read a long passage or copy a
        /// line from it.
        /// </summary>
        private void PinButton_Click(object sender, RoutedEventArgs e)
        {
            isPinned = !isPinned;

            PinIcon.Fill = isPinned
                ? (Brush)new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA))
                : (Brush)new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x92));

            PinButton.ToolTip = isPinned
                ? "取消固定 / Unpin the translation"
                : "固定翻译内容 / Pin the translation";

            if (isPinned)
            {
                // Snapshot the text: while the card is pinned the caption
                // state keeps moving, but the card must show what the
                // user pinned.
                pinnedText = TranslatedText.Text;
                pinnedOriginal = OriginalText.Text;

                // The card must not disappear while it is pinned.
                fadeTimer.Stop();
            }
            else
            {
                fadeTimer.Stop();
                fadeTimer.Start();
            }
        }

        /// <summary>
        /// A click on the card pins it.
        ///
        /// The card is draggable, so the click is only treated as a pin
        /// when the pointer did not move: a drag has to stay a drag.
        /// </summary>
        private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                pendingDragStart = e.GetPosition(this);
                dragMoved = false;
                CaptionCard.CaptureMouse();
            }
        }

        private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            bool wasPending = pendingDragStart != null;
            bool moved = dragMoved;
            pendingDragStart = null;
            CaptionCard.ReleaseMouseCapture();

            if (!wasPending || moved)
                return;

            // A click without a drag pins the card.
            PinButton_Click(PinButton, new RoutedEventArgs());
        }

        private void Card_MouseMove(object sender, MouseEventArgs e)
        {
            if (pendingDragStart == null || e.LeftButton != MouseButtonState.Pressed)
                return;

            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - pendingDragStart.Value.X) +
                Math.Abs(pos.Y - pendingDragStart.Value.Y) <= 4)
                return;

            dragMoved = true;
            pendingDragStart = null;
            CaptionCard.ReleaseMouseCapture();
            DragMove();
            ClampToScreen();
            WindowHandler.SaveState(this, Translator.Setting);
        }

        private void ShowSnack(string message, SnackbarType type = SnackbarType.Info)
        {
            TranslationFeatures.ShowMessage(message, type);
        }

        public static void ToggleConfig()
        {
            var ball = App.Current.MainWindow as FloatingBallWindow;
            if (ball == null)
                return;
            if (ConfigWindow != null && ConfigWindow.IsLoaded)
            {
                ConfigWindow.Activate();
                return;
            }
            ConfigWindow = new BallConfigWindow();
            ConfigWindow.Left = Math.Min(
                ball.Left + 92, SystemParameters.WorkArea.Right - ConfigWindow.Width - 10);
            ConfigWindow.Left = Math.Max(ConfigWindow.Left, SystemParameters.WorkArea.Left + 10);
            ConfigWindow.Top = Math.Max(ball.Top - 40, SystemParameters.WorkArea.Top + 10);
            ConfigWindow.Show();
        }

        public static void ShowOverlay(bool enable)
        {
            if (enable && Overlay == null)
                Overlay = new OverlayWindow();
            else if (!enable && Overlay != null)
            {
                Overlay.Close();
                Overlay = null;
            }
        }

        private void ClampToScreen()
        {
            double minX = SystemParameters.VirtualScreenLeft;
            double minY = SystemParameters.VirtualScreenTop;
            double maxX = minX + SystemParameters.VirtualScreenWidth - Width;
            double maxY = minY + SystemParameters.VirtualScreenHeight - ActualHeight;

            Left = Math.Clamp(Left, minX, Math.Max(minX, maxX));
            Top = Math.Clamp(Top, minY, Math.Max(minY, maxY));
        }

        private void RestoreBallPosition()
        {
            var setting = Translator.Setting;
            if (setting.WindowBounds.TryGetValue("FloatingBallWindow", out string? bounds))
            {
                try
                {
                    var rect = Rect.Parse(bounds);
                    // Stored bounds may come from a wider window variant.
                    Left = rect.Left;
                    Top = rect.Top;
                    ClampToScreen();
                    return;
                }
                catch
                {
                }
            }

            // Default: bottom-right area of the primary screen.
            Left = SystemParameters.WorkArea.Right - Width - 48;
            Top = SystemParameters.WorkArea.Bottom - ActualHeight - 24;
        }

        protected override void OnClosed(EventArgs e)
        {
            Translator.Caption.PropertyChanged -= CaptionChanged;
            stateTimer.Stop();
            base.OnClosed(e);
        }
    }
}
