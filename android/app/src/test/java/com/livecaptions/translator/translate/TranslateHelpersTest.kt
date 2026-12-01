package com.livecaptions.translator.translate

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * Tests of the offline helpers of the Android app.
 *
 * The helpers are pure functions, so they can be tested without an
 * emulator: the tests run on the JVM.
 */
class TranslateHelpersTest {

    // ---------------------------------------------------------------
    // CodeFilter
    // ---------------------------------------------------------------

    @Test
    fun `an ordinary english sentence is not code`() {
        assertFalse(CodeFilter.isCode("I will return to the office tomorrow."))
        assertFalse(CodeFilter.isCode("The meeting has been moved to the next Monday."))
        assertFalse(CodeFilter.isCode("Please send me the file when you have a moment."))
    }

    @Test
    fun `a chinese sentence is not code`() {
        // Chinese is written without spaces, so the heuristics must not
        // treat it as a single long identifier.
        assertFalse(CodeFilter.isCode("我明天会回到办公室，请把文件发给我。"))
        assertFalse(CodeFilter.isCode("今天的会议改到下周一了。"))
    }

    @Test
    fun `real source code is detected`() {
        assertTrue(CodeFilter.isCode("public static void Main(string[] args)"))
        assertTrue(CodeFilter.isCode("x = compute(a, b)"))
        assertTrue(CodeFilter.isCode("obj.method(arg)"))
        assertTrue(CodeFilter.isCode("import os"))
        assertTrue(CodeFilter.isCode("const value = 42;"))
        assertTrue(CodeFilter.isCode("value := compute(x)"))
    }

    @Test
    fun `the code filter matches the windows implementation`() {
        // The Windows CodeDetector has a broader set of rules; the
        // Android filter has to behave the same way, otherwise the two
        // platforms translate different text.
        assertTrue(CodeFilter.isCode("function add(a, b) { return a + b; }"))
        assertTrue(CodeFilter.isCode("if (x > 0) { y = z; }"))
        assertTrue(CodeFilter.isCode("for (int i = 0; i < 10; i++) { sum += i; }"))
        assertTrue(CodeFilter.isCode("class Foo extends Bar { }"))
        assertTrue(CodeFilter.isCode("let myVariable = someOtherValue;"))
        assertTrue(CodeFilter.isCode("def main():"))
        assertTrue(CodeFilter.isCode("System.out.println(\"hello\");"))
        assertTrue(CodeFilter.isCode("const result = await fetch(url);"))
        assertTrue(CodeFilter.isCode("self.assertEqual(actual, expected)"))
        assertTrue(CodeFilter.isCode("printf(\"%d\\n\", value);"))
        assertTrue(CodeFilter.isCode("namespace Foo.Bar { }"))
        assertTrue(CodeFilter.isCode("arr.map(item => item * 2)"))
        assertTrue(CodeFilter.isCode("C:\\Users\\test\\file.txt"))
        assertTrue(CodeFilter.isCode("https://example.com/some/path"))
    }

    @Test
    fun `prose is not turned into code by the structural rules`() {
        assertFalse(CodeFilter.isCode("I will return to the office tomorrow morning."))
        assertFalse(CodeFilter.isCode("He gave me a public lecture yesterday."))
        assertFalse(CodeFilter.isCode("The static analysis report is attached."))
        assertFalse(CodeFilter.isCode("She said the class would start at nine."))
        assertFalse(CodeFilter.isCode("This is a private and confidential document."))
        assertFalse(CodeFilter.isCode("I usually import my coffee from Colombia."))
        assertFalse(CodeFilter.isCode("The package will arrive on Monday."))
        assertFalse(CodeFilter.isCode("Google Drive is syncing my files."))
        assertFalse(CodeFilter.isCode("Please export the report as a PDF file."))
        assertFalse(CodeFilter.isCode("3.14"))
    }

    @Test
    fun `empty and short input is not code`() {
        assertFalse(CodeFilter.isCode(null))
        assertFalse(CodeFilter.isCode(""))
        assertFalse(CodeFilter.isCode("   "))
        assertFalse(CodeFilter.isCode("a"))
    }

    // ---------------------------------------------------------------
    // LanguageDetector
    // ---------------------------------------------------------------

