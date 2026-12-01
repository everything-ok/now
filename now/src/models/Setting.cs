using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;

using LiveCaptionsTranslator.apis;
using LiveCaptionsTranslator.utils;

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
        // On by default: "copy = translate" is the single most used
        // entry point, and a feature the user never finds is a feature
        // the user never uses.
        private bool clipboardWatchEnabled = true;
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
        // Speak the translation out loud. "Edge" is the natural neural
        // engine (needs a network), "Local" is the always-available
        // Windows speech engine.
        private bool speechOutputEnabled = false;
        private string speechEngine = "Edge";
        // Preferred English accent of the neural voices: "US" or "GB".
        private string speechAccent = "US";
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

        // Start with Windows (HKCU Run key).
        private bool autoStart = false;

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
        /// The speech engine: "Edge" for the natural neural voices, or
        /// "Local" for the Windows speech engine, which works offline.
        /// An unknown value falls back to the local engine.
        /// </summary>
        public string SpeechEngine
        {
            get => speechEngine == "Edge" ? "Edge" : "Local";
            set
            {
                speechEngine = value == "Edge" ? "Edge" : "Local";
                OnPropertyChanged("SpeechEngine");
            }
        }

        /// <summary>
        /// The preferred English accent of the neural voices: "US" or
        /// "GB". Any other value falls back to "US".
        /// </summary>
        public string SpeechAccent
        {
            get => speechAccent == "GB" ? "GB" : "US";
            set
            {
                speechAccent = value == "GB" ? "GB" : "US";
                OnPropertyChanged("SpeechAccent");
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

        /// <summary>
        /// Start the translator automatically when Windows starts.
        /// Backed by the HKCU Run key; the property is the persisted
        /// opinion, the registry is written when the value changes.
        /// </summary>
        public bool AutoStart
        {
            get => autoStart;
            set
            {
                autoStart = value;
                OnPropertyChanged("AutoStart");
            }
        }

        public string ApiName
        {
            get => ApiNameOverride.Value ?? apiName;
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

        /// <summary>
        /// Per-call engine override.
        ///
        /// The same problem as <see cref="TargetLanguageOverride"/>: the
        /// "translate in parallel" feature calls several engines at the
        /// same time, and they cannot all use the globally selected one.
        /// The override carries the engine through the call chain without
        /// mutating the shared setting.
        /// </summary>
        public static readonly AsyncLocal<string?> ApiNameOverride = new();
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
            string jsonPath = GetSettingsPath();

            // Older versions stored the settings next to the executable.
            // When the program is started from a shortcut, that directory
            // was the working directory of the shortcut, so the file can
            // be found in a few well-known places. It is migrated once
            // into the application data directory.
            MigrateLegacySettings(jsonPath);

            try
            {
                return Load(jsonPath);
            }
            catch (JsonException)
            {
                // The backup written by the atomic save holds the state
                // from before the last write. It is tried first, so a
                // corruption does not lose the user's settings.
                //
                // The damaged file is only copied over the backup after
                // the backup was read: copying first would destroy the
                // only intact copy.
                string backupPath = jsonPath + ".bak";
                Setting? recovered = null;
                try
                {
                    if (File.Exists(backupPath))
                        recovered = Load(backupPath);
                }
                catch (JsonException)
                {
                    // The backup is damaged as well.
                }

                // Keep the damaged file as ".bak" for the user to inspect.
                //
                // The damaged file is copied (not moved) and then deleted,
                // so a leftover ".bak" from an earlier crash cannot make
                // the copy fail, and the fresh settings file can be
                // written to the original path.
                try
                {
                    File.Copy(jsonPath, backupPath, overwrite: true);
                    File.Delete(jsonPath);
                }
                catch
                {
                    // If the copy fails the file is still there; loading it
                    // again would throw again, so fall back to the defaults.
                    return recovered ?? new Setting();
                }

                if (recovered != null)
                    return recovered;

                return Load(jsonPath);
            }
        }

        /// <summary>
        /// Moves a settings file from an old location into the application
        /// data directory.
        ///
        /// The migration only runs when there is no settings file yet, so
        /// it never overwrites the current settings.
        /// </summary>
        private static void MigrateLegacySettings(string jsonPath)
        {
            SettingsFile.MigrateLegacySettings(jsonPath, FILENAME);
        }

        public static Setting Load(string jsonPath)
        {
            Setting setting;

            // Load from JSON file if it exists
            if (File.Exists(jsonPath))
            {
                using (FileStream fileStream = File.Open(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    setting = JsonSerializer.Deserialize<Setting>(fileStream, CreateSerializerOptions()) ?? new Setting();
                }
            }
            else
                setting = new Setting();

            // A hand-edited or a corrupted settings file can hold null for
            // the dictionaries. The deserialiser assigns the null as it
            // is, and every later access would throw a
            // NullReferenceException - which is not a JsonException, so
            // the recovery path below never ran and the application died
            // during the start-up.
            setting.Configs ??= new Dictionary<string, List<TranslateAPIConfig>>();
            setting.ConfigIndices ??= new Dictionary<string, int>();
            setting.WindowBounds ??= new Dictionary<string, string>();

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

            // A configuration list that is empty would make the indexer
            // return an empty configuration, and the settings window
            // would show nothing at all.
            foreach (string key in setting.Configs.Keys.ToList())
            {
                if (setting.Configs[key] == null || setting.Configs[key].Count == 0)
                {
                    var configType = Type.GetType($"LiveCaptionsTranslator.models.{key}Config");
                    if (configType != null && typeof(TranslateAPIConfig).IsAssignableFrom(configType))
                        setting.Configs[key] = [(TranslateAPIConfig)Activator.CreateInstance(configType)];
                    else
                        setting.Configs[key] = [new TranslateAPIConfig()];
                }
            }

            // Ensure ConfigIndices has all keys (for upgrades from older setting.json)
            foreach (string key in TranslateAPI.TRANSLATE_FUNCTIONS.Keys)
            {
                if (!setting.ConfigIndices.ContainsKey(key))
                    setting.ConfigIndices[key] = 0;
            }

            // An index that points outside of the configuration list would
            // throw an ArgumentOutOfRangeException when the configuration
            // was opened.
            foreach (string key in setting.ConfigIndices.Keys.ToList())
            {
                int index = setting.ConfigIndices[key];
                if (!setting.Configs.TryGetValue(key, out var list) || list.Count == 0)
                {
                    setting.ConfigIndices[key] = 0;
                    continue;
                }
                if (index < 0 || index >= list.Count)
                    setting.ConfigIndices[key] = 0;
            }

            // Every window needs a stored position: the lookup is a
            // dictionary index and threw a KeyNotFoundException when the
            // key was missing - which killed the main window during its
            // construction.
            var defaults = new Setting().WindowBounds;
            foreach (string key in defaults.Keys)
            {
                if (!setting.WindowBounds.TryGetValue(key, out string? bounds)
                    || string.IsNullOrWhiteSpace(bounds)
                    || !IsValidRect(bounds))
                {
                    setting.WindowBounds[key] = defaults[key];
                }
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

            // Migrate settings that were written before the clipboard
            // watch existed: "copy = translate" is on for them, which is
            // the default of a fresh installation as well. The key only
            // exists when the user (or a newer version) has made a
            // decision already, and that decision is kept.
            if (!File.Exists(jsonPath) || !ContainsKey(jsonPath, "ClipboardWatchEnabled"))
                setting.clipboardWatchEnabled = true;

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

        /// <summary>
        /// True when the stored value is a rectangle that WPF can parse.
        ///
        /// A hand-edited or a corrupted settings file can hold a value
        /// that Rect.Parse throws a FormatException on. The exception
        /// happened while the main window was being constructed, so the
        /// application died on the start-up.
        /// </summary>
        private static bool IsValidRect(string value)
        {
            try
            {
                var rect = System.Windows.Rect.Parse(value);
                // A rectangle with a negative size or a NaN coordinate is
                // not usable either.
                return !double.IsNaN(rect.Left) && !double.IsNaN(rect.Top) &&
                       !double.IsInfinity(rect.Left) && !double.IsInfinity(rect.Top) &&
                       rect.Width >= 0 && rect.Height >= 0 &&
                       !double.IsNaN(rect.Width) && !double.IsNaN(rect.Height);
            }
            catch
            {
                return false;
            }
        }

        public void Save()
        {
            Save(GetSettingsPath());
        }

        /// <summary>
        /// The directory that holds the settings file, the history database
        /// and the downloaded speech recognition model.
        ///
        /// The files must not live next to the executable: the program is
        /// often started from a shortcut, a taskbar entry or a file
        /// manager, and the current working directory is then something
        /// entirely different (often C:\Windows\System32, which is not
        /// writable by a normal user).
        /// </summary>
        public static string AppDataDirectory => SettingsFile.AppDataDirectory;

        /// <summary>The full path of the settings file.</summary>
        public static string GetSettingsPath() =>
            SettingsFile.GetSettingsPath(FILENAME);

        /// <summary>
        /// Writes the settings file.
        ///
        /// The file is written to a temporary file first and then moved
        /// into place, so a crash halfway through cannot leave a truncated
        /// (and therefore unreadable) settings file behind. Writing
        /// directly with FileMode.Create would truncate the file before
        /// the first byte was written.
        /// </summary>
        public void Save(string jsonPath)
        {
            try
            {
                SettingsFile.Save(this, jsonPath, CreateSerializerOptions());
            }
            catch
            {
                // A failed write must never take the application down.
                // The in-memory settings are still valid.
            }
        }

        /// <summary>
        /// The serialiser options used for the settings file.
        /// </summary>
        private static JsonSerializerOptions CreateSerializerOptions() =>
            new()
            {
                WriteIndented = true,
                Converters = { new ConfigDictConverter() }
            };

        public void OnPropertyChanged([CallerMemberName] string? propName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
            ScheduleSave();
        }

        /// <summary>
        /// Writes the settings file after the change burst has settled.
        ///
        /// Every property change triggers a save. Dragging the floating
        /// ball alone produces dozens of changes per second, and writing
        /// the whole file each time is both slow and unnecessary. The
        /// writes are therefore coalesced: the file is written once,
        /// shortly after the last change.
        /// </summary>
        private static readonly object saveLock = new object();
        private static Timer? saveTimer;

        /// <summary>
        /// Requests a write of the settings file. Multiple requests
        /// within a short window result in a single write.
        /// </summary>
        public static void ScheduleSave()
        {
            lock (saveLock)
            {
                if (saveTimer != null)
                {
                    // A write is already pending: it will pick up the
                    // current state, so there is nothing more to do.
                    saveTimer.Change(SAVE_DEBOUNCE_MS, Timeout.Infinite);
                    return;
                }

                saveTimer = new Timer(
                    _ => FlushSave(),
                    null, SAVE_DEBOUNCE_MS, Timeout.Infinite);
            }
        }

        private const int SAVE_DEBOUNCE_MS = 500;

        /// <summary>
        /// Writes the pending settings change to disk.
        /// </summary>
        private static void FlushSave()
        {
            lock (saveLock)
            {
                saveTimer?.Dispose();
                saveTimer = null;
            }

            try
            {
                Translator.Setting?.Save();
            }
            catch
            {
                // Never let a settings write take the application down.
            }
        }

        /// <summary>
        /// Writes the settings immediately, bypassing the debounce.
        /// Used on shutdown so that nothing is lost.
        /// </summary>
        public static void FlushPendingSave()
        {
            lock (saveLock)
            {
                if (saveTimer == null)
                    return;
            }
            FlushSave();
        }

        public static bool IsConfigExist()
        {
            return File.Exists(GetSettingsPath());
        }
    }
}