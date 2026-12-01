package com.livecaptions.translator

import android.accessibilityservice.AccessibilityServiceInfo
import android.content.Intent
import android.os.Bundle
import android.provider.Settings
import android.view.View
import android.widget.ArrayAdapter
import android.widget.Toast
import androidx.appcompat.app.AppCompatActivity
import com.livecaptions.translator.databinding.ActivitySettingsBinding

class SettingsActivity : AppCompatActivity() {

    private lateinit var binding: ActivitySettingsBinding

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // The preferences must be initialised before they are read. This
        // activity can be started on its own (e.g. when the process was
        // recreated by the system), so the initialisation cannot be
        // assumed to have happened in MainActivity.
        AppPrefs.init(applicationContext)
        binding = ActivitySettingsBinding.inflate(layoutInflater)
        setContentView(binding.root)

        binding.toolbar.setNavigationOnClickListener { finish() }

        // Engine spinner
        binding.engineSpinner.adapter = ArrayAdapter(
            this, android.R.layout.simple_spinner_dropdown_item, AppPrefs.ENGINES
        )
        binding.engineSpinner.setSelection(AppPrefs.ENGINES.indexOf(AppPrefs.engine))

        // Language spinners
        val codes = AppPrefs.LANGUAGES.keys.toList()
        val labels = AppPrefs.LANGUAGES.values.toList()
        val srcCodes = listOf(AppPrefs.SOURCE_AUTO) + codes
        val srcLabels = listOf("自动检测") + labels

        binding.sourceLangSpinner.adapter = ArrayAdapter(
            this, android.R.layout.simple_spinner_dropdown_item, srcLabels
        )
        binding.sourceLangSpinner.setSelection(srcCodes.indexOf(AppPrefs.sourceLanguage).coerceAtLeast(0))

        binding.targetLangSpinner.adapter = ArrayAdapter(
            this, android.R.layout.simple_spinner_dropdown_item, labels
        )
        binding.targetLangSpinner.setSelection(codes.indexOf(AppPrefs.targetLanguage).coerceAtLeast(0))

        // Overlay lines
        val lineOptions = arrayOf(1, 2, 3)
        binding.overlayLinesSpinner.adapter = ArrayAdapter(
            this, android.R.layout.simple_spinner_dropdown_item,
            lineOptions.map { "$it 句" }
        )
        binding.overlayLinesSpinner.setSelection(
            lineOptions.indexOf(AppPrefs.overlayLines).coerceAtLeast(0)
        )

        binding.promptInput.setText(AppPrefs.promptTemplate)

        binding.engineSpinner.onItemSelectedListener =
            object : android.widget.AdapterView.OnItemSelectedListener {
                override fun onItemSelected(p: android.widget.AdapterView<*>, v: android.view.View?, pos: Int, id: Long) {
                    applyEngineVisibility(AppPrefs.ENGINES[pos])
                }
                override fun onNothingSelected(p: android.widget.AdapterView<*>) {}
            }

        binding.saveButton.setOnClickListener { save() }
        applyEngineVisibility(AppPrefs.engine)

