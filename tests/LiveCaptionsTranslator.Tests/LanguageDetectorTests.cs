using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests for the offline language detector that powers the
    /// "smart translation" feature.
    /// </summary>
    public class LanguageDetectorTests
    {
        [Fact]
        public void Detect_IdentifiesChinese()
        {
            var result = LanguageDetector.Detect("这是一段中文文本，用于测试语言检测功能。");

            Assert.Equal(LanguageDetector.Language.Chinese, result);
        }

        [Fact]
        public void Detect_IdentifiesJapanese()
        {
            var result = LanguageDetector.Detect("これは日本語のテキストです。言語検出のテストに使います。");

            Assert.Equal(LanguageDetector.Language.Japanese, result);
        }

        [Fact]
        public void Detect_IdentifiesKorean()
        {
            var result = LanguageDetector.Detect("이것은 한국어 텍스트입니다 언어 감지를 테스트합니다");

            Assert.Equal(LanguageDetector.Language.Korean, result);
        }

        [Fact]
        public void Detect_IdentifiesEnglish()
        {
            var result = LanguageDetector.Detect(
                "The quick brown fox jumps over the lazy dog and this is a test of the language detector.");

            Assert.Equal(LanguageDetector.Language.English, result);
        }

        [Fact]
        public void Detect_IdentifiesFrench()
        {
            var result = LanguageDetector.Detect(
                "Le renard brun rapide saute par-dessus le chien paresseux et nous testons la detection");

            Assert.Equal(LanguageDetector.Language.French, result);
        }

        [Fact]
        public void Detect_IdentifiesGerman()
        {
            var result = LanguageDetector.Detect(
                "Der schnelle braune Fuchs springt über den faulen Hund und wir testen die Erkennung");

            Assert.Equal(LanguageDetector.Language.German, result);
        }

        [Fact]
        public void Detect_IdentifiesRussian()
        {
            var result = LanguageDetector.Detect(
                "Быстрая коричневая лиса прыгает через ленивую собаку и мы проверяем определение языка");

            Assert.Equal(LanguageDetector.Language.Russian, result);
        }

        [Fact]
        public void Detect_ReturnsUnknownForEmptyInput()
        {
            Assert.Equal(LanguageDetector.Language.Unknown, LanguageDetector.Detect(null));
            Assert.Equal(LanguageDetector.Language.Unknown, LanguageDetector.Detect(""));
            Assert.Equal(LanguageDetector.Language.Unknown, LanguageDetector.Detect("   "));
        }

        [Fact]
        public void ToTag_MapsLanguagesToBcp47()
        {
            Assert.Equal("zh-CN", LanguageDetector.ToTag(LanguageDetector.Language.Chinese));
            Assert.Equal("ja", LanguageDetector.ToTag(LanguageDetector.Language.Japanese));
            Assert.Equal("en", LanguageDetector.ToTag(LanguageDetector.Language.English));
        }

        [Fact]
        public void IsSameLanguage_TreatsChineseVariantsAsSame()
        {
            // zh-CN and zh-TW are different tags but the same language.
            Assert.True(LanguageDetector.IsSameLanguage("zh-CN", "zh-TW"));
            Assert.True(LanguageDetector.IsSameLanguage("en", "en-US"));
            Assert.False(LanguageDetector.IsSameLanguage("en", "zh-CN"));
        }

        [Fact]
        public void IsSameLanguage_HandlesEmptyInput()
        {
            Assert.False(LanguageDetector.IsSameLanguage(null, "en"));
            Assert.False(LanguageDetector.IsSameLanguage("en", ""));
        }
    }
}
