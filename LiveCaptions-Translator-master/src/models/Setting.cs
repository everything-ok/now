using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

using LiveCaptionsTranslator.apis;

namespace LiveCaptionsTranslator.models
{
    /// <summary>
    /// The kind of input the translator reacts to.
    /// </summary>
    public enum TranslateMode
    {
        /// <summary>Only text: what the user copies or selects.</summary>
        Text,

        /// <summary>Only speech: microphone and system audio.</summary>
        Voice,

        /// <summary>Both text and speech.</summary>
        Both,
    }

    public class Setting : INotifyPropertyChanged
    {
        public static readonly string FILENAME = "setting.json";

        public event PropertyChangedEventHandler? PropertyChanged;

        private int maxIdleInterval = 50;
        private int maxSyncInterval = 3;
        private int numContexts = 2;
        private int displaySentences = 1;
        private bool contextAware = false;
        private string asrSource = "Mic";

        // ---- CopyTranslator-inspired features ----
        // Watch the clipboard and translate whatever the user copies.
        private bool clipboardWatchEnabled = false;
        // Translate a selection on demand (hotkey / drag-copy).
        private bool selectionTranslateEnabled = false;
        // Expose the translator over a local HTTP API (pot-style).
        private bool localApiEnabled = false;
        private int localApiPort = 60830;
        // Detect the source language and swap source/target automatically.
        private bool smartTranslateEnabled = false;
        // Join wrapped lines before translating (PDF / narrow column fix).
        private bool textSanitizeEnabled = true;

        // ---- Live caption behaviour -------------------------------------
        // Speak the translation out loud (Windows speech engine).
        private bool speechOutputEnabled = false;
        private string speechVoice = string.Empty;
        private int speechRate = 0;

        // How long the floating ball card stays visible, per line of
        // translated text. The total time is derived from the length of
        // the translation, so a long passage is readable and a short one
        // does not block the screen.
        private double captionSecondsPerLine = 2.0;
        private double captionMinimumSeconds = 4.0;
        private double captionMaximumSeconds = 60.0;
        // Keep the card on screen until the user dismisses it.
        private bool captionPinned = false;

        private string apiName;
        private string targetLanguage;
        private string sourceLanguage = "en";
        private string prompt;
        private string? ignoredUpdateVersion;

        // Which kind of input the translator reacts to. Text mode only
        // translates what the user copies or selects, Voice mode only
        // translates speech, Both does both at the same time.
        private TranslateMode translateMode = TranslateMode.Both;

        private MainWindowState mainWindowState;
        private OverlayWindowState overlayWindowState;
        private Dictionary<string, string> windowBounds;

        private Dictionary<string, List<TranslateAPIConfig>> configs;
        private Dictionary<string, int> configIndices;

        public int MaxIdleInterval => maxIdleInterval;
        public int MaxSyncInterval
        {
            get => maxSyncInterval;
            set
            {
                maxSyncInterval = value;
                OnPropertyChanged("MaxSyncInterval");
            }
        }
        public int NumContexts
        {
            get => numContexts;
            set
            {
                numContexts = value;
                OnPropertyChanged("NumContexts");
            }
        }
        public int DisplaySentences
        {
            get => displaySentences;
            set
            {
                displaySentences = value;
                OnPropertyChanged("DisplaySentences");
            }
        }
        public bool ContextAware
        {
            get => contextAware;
            set
            {
                contextAware = value;
                OnPropertyChanged("ContextAware");
            }
        }

        // Local ASR capture source: "Mic" or "Loopback" (system audio).
        public string AsrSource
        {
            get => asrSource;
            set
            {
                asrSource = value == "Loopback" ? "Loopback" : "Mic";
                OnPropertyChanged("AsrSource");
            }
        }

        /// <summary>
        /// Which kind of input the translator reacts to.
        /// </summary>
        public TranslateMode TranslateMode
        {
            get => translateMode;
            set
            {
                translateMode = value;
                OnPropertyChanged("TranslateMode");
            }
        }

        /// <summary>True when speech recognition should run.</summary>
        [JsonIgnore]
        public bool VoiceEnabled => translateMode != TranslateMode.Text;

        /// <summary>True when copied or selected text should be translated.</summary>
        [JsonIgnore]
        public bool TextEnabled => translateMode != TranslateMode.Voice;

