using Xunit;

using LiveCaptionsTranslator.models;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests for extracting the translation of the current sentence from a
    /// raw engine answer.
    ///
    /// The context-aware path sends "{context}\n🔤 {sentence} 🔤" and needs
    /// to return only the translation of the sentence. The previous
    /// implementation always took the first marker group, which returned
    /// the translation of the context - or an empty string when the engine
    /// dropped the marker.
    /// </summary>
    public class TranslationServiceTests
    {
        [Fact]
        public void MarkerSurvives_TakesTheGroupBetweenTheMarkers()
        {
            string raw = "🔤你好世界🔤";

            string result = SentenceExtractor.Extract(raw, "hello world");

            Assert.Equal("你好世界", result);
        }

        [Fact]
        public void ContextBeforeTheMarker_IsIgnored()
        {
            string raw = "上一句的译文\n🔤当前句的译文🔤";

            string result = SentenceExtractor.Extract(raw, "current sentence");

            Assert.Equal("当前句的译文", result);
        }

        [Fact]
        public void MarkerMissing_FallsBackToTheLastLine()
        {
            // The engine dropped the markers but kept the line break.
            string raw = "上一句的译文\n当前句的译文";

            string result = SentenceExtractor.Extract(raw, "current sentence");

            Assert.Equal("当前句的译文", result);
        }

        [Fact]
        public void MarkerMissing_AndNoLineBreak_ReturnsTheCleanedAnswer()
        {
            // Nothing to split on: the whole answer is the best guess.
            // Returning an empty string would blank the caption.
            string raw = "当前句的译文";

            string result = SentenceExtractor.Extract(raw, "current sentence");

            Assert.Equal("当前句的译文", result);
        }

        [Fact]
        public void EmptyAnswer_ReturnsEmpty()
        {
            Assert.Equal(string.Empty, SentenceExtractor.Extract("", "text"));
            Assert.Equal(string.Empty, SentenceExtractor.Extract("   ", "text"));
        }
    }
}
