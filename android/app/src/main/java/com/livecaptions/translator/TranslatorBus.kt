package com.livecaptions.translator

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

/**
 * Shared state bus between the ASR pipeline (MainActivity), the translation
 * pipeline and the overlay window (OverlayService).
 */
object TranslatorBus {

    data class Caption(
        val id: Long,
        val source: String,
        val translated: String
    )

    private var nextId = 1L

    /** Last finished (endpoint-triggered) source sentence. */
    val finalSource = MutableStateFlow("")

    /** In-progress (partial) ASR hypothesis, empty when nothing is being spoken. */
    val partialSource = MutableStateFlow("")

    /** Translation of the current final sentence (may briefly be an [ERROR]... string). */
    val currentTranslation = MutableStateFlow("")

    /** Recent finished caption pairs, newest first (for overlay + history cards). */
    private val _captions = MutableStateFlow<List<Caption>>(emptyList())
    val captions: StateFlow<List<Caption>> = _captions

    val lastError = MutableStateFlow<String?>(null)

    fun postFinal(source: String, translated: String, isError: Boolean = false) {
        val clean = translated.trim()
        if (!isError) {
            _captions.value = listOf(Caption(nextId++, source, clean)) + _captions.value
            if (_captions.value.size > 20) {
                _captions.value = _captions.value.take(20)
            }
        }
    }

    fun reset() {
        partialSource.value = ""
        finalSource.value = ""
        currentTranslation.value = ""
    }
}