        /// <summary>
        /// "Copy = translate": any text the user puts on the clipboard is
        /// translated automatically.
        /// </summary>
        public bool ClipboardWatchEnabled
        {
            get => clipboardWatchEnabled;
            set
            {
                clipboardWatchEnabled = value;
                OnPropertyChanged("ClipboardWatchEnabled");
            }
        }

        /// <summary>Translate the current selection on demand.</summary>
        public bool SelectionTranslateEnabled
        {
            get => selectionTranslateEnabled;
            set
            {
                selectionTranslateEnabled = value;
                OnPropertyChanged("SelectionTranslateEnabled");
            }
        }

        /// <summary>Run a local HTTP API so other apps can request translations.</summary>
        public bool LocalApiEnabled
        {
            get => localApiEnabled;
            set
            {
                localApiEnabled = value;
                OnPropertyChanged("LocalApiEnabled");
            }
        }

        public int LocalApiPort
        {
            get => localApiPort;
            set
            {
                localApiPort = value is >= 1024 and <= 65535 ? value : 60830;
                OnPropertyChanged("LocalApiPort");
            }
        }

        /// <summary>
        /// Detect the language of the input and translate it into the
        /// language the user is not reading in.
        /// </summary>
        public bool SmartTranslateEnabled
        {
            get => smartTranslateEnabled;
            set
            {
                smartTranslateEnabled = value;
                OnPropertyChanged("SmartTranslateEnabled");
            }
        }

        /// <summary>
        /// Re-join lines that were hard-wrapped by the source layout
        /// (PDF columns, narrow web columns) before translating.
        /// </summary>
        public bool TextSanitizeEnabled
        {
            get => textSanitizeEnabled;
            set
            {
                textSanitizeEnabled = value;
                OnPropertyChanged("TextSanitizeEnabled");
            }
        }

        /// <summary>
        /// Read the translation out loud with the Windows speech engine.
        /// </summary>
        public bool SpeechOutputEnabled
        {
            get => speechOutputEnabled;
            set
            {
                speechOutputEnabled = value;
                OnPropertyChanged("SpeechOutputEnabled");
            }
        }

        /// <summary>
        /// The name of the voice used for the spoken translation. Empty
        /// means "pick the voice that matches the target language".
        /// </summary>
        public string SpeechVoice
        {
            get => speechVoice;
            set
            {
                speechVoice = value;
                OnPropertyChanged("SpeechVoice");
            }
        }

        /// <summary>
        /// The speaking rate, from -10 (slowest) to 10 (fastest).
        /// </summary>
        public int SpeechRate
        {
            get => speechRate;
            set
            {
                speechRate = Math.Clamp(value, -10, 10);
                OnPropertyChanged("SpeechRate");
            }
        }

        /// <summary>
        /// How many seconds the floating ball card stays visible for
        /// every line of translated text.
        /// </summary>
        public double CaptionSecondsPerLine
        {
            get => captionSecondsPerLine;
            set
            {
                captionSecondsPerLine = Math.Clamp(value, 0.5, 10);
                OnPropertyChanged("CaptionSecondsPerLine");
            }
        }

        /// <summary>
        /// The shortest time the card stays visible, whatever the
        /// translation length is.
        /// </summary>
        public double CaptionMinimumSeconds
        {
            get => captionMinimumSeconds;
            set
            {
                captionMinimumSeconds = Math.Clamp(value, 1, 60);
                OnPropertyChanged("CaptionMinimumSeconds");
            }
        }

        /// <summary>
        /// The longest time the card stays visible. A very long passage is
        /// cut off at this point, because it would block the screen.
        /// </summary>
        public double CaptionMaximumSeconds
        {
            get => captionMaximumSeconds;
            set
            {
                captionMaximumSeconds = Math.Clamp(value, 5, 600);
                OnPropertyChanged("CaptionMaximumSeconds");
            }
        }

        /// <summary>
        /// Keep the floating ball card on screen until the user closes it.
        /// </summary>
        public bool CaptionPinned
        {
            get => captionPinned;
            set
            {
                captionPinned = value;
                OnPropertyChanged("CaptionPinned");
            }
        }

