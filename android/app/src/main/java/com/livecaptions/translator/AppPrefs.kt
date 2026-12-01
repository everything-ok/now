package com.livecaptions.translator

import android.content.Context
import android.content.SharedPreferences
import com.livecaptions.translator.BuildConfig

/**
 * Central settings store backed by SharedPreferences.
 */
object AppPrefs {
    private const val FILE = "settings"

    const val ENGINE_GOOGLE = "Google"
    const val ENGINE_GOOGLE2 = "Google2"
    const val ENGINE_OPENAI = "OpenAI"
    const val ENGINE_OLLAMA = "Ollama"
    const val ENGINE_DEEPL = "DeepL"

    val ENGINES = arrayOf(ENGINE_GOOGLE, ENGINE_GOOGLE2, ENGINE_OPENAI, ENGINE_OLLAMA, ENGINE_DEEPL)

    const val SOURCE_AUTO = "auto"

    val LANGUAGES = linkedMapOf(
        "zh" to "中文",
        "en" to "English",
        "ja" to "日本語",
        "ko" to "한국어",
        "fr" to "Français",
        "de" to "Deutsch",
        "es" to "Español",
        "ru" to "Русский",
        "pt" to "Português",
        "it" to "Italiano"
    )

    private lateinit var prefs: SharedPreferences

    fun init(context: Context) {
        if (!::prefs.isInitialized) {
            prefs = context.applicationContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)
        }
    }

    private fun string(key: String, def: String) = prefs.getString(key, def) ?: def

    var engine: String
        get() = string("engine", ENGINE_GOOGLE)
        set(v) = prefs.edit().putString("engine", v).apply()

    var sourceLanguage: String
        get() = string("source_language", SOURCE_AUTO)
        set(v) = prefs.edit().putString("source_language", v).apply()

    var targetLanguage: String
        get() = string("target_language", "zh")
        set(v) = prefs.edit().putString("target_language", v).apply()

    var overlayLines: Int
        get() = prefs.getInt("overlay_lines", 2)
        set(v) = prefs.edit().putInt("overlay_lines", v).apply()

    var overlayEnabled: Boolean
        get() = prefs.getBoolean("overlay_enabled", false)
        set(v) = prefs.edit().putBoolean("overlay_enabled", v).apply()

    /**
     * Whether the accessibility-based screen text capture is active.
     * Defaults to ON so the feature is usable right after the user has
     * granted the accessibility permission - no extra hunting for a switch.
     */
    var captureEnabled: Boolean
        get() = prefs.getBoolean("capture_enabled", true)
        set(v) = prefs.edit().putBoolean("capture_enabled", v).apply()

    /**
     * Translate text the user selects in any app.
     *
     * This is the "selection translation" trigger of screen-translator: a
     * long-press selection fires the accessibility selection event, and
     * the selected fragment is translated on its own.
     */
    var selectionTranslateEnabled: Boolean
        get() = prefs.getBoolean("selection_translate_enabled", true)
        set(v) = prefs.edit().putBoolean("selection_translate_enabled", v).apply()

    /**
     * Show the floating translation ball.
     *
     * The ball can be dragged onto a word to translate it, which works
     * even in apps whose text is not exposed to the accessibility tree
     * as selectable text.
     */
    var floatingBallEnabled: Boolean
        get() = prefs.getBoolean("floating_ball_enabled", false)
        set(v) = prefs.edit().putBoolean("floating_ball_enabled", v).apply()

    /**
     * Detect the language of the captured text and translate it into the
     * language the user is not reading in.
     */
    var smartTranslateEnabled: Boolean
        get() = prefs.getBoolean("smart_translate_enabled", false)
        set(v) = prefs.edit().putBoolean("smart_translate_enabled", v).apply()

    /**
     * Re-join lines that were hard-wrapped by the source layout
     * (PDF columns, narrow web columns) before translating.
     */
    var textSanitizeEnabled: Boolean
        get() = prefs.getBoolean("text_sanitize_enabled", true)
        set(v) = prefs.edit().putBoolean("text_sanitize_enabled", v).apply()

    /**
     * Package names that must never be captured, separated by commas.
     * An empty list means "capture everywhere".
     */
    var captureBlacklist: String
        get() = string("capture_blacklist", "")
        set(v) = prefs.edit().putString("capture_blacklist", v).apply()

    /**
     * Package names that are the only ones captured. When this list is
     * not empty, the blacklist is ignored.
     */
    var captureWhitelist: String
        get() = string("capture_whitelist", "")
        set(v) = prefs.edit().putString("capture_whitelist", v).apply()

    /**
     * True when the given package may be captured, honouring the
     * whitelist/blacklist rules.
     */
    fun isPackageAllowed(packageName: String?): Boolean {
        if (packageName.isNullOrEmpty()) return true
        // Never capture our own UI.
        if (packageName == thisPackageName()) return false

        val white = captureWhitelist.split(',')
            .map { it.trim() }
            .filter { it.isNotEmpty() }
        if (white.isNotEmpty())
            return white.any { packageName == it || packageName.startsWith("$it.") }

        val black = captureBlacklist.split(',')
            .map { it.trim() }
            .filter { it.isNotEmpty() }
        if (black.isNotEmpty())
            return black.none { packageName == it || packageName.startsWith("$it.") }

        return true
    }

    /**
     * The application id of this app.
     *
     * The id comes from the manifest (BuildConfig), not from the source
     * package name: the application id and the namespace are independent
     * in Gradle ("com.now.translator" vs "com.livecaptions.translator"),
     * and hardcoding either of them makes the "do not capture our own UI"
     * check silently stop working.
     */
    private fun thisPackageName(): String = BuildConfig.APPLICATION_ID

    var promptTemplate: String
        get() = string(
            "prompt_template",
            "You are a helpful assistant that translates subtitles. " +
                "Translate the user message to %s. Output ONLY the translation, " +
                "no explanations, no notes, keep it concise."
        )
        set(v) = prefs.edit().putString("prompt_template", v).apply()

    // ---- OpenAI ----
    var openaiBaseUrl: String
        get() = string("openai_base_url", "https://api.openai.com/v1/chat/completions")
        set(v) = prefs.edit().putString("openai_base_url", v).apply()
    var openaiKey: String
        get() = string("openai_key", "")
        set(v) = prefs.edit().putString("openai_key", v).apply()
    var openaiModel: String
        get() = string("openai_model", "gpt-4o-mini")
        set(v) = prefs.edit().putString("openai_model", v).apply()

    // ---- Ollama ----
    var ollamaBaseUrl: String
        get() = string("ollama_base_url", "http://127.0.0.1:11434")
        set(v) = prefs.edit().putString("ollama_base_url", v).apply()
    var ollamaModel: String
        get() = string("ollama_model", "qwen2.5:3b")
        set(v) = prefs.edit().putString("ollama_model", v).apply()

    // ---- DeepL ----
    var deeplKey: String
        get() = string("deepl_key", "")
        set(v) = prefs.edit().putString("deepl_key", v).apply()

    val isLLMBased: Boolean
        get() = engine == ENGINE_OPENAI || engine == ENGINE_OLLAMA
}
