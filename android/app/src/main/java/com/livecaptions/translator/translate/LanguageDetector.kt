package com.livecaptions.translator.translate

/**
 * Lightweight, offline language identification.
 *
 * CopyTranslator uses this for its "smart translation" feature: when you
 * copy Chinese while your target language is English, it translates back
 * to Chinese instead of into English.
 *
 * RTranslator replaced MLKit with FastText + Lingua to stay 100% open
 * source; we use script detection plus a small stop-word table instead,
 * which needs no model download and is accurate enough for the
 * "is this my source or my target language?" decision.
 */
object LanguageDetector {

    enum class Language {
        Unknown, Chinese, Japanese, Korean, Russian, Arabic, Hebrew, Greek,
        Thai, Devanagari, English, French, German, Spanish, Portuguese,
        Italian, Dutch, Polish, Turkish, Vietnamese, Indonesian
    }

    private val ENGLISH = setOf(
        "the", "and", "is", "are", "was", "were", "be", "been", "being",
        "have", "has", "had", "do", "does", "did", "will", "would",
        "can", "could", "should", "may", "might", "must", "this", "that",
        "these", "those", "there", "their", "they", "you", "your", "we",
        "our", "not", "with", "for", "from", "about", "into", "than",
        "then", "them", "his", "her", "she", "him", "who", "what",
        "when", "where", "which", "how", "all", "some", "any", "each"
    )

    private val FRENCH = setOf(
        "le", "la", "les", "un", "une", "des", "et", "est", "sont",
        "avec", "pour", "dans", "que", "qui", "pas", "plus", "sur",
        "nous", "vous", "ils", "elle", "au", "aux", "ce", "cette",
        "mais", "par", "comme", "tout", "bien", "être", "faire"
    )

    private val GERMAN = setOf(
        "der", "die", "das", "und", "ist", "sind", "ein", "eine",
        "nicht", "mit", "für", "von", "auf", "den", "dem", "des",
        "sich", "auch", "wir", "ich", "sie", "aber", "wenn", "oder",
        "nach", "bei", "aus", "über", "mehr", "werden", "kann"
    )

    private val SPANISH = setOf(
        "el", "la", "los", "las", "un", "una", "y", "es", "son",
        "con", "para", "por", "que", "como", "más", "pero", "sus",
        "este", "esta", "esto", "todo", "muy", "hay", "ser", "hacer",
        "del", "nos", "les"
    )

    private val PORTUGUESE = setOf(
        "o", "a", "os", "as", "um", "uma", "e", "é", "são", "com",
        "para", "por", "que", "não", "mais", "como", "mas", "seu",
        "esta", "este", "isso", "todo", "muito", "há", "ser", "fazer",
        "eles", "ela"
    )

    private val ITALIAN = setOf(
        "il", "lo", "la", "gli", "le", "un", "uno", "una", "e", "è",
        "sono", "con", "per", "che", "non", "più", "come", "ma",
        "questo", "questa", "tutto", "molto", "fare", "della", "dei",
        "nel", "alla"
    )

    private val DUTCH = setOf(
        "de", "het", "een", "en", "is", "zijn", "niet", "met", "voor",
        "van", "op", "in", "te", "dat", "die", "aan", "ook", "als",
        "maar", "dan", "worden", "wordt", "heeft", "hebben", "naar"
    )

    private val POLISH = setOf(
        "i", "w", "nie", "na", "jest", "że", "do", "to", "się", "z",
        "jak", "ale", "po", "za", "od", "przez", "dla", "o", "co",
        "oraz", "tak", "być", "który", "która", "które"
    )

    private val TURKISH = setOf(
        "bir", "ve", "bu", "için", "ile", "de", "da", "ne", "çok",
        "olarak", "daha", "olan", "gibi", "ama", "her", "veya",
        "ben", "sen", "o", "biz", "siz", "onlar", "var", "yok"
    )

    private val VIETNAMESE = setOf(
        "và", "của", "là", "có", "không", "được", "trong", "người",
        "những", "cho", "với", "các", "này", "đã", "khi", "để",
        "tôi", "bạn", "chúng", "nói", "đi", "về"
    )

    private val INDONESIAN = setOf(
        "yang", "dan", "di", "ini", "dengan", "untuk", "tidak", "dari",
        "dalam", "akan", "pada", "itu", "adalah", "atau", "juga",
        "saya", "kamu", "kami", "mereka", "bisa", "telah"
    )

