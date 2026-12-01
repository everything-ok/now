using System;
using System.Linq;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the neural speech engine: the DRM token, the SSML
    /// document, the voice catalogue and the automatic voice choice.
    ///
    /// Everything that touches the network is deliberately excluded:
    /// the synthesis itself is exercised by the real application, and a
    /// test that needs the internet would be flaky.
    /// </summary>
    public class EdgeTtsTests
    {
        /// <summary>
        /// Reference tokens computed with the original Python
        /// implementation (edge-tts drm.py, generate_sec_ms_gec_v2).
        /// These pin the port: any difference in the obfuscated digest
        /// changes the whole token.
        /// </summary>
        [Theory]
        [InlineData(1748783696, "1B76EE3553658B1B-D033E7BC0C8DC0AA38674AFDD92A106A87B8125B5AC8B16785DB01C667D5EE28")]
        [InlineData(1748779200, "2DE0FA085D6CE910-DFB61A6A0172C0F8ADE53248235E9CFB09E318D7E70EF79222B12DB79FD7E440")]
        [InlineData(1748779500, "2A0C6406B3177760-BBC37AA19B261564AA2D2D4F125E2EAB789D95CE9AA506EBE218F8DC2F405DDE")]
        public void TheSecMsGecTokenMatchesTheReferenceImplementation(
            long unixSeconds, string expected)
        {
            var utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);

            string token = EdgeTts.GenerateSecMsGec(utc);

            Assert.Equal(expected, token);
        }

        [Fact]
        public void TheSecMsGecTokenHasTheV2Shape()
        {
            // "<16 hex upper>-<64 hex upper>"
            string token = EdgeTts.GenerateSecMsGec(DateTimeOffset.UtcNow);

            Assert.Matches("^[0-9A-F]{16}-[0-9A-F]{64}$", token);
        }

        [Fact]
        public void TheSecMsGecTokenIsStableWithinTheFiveMinuteWindow()
        {
            var t0 = DateTimeOffset.Parse("2025-06-01T12:00:00Z");
            var t1 = DateTimeOffset.Parse("2025-06-01T12:04:59Z");
            var t2 = DateTimeOffset.Parse("2025-06-01T12:05:00Z");

            string a = EdgeTts.GenerateSecMsGec(t0);
            string b = EdgeTts.GenerateSecMsGec(t1);
            string c = EdgeTts.GenerateSecMsGec(t2);

            Assert.Equal(a, b);
            Assert.NotEqual(a, c);
        }

        [Fact]
        public void TheSsmlContainsTheVoiceAndTheEscapedText()
        {
            string ssml = EdgeTts.BuildSsml("Hello <world> & friends", "en-US-AvaNeural", 0);

            Assert.Contains("en-US-AvaNeural", ssml);
            // The text is escaped: the angle brackets and the ampersand
            // must not break the document.
            Assert.Contains("&lt;world&gt;", ssml);
            Assert.Contains("&amp; friends", ssml);
            Assert.StartsWith("<speak", ssml);
        }

        [Fact]
        public void TheSpeakingRateIsMappedIntoPercentages()
        {
            Assert.Contains("+0%", EdgeTts.BuildSsml("x", "en-US-AvaNeural", 0));
            Assert.Contains("+25%", EdgeTts.BuildSsml("x", "en-US-AvaNeural", 5));
            Assert.Contains("-25%", EdgeTts.BuildSsml("x", "en-US-AvaNeural", -5));

            // The scale is clamped: an insane rate must not produce an
            // insane document.
            Assert.Contains("+50%", EdgeTts.BuildSsml("x", "en-US-AvaNeural", 100));
            Assert.Contains("-50%", EdgeTts.BuildSsml("x", "en-US-AvaNeural", -100));
        }

        [Fact]
        public void TheVoiceCatalogCoversUsGbAndChinese()
        {
            Assert.NotEmpty(EdgeTts.Voices);
            Assert.Contains(EdgeTts.Voices, v => v.Accent == "US");
            Assert.Contains(EdgeTts.Voices, v => v.Accent == "GB");
            Assert.Contains(EdgeTts.Voices, v => v.Accent == "ZH");

            foreach (var voice in EdgeTts.Voices)
                Assert.True(EdgeTts.IsEdgeVoice(voice.Id), voice.Id + " must be recognised as a neural voice");
        }

        [Fact]
        public void NeuralVoiceIdsAreRecognised()
        {
            Assert.True(EdgeTts.IsEdgeVoice("en-US-AvaNeural"));
            Assert.True(EdgeTts.IsEdgeVoice("zh-CN-XiaoxiaoNeural"));
            Assert.False(EdgeTts.IsEdgeVoice("Microsoft Zira Desktop"));
            Assert.False(EdgeTts.IsEdgeVoice(""));
            Assert.False(EdgeTts.IsEdgeVoice(null));
        }

        [Fact]
        public void TheAutoVoiceFollowsTheTargetLanguageAndTheAccent()
        {
            Assert.Equal("zh-CN-XiaoxiaoNeural", EdgeTts.ResolveAutoVoice("zh-CN", "US"));
            Assert.Equal("en-US-AvaNeural", EdgeTts.ResolveAutoVoice("en", "US"));
            Assert.Equal("en-GB-SoniaNeural", EdgeTts.ResolveAutoVoice("en", "GB"));
            Assert.Equal("en-GB-SoniaNeural", EdgeTts.ResolveAutoVoice("fr", "GB"));
        }

        [Fact]
        public async Task SynthesizeWithAnEmptyTextReturnsNullWithoutTheNetwork()
        {
            byte[]? audio = await EdgeTts.Synthesize("", "en-US-AvaNeural", 0);
            Assert.Null(audio);
        }

        // -----------------------------------------------------------------
        // Long text splitting: the service rejects oversized SSML, so long
        // translations must be split at sentence boundaries.
        // -----------------------------------------------------------------

        [Fact]
        public void ShortTextStaysOneChunk()
        {
            var chunks = EdgeTts.SplitTextByByteLength("Hello world.", 3500);

            Assert.Single(chunks);
            Assert.Equal("Hello world.", chunks[0]);
        }

        [Fact]
        public void LongChineseTextSplitsAtSentencePunctuation()
        {
            string sentence = "今天天气真好，我们去公园散步吧。";
            string text = string.Concat(System.Linq.Enumerable.Repeat(sentence, 100)); // ~4.8 KB

            var chunks = EdgeTts.SplitTextByByteLength(text, EdgeTts.MaxChunkBytes);

            Assert.True(chunks.Count > 1, "the text must be split");
            foreach (string chunk in chunks)
                Assert.True(
                    System.Text.Encoding.UTF8.GetByteCount(chunk) <= EdgeTts.MaxChunkBytes,
                    "every chunk must fit the byte budget");
            // Sentence boundaries: every chunk but the last ends with "。".
            for (int i = 0; i < chunks.Count - 1; i++)
                Assert.EndsWith("。", chunks[i]);

            // Reassembly loses nothing (modulo the trimmed whitespace).
            Assert.Equal(text.Trim(),
                string.Concat(chunks));
        }

        [Fact]
        public void LongEnglishTextSplitsAtSpaces()
        {
            string word = "wonderful ";
            string text = string.Concat(System.Linq.Enumerable.Repeat(word, 500)); // ~5 KB

            var chunks = EdgeTts.SplitTextByByteLength(text, EdgeTts.MaxChunkBytes);

            Assert.True(chunks.Count > 1);
            foreach (string chunk in chunks)
                Assert.True(
                    System.Text.Encoding.UTF8.GetByteCount(chunk) <= EdgeTts.MaxChunkBytes);
            Assert.Equal(text.Trim(), string.Join(" ", chunks));
        }

        [Fact]
        public void EmojiIsNeverCutInHalf()
        {
            // An emoji is a surrogate pair (4 UTF-8 bytes). A hard byte
            // budget must not split it.
            string text = new string('a', 10) + "👍" + new string('b', 10);

            var chunks = EdgeTts.SplitTextByByteLength(text, 12);

            Assert.Equal(text, string.Concat(chunks));
            foreach (string chunk in chunks)
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(chunk);
                // Every chunk must still be valid UTF-8 round-trip.
                Assert.Equal(chunk, System.Text.Encoding.UTF8.GetString(bytes));
            }
        }

        [Fact]
        public void EmptyAndNullTextGiveNoChunks()
        {
            Assert.Empty(EdgeTts.SplitTextByByteLength("", 3500));
            Assert.Empty(EdgeTts.SplitTextByByteLength(null!, 3500));
        }
    }
}
