package com.livecaptions.translator.asr

import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.util.Log
import com.k2fsa.sherpa.onnx.EndpointConfig
import com.k2fsa.sherpa.onnx.EndpointRule
import com.k2fsa.sherpa.onnx.FeatureConfig
import com.k2fsa.sherpa.onnx.OnlineRecognizer
import com.k2fsa.sherpa.onnx.OnlineRecognizerConfig
import com.k2fsa.sherpa.onnx.OnlineStream
import com.k2fsa.sherpa.onnx.OnlineTransducerModelConfig

/**
 * Streaming ASR built on sherpa-onnx OnlineRecognizer.
 *
 * Model: sherpa-onnx-streaming-zipformer-small-bilingual-zh-en-2023-02-16
 * (int8 encoder/decoder/joiner + tokens.txt bundled in app assets).
 *
 * Audio: 16 kHz mono PCM-16 from AudioRecord, fed to the recognizer on a
 * background thread. Endpoint rule 2 (>= 1.4 s trailing silence) finalizes a
 * sentence -> onFinal; intermediate hypotheses stream out via onPartial.
 */
class SherpaAsrEngine(private val context: Context) {

    companion object {
        const val TAG = "SherpaAsrEngine"
        const val SAMPLE_RATE = 16000
        const val MODEL_DIR = "asr-model"

        // Endpoint rule 2: decoded non-silence followed by >= 1.4 s of silence.
        const val ENDPOINT_TRAILING_SILENCE = 1.4f
    }

    @Volatile
    var isReady = false
        private set

    private var recognizer: OnlineRecognizer? = null
    private var record: AudioRecord? = null
    private var workerThread: Thread? = null

    @Volatile
    private var running = false

    private var onPartial: ((String) -> Unit)? = null
    private var onFinal: ((String) -> Unit)? = null

    @SuppressLint("MissingPermission") // caller checks RECORD_AUDIO before start()
    fun start(onPartial: (String) -> Unit, onFinal: (String) -> Unit): Boolean {
        val rec = recognizer
        if (!isReady || rec == null) {
            Log.e(TAG, "start() called before initialize() succeeded")
            return false
        }
        if (running) return true
        this.onPartial = onPartial
        this.onFinal = onFinal

        val minBuf = AudioRecord.getMinBufferSize(
            SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT
        )
        if (minBuf <= 0) {
            Log.e(TAG, "AudioRecord.getMinBufferSize failed: $minBuf")
            return false
        }
        val bufSize = maxOf(minBuf * 4, SAMPLE_RATE) // >= 0.5 s of PCM16
        val audioRecord = AudioRecord(
            MediaRecorder.AudioSource.MIC,
            SAMPLE_RATE,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
            bufSize
        )
        if (audioRecord.state != AudioRecord.STATE_INITIALIZED) {
            Log.e(TAG, "AudioRecord init failed, state=${audioRecord.state}")
            audioRecord.release()
            return false
        }
        record = audioRecord
        running = true
        audioRecord.startRecording()
        Log.i(TAG, "AudioRecord started (buffer=$bufSize)")

        workerThread = Thread({
            audioLoop(audioRecord, rec)
        }, "sherpa-asr-worker").apply { start() }
        return true
    }

    fun stop() {
        running = false
        workerThread?.interrupt()
        try {
            workerThread?.join(1500)
        } catch (_: InterruptedException) {
        }
        workerThread = null
        try {
            record?.stop()
        } catch (e: Exception) {
            Log.w(TAG, "AudioRecord.stop: ${e.message}")
        }
        record?.release()
        record = null
        Log.i(TAG, "stopped")
    }

    fun release() {
        stop()
        recognizer?.release()
        recognizer = null
        isReady = false
    }

    /** Load the model from assets; call once on a background thread. */
    fun initialize(): Boolean {
        if (isReady) return true
        val t0 = System.currentTimeMillis()
        return try {
            val feat = FeatureConfig(sampleRate = SAMPLE_RATE, featureDim = 80)
            val transducer = OnlineTransducerModelConfig(
                encoder = "$MODEL_DIR/encoder-epoch-99-avg-1.int8.onnx",
                decoder = "$MODEL_DIR/decoder-epoch-99-avg-1.int8.onnx",
                joiner = "$MODEL_DIR/joiner-epoch-99-avg-1.int8.onnx"
            )
            val config = OnlineRecognizerConfig(
                featConfig = feat,
                modelConfig = com.k2fsa.sherpa.onnx.OnlineModelConfig(
                    transducer = transducer,
                    tokens = "$MODEL_DIR/tokens.txt",
                    numThreads = 2,
                    debug = false,
                    provider = "cpu",
                    modelType = "zipformer"
                ),
                endpointConfig = EndpointConfig(
                    rule2 = EndpointRule(
                        mustContainNonSilence = true,
                        minTrailingSilence = ENDPOINT_TRAILING_SILENCE,
                        minUtteranceLength = 0.0f
                    )
                ),
                enableEndpoint = true,
                decodingMethod = "greedy_search"
            )
            recognizer = OnlineRecognizer(context.assets, config)
            isReady = true
            Log.i(
                TAG,
                "OnlineRecognizer created OK in ${System.currentTimeMillis() - t0} ms"
            )
            true
        } catch (e: Throwable) {
            Log.e(TAG, "Failed to create OnlineRecognizer", e)
            false
        }
    }

    private fun audioLoop(audioRecord: AudioRecord, rec: OnlineRecognizer) {
        val stream: OnlineStream = try {
            rec.createStream()
        } catch (e: Throwable) {
            Log.e(TAG, "createStream failed", e)
            return
        }
        val chunk = 1024 // samples per read (~64 ms)
        val pcm = ShortArray(chunk)
        var lastPartial = ""

        try {
            while (running) {
                val n = audioRecord.read(pcm, 0, chunk)
                if (n <= 0) continue

                val floats = FloatArray(n)
                for (i in 0 until n) floats[i] = pcm[i] / 32768.0f
                stream.acceptWaveform(floats, SAMPLE_RATE)

                while (rec.isReady(stream)) {
                    rec.decode(stream)
                }

                val text = rec.getResult(stream).text.trim()
                if (text != lastPartial) {
                    lastPartial = text
                    onPartial?.invoke(text)
                }

                if (rec.isEndpoint(stream)) {
                    if (lastPartial.isNotEmpty()) {
                        Log.i(TAG, "endpoint fired, final: $lastPartial")
                        onFinal?.invoke(lastPartial)
                        onPartial?.invoke("")
                        lastPartial = ""
                    }
                    rec.reset(stream)
                }
            }
        } catch (e: InterruptedException) {
            Log.i(TAG, "worker interrupted")
        } catch (e: Throwable) {
            Log.e(TAG, "audioLoop crashed", e)
        } finally {
            stream.release()
        }
    }
}
