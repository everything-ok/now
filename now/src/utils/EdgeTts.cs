using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// A neural voice of the Edge speech service, with the label the
    /// user sees in the voice picker.
    /// </summary>
    public sealed record EdgeVoice(string Id, string Label, string Accent, string Gender);

    /// <summary>
    /// Synthesises speech with the neural voices of the Microsoft Edge
    /// "read aloud" service.
    ///
    /// The service is the one the Edge browser itself uses, it needs no
    /// key and the voices are the natural neural ones: the English
    /// voices are native speakers, so a translation read out loud sounds
    /// like a person and not like the robotic SAPI engine.
    ///
    /// The class only does the network part: it returns MP3 bytes and
    /// leaves the playback to the caller, so it can be tested and reused
    /// without an audio device.
    /// </summary>
    public static class EdgeTts
    {
        /// <summary>Diagnostic sink, wired to the application crash log.</summary>
        public static Action<string>? Trace { get; set; }

        /// <summary>
        /// The trusted client token of the Edge browser. It is public and
        /// stable - the browser ships it in every installation.
        /// </summary>
        public const string TrustedClientToken = "6A5AA1D4EAFF4E9FB37E23D68491D6F4";

        /// <summary>Version string reported to the service. The "2-" prefix selects the v2 DRM token.</summary>
        public const string SecMsGecVersion = "2-143.0.3650.75";

        private const string WssUrl =
            "wss://speech.platform.bing.com/consumer/speech/synthesize/readaloud/edge/v1";

        private const string ChromiumUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
            "(KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36 Edg/143.0.0.0";

        /// <summary>
        /// The curated voice list of the voice picker: native US English,
        /// native UK English and Chinese, female and male each.
        /// </summary>
        public static readonly EdgeVoice[] Voices =
        [
            new("en-US-AvaNeural", "美音 · 女 (Ava)", "US", "Female"),
            new("en-US-AndrewNeural", "美音 · 男 (Andrew)", "US", "Male"),
            new("en-US-EmmaNeural", "美音 · 女2 (Emma)", "US", "Female"),
            new("en-US-BrianNeural", "美音 · 男2 (Brian)", "US", "Male"),
            new("en-GB-SoniaNeural", "英音 · 女 (Sonia)", "GB", "Female"),
            new("en-GB-RyanNeural", "英音 · 男 (Ryan)", "GB", "Male"),
            new("en-GB-LibbyNeural", "英音 · 女2 (Libby)", "GB", "Female"),
            new("en-GB-ThomasNeural", "英音 · 男2 (Thomas)", "GB", "Male"),
            new("zh-CN-XiaoxiaoNeural", "中文 · 女 (晓晓)", "ZH", "Female"),
            new("zh-CN-YunxiNeural", "中文 · 男 (云希)", "ZH", "Male"),
            new("zh-CN-YunjianNeural", "中文 · 男2 (云健)", "ZH", "Male"),
        ];

        /// <summary>
        /// True when the voice id belongs to the neural engine.
        /// </summary>
        public static bool IsEdgeVoice(string? voice) =>
            !string.IsNullOrWhiteSpace(voice) && voice.EndsWith("Neural", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Picks a neural voice for the target language and the accent
        /// the user chose.
        ///
        /// Chinese translations get a Chinese voice, English ones get the
        /// American or the British voice depending on
        /// <paramref name="accent"/> ("US" or "GB"). Everything else falls
        /// back to the American voice.
        /// </summary>
        public static string ResolveAutoVoice(string targetLanguage, string accent)
        {
            string language = (targetLanguage ?? string.Empty).Trim();
            if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return "zh-CN-XiaoxiaoNeural";

            bool british = accent.Equals("GB", StringComparison.OrdinalIgnoreCase);
            if (language.StartsWith("en", StringComparison.OrdinalIgnoreCase) || language.Length == 0)
                return british ? "en-GB-SoniaNeural" : "en-US-AvaNeural";

            // Other languages: keep the requested accent, the voice then
            // reads a foreign text with a slight English intonation but
            // the pronunciation of the words is still understandable.
            return british ? "en-GB-SoniaNeural" : "en-US-AvaNeural";
        }

        /// <summary>
        /// Computes the Sec-MS-GEC DRM token.
        ///
        /// The heavy lifting lives in <see cref="EdgeTtsDrm"/>; this
        /// wrapper keeps the trusted client token in one place.
        /// </summary>
        /// <param name="utcNow">The current UTC time (injectable for tests).</param>
        public static string GenerateSecMsGec(DateTimeOffset utcNow) =>
            EdgeTtsDrm.GenerateSecMsGec(utcNow, TrustedClientToken);

        /// <summary>
        /// Builds the SSML document for one utterance.
        ///
        /// The speaking rate is given in the SAPI scale (-10 slowest ..
        /// 10 fastest) and is mapped into the SSML percentage scale, five
        /// percent per step.
        /// </summary>
        public static string BuildSsml(string text, string voice, int rate)
        {
            int percent = Math.Clamp(rate, -10, 10) * 5;
            string rateSpec = percent == 0 ? "+0%" :
                (percent > 0 ? "+" : "") + percent.ToString(CultureInfo.InvariantCulture) + "%";

            string escaped = System.Security.SecurityElement.Escape(text) ?? string.Empty;

            return "<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='en-US'>" +
                   $"<voice name='{voice}'>" +
                   "<prosody pitch='+0Hz'" +
                   $" rate='{rateSpec}' volume='+0%'>" +
                   escaped +
                   "</prosody></voice></speak>";
        }

        /// <summary>
        /// The text budget of one request. The service rejects requests
        /// whose SSML payload grows beyond roughly 4 KB, so long texts
        /// are split into chunks and synthesised one by one.
        /// </summary>
        public const int MaxChunkBytes = 3500;

        /// <summary>
        /// Synthesises the text and returns the MP3 audio.
        ///
        /// Long texts are split at sentence boundaries into chunks that
        /// each fit into one request; the audio of the chunks is
        /// concatenated (MP3 frames are self-contained, so a plain
        /// concatenation plays as one continuous stream).
        ///
        /// The call fails (returns null) when the network is unreachable
        /// or the service refuses the request; the caller falls back to
        /// the local engine, so the speech keeps working offline.
        /// </summary>
        /// <param name="text">The text to speak. It is embedded in SSML.</param>
        /// <param name="voice">A neural voice id, e.g. "en-US-AvaNeural".</param>
        /// <param name="rate">The speaking rate, from -10 to 10.</param>
        /// <param name="timeout">The timeout of each chunk.</param>
        public static async Task<byte[]?> Synthesize(
            string text, string voice, int rate, int timeoutMilliseconds = 15000)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(voice))
                return null;

            // The service does not accept a few control character ranges
            // (the vertical tab of OCR-ed PDFs above all), so they are
            // replaced by spaces before the text enters the SSML.
            text = RemoveIncompatibleCharacters(text);

            List<string> chunks = SplitTextByByteLength(text, MaxChunkBytes);
            if (chunks.Count == 0)
                return null;

            using var timeoutSource = new CancellationTokenSource(
                timeoutMilliseconds + (chunks.Count - 1) * 10000);
            try
            {
                using var audio = new MemoryStream();
                foreach (string chunk in chunks)
                {
                    byte[] part = await SynthesizeCore(chunk, voice, rate, timeoutSource.Token);
                    audio.Write(part, 0, part.Length);
                }
                return audio.ToArray();
            }
            catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
            {
                Trace?.Invoke("edge-tts: timed out");
                return null;
            }
            catch (Exception ex)
            {
                Trace?.Invoke("edge-tts: failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Splits the text into chunks of at most
        /// <paramref name="maxBytes"/> UTF-8 bytes.
        ///
        /// The split prefers sentence punctuation ("。", "!", "?" and
        /// friends), then commas, then spaces, so every chunk reads as a
        /// complete sentence. A surrogate pair is never cut in half.
        /// </summary>
        public static List<string> SplitTextByByteLength(string text, int maxBytes)
        {
            var chunks = new List<string>();
            if (string.IsNullOrEmpty(text))
                return chunks;

            int start = 0;
            while (start < text.Length)
            {
                // Grow the window until the byte budget is exhausted.
                // High surrogates always take their low surrogate with
                // them, so a pair is never separated.
                int end = start;
                int bytes = 0;
                while (end < text.Length)
                {
                    int step = char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
                    int stepBytes = Encoding.UTF8.GetByteCount(text, end, step);
                    if (bytes + stepBytes > maxBytes)
                        break;
                    bytes += stepBytes;
                    end += step;
                }

                if (end >= text.Length)
                {
                    AddChunk(chunks, text[start..text.Length]);
                    break;
                }

                // Prefer the last sentence punctuation inside the window,
                // then a comma, then a space; otherwise cut hard.
                int split = FindLastAny(text, start, end, "。！？!?；;\n…");
                if (split < 0)
                    split = FindLastAny(text, start, end, "，,、—：:");
                if (split < 0)
                    split = text.LastIndexOf(' ', end - 1, end - start);
                if (split < start)
                    split = end;

                AddChunk(chunks, text[start..split]);
                start = split;
                // Skip the separator itself and any following spaces.
                while (start < text.Length && (char.IsWhiteSpace(text[start])))
                    start++;
            }

            return chunks;
        }

        private static void AddChunk(List<string> chunks, string chunk)
        {
            chunk = chunk.Trim();
            if (chunk.Length > 0)
                chunks.Add(chunk);
        }

        /// <summary>
        /// The index of the last occurrence of any of the given
        /// separators within [start, end), or -1.
        /// </summary>
        private static int FindLastAny(string text, int start, int end, string separators)
        {
            for (int i = end - 1; i >= start; i--)
            {
                if (separators.IndexOf(text[i]) >= 0)
                    return i + 1;   // split after the separator
            }
            return -1;
        }

        private static string RemoveIncompatibleCharacters(string text)
        {
            var builder = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                int code = c;
                builder.Append(code is >= 0 and <= 8 or >= 11 and <= 12 or >= 14 and <= 31
                    ? ' '
                    : c);
            }
            return builder.ToString();
        }

        /// <summary>
        /// A Javascript-style timestamp, the format the browser sends
        /// ("Thu Nov 27 2025 10:00:00 GMT+0000 (Coordinated Universal
        /// Time)").
        /// </summary>
        private static string DateToString() =>
            DateTime.UtcNow.ToString(
                "ddd MMM dd yyyy HH:mm:ss 'GMT+0000 (Coordinated Universal Time)'",
                CultureInfo.InvariantCulture);

        private static async Task<byte[]> SynthesizeCore(
            string text, string voice, int rate, CancellationToken token)
        {
            string connectionId = Guid.NewGuid().ToString("N");
            string url = WssUrl +
                "?TrustedClientToken=" + TrustedClientToken +
                "&ConnectionId=" + connectionId +
                "&Sec-MS-GEC=" + GenerateSecMsGec(DateTimeOffset.UtcNow) +
                "&Sec-MS-GEC-Version=" + SecMsGecVersion;

            using var client = new ClientWebSocket();
            client.Options.SetRequestHeader("Pragma", "no-cache");
            client.Options.SetRequestHeader("Cache-Control", "no-cache");
            client.Options.SetRequestHeader("Origin", "chrome-extension://jdiccldimpdaibmpdkjnbmckianbfold");
            client.Options.SetRequestHeader("User-Agent", ChromiumUserAgent);
            client.Options.SetRequestHeader("Accept-Encoding", "gzip, deflate, br, zstd");
            client.Options.SetRequestHeader("Accept-Language", "en-US,en;q=0.9");
            // The browser presents a random machine id as a cookie.
            client.Options.Cookies = new System.Net.CookieContainer();
            client.Options.Cookies.Add(new Uri("https://speech.platform.bing.com"),
                new System.Net.Cookie("muid", Guid.NewGuid().ToString("N").ToUpperInvariant()));

            await client.ConnectAsync(new Uri(url), token);

            // The service wants the session configuration first. The
            // payload ends with a blank line, exactly like the browser's.
            string config =
                "X-Timestamp:" + DateToString() +
                "\r\nContent-Type:application/json; charset=utf-8\r\nPath:speech.config\r\n\r\n" +
                "{\"context\":{\"synthesis\":{\"audio\":{\"metadataoptions\":{" +
                "\"sentenceBoundaryEnabled\":\"true\",\"wordBoundaryEnabled\":\"false\"}," +
                "\"outputFormat\":\"audio-24khz-48kbitrate-mono-mp3\"}}}}\r\n";
            await SendTextAsync(client, config, token);

            string ssml = BuildSsml(text, voice, rate);
            string request =
                "X-RequestId:" + connectionId +
                "\r\nContent-Type:application/ssml+xml\r\n" +
                "X-Timestamp:" + DateToString() + "Z" +
                "\r\nPath:ssml\r\n\r\n" + ssml;
            await SendTextAsync(client, request, token);

            // The audio arrives as binary frames: a two byte big endian
            // header length, the header ("Path:audio"), then raw MP3.
            // The "turn.end" text frame marks the end of the turn.
            using var audio = new MemoryStream();
            var buffer = new byte[64 * 1024];

            while (true)
            {
                WebSocketReceiveResult first = await client.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (first.MessageType == WebSocketMessageType.Close)
                    throw new IOException("the service closed the connection: " + first.CloseStatus);

                // A frame can span several receives; the header of the
                // binary frame is at the very start.
                byte[] frame = buffer.Take(first.Count).ToArray();
                while (!first.EndOfMessage)
                {
                    WebSocketReceiveResult rest = await client.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                    frame = frame.Concat(buffer.Take(rest.Count)).ToArray();
                }

                if (first.MessageType == WebSocketMessageType.Text)
                {
                    string message = Encoding.UTF8.GetString(frame);
                    if (message.Contains("Path:turn.end"))
                        break;
                    continue;
                }

                if (frame.Length < 2)
                    continue;

                int headerLength = (frame[0] << 8) | frame[1];
                if (frame.Length <= headerLength)
                    continue;

                audio.Write(frame, headerLength + 2, frame.Length - headerLength - 2);
            }

            return audio.ToArray();
        }

        private static async Task SendTextAsync(ClientWebSocket client, string message, CancellationToken token)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            await client.SendAsync(new ArraySegment<byte>(bytes),
                WebSocketMessageType.Text, true, token);
        }
    }
}
