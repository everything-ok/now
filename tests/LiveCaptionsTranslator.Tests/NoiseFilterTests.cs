using System;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the recognizer noise filter: fragments like "M." that
    /// come from breaths and clicks must not enter the translation
    /// pipeline, while genuinely short utterances must survive.
    /// </summary>
    public class NoiseFilterTests
    {
        [Theory]
        [InlineData("M.")]
        [InlineData("N.")]
        [InlineData("M。")]
        [InlineData("M. ")]
        [InlineData("a")]
        [InlineData("Z")]
        [InlineData("5.")]
        [InlineData(".?!")]
        [InlineData("   ")]
        [InlineData("")]
        [InlineData("。。")]
        public void RecognizerFragmentsAreNoise(string text)
        {
            Assert.True(TextUtil.IsNoiseFragment(text), $"'{text}' should be noise");
        }

        [Theory]
        [InlineData("OK")]
        [InlineData("Yes.")]
        [InlineData("好。")]
        [InlineData("好的。")]
        [InlineData("一个。")]
        [InlineData("你好")]
        [InlineData("Hello world.")]
        [InlineData("今天天气真好。")]
        [InlineData("123")]
        [InlineData("I agree with that.")]
        [InlineData("一个你没有播没有发。")]
        public void RealUtterancesAreKept(string text)
        {
            Assert.False(TextUtil.IsNoiseFragment(text), $"'{text}' should be kept");
        }

        [Fact]
        public void NullIsNoise()
        {
            Assert.True(TextUtil.IsNoiseFragment(null));
        }

        [Fact]
        public void ASingleCjkCharacterIsKeptAsAPlausibleRealAnswer()
        {
            // A bare "好" (with or without closing punctuation) is a
            // plausible real answer and is kept; the noise filter only
            // cuts latin fragments, which is what the recognizer
            // actually produces from breaths and clicks.
            Assert.False(TextUtil.IsNoiseFragment("好"));
            Assert.False(TextUtil.IsNoiseFragment("好。"));
        }
    }
}
