package com.livecaptions.translator.translate

import android.util.Log
import com.livecaptions.translator.AppPrefs
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.net.URLEncoder
import java.util.concurrent.TimeUnit

/**
 * Port of the desktop WPF app's TranslateAPI.cs (Google / Google2 / OpenAI /
 * Ollama / DeepL). Every call returns the translated text or a string starting
 * with "[ERROR]" (mirrors the desktop behaviour so the UI can flag failures).
 */
object TranslationClient {

    private const val TIMEOUT_SECONDS = 15L
    private const val GOOGLE2_API_KEY = "AIzaSyA6EEtrDCfBkHV8uU2lgGY-N383ZgAOo7Y"

    // English names used inside LLM prompts (mirrors desktop SupportedLanguages).
    private val LANG_NAMES = mapOf(
        "zh" to "Simplified Chinese", "en" to "English", "ja" to "Japanese",
        "ko" to "Korean", "fr" to "French", "de" to "German", "es" to "Spanish",
        "ru" to "Russian", "pt" to "Portuguese", "it" to "Italian"
    )

    private val jsonMedia = "application/json; charset=utf-8".toMediaType()

    private val http: OkHttpClient by lazy {
        OkHttpClient.Builder()
            .connectTimeout(TIMEOUT_SECONDS, TimeUnit.SECONDS)
            .readTimeout(TIMEOUT_SECONDS, TimeUnit.SECONDS)
            .writeTimeout(TIMEOUT_SECONDS, TimeUnit.SECONDS)
            .build()
    }

    fun languageName(code: String): String = LANG_NAMES[code] ?: code

    /**
     * Applies the optional pre-processing steps the user enabled:
     * text sanitation (merge wrapped lines) and the code filter.
     *
     * Returns an empty string when the text should not be translated.
     */
    fun prepare(text: String): String {
        var result = text
        if (AppPrefs.textSanitizeEnabled) {
            result = TextSanitizer.sanitize(result)
        }
        if (result.isBlank()) return ""
        if (CodeFilter.isCode(result)) return ""
        return result
    }

    /**
     * Determines the language the text should be translated into.
     *
     * With "smart translation" enabled, text that is already in the
     * target language is translated back into the source language. This
     * is the behaviour of CopyTranslator's smart translation.
     */
    fun resolveTargetLanguage(text: String): String {
        val target = AppPrefs.targetLanguage
        if (!AppPrefs.smartTranslateEnabled) return target

        val detected = LanguageDetector.detect(text)
        if (detected == LanguageDetector.Language.Unknown) return target

        val detectedTag = LanguageDetector.toTag(detected)
        val targetTag = targetTagOf(target)

        if (LanguageDetector.isSameLanguage(detectedTag, targetTag)) {
            val source = AppPrefs.sourceLanguage
            // "auto" means the source language is unknown, so there is
            // nothing sensible to translate back into.
            if (source != AppPrefs.SOURCE_AUTO &&
                !LanguageDetector.isSameLanguage(sourceTagOf(source), targetTag)
            ) {
                return sourceTagOf(source)
            }
        }
        return target
    }

    /**
     * Maps the short language codes used in the settings to BCP-47 tags.
     */
    private fun targetTagOf(code: String): String = when (code) {
        "zh" -> "zh-CN"
        else -> code
    }

    private fun sourceTagOf(code: String): String = when (code) {
        "zh" -> "zh-CN"
        "auto" -> ""
        else -> code
    }

    /**
     * Translates a piece of text with the configured engine.
     *
     * The text is sanitised first, and the target language may be swapped
     * by the smart translation logic.
     *
     * Returns an empty string when the text must not be translated (code,
     * or nothing left after sanitising).
     */
    suspend fun translate(text: String): String {
        val prepared = prepare(text)
        if (prepared.isBlank()) {
            Log.i("TranslationClient", "skipped (code or empty)")
            return ""
        }
        return translatePrepared(prepared)
    }

    /**
     * Translates text that has already been through [prepare].
     */
    suspend fun translatePrepared(prepared: String): String = withContext(Dispatchers.IO) {
        if (prepared.isBlank()) return@withContext ""
        try {
            val target = resolveTargetLanguage(prepared)
            when (AppPrefs.engine) {
                AppPrefs.ENGINE_GOOGLE -> google(prepared, target)
                AppPrefs.ENGINE_GOOGLE2 -> google2(prepared, target)
                AppPrefs.ENGINE_OPENAI -> openAI(prepared, target)
                AppPrefs.ENGINE_OLLAMA -> ollama(prepared, target)
                AppPrefs.ENGINE_DEEPL -> deepL(prepared, target)
                else -> "[ERROR] Unknown engine: ${AppPrefs.engine}"
            }
        } catch (e: Exception) {
            "[ERROR] Translation Failed: ${e.message ?: e.javaClass.simpleName}"
        }
    }

    private fun encode(s: String) = URLEncoder.encode(s, "UTF-8")

    // ---------------------------------------------------------------- Google
    // GET https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl=auto&tl=xx&q=...
    // Response: [[ "translated" ], ... ] -> take [0][0]
    private fun google(text: String, target: String): String {
        val source = AppPrefs.sourceLanguage
        val url = "https://clients5.google.com/translate_a/t" +
            "?client=dict-chrome-ex&sl=${encode(source)}&tl=${encode(target)}&q=${encode(text)}"
        val resp = http.newCall(Request.Builder().url(url).build()).execute()
        resp.use { r ->
            val body = r.body?.string() ?: return "[ERROR] Empty response"
            if (!r.isSuccessful) return "[ERROR] Translation Failed: HTTP Error - ${r.code}"
            val arr = JSONArray(body)
            val first = arr.optJSONArray(0) ?: return "[ERROR] Unexpected response format"
            return first.optString(0, body)
        }
    }

