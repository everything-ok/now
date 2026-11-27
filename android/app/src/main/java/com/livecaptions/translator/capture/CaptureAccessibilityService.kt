package com.livecaptions.translator.capture

import android.accessibilityservice.AccessibilityService
import android.content.Intent
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import com.livecaptions.translator.TranslatorBus
import com.livecaptions.translator.db.HistoryDbHelper
import com.livecaptions.translator.translate.CodeFilter
import com.livecaptions.translator.translate.TranslationClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/**
 * Screen text capture: reads the foreground window content through the
 * accessibility pipeline, extracts only NEW text (baseline + seen-set +
 * prefix growth, mirroring the Windows WindowCaptureService), buffers
 * fragments into complete sentences, filters code lines, then pushes each
 * sentence through the shared translation pipeline
 * (TranslatorBus -> overlay/UI + history database).
 *
 * It additionally implements the "selection translation" trigger used by
 * screen-translator: when the user selects text in any app, the selection
 * is picked up from the
 * `TYPE_VIEW_TEXT_SELECTION_CHANGED` event and translated on its own.
 */
class CaptureAccessibilityService : AccessibilityService() {

    companion object {
        const val TAG = "CaptureA11y"
        const val PREFS_ACTION = "com.now.translator.CAPTURE_STATE"

        /** Broadcast action telling the UI that a new line was captured. */
        const val ACTION_CAPTURED = "com.now.translator.ACTION_CAPTURED"
        const val EXTRA_TEXT = "text"

        /** Broadcast action for a selection-triggered translation. */
        const val ACTION_SELECTION = "com.now.translator.ACTION_SELECTION"
        const val EXTRA_SOURCE = "source"
        const val EXTRA_TRANSLATED = "translated"

        @Volatile
        var running: Boolean = false
            private set

        // Last lines captured, for the settings screen to display.
        @Volatile
        var lastCapturedLine: String = ""
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private val mainHandler = Handler(Looper.getMainLooper())
    private var pendingRunnable: Runnable? = null

    // Incremental extraction state
    private var baselineTaken = false
    private var lastBlob = ""
    private val seenQueue = ArrayDeque<String>()
    private val seenSet = HashSet<String>()
    private val aggregator = CaptureAggregator()

    private var db: HistoryDbHelper? = null

    private var floatingBall: FloatingBallController? = null

    override fun onServiceConnected() {
        super.onServiceConnected()
        // The service may run before MainActivity ever starts; prefs must be
        // initialized for the translation client and history writer.
        com.livecaptions.translator.AppPrefs.init(applicationContext)
        running = true
        baselineTaken = false
        aggregator.reset()
        applyFloatingBall()
        Log.i(TAG, "Service connected - screen text capture active")
    }

    /**
     * Shows or hides the floating ball, following the user's setting.
     */
    private fun applyFloatingBall() {
        val enabled = com.livecaptions.translator.AppPrefs.floatingBallEnabled
        if (enabled) {
            if (floatingBall != null) return
            val controller = FloatingBallController(this, scope)
            controller.onTap = {
                // Tapping the ball toggles the caption overlay.
                val intent = android.content.Intent(this, com.livecaptions.translator.OverlayService::class.java)
                if (com.livecaptions.translator.AppPrefs.overlayEnabled) {
                    com.livecaptions.translator.AppPrefs.overlayEnabled = false
                    stopService(intent)
                } else {
                    com.livecaptions.translator.AppPrefs.overlayEnabled = true
                    startForegroundService(intent)
                }
            }
            floatingBall = controller
            controller.show()
        } else {
            floatingBall?.hide()
            floatingBall = null
        }
    }

    override fun onUnbind(intent: Intent?): Boolean {
        running = false
        floatingBall?.hide()
        floatingBall = null
        Log.i(TAG, "Service unbound - capture stopped")
        return super.onUnbind(intent)
    }

    override fun onInterrupt() {}

    override fun onDestroy() {
        running = false
        floatingBall?.hide()
        floatingBall = null
        scope.cancel()
        super.onDestroy()
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (event == null) return

        // Selection events drive the "selection translation" feature and are
        // handled separately from the continuous screen capture.
        if (event.eventType == AccessibilityEvent.TYPE_VIEW_TEXT_SELECTION_CHANGED) {
            handleSelectionChanged(event)
            return
        }

        if (!com.livecaptions.translator.AppPrefs.captureEnabled) return
        if (event.eventType != AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED &&
            event.eventType != AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED
        ) return

        // Per-app rules: the user can restrict capture to specific apps
        // (whitelist) or exclude noisy apps (blacklist). This is what keeps
        // the feature usable day to day.
        val packageName = event.packageName?.toString()
        if (!com.livecaptions.translator.AppPrefs.isPackageAllowed(packageName)) {
            Log.d(TAG, "package not allowed: $packageName")
            return
        }

        // Debounce bursty content-changed events (lists fire many per second).
        pendingRunnable?.let { mainHandler.removeCallbacks(it) }
        val r = Runnable { processWindow() }
        pendingRunnable = r
        mainHandler.postDelayed(r, 450)
    }

    /**
     * Handles the user selecting text inside any app.
     *
     * The event carries the host node plus the selection range; the actual
     * selected substring has to be cut out of the node's text. A short
     * debounce avoids firing twice while the user is still adjusting the
     * selection handles.
     */
    private fun handleSelectionChanged(event: AccessibilityEvent) {
        if (!com.livecaptions.translator.AppPrefs.selectionTranslateEnabled) return

        val node = event.source ?: return
        try {
            val text = node.text?.toString() ?: return
            val start = event.fromIndex
            val end = event.toIndex
            if (start < 0 || end <= start || end > text.length) return

            val selected = text.substring(start, end).trim()
            if (selected.length < 2) return

            // Same selection twice in a row must not translate twice.
            if (selected == lastSelection) return

            val now = System.currentTimeMillis()
            if (now - lastSelectionTime < 400) return
            lastSelectionTime = now
            lastSelection = selected

            Log.i(TAG, "selection: $selected")
            translateSelection(selected)
        } finally {
            try { node.recycle() } catch (e: Exception) { /* ignore */ }
        }
    }

    private var lastSelection = ""
    private var lastSelectionTime = 0L

    /**
     * Translates a selected fragment and shows it in the overlay.
     */
    private fun translateSelection(selected: String) {
        val prepared = com.livecaptions.translator.translate.TextSanitizer.sanitize(selected)
        if (prepared.isEmpty() || CodeFilter.isCode(prepared)) return

        scope.launch {
            val result = TranslationClient.translate(prepared)
            TranslatorBus.postFinal(prepared, result)

            try {
                sendBroadcast(
                    Intent(ACTION_SELECTION).apply {
                        putExtra(EXTRA_SOURCE, prepared)
                        putExtra(EXTRA_TRANSLATED, result)
                        setPackage(packageName)
                    }
                )
            } catch (e: Exception) {
                Log.w(TAG, "selection broadcast failed: ${e.message}")
            }

            try {
                db ?: HistoryDbHelper(applicationContext).also { db = it }
                db?.insert(prepared, result, com.livecaptions.translator.AppPrefs.engine)
            } catch (e: Exception) {
                Log.w(TAG, "history insert failed: ${e.message}")
            }
        }
    }

    private fun processWindow() {
        val root = rootInActiveWindow ?: return

        val blob = StringBuilder()
        collectText(root, blob, 0, 0)
        root.recycle()

        val normalized = blob.toString().trim()
        if (normalized.length < 2) {
            flushAggregatorIfIdle()
            return
        }
        val clipped = if (normalized.length > 2500) normalized.substring(normalized.length - 2500) else normalized

        if (!baselineTaken) {
            // First observation after enabling: mark everything as seen,
            // translate nothing (avoids flooding with existing screen text).
            baselineTaken = true
            lastBlob = clipped
            for (line in splitLines(clipped)) rememberLine(line)
            return
        }

        if (clipped == lastBlob) {
            flushAggregatorIfIdle()
            return
        }

        val newLines = mutableListOf<String>()
        if (clipped.length > lastBlob.length && clipped.startsWith(lastBlob)) {
            // Growing text: emit only the appended part.
            newLines.addAll(splitLines(clipped.substring(lastBlob.length).trim()))
        } else {
            // Arbitrary edit: fall back to line-level new detection.
            for (line in splitLines(clipped)) {
                if (line !in seenSet) newLines.add(line)
            }
        }
        lastBlob = clipped

        for (line in newLines) {
            rememberLine(line)
            emitLine(line)
        }
    }

    private fun flushAggregatorIfIdle() {
        aggregator.flushIfIdle()?.let { publish(it) }
    }

    private fun splitLines(text: String): List<String> =
        text.split('\n', '\r')
            .map { it.trim() }
            .filter { it.isNotEmpty() }

    private fun rememberLine(line: String) {
        if (line in seenSet) return
        seenSet.add(line)
        seenQueue.addLast(line)
        while (seenQueue.size > 400) {
            seenSet.remove(seenQueue.removeFirst())
        }
    }

    /**
     * Buffers the fragment and only emits a complete sentence, so the
     * translator receives "Water freezes at zero degrees Celsius." instead
     * of the intermediate fragments "Water freezes at zero deg".
     */
    private fun emitLine(rawLine: String) {
        val line = rawLine.take(300)
        // Skip trivial noise (single numbers, ticks like "15", "4.3").
        if (line.length < 3 || line.all { it.isDigit() || it == '.' || it == ',' }) return
        if (CodeFilter.isCode(line)) return

        aggregator.append(line)?.let { publish(it) }
    }

    private fun publish(sentence: String) {
        if (sentence.length < 3) return
        if (CodeFilter.isCode(sentence)) return

        lastCapturedLine = sentence
        Log.i(TAG, "captured: $sentence")

        // Let the UI show what is currently being captured.
        try {
            sendBroadcast(
                Intent(ACTION_CAPTURED).apply {
                    putExtra(EXTRA_TEXT, sentence)
                    setPackage(packageName)
                }
            )
        } catch (e: Exception) {
            Log.w(TAG, "broadcast failed: ${e.message}")
        }

        scope.launch {
            val result = TranslationClient.translate(sentence)
            Log.i(TAG, "translated: $sentence -> $result")
            TranslatorBus.postFinal(sentence, result)
            try {
                db ?: HistoryDbHelper(applicationContext).also { db = it }
                db?.insert(sentence, result, com.livecaptions.translator.AppPrefs.engine)
            } catch (e: Exception) {
                Log.w(TAG, "history insert failed: ${e.message}")
            }
        }
    }

    /** Depth-limited, node-limited text collection (UI trees can be huge). */
    private fun collectText(
        node: AccessibilityNodeInfo,
        out: StringBuilder,
        depth: Int,
        visitedIn: Int
    ): Int {
        var visited = visitedIn
        if (depth > 8 || visited > 220) return visited

        val text = node.text
        if (!text.isNullOrBlank()) {
            for (part in text.split('\n', '\r')) {
                val trimmed = part.trim()
                if (trimmed.length > 1) {
                    if (out.isNotEmpty()) out.append('\n')
                    out.append(if (trimmed.length > 300) trimmed.substring(0, 300) else trimmed)
                }
            }
        }
        visited++

        if (depth < 8) {
            for (i in 0 until node.childCount) {
                val child = node.getChild(i) ?: continue
                visited = collectText(child, out, depth + 1, visited)
                child.recycle()
                if (visited > 220) break
            }
        }
        return visited
    }
}
