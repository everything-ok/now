using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.apis;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.models
{
    /// <summary>
    /// The single entry point for translating a piece of text.
    ///
    /// Every capture path - speech, window capture, clipboard, selection,
    /// the local HTTP API - funnels through here, so that the optional
    /// pre-processing (text sanitation, smart language swapping) is applied
    /// consistently everywhere.
    /// </summary>
    public static class TranslationService
    {
        /// <summary>
        /// Runs the full pre-processing chain and then the translation.
        /// </summary>
        /// <param name="text">Raw input text.</param>
        /// <param name="token">Cancellation token.</param>
        public static async Task<string> Translate(string text, CancellationToken token = default)
        {
            return await Translate(text, null, token);
        }

        /// <summary>
        /// Runs the full pre-processing chain and then the translation.
        /// </summary>
        /// <param name="text">Raw input text.</param>
        /// <param name="context">
        /// Optional previous sentences. They are sent as a prefix so that
        /// the engine can use them for context, but only the translation of
        /// <paramref name="text"/> is returned.
        /// </param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="skipCodeCheck">
        /// Set when the caller has already filtered out the code lines
        /// itself. The code detector is a per-line heuristic, so running it
        /// on a whole block would let a single code-like line discard the
        /// entire block.
        /// </param>
        public static async Task<string> Translate(
            string text, string? context, CancellationToken token = default,
            bool skipCodeCheck = false)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string prepared = Prepare(text, skipCodeCheck);
            if (string.IsNullOrEmpty(prepared))
                return string.Empty;

            // Carry the resolved target language through the call chain so
            // that every engine picks it up, without mutating the shared
            // setting object.
            string targetLanguage = ResolveTargetLanguage(prepared);
            Setting.TargetLanguageOverride.Value = targetLanguage;

            try
            {
                string request = string.IsNullOrWhiteSpace(context)
                    ? prepared
                    : $"{context}\n🔤 {prepared} 🔤";

                string translated = await TranslateAPI.TranslateFunction(request, token);
                string result = string.IsNullOrWhiteSpace(context)
                    ? translated.Replace("🔤", "").Trim()
                    : ExtractTargetSentence(translated, prepared);

                App.CaptureTrace("translated [" + targetLanguage + "]: " + result);
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
            finally
            {
                Setting.TargetLanguageOverride.Value = null;
            }
        }

        /// <summary>
        /// Extracts the translation of the current sentence from a raw API
        /// answer that was prefixed with the previous context.
        /// </summary>
        internal static string ExtractTargetSentence(string raw, string original) =>
            SentenceExtractor.Extract(raw, original);

        /// <summary>
        /// Applies the optional pre-processing steps that the user enabled.
        /// </summary>
        public static string Prepare(string text, bool skipCodeCheck = false)
        {
            Setting? setting = Translator.Setting;
            if (setting == null)
                return text;

            string result = text;

            // 1. Remove layout artefacts (wrapped lines, stray whitespace).
            if (setting.TextSanitizeEnabled)
                result = TextSanitizer.Sanitize(result);

            // 2. Skip source code: it is never worth translating.
            if (!skipCodeCheck && CodeDetector.IsCode(result))
                return string.Empty;

            return result;
        }

        /// <summary>
        /// Determines the language the text should be translated into.
        ///
        /// With "smart translation" enabled, text that is already in the
        /// target language is translated back into the source language,
        /// which is what CopyTranslator does.
        /// </summary>
        public static string ResolveTargetLanguage(string text)
        {
            Setting? setting = Translator.Setting;
            string target = setting?.TargetLanguage ?? "zh-CN";

            if (setting == null || !setting.SmartTranslateEnabled)
                return target;

            var detected = LanguageDetector.Detect(text);
            if (detected == LanguageDetector.Language.Unknown)
                return target;

            string detectedTag = LanguageDetector.ToTag(detected);

            // If the text is already in the target language, translate it
            // back to the source language instead of into the same language.
            if (LanguageDetector.IsSameLanguage(detectedTag, target))
            {
                string source = setting.SourceLanguage;
                if (!string.IsNullOrEmpty(source)
                    && !LanguageDetector.IsSameLanguage(source, target))
                {
                    return source;
                }
            }

            return target;
        }

        /// <summary>
        /// Translates the same text with several engines in parallel and
        /// returns all results. This mirrors the "multi-interface parallel
        /// translation" of pot, letting the user compare engine quality.
        /// </summary>
        public static async Task<List<(string Engine, string Result)>> TranslateParallel(
            string text, IEnumerable<string> engines, CancellationToken token = default)
        {
            string prepared = Prepare(text);
            if (string.IsNullOrEmpty(prepared))
                return new List<(string, string)>();

            var engineList = engines.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct().ToList();
            if (engineList.Count == 0)
                return new List<(string, string)>();

            var tasks = engineList.Select(async engine =>
            {
                try
                {
                    string result = await TranslateWithEngine(engine, prepared, token);
                    return (engine, result);
                }
                catch (OperationCanceledException)
                {
                    return (engine, "[CANCELLED]");
                }
                catch (Exception ex)
                {
                    return (engine, $"[ERROR] {ex.Message}");
                }
            });

            var results = await Task.WhenAll(tasks);
            return results.ToList();
        }

        /// <summary>
        /// Translates with a specific engine, without touching the global
        /// selected engine.
        /// </summary>
        public static async Task<string> TranslateWithEngine(
            string engine, string text, CancellationToken token = default)
        {
            Setting? setting = Translator.Setting;
            if (setting == null)
                return "[ERROR] Settings not loaded.";

            if (!setting.Configs.ContainsKey(engine))
                return $"[ERROR] Unknown engine: {engine}";

            // The engine is passed through an override instead of being
            // written into the shared setting: the parallel translation
            // runs several engines at the same time, and they would
            // otherwise overwrite each other's choice.
            Setting.ApiNameOverride.Value = engine;
            try
            {
                string result = await TranslateAPI.TranslateFunction(text, token);
                return result.Replace("🔤", "").Trim();
            }
            finally
            {
                Setting.ApiNameOverride.Value = null;
            }
        }
    }
}
