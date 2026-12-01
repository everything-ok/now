package com.livecaptions.translator.capture

import android.accessibilityservice.AccessibilityService
import android.content.Intent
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
import kotlinx.coroutines.delay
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

    /**
     * The scope of the capture work.
     *
     * The dispatcher is limited to a single thread: the capture reads
     * the screen and updates the extraction state, and that state has
     * to be seen in the same order by every run. With the default
     * dispatcher two traversals could run at the same time.
     */
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default.limitedParallelism(1))

    /**
     * The pending capture run.
     *
     * A new event cancels the previous run, so only the latest state of
     * the screen is read.
     */
    private var pendingJob: kotlinx.coroutines.Job? = null

    /**
     * Guards the incremental extraction state.
     *
     * The traversal runs on a background dispatcher, and the extraction
     * state (the last blob, the seen lines and the aggregator) must not
     * be touched by two traversals at the same time: they would
     * interleave and the new text would be detected twice or not at
     * all. The lock is only held while the state is read and written,
     * never while the tree is walked.
     */
    private val stateLock = Any()

    // Incremental extraction state
    private var baselineTaken = false
    private var lastBlob = ""
    private val seenQueue = ArrayDeque<String>()
    private val seenSet = HashSet<String>()
    private val aggregator = CaptureAggregator()

    /**
     * The database helper, created on first use.
     *
     * The helper is a single instance for the whole life of the
     * service: SQLiteOpenHelper keeps a connection open, so creating a
     * new one for every write would leak a connection each time. The
     * field is volatile because the writes happen on the background
     * dispatcher while the service itself lives on the main thread.
     */
    @Volatile
    private var dbHelper: HistoryDbHelper? = null

    private fun database(): HistoryDbHelper {
        dbHelper?.let { return it }
        synchronized(this) {
            dbHelper?.let { return it }
            val created = HistoryDbHelper(applicationContext)
            dbHelper = created
            return created
        }
    }

    private var floatingBall: FloatingBallController? = null

    override fun onServiceConnected() {
        super.onServiceConnected()
        // The service may run before MainActivity ever starts; prefs must be
        // initialized for the translation client and history writer.
        com.livecaptions.translator.AppPrefs.init(applicationContext)
        running = true
        synchronized(stateLock) {
            baselineTaken = false
            aggregator.reset()
        }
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
        // The database helper keeps a connection open; it has to be
        // closed, otherwise the connection leaks every time the
        // accessibility service is restarted.
        try {
            dbHelper?.close()
        } catch (e: Exception) {
            Log.w(TAG, "history db close failed: ${e.message}")
        }
        dbHelper = null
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
        //
        // The tree traversal is done on a background thread: it walks the
        // whole node hierarchy of the foreground app, which on a long
        // chat or a document takes long enough to stall the UI thread
        // and make the app that is being captured feel sluggish.
        pendingJob?.cancel()
        pendingJob = scope.launch {
            delay(450)
            processWindow()
        }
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
                database().insert(prepared, result, com.livecaptions.translator.AppPrefs.engine)
            } catch (e: Exception) {
                Log.w(TAG, "history insert failed: ${e.message}")
            }
        }
    }

    /**
     * Reads the current screen and emits the text that appeared since
     * the last run.
     *
     * The walk of the accessibility tree happens outside the lock, so
     * that a slow tree does not block the state. Only the comparison
     * with the previous state and the update of that state are guarded.
     */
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

        // The whole state update is guarded: two traversals that ran at
        // the same time would otherwise compare against the same
        // previous blob and emit the same new text twice.
        val newLines = mutableListOf<String>()
        synchronized(stateLock) {
            if (!baselineTaken) {
                // First observation after enabling: mark everything as
                // seen, translate nothing (avoids flooding with existing
                // screen text).
                baselineTaken = true
                lastBlob = clipped
                for (line in splitLines(clipped)) rememberLine(line)
                return
            }

            if (clipped == lastBlob) {
                flushAggregatorIfIdle()
                return
            }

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
            }
        }

        // The emission happens outside the lock: it starts a
        // translation, and the lock must not be held that long.
        for (line in newLines) {
            emitLine(line)
        }
    }

    /**
     * Emits the buffered sentence when the capture has been idle for a
     * while.
     *
     * The aggregator is not thread safe, so the call is guarded. The
     * publication happens outside the lock.
     */
    private fun flushAggregatorIfIdle() {
        val ready = synchronized(stateLock) { aggregator.flushIfIdle() } ?: return
        publish(ready)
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

        // The aggregator buffers the fragments and is not thread safe.
        val ready = synchronized(stateLock) { aggregator.append(line) } ?: return
        publish(ready)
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
                database().insert(sentence, result, com.livecaptions.translator.AppPrefs.engine)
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
