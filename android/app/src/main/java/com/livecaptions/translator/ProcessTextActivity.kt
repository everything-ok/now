package com.livecaptions.translator

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.TextView
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.lifecycle.lifecycleScope
import com.livecaptions.translator.db.HistoryDbHelper
import com.livecaptions.translator.translate.CodeFilter
import com.livecaptions.translator.translate.LanguageDetector
import com.livecaptions.translator.translate.TextSanitizer
import com.livecaptions.translator.translate.TranslationClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

/**
 * Handles the "Translate" entry that Android shows in the text selection
 * menu of any app.
 *
 * This is the "menu selection translation" of screen-translator. It is the
 * fallback for apps that do not emit the selection-changed accessibility
 * event (WebView based apps in particular), and it is also the most
 * discoverable entry point for users: long-press any word, tap 翻译, done.
 *
 * The activity is transparent and finishes itself once the translation is
 * shown.
 */
class ProcessTextActivity : ComponentActivity() {

    companion object {
        /** The longest text that is sent to the translation service. */
        const val MAX_TEXT_LENGTH = 5000
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        // The preferences must be initialised before they are read. This
        // activity is started by the system from the text selection menu,
        // so the initialisation cannot be assumed to have happened in
        // MainActivity.
        AppPrefs.init(applicationContext)

        val selected = extractSelectedText(intent)
        if (selected.isNullOrBlank()) {
            Toast.makeText(this, R.string.process_text_empty, Toast.LENGTH_SHORT).show()
            finish()
            return
        }

        val prepared = TextSanitizer.sanitize(selected)
        if (prepared.isEmpty() || CodeFilter.isCode(prepared)) {
            Toast.makeText(this, R.string.process_text_skipped, Toast.LENGTH_SHORT).show()
            finish()
            return
        }

        // A malicious or a buggy app could put a huge amount of text
        // into the intent. The text is sent to the translation service
        // and shown on the screen, so it has to be limited.
        val limited = prepared.take(MAX_TEXT_LENGTH)

        showResult("…", limited)

        lifecycleScope.launch(Dispatchers.IO) {
            val result = TranslationClient.translate(limited)
            runOnUiThread {
                // The activity may have been closed while the
                // translation was running.
                if (isFinishing || isDestroyed) return@runOnUiThread
                showResult(result, limited)
                persist(limited, result)
            }
        }
    }

    /**
     * Reads the selected text out of the PROCESS_TEXT intent.
     *
     * The text can arrive in EXTRA_PROCESS_TEXT as a CharSequence, and
     * additionally in EXTRA_SELECTION for some apps.
     */
    private fun extractSelectedText(intent: Intent?): String? {
        if (intent == null) return null

        intent.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT)?.let {
            return it.toString()
        }

        // Some apps put the selection in a ClipData item instead.
        val clip = intent.clipData
        if (clip != null && clip.itemCount > 0) {
            clip.getItemAt(0).text?.let { return it.toString() }
        }

        return null
    }

    private var resultText: TextView? = null
    private var sourceText: TextView? = null

    private fun showResult(translated: String, source: String) {
        if (resultText == null) {
            val density = resources.displayMetrics.density
            val container = android.widget.LinearLayout(this).apply {
                orientation = android.widget.LinearLayout.VERTICAL
                setPadding(
                    (16 * density).toInt(), (12 * density).toInt(),
                    (16 * density).toInt(), (12 * density).toInt()
                )
                setBackgroundColor(getColor(R.color.overlay_bg))
            }

            sourceText = TextView(this).apply {
                text = source
                textSize = 13f
                setTextColor(0xFFB0B0B0.toInt())
                maxLines = 3
            }
            resultText = TextView(this).apply {
                text = translated
                textSize = 16f
                setTextColor(0xFFFFFFFF.toInt())
                maxLines = 6
            }

            container.addView(sourceText)
            container.addView(resultText)
            setContentView(container)
        } else {
            resultText?.text = translated
        }
    }

    private fun persist(source: String, translated: String) {
        try {
            // The helper keeps a connection open, so it has to be
            // closed again. It is created for the single write.
            val db = HistoryDbHelper(this)
            try {
                db.insert(source, translated, AppPrefs.engine)
            } finally {
                db.close()
            }
        } catch (e: Exception) {
            // History is best-effort.
        }
    }
}
