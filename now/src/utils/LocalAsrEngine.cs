using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

using SherpaOnnx;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Local streaming speech recognition engine (sherpa-onnx) for systems
    /// without Windows Live Captions (e.g. Windows 10).
    /// Captures audio from the microphone or system loopback via WASAPI,
    /// resamples it to 16 kHz mono, and feeds it to a streaming zipformer model.
    /// </summary>
    public static class LocalAsrEngine
    {
        private static readonly object lockObject = new();

        private static OnlineRecognizer? recognizer = null;
        private static OnlineStream? stream = null;
        private static WasapiCapture? capture = null;
        private static BufferedWaveProvider? buffer = null;
        private static WdlResamplingSampleProvider? resampler = null;
        private static Thread? decodeThread = null;
        private static CancellationTokenSource? cancellation = null;

        /// <summary>
        /// Mono 16 kHz samples that were captured but not decoded yet.
        /// </summary>
        private static List<float>? pendingSamples = null;
        private static readonly object audioLock = new();

        /// <summary>
        /// Ratio between the capture sample rate and the 16 kHz the
        /// recognizer expects.
        /// </summary>
        private static double resampleRatio = 1.0;

        /// <summary>
        /// Last partial result, used to avoid logging the same text
        /// several times per second.
        /// </summary>
        private static string lastPartial = string.Empty;

        private static string modelDir = string.Empty;
        private static bool running = false;

        /// <summary>Raised on the decode thread with the unfinished (partial) text.</summary>
        public static event Action<string>? PartialReceived;
        /// <summary>Raised on the decode thread with a completed sentence (endpoint reached).</summary>
        public static event Action<string>? SentenceReceived;

        /// <summary>
        /// Raised when the recognizer starts or stops, so the UI can show
        /// the "listening" indicator without polling.
        /// </summary>
        public static event Action<bool>? RunningChanged;

        public static bool IsRunning => running;
        public static string ModelDir => modelDir;

        public static readonly string[] REQUIRED_FILES =
        [
            "tokens.txt",
            "encoder-epoch-99-avg-1.int8.onnx",
            "decoder-epoch-99-avg-1.int8.onnx",
            "joiner-epoch-99-avg-1.int8.onnx",
        ];

        public static string DefaultModelDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LiveCaptionsTranslator", "asr-models", "zipformer-bilingual-zh-en-2023-02-20-int8");

        public static bool IsModelReady(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                return false;
            return REQUIRED_FILES.All(file => File.Exists(Path.Combine(dir, file)));
        }

        /// <summary>Initialize the recognizer with the given model directory and start capture.</summary>
        public static void Start(string dir, string audioSource)
        {
            lock (lockObject)
            {
                if (running)
                    StopInternal();

                modelDir = dir;
                var config = new OnlineRecognizerConfig();
                config.FeatConfig.SampleRate = 16000;
                config.ModelConfig.Tokens = Path.Combine(dir, "tokens.txt");
                config.ModelConfig.Transducer.Encoder = Path.Combine(dir, "encoder-epoch-99-avg-1.int8.onnx");
                config.ModelConfig.Transducer.Decoder = Path.Combine(dir, "decoder-epoch-99-avg-1.int8.onnx");
                config.ModelConfig.Transducer.Joiner = Path.Combine(dir, "joiner-epoch-99-avg-1.int8.onnx");
                config.ModelConfig.NumThreads = 2;
                config.ModelConfig.ModelType = "zipformer";
                config.ModelConfig.Debug = 0;
                config.EnableEndpoint = 1;
                config.Rule1MinTrailingSilence = 2.4f;
                config.Rule2MinTrailingSilence = 1.2f;
                config.Rule3MinUtteranceLength = 20f;

                recognizer = new OnlineRecognizer(config);
                stream = recognizer.CreateStream();

                OpenCapture(audioSource);
                App.CaptureTrace("ASR: recognizer ready, capture open");

                running = true;
                App.CaptureTrace("ASR: running flag set");
                RunningChanged?.Invoke(true);
                cancellation = new CancellationTokenSource();
                decodeThread = new Thread(DecodeLoop)
                {
                    IsBackground = true,
                    Name = "LocalAsrDecodeThread",
                };
                decodeThread.Start();
            }
        }

        public static void Stop()
        {
            lock (lockObject)
            {
                if (running)
                    StopInternal();
            }
        }

        /// <summary>Restart capture with the given audio source (keeps the recognizer loaded).</summary>
        public static void SwitchAudioSource(string audioSource)
        {
            lock (lockObject)
            {
                if (!running)
                    return;
                OpenCapture(audioSource);
            }
        }

        private static void OpenCapture(string audioSource)
        {
            App.CaptureTrace("ASR: OpenCapture " + audioSource);
            capture?.Dispose();
            capture = null;
            buffer = null;
            resampler = null;
            pendingSamples = null;

            WaveFormat deviceFormat;
            if (audioSource == "Loopback")
            {
                var enumerator = new MMDeviceEnumerator();
                var outputDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Console);
                capture = new WasapiLoopbackCapture(outputDevice);
            }
            else
            {
                var enumerator = new MMDeviceEnumerator();
                var inputDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                capture = new WasapiCapture(inputDevice);
            }

            deviceFormat = capture.WaveFormat;
            App.CaptureTrace("ASR: capture format " + deviceFormat);

            // The audio is converted to 16 kHz mono right here, in the
            // DataAvailable handler. Going through BufferedWaveProvider
            // and WdlResamplingSampleProvider looked cleaner, but that
            // chain stalls as soon as the source delivers nothing for a
            // moment: the resampler returned 0 samples and never
            // recovered, so nothing was ever recognised.
            int channels = Math.Max(1, deviceFormat.Channels);
            int blockAlign = Math.Max(1, deviceFormat.BlockAlign);
            resampleRatio = deviceFormat.SampleRate > 0
                ? 16000.0 / deviceFormat.SampleRate
                : 1.0;

            capture.DataAvailable += (s, e) =>
            {
                if (e.BytesRecorded <= 0)
                    return;

                int frames = e.BytesRecorded / blockAlign;
                if (frames <= 0)
                    return;

                // Convert the raw interleaved 32 bit float samples into
                // mono samples and hand them to the decoder thread.
                int sampleCount = frames * channels;
                float[] source = new float[sampleCount];
                System.Buffer.BlockCopy(e.Buffer, 0, source, 0, sampleCount * 4);

                float[] mono = new float[frames];
                for (int i = 0; i < frames; i++)
                {
                    float sum = 0f;
                    for (int c = 0; c < channels; c++)
                        sum += source[i * channels + c];
                    mono[i] = sum / channels;
                }

                EnqueueAudio(mono);
            };
            capture.RecordingStopped += (s, e) => { };
            capture.StartRecording();
        }

        /// <summary>
        /// Resamples the mono samples to 16 kHz and appends them to the
        /// pending queue that the decode thread consumes.
        /// </summary>
        private static void EnqueueAudio(float[] mono)
        {
            int outLength = (int)(mono.Length * resampleRatio);
            if (outLength <= 0)
                return;

            float[] resampled = new float[outLength];
            int sourceIndex = 0;
            for (int i = 0; i < outLength; i++)
            {
                double position = i / resampleRatio;
                int index = (int)position;
                if (index >= mono.Length)
                    index = mono.Length - 1;
                float fraction = (float)(position - index);
                float current = mono[index];
                float next = index + 1 < mono.Length ? mono[index + 1] : current;
                resampled[i] = current + (next - current) * fraction;
                sourceIndex = index;
            }
            _ = sourceIndex;

            lock (audioLock)
            {
                pendingSamples ??= new List<float>(outLength * 4);
                pendingSamples.AddRange(resampled);
            }
        }

        private static void StopInternal()
        {
            bool wasRunning = running;
            running = false;
            if (wasRunning)
                RunningChanged?.Invoke(false);
            try
            {
                capture?.StopRecording();
            }
            catch
            {
            }
            decodeThread?.Join(1500);
            decodeThread = null;
            capture?.Dispose();
            capture = null;
            buffer = null;
            resampler = null;
            lock (audioLock)
            {
                pendingSamples?.Clear();
            }
            stream?.Dispose();
            stream = null;
            recognizer?.Dispose();
            recognizer = null;
            cancellation?.Dispose();
            cancellation = null;
        }

        private static void DecodeLoop()
        {
            var token = cancellation!.Token;
            var silence = new float[1600]; // 100 ms of digital silence at 16 kHz
            int emptyLoops = 0;
            long lastStatsTick = Environment.TickCount64;
            long windowStartTicks = lastStatsTick;
            long statSamples = 0;

            while (!token.IsCancellationRequested)
            {
                float[] samples = null;

                lock (audioLock)
                {
                    if (pendingSamples is { Count: > 0 })
                    {
                        samples = pendingSamples.ToArray();
                        pendingSamples.Clear();
                    }
                }

                if (samples == null || samples.Length == 0)
                {
                    // Keep feeding silence so the endpoint detector can fire
                    // while the source stays quiet.
                    if (++emptyLoops >= 15 && stream != null)
                    {
                        emptyLoops = 0;
                        stream.AcceptWaveform(16000, silence);
                        DecodeAvailable();
                    }
                    Thread.Sleep(30);
                    continue;
                }
                emptyLoops = 0;

                // Diagnostics: how much audio actually arrives. A silent
                // source is the usual reason why nothing is recognised.
                long nowTicks = Environment.TickCount64;
                if (nowTicks - lastStatsTick > 5000)
                {
                    lastStatsTick = nowTicks;
                    double seconds = (nowTicks - windowStartTicks) / 1000.0;
                    App.CaptureTrace(string.Format(
                        "ASR: audio {0} samples in {1:F1}s ({2:F0} samples/s)",
                        statSamples, seconds, seconds > 0 ? statSamples / seconds : 0));
                    statSamples = 0;
                    windowStartTicks = nowTicks;
                }
                statSamples += samples.Length;

                stream?.AcceptWaveform(16000, samples);
                DecodeAvailable();
            }
        }

        private static void DecodeAvailable()
        {
            if (recognizer == null || stream == null)
                return;

            while (recognizer.IsReady(stream))
                recognizer.Decode(stream);

            var result = recognizer.GetResult(stream);
            if (!string.IsNullOrWhiteSpace(result.Text))
            {
                PartialReceived?.Invoke(result.Text);

                // The partial result changes several times per second.
                // Logging every change would flood the log, so only the
                // first one of a new utterance is recorded.
                if (lastPartial != result.Text)
                {
                    lastPartial = result.Text;
                    App.CaptureTrace("ASR: partial -> " + result.Text);
                }
            }

            if (recognizer.IsEndpoint(stream))
            {
                string sentence = result.Text.Trim();
                recognizer.Reset(stream);
                lastPartial = string.Empty;
                App.CaptureTrace("ASR: endpoint, sentence='" + sentence + "'");
                if (!string.IsNullOrEmpty(sentence))
                {
                    sentence = EnsureSentenceEnd(sentence);
                    SentenceReceived?.Invoke(sentence);
                }
            }
        }

        // The zh-en zipformer model outputs text without punctuation; add a
        // sentence terminator so downstream EOS-based logic keeps working.
        private static string EnsureSentenceEnd(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            char last = text[^1];
            if (TextUtil.isCJChar(last))
                return text + "。";
            if (char.IsAsciiLetterOrDigit(last))
                return text + ". ";
            return text;
        }
    }
}