        // Screen text capture: reflect service state, offer to enable it.
        binding.captureEnableButton.setOnClickListener {
            startActivity(Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS))
        }

        binding.captureSwitch.setOnCheckedChangeListener { _, checked ->
            AppPrefs.captureEnabled = checked
        }
        binding.captureSwitch.isChecked = AppPrefs.captureEnabled

        // Selection translation, floating ball, smart translation and
        // text optimisation.
        binding.floatingBallSwitch.isChecked = AppPrefs.floatingBallEnabled
        binding.floatingBallSwitch.setOnCheckedChangeListener { _, checked ->
            AppPrefs.floatingBallEnabled = checked
        }

        binding.smartTranslateSwitch.isChecked = AppPrefs.smartTranslateEnabled
        binding.smartTranslateSwitch.setOnCheckedChangeListener { _, checked ->
            AppPrefs.smartTranslateEnabled = checked
        }

        binding.textSanitizeSwitch.isChecked = AppPrefs.textSanitizeEnabled
        binding.textSanitizeSwitch.setOnCheckedChangeListener { _, checked ->
            AppPrefs.textSanitizeEnabled = checked
        }

        binding.whitelistInput.setText(AppPrefs.captureWhitelist)
        binding.blacklistInput.setText(AppPrefs.captureBlacklist)
    }

    override fun onResume() {
        super.onResume()
        val am = getSystemService(ACCESSIBILITY_SERVICE) as android.view.accessibility.AccessibilityManager
        val enabled = am.getEnabledAccessibilityServiceList(
            AccessibilityServiceInfo.FEEDBACK_GENERIC
        ).any { it.resolveInfo.serviceInfo.packageName == packageName }
        binding.captureStatus.setText(
            when {
                !enabled -> R.string.text_capture_desc_off
                AppPrefs.captureEnabled -> R.string.text_capture_desc_on
                else -> R.string.text_capture_desc_paused
            }
        )
        binding.captureSwitch.isChecked = enabled && AppPrefs.captureEnabled
        binding.captureEnableButton.visibility =
            if (enabled) android.view.View.GONE else android.view.View.VISIBLE
    }

    private fun applyEngineVisibility(engine: String) {
        val showBaseUrl = engine == AppPrefs.ENGINE_OPENAI || engine == AppPrefs.ENGINE_OLLAMA
        val showKey = engine == AppPrefs.ENGINE_OPENAI || engine == AppPrefs.ENGINE_DEEPL
        val showModel = engine == AppPrefs.ENGINE_OPENAI || engine == AppPrefs.ENGINE_OLLAMA
        val showPrompt = engine == AppPrefs.ENGINE_OPENAI || engine == AppPrefs.ENGINE_OLLAMA

        binding.baseUrlLabel.visibility = if (showBaseUrl) android.view.View.VISIBLE else android.view.View.GONE
        binding.baseUrlInput.visibility = binding.baseUrlLabel.visibility
        binding.apiKeyLabel.visibility = if (showKey) android.view.View.VISIBLE else android.view.View.GONE
        binding.apiKeyInput.visibility = binding.apiKeyLabel.visibility
        binding.modelLabel.visibility = if (showModel) android.view.View.VISIBLE else android.view.View.GONE
        binding.modelInput.visibility = binding.modelLabel.visibility
        binding.promptLabel.visibility = if (showPrompt) android.view.View.VISIBLE else android.view.View.GONE
        binding.promptInput.visibility = binding.promptLabel.visibility

        when (engine) {
            AppPrefs.ENGINE_OPENAI -> {
                binding.baseUrlInput.setText(AppPrefs.openaiBaseUrl)
                binding.apiKeyInput.setText(AppPrefs.openaiKey)
                binding.modelInput.setText(AppPrefs.openaiModel)
            }
            AppPrefs.ENGINE_OLLAMA -> {
                binding.baseUrlInput.setText(AppPrefs.ollamaBaseUrl)
                binding.apiKeyInput.setText("")
                binding.modelInput.setText(AppPrefs.ollamaModel)
            }
            AppPrefs.ENGINE_DEEPL -> {
                binding.apiKeyInput.setText(AppPrefs.deeplKey)
            }
        }
    }

    private fun save() {
        AppPrefs.engine = AppPrefs.ENGINES[binding.engineSpinner.selectedItemPosition]

        val srcCodes = listOf(AppPrefs.SOURCE_AUTO) + AppPrefs.LANGUAGES.keys.toList()
        AppPrefs.sourceLanguage = srcCodes[binding.sourceLangSpinner.selectedItemPosition]
        AppPrefs.targetLanguage = AppPrefs.LANGUAGES.keys.toList()[binding.targetLangSpinner.selectedItemPosition]
        AppPrefs.overlayLines = binding.overlayLinesSpinner.selectedItemPosition + 1

        val url = binding.baseUrlInput.text.toString().trim()
        val key = binding.apiKeyInput.text.toString().trim()
        val model = binding.modelInput.text.toString().trim()

        when (AppPrefs.engine) {
            AppPrefs.ENGINE_OPENAI -> {
                if (url.isNotEmpty()) AppPrefs.openaiBaseUrl = url
                AppPrefs.openaiKey = key
                if (model.isNotEmpty()) AppPrefs.openaiModel = model
            }
            AppPrefs.ENGINE_OLLAMA -> {
                if (url.isNotEmpty()) AppPrefs.ollamaBaseUrl = url
                if (model.isNotEmpty()) AppPrefs.ollamaModel = model
            }
            AppPrefs.ENGINE_DEEPL -> {
                AppPrefs.deeplKey = key
            }
        }
        AppPrefs.promptTemplate = binding.promptInput.text.toString().trim()
            .ifEmpty { "Translate to %s. Output only the translation." }

        AppPrefs.captureWhitelist = binding.whitelistInput.text.toString().trim()
        AppPrefs.captureBlacklist = binding.blacklistInput.text.toString().trim()

        Toast.makeText(this, R.string.saved, Toast.LENGTH_SHORT).show()
        finish()
    }
}