    @Test
    fun `script based detection works`() {
        assertEquals(LanguageDetector.Language.Chinese, LanguageDetector.detect("你好世界"))
        assertEquals(LanguageDetector.Language.Japanese, LanguageDetector.detect("こんにちは世界"))
        assertEquals(LanguageDetector.Language.Korean, LanguageDetector.detect("안녕하세요"))
        assertEquals(LanguageDetector.Language.Russian, LanguageDetector.detect("Привет мир"))
    }

    @Test
    fun `empty input is unknown`() {
        assertEquals(LanguageDetector.Language.Unknown, LanguageDetector.detect(null))
        assertEquals(LanguageDetector.Language.Unknown, LanguageDetector.detect(""))
        assertEquals(LanguageDetector.Language.Unknown, LanguageDetector.detect("   "))
    }

    @Test
    fun `the tags are compared by language family`() {
        assertTrue(LanguageDetector.isSameLanguage("zh-CN", "zh-TW"))
        assertTrue(LanguageDetector.isSameLanguage("en-US", "en-GB"))
        assertFalse(LanguageDetector.isSameLanguage("zh-CN", "en-US"))
        assertFalse(LanguageDetector.isSameLanguage(null, "en"))
        assertFalse(LanguageDetector.isSameLanguage("", "en"))
    }

    // ---------------------------------------------------------------
    // TextSanitizer
    // ---------------------------------------------------------------

    @Test
    fun `wrapped lines are joined`() {
        val wrapped = """
            The quick brown fox jumps over the
            lazy dog and keeps running until it
            reaches the end of the field.
        """.trimIndent()

        val result = TextSanitizer.sanitize(wrapped)

        // The line breaks inside the sentence must be gone.
        assertFalse(result.contains("\n"))
        assertTrue(result.contains("lazy dog"))
    }

    @Test
    fun `a complete sentence starts a new paragraph`() {
        val text = "First sentence ends here.\nSecond sentence starts here."

        val result = TextSanitizer.sanitize(text)

        assertTrue(result.contains("\n"))
    }

    @Test
    fun `empty input returns an empty string`() {
        assertEquals("", TextSanitizer.sanitize(null))
        assertEquals("", TextSanitizer.sanitize(""))
        assertEquals("", TextSanitizer.sanitize("   \n  \n "))
    }

    @Test
    fun `a fenced code block is kept verbatim`() {
        val text = """
            Here is the code:

            ```
            def main():
                print("hello")
            ```

            That is all.
        """.trimIndent()

        val result = TextSanitizer.sanitize(text)

        assertTrue(result.contains("def main():"))
        assertTrue(result.contains("print(\"hello\")"))
    }

    // ---------------------------------------------------------------
    // Cross-platform parity
    //
    // The Windows TextSanitizer has its own test suite; these cases
    // mirror it so that a change on one platform cannot silently
    // change the behaviour on the other.
    // ---------------------------------------------------------------

    @Test
    fun `hard wrapped pdf lines are joined`() {
        val input = "This is the first part of a sentence that was\n" +
            "wrapped by the PDF layout and continues here."

        val result = TextSanitizer.sanitize(input)

        assertFalse(result.contains("\n"))
        assertTrue(result.contains("wrapped by the PDF layout"))
    }

    @Test
    fun `a lower case continuation is joined`() {
        val input = "Machine learning is a field of study\n" +
            "that gives computers the ability to learn."

        val result = TextSanitizer.sanitize(input)

        assertFalse(result.contains("\n"))
        assertTrue(result.contains("study that gives"))
    }

    @Test
    fun `bullet list items stay separate`() {
        val input = "- first item of the list\n- second item of the list"

        val result = TextSanitizer.sanitize(input)

        assertTrue(result.contains("\n"))
        assertTrue(result.contains("- first item of the list"))
    }

    @Test
    fun `multiple blank lines are collapsed`() {
        val result = TextSanitizer.sanitize("First paragraph.\n\n\n\nSecond paragraph.")

        assertFalse(result.contains("\n\n\n"))
    }

    @Test
    fun `cjk lines are joined without a space`() {
        val input = "人工智能正在改变\n我们与世界交互的方式。"

        val result = TextSanitizer.sanitize(input)

        assertFalse(result.contains(" "))
        assertTrue(result.contains("人工智能正在改变我们与世界交互的方式。"))
    }

    @Test
    fun `trailing whitespace is trimmed`() {
        assertEquals("Hello world.", TextSanitizer.sanitize("Hello world.   "))
    }
}
