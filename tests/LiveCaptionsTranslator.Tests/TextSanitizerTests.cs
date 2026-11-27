using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests for the text sanitiser, the CopyTranslator-style cleanup that
    /// re-joins lines broken by the source layout.
    /// </summary>
    public class TextSanitizerTests
    {
        [Fact]
        public void Sanitize_JoinsHardWrappedPdfLines()
        {
            // A PDF column breaks the sentence after "the".
            string input = "This is the first part of a sentence that was\n" +
                           "wrapped by the PDF layout and continues here.";

            string result = TextSanitizer.Sanitize(input);

            // The line break must be gone and the words joined by a space.
            Assert.DoesNotContain("\n", result);
            Assert.Contains("wrapped by the PDF layout", result);
        }

        [Fact]
        public void Sanitize_KeepsCompleteSentencesSeparated()
        {
            string input = "The first sentence ends here.\n" +
                           "The second sentence starts here.";

            string result = TextSanitizer.Sanitize(input);

            // Two complete sentences must not be glued together.
            Assert.Contains("\n", result);
            Assert.Contains("The first sentence ends here.", result);
            Assert.Contains("The second sentence starts here.", result);
        }

        [Fact]
        public void Sanitize_JoinsLowerCaseContinuation()
        {
            string input = "Machine learning is a field of study\n" +
                           "that gives computers the ability to learn.";

            string result = TextSanitizer.Sanitize(input);

            Assert.DoesNotContain("\n", result);
            Assert.Contains("study that gives", result);
        }

        [Fact]
        public void Sanitize_PreservesCodeBlocks()
        {
            string input = "```csharp\n" +
                           "public static void Main()\n" +
                           "{\n" +
                           "    Console.WriteLine(\"hi\");\n" +
                           "}\n" +
                           "```";

            string result = TextSanitizer.Sanitize(input);

            // The code must survive verbatim.
            Assert.Contains("public static void Main()", result);
            Assert.Contains("Console.WriteLine", result);
        }

        [Fact]
        public void Sanitize_KeepsBulletListItemsSeparate()
        {
            string input = "- first item of the list\n" +
                           "- second item of the list";

            string result = TextSanitizer.Sanitize(input);

            Assert.Contains("\n", result);
            Assert.Contains("- first item of the list", result);
        }

        [Fact]
        public void Sanitize_HandlesEmptyInput()
        {
            Assert.Equal(string.Empty, TextSanitizer.Sanitize(null));
            Assert.Equal(string.Empty, TextSanitizer.Sanitize(""));
            Assert.Equal(string.Empty, TextSanitizer.Sanitize("   \n  "));
        }

        [Fact]
        public void Sanitize_CollapsesMultipleBlankLines()
        {
            string input = "First paragraph.\n\n\n\nSecond paragraph.";

            string result = TextSanitizer.Sanitize(input);

            Assert.DoesNotContain("\n\n\n", result);
        }

        [Fact]
        public void Sanitize_JoinsCjkLinesWithoutSpace()
        {
            string input = "人工智能正在改变\n" +
                           "我们与世界交互的方式。";

            string result = TextSanitizer.Sanitize(input);

            // CJK does not use spaces between words.
            Assert.DoesNotContain(" ", result);
            Assert.Contains("人工智能正在改变我们与世界交互的方式。", result);
        }

        [Fact]
        public void Sanitize_TrimsTrailingWhitespace()
        {
            string result = TextSanitizer.Sanitize("Hello world.   ");

            Assert.Equal("Hello world.", result);
        }
    }
}
