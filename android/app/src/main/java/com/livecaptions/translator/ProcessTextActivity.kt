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

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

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

        showResult("…", prepared)

        lifecycleScope.launch(Dispatchers.IO) {
            val result = TranslationClient.translate(prepared)
            runOnUiThread {
                showResult(result, prepared)
                persist(prepared, result)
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
            val db = HistoryDbHelper(this)
            db.insert(source, translated, AppPrefs.engine)
        } catch (e: Exception) {
            // History is best-effort.
        }
    }
}