    private val WORD = Regex("[A-Za-zÀ-ÿА-Яа-яЀ-ӿ]+")

    /** Detects the dominant language of the given text. */
    fun detect(text: String?): Language {
        if (text.isNullOrBlank()) return Language.Unknown

        val trimmed = text.trim()
        if (trimmed.isEmpty()) return Language.Unknown

        // 1. Script-based detection first: it is unambiguous.
        var han = 0; var kana = 0; var hangul = 0; var cyrillic = 0
        var arabic = 0; var hebrew = 0; var greek = 0; var thai = 0
        var devanagari = 0

        for (c in trimmed) {
            when (c.code) {
                in 0x4E00..0x9FFF -> han++
                in 0x3040..0x30FF -> kana++
                in 0xAC00..0xD7AF -> hangul++
                in 0x0400..0x04FF -> cyrillic++
                in 0x0600..0x06FF -> arabic++
                in 0x0590..0x05FF -> hebrew++
                in 0x0370..0x03FF -> greek++
                in 0x0E00..0x0E7F -> thai++
                in 0x0900..0x097F -> devanagari++
            }
        }

        val total = trimmed.length
        // Kana is decisive even when mixed with kanji.
        if (kana > 0 && kana * 4 >= total) return Language.Japanese
        if (hangul > 0 && hangul * 2 >= total) return Language.Korean
        if (han > 0 && han * 2 >= total) return Language.Chinese
        if (cyrillic > 0 && cyrillic * 3 >= total) return Language.Russian
        if (arabic > 0 && arabic * 3 >= total) return Language.Arabic
        if (hebrew > 0 && hebrew * 3 >= total) return Language.Hebrew
        if (greek > 0 && greek * 3 >= total) return Language.Greek
        if (thai > 0 && thai * 3 >= total) return Language.Thai
        if (devanagari > 0 && devanagari * 3 >= total) return Language.Devanagari

        // 2. Latin-script languages: stop-word voting.
        val words = WORD.findAll(trimmed).map { it.value.lowercase() }.toList()
        if (words.isEmpty()) return Language.Unknown

        val scores = listOf(
            Language.English to words.count { it in ENGLISH },
            Language.French to words.count { it in FRENCH },
            Language.German to words.count { it in GERMAN },
            Language.Spanish to words.count { it in SPANISH },
            Language.Portuguese to words.count { it in PORTUGUESE },
            Language.Italian to words.count { it in ITALIAN },
            Language.Dutch to words.count { it in DUTCH },
            Language.Polish to words.count { it in POLISH },
            Language.Turkish to words.count { it in TURKISH },
            Language.Vietnamese to words.count { it in VIETNAMESE },
            Language.Indonesian to words.count { it in INDONESIAN }
        )

        val best = scores.maxByOrNull { it.second }!!
        // A single stop word in a long text is not enough evidence.
        if (best.second == 0) return Language.English
        if (best.second == 1 && words.size > 12) return Language.English

        return best.first
    }

    /** Maps a detected language onto a BCP-47 tag. */
    fun toTag(language: Language): String = when (language) {
        Language.Chinese -> "zh-CN"
        Language.Japanese -> "ja"
        Language.Korean -> "ko"
        Language.Russian -> "ru"
        Language.Arabic -> "ar"
        Language.Hebrew -> "he"
        Language.Greek -> "el"
        Language.Thai -> "th"
        Language.Devanagari -> "hi"
        Language.English -> "en"
        Language.French -> "fr"
        Language.German -> "de"
        Language.Spanish -> "es"
        Language.Portuguese -> "pt"
        Language.Italian -> "it"
        Language.Dutch -> "nl"
        Language.Polish -> "pl"
        Language.Turkish -> "tr"
        Language.Vietnamese -> "vi"
        Language.Indonesian -> "id"
        else -> "en"
    }

    /** True when both tags denote the same language (zh-CN vs zh-TW count as same). */
    fun isSameLanguage(tagA: String?, tagB: String?): Boolean {
        if (tagA.isNullOrEmpty() || tagB.isNullOrEmpty()) return false
        return tagA.substringBefore('-').lowercase() == tagB.substringBefore('-').lowercase()
    }
}