    // --------------------------------------------------------------- Google2
    // GET https://dictionaryextension-pa.googleapis.com/v1/dictionaryExtensionData
    //     ?language=xx&key=..&term=..&strategy=2   header: x-referer chrome-extension://...
    // Response: { "translateResponse": { "translateText": "..." } }
    private fun google2(text: String, target: String): String {
        val url = "https://dictionaryextension-pa.googleapis.com/v1/dictionaryExtensionData" +
            "?language=${encode(target)}&key=$GOOGLE2_API_KEY&term=${encode(text)}&strategy=2"
        val req = Request.Builder()
            .url(url)
            .header("x-referer", "chrome-extension://mgijmajocgfcbeboacabfgobmjgjcoja")
            .build()
        val resp = http.newCall(req).execute()
        resp.use { r ->
            val body = r.body?.string() ?: return "[ERROR] Empty response"
            if (!r.isSuccessful) return "[ERROR] Translation Failed: HTTP Error - ${r.code}"
            val root = JSONObject(body)
            val tr = root.optJSONObject("translateResponse")
                ?: return "[ERROR] Translation Failed: Unexpected API response format"
            return tr.optString("translateText", body)
        }
    }

    // ---------------------------------------------------- LLM shared helpers
    private fun buildMessages(text: String, target: String): JSONArray {
        val messages = JSONArray()
        val prompt = AppPrefs.promptTemplate.replace("%s", languageName(target))
        messages.put(JSONObject().put("role", "system").put("content", prompt))
        messages.put(JSONObject().put("role", "user").put("content", "🔤 $text 🔤"))
        return messages
    }

    private fun stripThinking(output: String): String {
        // Remove <think>...</think> style model reasoning blocks.
        val cleaned = output.replace(Regex("(?s)<think>.*?</think>"), "").trim()
        return cleaned.ifEmpty { output.trim() }
    }

    // ---------------------------------------------------------------- OpenAI
    // POST {base}/chat/completions  Authorization: Bearer <key>
    // Response: choices[0].message.content
    private fun openAI(text: String, target: String): String {
        val payload = JSONObject()
            .put("model", AppPrefs.openaiModel)
            .put("temperature", 0.0)
            .put("messages", buildMessages(text, target))
        val req = Request.Builder()
            .url(AppPrefs.openaiBaseUrl)
            .header("Authorization", "Bearer ${AppPrefs.openaiKey}")
            .post(payload.toString().toRequestBody(jsonMedia))
            .build()
        val resp = http.newCall(req).execute()
        resp.use { r ->
            val body = r.body?.string() ?: return "[ERROR] Empty response"
            if (!r.isSuccessful) return "[ERROR] Translation Failed: HTTP Error - ${r.code}"
            val root = JSONObject(body)
            val content = root.getJSONArray("choices").getJSONObject(0)
                .getJSONObject("message").getString("content")
            return stripThinking(content)
        }
    }

    // ---------------------------------------------------------------- Ollama
    // POST {base}/api/chat  Response: { "message": { "content": "..." } }
    private fun ollama(text: String, target: String): String {
        val base = AppPrefs.ollamaBaseUrl.trimEnd('/')
        val payload = JSONObject()
            .put("model", AppPrefs.ollamaModel)
            .put("stream", false)
            .put("keep_alive", "5m")
            .put("messages", buildMessages(text, target))
        val req = Request.Builder()
            .url("$base/api/chat")
            .post(payload.toString().toRequestBody(jsonMedia))
            .build()
        val resp = http.newCall(req).execute()
        resp.use { r ->
            val body = r.body?.string() ?: return "[ERROR] Empty response"
            if (!r.isSuccessful) return "[ERROR] Translation Failed: HTTP Error - ${r.code}"
            val root = JSONObject(body)
            val content = root.getJSONObject("message").getString("content")
            return stripThinking(content)
        }
    }

    // ----------------------------------------------------------------- DeepL
    // POST {base}  Authorization: DeepL-Auth-Key <key>
    // Body: {"text":["..."],"target_lang":"XX"}  Response: translations[0].text
    private fun deepL(text: String, target: String): String {
        var targetLang = target.uppercase()
        // DeepL needs regional variants for some languages.
        if (targetLang == "ZH") targetLang = "ZH"
        if (targetLang == "PT") targetLang = "PT-BR"
        val payload = JSONObject()
            .put("text", JSONArray().put(text))
            .put("target_lang", targetLang)
        val req = Request.Builder()
            .url("https://api-free.deepl.com/v2/translate")
            .header("Authorization", "DeepL-Auth-Key ${AppPrefs.deeplKey}")
            .post(payload.toString().toRequestBody(jsonMedia))
            .build()
        val resp = http.newCall(req).execute()
        resp.use { r ->
            val body = r.body?.string() ?: return "[ERROR] Empty response"
            if (!r.isSuccessful) return "[ERROR] Translation Failed: HTTP Error - ${r.code}"
            val translations = JSONObject(body).getJSONArray("translations")
            if (translations.length() == 0) return "[ERROR] Translation Failed: No valid feedback"
            return translations.getJSONObject(0).getString("text")
        }
    }
}