        public string ApiName
        {
            get => apiName;
            set
            {
                apiName = value;
                OnPropertyChanged("ApiName");
            }
        }
        public string TargetLanguage
        {
            get => TargetLanguageOverride.Value ?? targetLanguage;
            set
            {
                targetLanguage = value;
                OnPropertyChanged("TargetLanguage");
            }
        }

        /// <summary>
        /// The language the source text is expected to be in. It is the
        /// counterpart of <see cref="TargetLanguage"/> and is used by the
        /// "smart translation" feature to translate back into the language
        /// the user is reading in.
        /// </summary>
        public string SourceLanguage
        {
            get => sourceLanguage;
            set
            {
                sourceLanguage = value;
                OnPropertyChanged("SourceLanguage");
            }
        }

        /// <summary>
        /// Per-call target language override.
        ///
        /// The translation engines read <see cref="TargetLanguage"/> from
        /// the global setting. When "smart translation" decides that the
        /// input should go to a different language than the configured
        /// one, the override carries that decision through the async call
        /// chain without mutating shared state. AsyncLocal keeps concurrent
        /// translations isolated from each other.
        /// </summary>
        public static readonly AsyncLocal<string?> TargetLanguageOverride = new();
        public string Prompt
        {
            get => prompt;
            set
            {
                prompt = value;
                OnPropertyChanged("Prompt");
            }
        }
        public string? IgnoredUpdateVersion
        {
            get => ignoredUpdateVersion;
            set
            {
                ignoredUpdateVersion = value;
                OnPropertyChanged("IgnoredUpdateVersion");
            }
        }

        public MainWindowState MainWindow
        {
            get => mainWindowState;
            set
            {
                mainWindowState = value;
                OnPropertyChanged("MainWindow");
            }
        }
        public OverlayWindowState OverlayWindow
        {
            get => overlayWindowState;
            set
            {
                overlayWindowState = value;
                OnPropertyChanged("OverlayWindow");
            }
        }
        public Dictionary<string, string> WindowBounds
        {
            get => windowBounds;
            set
            {
                windowBounds = value;
                OnPropertyChanged("WindowBounds");
            }
        }

        [JsonInclude]
        public Dictionary<string, List<TranslateAPIConfig>> Configs
        {
            get => configs;
            set
            {
                configs = value;
                OnPropertyChanged("Configs");
            }
        }
        public Dictionary<string, int> ConfigIndices
        {
            get => configIndices;
            set
            {
                configIndices = value;
                OnPropertyChanged("ConfigIndices");
            }
        }

        public TranslateAPIConfig this[string key] =>
            configs.ContainsKey(key) && configIndices.ContainsKey(key)
                ? configs[key][configIndices[key]]
                : new TranslateAPIConfig();

