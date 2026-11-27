using System.Text.RegularExpressions;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Lightweight, offline language identification.
    ///
    /// CopyTranslator uses this for its "smart translation" feature: when
    /// you copy Chinese while your target language is English, it
    /// translates back to Chinese instead of into English.
    ///
    /// RTranslator replaced MLKit with FastText + Lingua to stay 100%
    /// open source; we use script detection plus a small stop-word table
    /// instead, which needs no model download and is accurate enough for
    /// the "is this my source or my target language?" decision.
    /// </summary>
    public static class LanguageDetector
    {
        public enum Language
        {
            Unknown,
            Chinese,
            Japanese,
            Korean,
            Russian,
            Arabic,
            Hebrew,
            Greek,
            Thai,
            Devanagari,
            English,
            French,
            German,
            Spanish,
            Portuguese,
            Italian,
            Dutch,
            Polish,
            Turkish,
            Vietnamese,
            Indonesian,
        }

        // Function words that are strong evidence for a Latin-script
        // language. Kept small and unambiguous.
        private static readonly string[] EnglishWords =
        [
            "the", "and", "is", "are", "was", "were", "be", "been", "being",
            "have", "has", "had", "do", "does", "did", "will", "would",
            "can", "could", "should", "may", "might", "must", "this", "that",
            "these", "those", "there", "their", "they", "you", "your", "we",
            "our", "not", "with", "for", "from", "about", "into", "than",
            "then", "them", "his", "her", "she", "him", "who", "what",
            "when", "where", "which", "how", "all", "some", "any", "each",
        ];

        private static readonly string[] FrenchWords =
        [
            "le", "la", "les", "un", "une", "des", "et", "est", "sont",
            "avec", "pour", "dans", "que", "qui", "pas", "plus", "sur",
            "nous", "vous", "ils", "elle", "au", "aux", "ce", "cette",
            "mais", "par", "comme", "tout", "bien", "être", "faire",
        ];

        private static readonly string[] GermanWords =
        [
            "der", "die", "das", "und", "ist", "sind", "ein", "eine",
            "nicht", "mit", "für", "von", "auf", "den", "dem", "des",
            "sich", "auch", "wir", "ich", "sie", "aber", "wenn", "oder",
            "nach", "bei", "aus", "über", "mehr", "werden", "kann",
        ];

        private static readonly string[] SpanishWords =
        [
            "el", "la", "los", "las", "un", "una", "y", "es", "son",
            "con", "para", "por", "que", "como", "más", "pero", "sus",
            "este", "esta", "esto", "todo", "muy", "hay", "ser", "hacer",
            "del", "los", "nos", "les",
        ];

        private static readonly string[] PortugueseWords =
        [
            "o", "a", "os", "as", "um", "uma", "e", "é", "são", "com",
            "para", "por", "que", "não", "mais", "como", "mas", "seu",
            "esta", "este", "isso", "todo", "muito", "há", "ser", "fazer",
            "del", "eles", "ela",
        ];

        private static readonly string[] ItalianWords =
        [
            "il", "lo", "la", "gli", "le", "un", "uno", "una", "e", "è",
            "sono", "con", "per", "che", "non", "più", "come", "ma",
            "questo", "questa", "sono", "tutto", "molto", "c'è", "fare",
            "della", "dei", "nel", "alla",
        ];

        private static readonly string[] DutchWords =
        [
            "de", "het", "een", "en", "is", "zijn", "niet", "met", "voor",
            "van", "op", "in", "te", "dat", "die", "aan", "ook", "als",
            "maar", "dan", "worden", "wordt", "heeft", "hebben", "naar",
        ];

        private static readonly string[] PolishWords =
        [
            "i", "w", "nie", "na", "jest", "że", "do", "to", "się", "z",
            "jak", "ale", "po", "za", "od", "przez", "dla", "o", "co",
            "oraz", "tak", "być", "który", "która", "które",
        ];

        private static readonly string[] TurkishWords =
        [
            "bir", "ve", "bu", "için", "ile", "de", "da", "ne", "çok",
            "olarak", "daha", "olan", "gibi", "ama", "her", "veya",
            "ben", "sen", "o", "biz", "siz", "onlar", "var", "yok",
        ];

        private static readonly string[] VietnameseWords =
        [
            "và", "của", "là", "có", "không", "được", "trong", "người",
            "những", "cho", "với", "các", "này", "đã", "khi", "để",
            "tôi", "bạn", "chúng", "nói", "đi", "về",
        ];

        private static readonly string[] IndonesianWords =
        [
            "yang", "dan", "di", "ini", "dengan", "untuk", "tidak", "dari",
            "dalam", "akan", "pada", "itu", "adalah", "atau", "juga",
            "saya", "kamu", "kami", "mereka", "bisa", "telah",
        ];

        private static readonly Regex WordRegex =
            new(@"[A-Za-zÀ-ÿА-Яа-яЀ-ӿ]+", RegexOptions.Compiled);

        /// <summary>
        /// Detects the dominant language of the given text.
        /// </summary>
        public static Language Detect(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return Language.Unknown;

            string trimmed = text.Trim();
            if (trimmed.Length == 0)
                return Language.Unknown;

            // 1. Script-based detection first: it is unambiguous.
            int han = 0, kana = 0, hangul = 0, cyrillic = 0, arabic = 0;
            int hebrew = 0, greek = 0, thai = 0, devanagari = 0;

            foreach (char c in trimmed)
            {
                if (c >= '\u4E00' && c <= '\u9FFF') han++;
                else if (c >= '\u3040' && c <= '\u30FF') kana++;
                else if (c >= '\uAC00' && c <= '\uD7AF') hangul++;
                else if (c >= '\u0400' && c <= '\u04FF') cyrillic++;
                else if (c >= '\u0600' && c <= '\u06FF') arabic++;
                else if (c >= '\u0590' && c <= '\u05FF') hebrew++;
                else if (c >= '\u0370' && c <= '\u03FF') greek++;
                else if (c >= '\u0E00' && c <= '\u0E7F') thai++;
                else if (c >= '\u0900' && c <= '\u097F') devanagari++;
            }

            int total = trimmed.Length;
            // Japanese kana is decisive even when mixed with kanji.
            if (kana > 0 && kana * 4 >= total)
                return Language.Japanese;
            if (hangul > 0 && hangul * 2 >= total)
                return Language.Korean;
            if (han > 0 && han * 2 >= total)
                return Language.Chinese;
            if (cyrillic > 0 && cyrillic * 3 >= total)
                return Language.Russian;
            if (arabic > 0 && arabic * 3 >= total)
                return Language.Arabic;
            if (hebrew > 0 && hebrew * 3 >= total)
                return Language.Hebrew;
            if (greek > 0 && greek * 3 >= total)
                return Language.Greek;
            if (thai > 0 && thai * 3 >= total)
                return Language.Thai;
            if (devanagari > 0 && devanagari * 3 >= total)
                return Language.Devanagari;

            // 2. Latin-script languages: stop-word voting.
            var words = WordRegex.Matches(trimmed);
            if (words.Count == 0)
                return Language.Unknown;

            int en = 0, fr = 0, de = 0, es = 0, pt = 0, it = 0;
            int nl = 0, pl = 0, tr = 0, vi = 0, id = 0;

            foreach (Match m in words)
            {
                string w = m.Value.ToLowerInvariant();
                if (EnglishWords.Contains(w)) en++;
                if (FrenchWords.Contains(w)) fr++;
                if (GermanWords.Contains(w)) de++;
                if (SpanishWords.Contains(w)) es++;
                if (PortugueseWords.Contains(w)) pt++;
                if (ItalianWords.Contains(w)) it++;
                if (DutchWords.Contains(w)) nl++;
                if (PolishWords.Contains(w)) pl++;
                if (TurkishWords.Contains(w)) tr++;
                if (VietnameseWords.Contains(w)) vi++;
                if (IndonesianWords.Contains(w)) id++;
            }

            (int score, Language lang) = (en, Language.English);
            void Consider(int s, Language l)
            {
                if (s > score) { score = s; lang = l; }
            }
            Consider(fr, Language.French);
            Consider(de, Language.German);
            Consider(es, Language.Spanish);
            Consider(pt, Language.Portuguese);
            Consider(it, Language.Italian);
            Consider(nl, Language.Dutch);
            Consider(pl, Language.Polish);
            Consider(tr, Language.Turkish);
            Consider(vi, Language.Vietnamese);
            Consider(id, Language.Indonesian);

            // A single stop word in a long text is not enough evidence.
            if (score == 0)
                return Language.English;   // Latin script, assume English
            if (score == 1 && words.Count > 12)
                return Language.English;

            return lang;
        }

        /// <summary>
        /// Maps a detected language onto a BCP-47 tag.
        /// </summary>
        public static string ToTag(Language language) => language switch
        {
            Language.Chinese => "zh-CN",
            Language.Japanese => "ja",
            Language.Korean => "ko",
            Language.Russian => "ru",
            Language.Arabic => "ar",
            Language.Hebrew => "he",
            Language.Greek => "el",
            Language.Thai => "th",
            Language.Devanagari => "hi",
            Language.English => "en",
            Language.French => "fr",
            Language.German => "de",
            Language.Spanish => "es",
            Language.Portuguese => "pt",
            Language.Italian => "it",
            Language.Dutch => "nl",
            Language.Polish => "pl",
            Language.Turkish => "tr",
            Language.Vietnamese => "vi",
            Language.Indonesian => "id",
            _ => "en",
        };

        /// <summary>
        /// True when the two tags denote the same language family for the
        /// purposes of "smart translation" (zh-CN and zh-TW count as the
        /// same language).
        /// </summary>
        public static bool IsSameLanguage(string? tagA, string? tagB)
        {
            if (string.IsNullOrEmpty(tagA) || string.IsNullOrEmpty(tagB))
                return false;
            string a = tagA.Split('-')[0].ToLowerInvariant();
            string b = tagB.Split('-')[0].ToLowerInvariant();
            return a == b;
        }
    }
}
