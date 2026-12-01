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

        // Endpoint rule 2: decoded non-silence followed by >= 0.6 s of silence.
        //
        // The old value was 1.4 s. That is long enough for the recognizer
        // to keep revising the words it had already produced while it
        // waited for the silence, so the sentence that came out was often
        // already wrong. 0.6 s is short enough that the words are still
        // in the buffer when the sentence is closed.
        const val ENDPOINT_TRAILING_SILENCE = 0.6f

        // Rule 3 is the safety net for a speaker who never pauses: it
        // closes the sentence after 12 s so that a long monologue does
        // not turn into one unusable sentence.
        const val ENDPOINT_MAX_UTTERANCE = 12f

        // The minimum time between two translations of the in-progress
        // hypothesis. The recognizer reports a new hypothesis every
        // 60-100 ms; translating that often would flood the engine.
        const val PARTIAL_TRANSLATION_INTERVAL_MS = 700L

        /** Below this RMS the block is the noise floor and is left alone. */
        private const val MIN_AUDIBLE_RMS = 0.002f

        /** The RMS level the models were trained on. */
        private const val TARGET_RMS = 0.06f

        /** The largest gain that is applied to a block. */
        private const val MAX_GAIN = 8.0f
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
                    ),
                    rule3 = EndpointRule(
                        mustContainNonSilence = false,
                        minTrailingSilence = 0.0f,
                        minUtteranceLength = ENDPOINT_MAX_UTTERANCE
                    )
                ),
                enableEndpoint = true,
                // Beam search instead of greedy search.
                //
                // Greedy search takes the best hypothesis at every step
                // and cannot recover from an early mistake. The beam
                // search keeps several candidates and picks the best
                // overall one, which is measurably more accurate on
                // noisy or accented speech.
                decodingMethod = "modified_beam_search",
                maxActivePaths = 4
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
                normalize(floats)
                stream.acceptWaveform(floats, SAMPLE_RATE)

                while (rec.isReady(stream)) {
                    rec.decode(stream)
                }

                // The endpoint has to be checked before the result is
                // read: otherwise the sentence is taken from a result
                // that is one decoding step behind, and the last words
                // of the utterance are missing from it.
                val endpoint = rec.isEndpoint(stream)

                val text = rec.getResult(stream).text.trim()
                if (text != lastPartial) {
                    lastPartial = text
                    onPartial?.invoke(text)
                }

                if (endpoint) {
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

    /**
     * Raises the level of a quiet microphone signal to the level the
     * recognizer was trained on.
     *
     * The zipformer models expect a signal around a normal speaking
     * level. A microphone that is turned down, or a quiet speaker,
     * delivers samples that are an order of magnitude too small. The
     * recognizer then has almost no signal to work with and produces
     * garbled text - which looks exactly like an accuracy problem, but
     * is not one.
     *
     * The gain is computed per block and limited, so a loud signal is
     * not amplified into clipping. A block that is essentially silent is
     * left alone: amplifying the noise floor would only make the
     * recognizer hallucinate.
     */
    private fun normalize(samples: FloatArray) {
        if (samples.isEmpty()) return

        var sumSquares = 0.0
        for (s in samples) sumSquares += (s * s).toDouble()
        val rms = kotlin.math.sqrt(sumSquares / samples.size)

        // Below this level there is no speech to amplify - it is the
        // noise floor.
        if (rms < MIN_AUDIBLE_RMS) return

        val gain = (TARGET_RMS.toDouble() / rms).coerceIn(1.0, MAX_GAIN.toDouble()).toFloat()
        if (gain <= 1.001f) return

        for (i in samples.indices) {
            // Clipping is worse than a quiet signal: it turns the peaks
            // into a square wave, which the recognizer reads as noise.
            samples[i] = (samples[i] * gain).coerceIn(-1.0f, 1.0f)
        }
    }
}
