using System;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the URL normalisation that every engine uses.
    ///
    /// The endpoint of an engine is configured by the user, so the
    /// value is attacker controlled in the sense that a typo or a
    /// hostile edit of the settings file must not lead to anything
    /// unexpected.
    /// </summary>
    public class UrlNormalizationTests
    {
        [Theory]
        [InlineData("https://api.example.com", "https://api.example.com")]
        [InlineData("https://api.example.com/", "https://api.example.com")]
        [InlineData("https://api.example.com///", "https://api.example.com")]
        [InlineData("https://api.example.com//v1//chat", "https://api.example.com/v1/chat")]
        [InlineData("http://127.0.0.1:11434", "http://127.0.0.1:11434")]
        [InlineData("https://api.example.com/v1/chat/", "https://api.example.com/v1/chat")]
        public void NormalizeUrl_ProducesACleanUrl(string input, string expected)
        {
            Assert.Equal(expected, TextUtil.NormalizeUrl(input));
        }

        [Fact]
        public void NormalizeUrl_KeepsThePathWhenItIsAlreadyClean()
        {
            Assert.Equal("https://a.b/c/d", TextUtil.NormalizeUrl("https://a.b/c/d"));
        }

        [Fact]
        public void NormalizeUrl_OnAnEmptyString_ReturnsAnEmptyString()
        {
            Assert.Equal(string.Empty, TextUtil.NormalizeUrl(string.Empty));
        }

        [Fact]
        public void NormalizeUrl_OnAUrlWithoutAScheme_KeepsItAsIs()
        {
            // A missing scheme is a configuration mistake. The function
            // does not silently invent one, because the engine that
            // receives it has to be able to report the problem.
            Assert.Equal("api.example.com", TextUtil.NormalizeUrl("api.example.com"));
        }

        [Fact]
        public void NormalizeUrl_DoesNotLoseTheQueryString()
        {
            string result = TextUtil.NormalizeUrl("https://api.example.com/v1?key=abc");

            Assert.Contains("key=abc", result);
        }

        [Fact]
        public void NormalizeUrl_WithANonHttpScheme_IsNotRewritten()
        {
            // The normalisation must not turn a file:// or javascript:
            // URL into something that looks like a web address. The
            // engine reports the failure.
            string result = TextUtil.NormalizeUrl("file:///C:/Windows/System32/config/SAM");

            Assert.StartsWith("file://", result);
        }

        [Fact]
        public void NormalizeUrl_IsIdempotent()
        {
            const string url = "https://api.example.com//v1//chat/";
            string once = TextUtil.NormalizeUrl(url);
            string twice = TextUtil.NormalizeUrl(once);

            Assert.Equal(once, twice);
        }

        [Fact]
        public void NormalizeUrl_HandlesAVeryLongUrl()
        {
            string url = "https://api.example.com/" + new string('a', 10_000);

            string result = TextUtil.NormalizeUrl(url);

            Assert.StartsWith("https://api.example.com/", result);
        }
    }
}
