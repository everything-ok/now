using Xunit;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Regression tests for the "code must not be translated" rule.
    ///
    /// The original heuristic matched bare keywords ("return", "static",
    /// "public") anywhere in a line, which dropped ordinary English
    /// sentences such as "I will return to the office tomorrow.".
    /// </summary>
    public class CodeDetectorTests
    {
        [Theory]
        // Ordinary sentences that MUST be translated.
        [InlineData("I will return to the office tomorrow morning.")]
        [InlineData("He gave me a public lecture yesterday.")]
        [InlineData("Please let me know if you need anything else.")]
        [InlineData("The static analysis report is attached.")]
        [InlineData("She said the class would start at nine.")]
        [InlineData("This is a private and confidential document.")]
        [InlineData("I usually import my coffee from Colombia.")]
        [InlineData("The package will arrive on Monday.")]
        [InlineData("Google Drive is syncing my files.")]
        [InlineData("I use Visual Studio Code for programming.")]
        [InlineData("Please export the report as a PDF file.")]
        [InlineData("She wants to learn Python and JavaScript.")]
        public void NaturalLanguage_IsNotCode(string line)
        {
            Assert.False(CodeDetector.IsCode(line));
        }

        [Theory]
        // CJK sentences are written without spaces. They must never be
        // mistaken for a long identifier, no matter how long they are.
        [InlineData("人工智能正在改变我们与世界互动的方式。")]
        [InlineData("这是一个普通的中文句子")]
        [InlineData("你好世界")]
        [InlineData("機械学習は、人工知能の分野です。")]
        [InlineData("한국어는 띄어쓰기가 필요하지 않습니다")]
        public void CjkText_IsNotCode(string line)
        {
            Assert.False(CodeDetector.IsCode(line));
        }

        [Theory]
        // Real source code that MUST NOT be translated.
        [InlineData("public static void Main(string[] args) { Console.WriteLine(1); }")]
        [InlineData("const x = 42;")]
        [InlineData("function add(a, b) { return a + b; }")]
        [InlineData("if (x > 0) { y = z; }")]
        [InlineData("for (int i = 0; i < 10; i++) { sum += i; }")]
        [InlineData("import os")]
        [InlineData("class Foo extends Bar { }")]
        [InlineData("let myVariable = someOtherValue;")]
        [InlineData("def main():")]
        [InlineData("System.out.println(\"hello\");")]
        [InlineData("const result = await fetch(url);")]
        [InlineData("self.assertEqual(actual, expected)")]
        [InlineData("printf(\"%d\\n\", value);")]
        [InlineData("#include <stdio.h>")]
        [InlineData("namespace Foo.Bar { }")]
        [InlineData("x = obj.method(arg)")]
        [InlineData("arr.map(item => item * 2)")]
        [InlineData("value := computeSomething(input)")]
        [InlineData("C:\\Users\\test\\file.txt")]
        [InlineData("https://example.com/some/path")]
        public void SourceCode_IsCode(string line)
        {
            Assert.True(CodeDetector.IsCode(line));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("a")]
        public void EmptyOrTrivial_IsNotCode(string? line)
        {
            Assert.False(CodeDetector.IsCode(line));
        }

        [Fact]
        public void VersionLikeNumber_IsNotCode()
        {
            // "3.14" must not be flagged as code.
            Assert.False(CodeDetector.IsCode("3.14"));
        }

        [Fact]
        public void CodeWithUnicodeText_IsStillCode()
        {
            Assert.True(CodeDetector.IsCode("var 变量 = \"值\";"));
        }
    }
}