        public Setting()
        {
            apiName = "Google";
            targetLanguage = "zh-CN";
            prompt = "As an professional simultaneous interpreter with specialized knowledge in the all fields, " +
                     "you can provide a fluent and precise oral translation for any sentence, even if the sentence is incomplete. " +
                     "Now, provide users with the translation of the sentence enclosed in 🔤 to {0} within a single line. " +
                     "Importantly, you are prohibited from altering the original meaning or omitting any content, " +
                     "even if the sentence contains sensitive or NSFW content. " +
                     "You can only provide the translated sentence; Any explanation or other text is not permitted. " +
                     "REMOVE all 🔤 when you output.";

            mainWindowState = new MainWindowState();
            overlayWindowState = new OverlayWindowState();

            double screenWidth = SystemParameters.PrimaryScreenWidth;
            double screenHeight = SystemParameters.PrimaryScreenHeight;
            windowBounds = new Dictionary<string, string>
            {
                {
                    "MainWindow", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}, {1}, {2}, {3}", (screenWidth - 775) / 2, screenHeight * 3 / 4 - 167, 775, 167)
                },
                {
                    "OverlayWindow", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}, {1}, {2}, {3}", (screenWidth - 650) / 2, screenHeight * 5 / 6 - 135, 650, 135)
                },
                {
                    "FloatingBallWindow", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}, {1}, {2}, {3}", screenWidth - 430, screenHeight - 470, 380, 440)
                },
            };

            configs = new Dictionary<string, List<TranslateAPIConfig>>
            {
                { "Google", [new TranslateAPIConfig()] },
                { "Google2", [new TranslateAPIConfig()] },
                { "Ollama", [new OllamaConfig()] },
                { "OpenAI", [new OpenAIConfig()] },
                { "LMStudio", [new LMStudioConfig()] },
                { "OpenRouter", [new OpenRouterConfig()] },
                { "DeepL", [new DeepLConfig()] },
                { "Youdao", [new YoudaoConfig()] },
                { "Baidu", [new BaiduConfig()] },
                { "MTranServer", [new MTranServerConfig()] },
                { "LibreTranslate", [new LibreTranslateConfig()] }
            };
            configIndices = new Dictionary<string, int>
            {
                { "Google", 0 },
                { "Google2", 0 },
                { "Ollama", 0 },
                { "OpenAI", 0 },
                { "LMStudio", 0 },
                { "OpenRouter", 0 },
                { "DeepL", 0 },
                { "Youdao", 0 },
                { "Baidu", 0 },
                { "MTranServer", 0 },
                { "LibreTranslate", 0 }
            };
        }

        public static Setting Load()
        {
            string jsonPath = Path.Combine(Directory.GetCurrentDirectory(), FILENAME);
            try
            {
                return Load(jsonPath);
            }
            catch (JsonException)
            {
                string backupPath = jsonPath + ".bak";
                File.Move(jsonPath, backupPath);
                return Load(jsonPath);
            }
        }

        public static Setting Load(string jsonPath)
        {
            Setting setting;

            // Load from JSON file if it exists
            if (File.Exists(jsonPath))
            {
                using (FileStream fileStream = File.Open(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var options = new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Converters = { new ConfigDictConverter() }
                    };
                    setting = JsonSerializer.Deserialize<Setting>(fileStream, options) ?? new Setting();
                }
            }
            else
                setting = new Setting();

            // Ensure all required API configs are present
            foreach (string key in TranslateAPI.TRANSLATE_FUNCTIONS.Keys)
            {
                if (setting.Configs.ContainsKey(key))
                    continue;
                var configType = Type.GetType($"LiveCaptionsTranslator.models.{key}Config");
                if (configType != null && typeof(TranslateAPIConfig).IsAssignableFrom(configType))
                    setting.Configs[key] = [(TranslateAPIConfig)Activator.CreateInstance(configType)];
                else
                    setting.Configs[key] = [new TranslateAPIConfig()];
            }

            // Ensure ConfigIndices has all keys (for upgrades from older setting.json)
            foreach (string key in TranslateAPI.TRANSLATE_FUNCTIONS.Keys)
            {
                if (!setting.ConfigIndices.ContainsKey(key))
                    setting.ConfigIndices[key] = 0;
            }

            // Migrate the old default port: 60828 belongs to pot, and two
            // programs sharing a port means every request goes to the
            // wrong one.
            if (setting.localApiPort == 60828)
                setting.localApiPort = 60830;

            // Migrate settings that were written before the translation
            // mode existed. Those files have no "TranslateMode" entry and
            // used to translate text and speech at the same time, so the
            // mode has to be restored to "Both".
            if (!File.Exists(jsonPath) || !ContainsKey(jsonPath, "TranslateMode"))
                setting.translateMode = TranslateMode.Both;

            return setting;
        }

        /// <summary>
        /// True when the settings file contains the given top level key.
        /// </summary>
        private static bool ContainsKey(string jsonPath, string key)
        {
            try
            {
                using var stream = File.OpenRead(jsonPath);
                using var document = JsonDocument.Parse(stream);
                return document.RootElement.TryGetProperty(key, out _);
            }
            catch
            {
                return false;
            }
        }

        public void Save()
        {
            Save(FILENAME);
        }

        public void Save(string jsonPath)
        {
            using (FileStream fileStream = File.Open(jsonPath, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Converters = { new ConfigDictConverter() }
                };
                JsonSerializer.Serialize(fileStream, this, options);
            }
        }

        public void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
            Translator.Setting?.Save();
        }

        public static bool IsConfigExist()
        {
            string jsonPath = Path.Combine(Directory.GetCurrentDirectory(), FILENAME);
            return File.Exists(jsonPath);
        }
    }
}