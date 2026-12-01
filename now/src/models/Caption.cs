using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.models
{
    public class Caption : INotifyPropertyChanged
    {
        public const int MAX_CONTEXTS = 10;

        private static Caption? instance = null;
        public event PropertyChangedEventHandler? PropertyChanged;

        private string displayOriginalCaption = string.Empty;
        private string displayTranslatedCaption = string.Empty;
        private string overlayOriginalCaption = " ";
        private string overlayCurrentTranslation = " ";
        private string overlayNoticePrefix = " ";

        private string originalCaption = string.Empty;
        private string translatedCaption = string.Empty;
        private bool showOriginalCaption = true;

        /// <summary>
        /// Whether the original text is shown next to the translation.
        ///
        /// For speech translation the original sentence helps the user
        /// follow the conversation. For copied text the user already knows
        /// what they copied, so only the translation is shown.
        /// </summary>
        public bool ShowOriginalCaption
        {
            get => showOriginalCaption;
            set
            {
                if (showOriginalCaption == value)
                    return;
                showOriginalCaption = value;
                OnPropertyChanged(nameof(ShowOriginalCaption));
            }
        }

        public string OriginalCaption
        {
            get => originalCaption;
            set
            {
                originalCaption = value;
                OnPropertyChanged(nameof(OriginalCaption));
                OnPropertyChanged(nameof(FullOriginalCaption));
            }
        }

        public string TranslatedCaption
        {
            get => translatedCaption;
            set
            {
                translatedCaption = value;
                OnPropertyChanged(nameof(TranslatedCaption));
                OnPropertyChanged(nameof(FullTranslatedCaption));
            }
        }

        /// <summary>
        /// The untruncated original text.
        ///
        /// <see cref="DisplayOriginalCaption"/> is deliberately shortened so
        /// the main page stays readable, but the floating ball has enough
        /// room to show the whole thing, so it binds to this instead.
        /// </summary>
        public string FullOriginalCaption
        {
            get => string.IsNullOrEmpty(OriginalCaption) ? DisplayOriginalCaption : OriginalCaption;
        }

        /// <summary>
        /// The untruncated translation, used by the floating ball.
        /// </summary>
        public string FullTranslatedCaption
        {
            get => string.IsNullOrEmpty(TranslatedCaption) ? DisplayTranslatedCaption : TranslatedCaption;
        }

        /// <summary>
        /// The recent translations that form the context for the next
        /// translation.
        ///
        /// The queue is read from the UI thread (the log cards) and
        /// written from the translation callback, so it must be thread
        /// safe. A plain Queue&lt;T&gt; is not: Enqueue replaces the
        /// internal array when the queue grows, which invalidates a
        /// concurrent enumerator.
        /// </summary>
        public ContextQueue Contexts { get; } = new(MAX_CONTEXTS);

        public IEnumerable<TranslationHistoryEntry> AwareContexts => GetPreviousContexts(Translator.Setting.NumContexts);
        public string AwareContextsCaption => GetPreviousText(Translator.Setting.NumContexts, TextType.Caption);

        public IEnumerable<TranslationHistoryEntry> DisplayLogCards =>
            GetPreviousContexts(Translator.Setting.DisplaySentences).Reverse();

        public string DisplayOriginalCaption
        {
            get => displayOriginalCaption;
            set
            {
                displayOriginalCaption = value;
                OnPropertyChanged("DisplayOriginalCaption");
            }
        }
        public string DisplayTranslatedCaption
        {
            get => displayTranslatedCaption;
            set
            {
                displayTranslatedCaption = value;
                OnPropertyChanged("DisplayTranslatedCaption");
            }
        }

        public string OverlayOriginalCaption
        {
            get => overlayOriginalCaption;
            set
            {
                overlayOriginalCaption = value;
                OnPropertyChanged("OverlayOriginalCaption");
            }
        }
        public string OverlayNoticePrefix
        {
            get => overlayNoticePrefix;
            set
            {
                overlayNoticePrefix = value;
                OnPropertyChanged("OverlayNoticePrefix");
            }
        }
        public string OverlayCurrentTranslation
        {
            get => overlayCurrentTranslation;
            set
            {
                overlayCurrentTranslation = value;
                OnPropertyChanged("OverlayCurrentTranslation");
            }
        }

        public string OverlayPreviousTranslation =>
            GetPreviousText(Translator.Setting.DisplaySentences, TextType.Translation);

        private Caption()
        {
        }

        public static Caption GetInstance()
        {
            if (instance != null)
                return instance;
            instance = new Caption();
            return instance;
        }

        public string GetPreviousText(int count, TextType textType)
        {
            if (count <= 0)
                return string.Empty;

            var snapshot = Contexts.ToList();
            if (snapshot.Count == 0)
                return string.Empty;

            // The last "count" entries, oldest first.
            var selected = snapshot.Skip(Math.Max(0, snapshot.Count - count)).ToList();

            var prev = selected
                .Select(entry => entry == null || string.CompareOrdinal(entry.TranslatedText, "N/A") == 0 ||
                                 entry.TranslatedText.Contains("[ERROR]") || entry.TranslatedText.Contains("[WARNING]") ?
                    "" : (textType == TextType.Caption ? entry.SourceText : entry.TranslatedText))
                .Aggregate((accu, cur) =>
                {
                    if (!string.IsNullOrEmpty(accu))
                    {
                        if (Array.IndexOf(TextUtil.PUNC_EOS, accu[^1]) == -1)
                            accu += TextUtil.isCJChar(accu[^1]) ? "。" : ". ";
                        else
                            accu += TextUtil.isCJChar(accu[^1]) ? "" : " ";
                    }
                    cur = RegexPatterns.NoticePrefix().Replace(cur, "");
                    return accu + cur;
                });

            if (textType == TextType.Translation)
                prev = RegexPatterns.NoticePrefix().Replace(prev, "");
            if (!string.IsNullOrEmpty(prev) && Array.IndexOf(TextUtil.PUNC_EOS, prev[^1]) == -1)
                prev += TextUtil.isCJChar(prev[^1]) ? "。" : ".";
            if (!string.IsNullOrEmpty(prev) && Encoding.UTF8.GetByteCount(prev[^1].ToString()) < 2)
                prev += " ";
            return prev;
        }

        public IEnumerable<TranslationHistoryEntry> GetPreviousContexts(int count)
        {
            if (count <= 0)
                return [];

            var snapshot = Contexts.ToList();
            if (snapshot.Count == 0)
                return [];

            // The last "count" entries, oldest first.
            return snapshot.Skip(Math.Max(0, snapshot.Count - count))
                .Where(entry => entry != null && string.CompareOrdinal(entry.TranslatedText, "N/A") != 0 &&
                                !entry.TranslatedText.Contains("[ERROR]") &&
                                !entry.TranslatedText.Contains("[WARNING]"));
        }

        public void OnPropertyChanged([CallerMemberName] string propName = "")
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
        }
    }

    public enum TextType
    {
        Caption,
        Translation
    }
}