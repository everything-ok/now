package com.livecaptions.translator

import android.Manifest
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Bundle
import android.provider.Settings
import android.view.View
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import com.livecaptions.translator.asr.PartialTranslationGate
import com.livecaptions.translator.asr.SherpaAsrEngine
import com.livecaptions.translator.capture.CaptureAccessibilityService
import com.livecaptions.translator.databinding.ActivityMainBinding
import com.livecaptions.translator.db.HistoryDbHelper
import com.livecaptions.translator.translate.TranslationClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var db: HistoryDbHelper
    private var engine: SherpaAsrEngine? = null
    private var translateJob: Job? = null
    private var listening = false

    /**
     * The gate that decides when the in-progress hypothesis is translated.
     *
     * The recognizer reports a new hypothesis several times per second.
     * Translating every one of them would flood the engine, so the
     * translations are throttled and only the newest hypothesis is sent.
     */
    private val partialGate = PartialTranslationGate()

    /** The hypothesis that is currently being translated. */
    private var partialInFlight = ""

    /** Receiver that shows the text currently captured from the screen. */
    private var captureReceiver: BroadcastReceiver? = null

    private val micPermissionLauncher =
        registerForActivityResult(androidx.activity.result.contract.ActivityResultContracts.RequestPermission()) { granted ->
            if (granted) startListening()
            else Toast.makeText(this, R.string.mic_permission_required, Toast.LENGTH_LONG).show()
        }

    private val overlaySettingsLauncher =
        registerForActivityResult(androidx.activity.result.contract.ActivityResultContracts.StartActivityForResult()) {
            maybeStartOverlay()
        }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        AppPrefs.init(applicationContext)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)
        db = HistoryDbHelper(this)

        binding.toolbar.setTitle(R.string.app_name)
        binding.startStopButton.setOnClickListener { toggleListening() }
        binding.settingsButton.setOnClickListener {
            startActivity(Intent(this, SettingsActivity::class.java))
        }
        binding.historyButton.setOnClickListener {
            startActivity(Intent(this, HistoryActivity::class.java))
        }
        binding.overlayButton.setOnClickListener {
            if (Settings.canDrawOverlays(this)) {
                toggleOverlay()
            } else {
                val intent = Intent(
                    Settings.ACTION_MANAGE_OVERLAY_PERMISSION,
                    Uri.parse("package:$packageName")
                )
                Toast.makeText(this, R.string.overlay_permission_required, Toast.LENGTH_LONG).show()
                overlaySettingsLauncher.launch(intent)
            }
        }

        // Screen text capture switch: the primary way to use the app.
        binding.captureSwitch.setOnCheckedChangeListener { _, checked ->
            AppPrefs.captureEnabled = checked
            if (checked) {
                if (!isAccessibilityServiceEnabled()) {
                    binding.captureSwitch.isChecked = false
                    AppPrefs.captureEnabled = false
                    Toast.makeText(this, R.string.text_capture_hint, Toast.LENGTH_LONG).show()
                    startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
                } else {
                    updateCaptureUi()
                }
            } else {
                updateCaptureUi()
            }
        }

        registerCaptureReceiver()
        observeState()

        // Selection translation switch: long-press a word in any app and
        // tap "Translate" (or let the accessibility selection event fire).
        binding.selectionSwitch.isChecked = AppPrefs.selectionTranslateEnabled
        binding.selectionSwitch.setOnCheckedChangeListener { _, checked ->
            AppPrefs.selectionTranslateEnabled = checked
        }

        // Pre-load the ASR model so the first "start" is instant.
        lifecycleScope.launch(Dispatchers.IO) {
            val e = SherpaAsrEngine(applicationContext)
            val ok = e.initialize()
            launch(Dispatchers.Main) {
                binding.statusText.text = if (ok) getString(R.string.model_loaded)
                else getString(R.string.model_load_failed)
            }
            if (ok) engine = e else e.release()
        }
    }

    private fun registerCaptureReceiver() {
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context?, intent: Intent?) {
                when (intent?.action) {
                    CaptureAccessibilityService.ACTION_CAPTURED -> {
                        val text = intent.getStringExtra(CaptureAccessibilityService.EXTRA_TEXT) ?: return
                        binding.capturedText.text = text
                        binding.capturedText.visibility = View.VISIBLE
                    }

                    CaptureAccessibilityService.ACTION_SELECTION -> {
                        val source = intent.getStringExtra(CaptureAccessibilityService.EXTRA_SOURCE) ?: return
                        val translated = intent.getStringExtra(CaptureAccessibilityService.EXTRA_TRANSLATED) ?: return
                        // A selection translation is a deliberate user
                        // action, so it takes over the main display.
                        binding.sourceText.text = source
                        binding.translatedText.text = translated
                    }
                }
            }
        }
        val filter = IntentFilter()
        filter.addAction(CaptureAccessibilityService.ACTION_CAPTURED)
        filter.addAction(CaptureAccessibilityService.ACTION_SELECTION)
        if (android.os.Build.VERSION.SDK_INT >= android.os.Build.VERSION_CODES.TIRAMISU) {
            registerReceiver(receiver, filter, Context.RECEIVER_NOT_EXPORTED)
        } else {
            @Suppress("UnspecifiedRegisterReceiverFlag")
            registerReceiver(receiver, filter)
        }
        captureReceiver = receiver
    }

    private fun isAccessibilityServiceEnabled(): Boolean {
        val am = getSystemService(ACCESSIBILITY_SERVICE) as android.view.accessibility.AccessibilityManager
        return am.getEnabledAccessibilityServiceList(
            android.accessibilityservice.AccessibilityServiceInfo.FEEDBACK_GENERIC
        ).any { it.resolveInfo.serviceInfo.packageName == packageName }
    }

    private fun observeState() {
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.STARTED) {
                launch {
                    TranslatorBus.partialSource.collect {
                        binding.partialText.visibility = if (it.isBlank()) View.GONE else View.VISIBLE
                        binding.partialText.text = it
                    }
                }
                launch {
                    TranslatorBus.finalSource.collect {
                        binding.sourceText.text = it
                    }
                }
                launch {
                    TranslatorBus.currentTranslation.collect {
                        binding.translatedText.text = it
                    }
                }
                launch {
                    TranslatorBus.captions.collect { renderRecentCards(it) }
                }
            }
        }
    }

    private fun renderRecentCards(captions: List<TranslatorBus.Caption>) {
        val container = binding.recentCards
        container.removeAllViews()
        captions.take(3).forEach { c ->
            val tv = TextView(this)
            tv.text = "${c.source}\n${c.translated}"
            tv.textSize = 13f
            tv.setPadding(24, 20, 24, 20)
            tv.background = ContextCompat.getDrawable(this, R.drawable.recent_card_bg)
            val lp = LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT
            )
            lp.topMargin = 12
            container.addView(tv, lp)
        }
    }

    private fun toggleListening() {
        if (listening) stopListening() else {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO)
                != PackageManager.PERMISSION_GRANTED
            ) {
                ActivityCompat.requestPermissions(
                    this, arrayOf(Manifest.permission.RECORD_AUDIO), 100
                )
            } else startListening()
        }
    }

    private fun startListening() {
        val e = engine
        if (e == null || !e.isReady) {
            binding.statusText.text = getString(R.string.loading_model)
            return
        }
        TranslatorBus.reset()
        partialGate.reset()
        e.start(
            onPartial = { partial ->
                TranslatorBus.partialSource.value = partial
                // The hypothesis is translated while the user is still
                // speaking, so the translation appears on the screen
                // instead of only after the sentence ended.
                offerPartialTranslation(partial)
            },
            onFinal = { final ->
                // The final sentence takes over the display: the partial
                // translation that may still be in flight has to be
                // dropped, or it would overwrite the final one.
                partialGate.reset()
                enqueueTranslation(final)
            }
        )
        listening = true
        binding.startStopButton.setText(R.string.stop_listening)
        binding.statusText.text = ""
    }

    /**
     * Translates the in-progress hypothesis.
     *
     * The gate throttles the requests: the recognizer produces a new
     * hypothesis every 60-100 ms, and translating that often would queue
     * more requests than the engine could answer.
     */
    private fun offerPartialTranslation(partial: String) {
        if (!partialGate.offer(partial, System.currentTimeMillis())) return

        lifecycleScope.launch(Dispatchers.IO) {
            val text = partialGate.take()
            if (text.isEmpty()) return@launch

            val result = TranslationClient.translate(text)

            // The recognizer may have moved on while the request was
            // running: the translation of an outdated hypothesis must not
            // overwrite the newer one.
            if (!partialGate.isCurrent(text)) return@launch
            if (result.isEmpty()) return@launch

            TranslatorBus.currentTranslation.value = result
        }
    }

    private fun stopListening() {
        engine?.stop()
        listening = false
        binding.startStopButton.setText(R.string.start_listening)
        TranslatorBus.partialSource.value = ""
    }

    private fun enqueueTranslation(finalText: String) {
        TranslatorBus.finalSource.value = finalText
        TranslatorBus.currentTranslation.value = "…"
        translateJob?.cancel()
        translateJob = lifecycleScope.launch(Dispatchers.IO) {
            val result = TranslationClient.translate(finalText)
            if (result.isEmpty()) {
                // The text was filtered out (code or empty after cleaning).
                return@launch
            }
            val isError = result.startsWith("[ERROR]")
            TranslatorBus.currentTranslation.value = result
            if (!isError) {
                TranslatorBus.postFinal(finalText, result, isError = false)
                db.insert(finalText, result, AppPrefs.engine)
            } else {
                TranslatorBus.lastError.value = result
                TranslatorBus.postFinal(finalText, result, isError = true)
            }
        }
    }

    private fun toggleOverlay() {
        if (AppPrefs.overlayEnabled) {
            AppPrefs.overlayEnabled = false
            stopService(Intent(this, OverlayService::class.java))
        } else {
            AppPrefs.overlayEnabled = true
            startForegroundService(Intent(this, OverlayService::class.java))
        }
        updateOverlayButton()
    }

    private fun maybeStartOverlay() {
        if (!Settings.canDrawOverlays(this)) return
        if (AppPrefs.overlayEnabled) {
            startForegroundService(Intent(this, OverlayService::class.java))
        }
        updateOverlayButton()
    }

    private fun updateOverlayButton() {
        binding.overlayButton.text = if (AppPrefs.overlayEnabled) "悬浮字幕 开" else getString(R.string.overlay_toggle)
    }

    /**
     * Shows the current capture state so the user always knows whether the
     * screen is being read: "capturing" / "switch off" / "no permission".
     */
    private fun updateCaptureUi() {
        val enabled = AppPrefs.captureEnabled
        binding.captureSwitch.isChecked = enabled
        binding.captureStatusText.text = when {
            !isAccessibilityServiceEnabled() -> getString(R.string.text_capture_desc_off)
            enabled -> getString(R.string.text_capture_desc_on)
            else -> getString(R.string.text_capture_desc_paused)
        }
    }

    override fun onResume() {
        super.onResume()
        updateOverlayButton()
        updateCaptureUi()
    }

    override fun onDestroy() {
        super.onDestroy()
        if (listening) engine?.stop()
        translateJob?.cancel()
        engine?.release()
        engine = null
        captureReceiver?.let {
            try { unregisterReceiver(it) } catch (e: Exception) { /* ignore */ }
        }
        captureReceiver = null
        // The helper keeps a database connection open. Without closing it
        // every rotation of the screen would leak one connection.
        if (::db.isInitialized) {
            db.close()
        }
    }
}
