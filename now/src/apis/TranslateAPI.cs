using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.apis
{
    public static class TranslateAPI
    {
        /*
         * The key of this field is used as the content for `translateAPIBox` in the `SettingPage`.
         * If you'd like to add a new API, please insert the key-value pair here.
         */
        public static readonly Dictionary<string, Func<string, CancellationToken, Task<string>>>
            TRANSLATE_FUNCTIONS = new()
        {
            { "Google", Google },
            { "Google2", Google2 },
            { "Ollama", Ollama },
            { "OpenAI", OpenAI },
            { "LMStudio", LMStudio },
            { "DeepL", DeepL },
            { "OpenRouter", OpenRouter },
            { "Youdao", Youdao },
            { "MTranServer", MTranServer },
            { "Baidu", Baidu },
            { "LibreTranslate", LibreTranslate },
        };
        public static readonly List<string> LLM_BASED_APIS = new()
        {
            "Ollama", "OpenAI", "OpenRouter", "LMStudio"
        };
        public static readonly List<string> NO_CONFIG_APIS = new()
        {
            "Google", "Google2"
        };

        public static Func<string, CancellationToken, Task<string>> TranslateFunction =>
            TRANSLATE_FUNCTIONS[Translator.Setting.ApiName];

        public static bool IsLLMBased => LLM_BASED_APIS.Contains(Translator.Setting.ApiName);

        public static string Prompt => Translator.Setting.Prompt;

        private static readonly HttpClient client = new HttpClient()
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        /// <summary>
        /// The index of the fallback request shape that is tried next when
        /// the server rejects the current one.
        ///
        /// It is guarded by a lock: several translations can run at the
        /// same time, and a shared unsynchronised counter would let one
        /// request change the fallback shape of another.
        /// </summary>
        private static int openai_fallback_index = 0;
        private static readonly object fallbackLock = new object();

        /// <summary>
        /// The message shown when a request exceeded the client timeout.
        /// </summary>
        private const string TIMEOUT_MESSAGE =
            "[ERROR] Translation Failed: The request was canceled due to timeout (> 8 seconds), " +
            "please use a faster API or check network connection.";

        /// <summary>
        /// Returns the configuration of an engine.
        /// </summary>
        /// <remarks>
        /// The settings are not loaded yet when the translation is called
        /// very early during the start-up. The engine then reports a
        /// readable error instead of throwing a NullReferenceException.
        /// </remarks>
        private static T? GetConfig<T>(string engine) where T : class
        {
            Setting? setting = Translator.Setting;
            if (setting == null)
                return null;

            return setting[engine] as T;
        }

        /// <summary>
        /// The error message for a missing configuration.
        /// </summary>
        private static string MissingConfigMessage(string engine) =>
            $"[ERROR] Translation Failed: The configuration of {engine} is missing.";

        /// <summary>
        /// Sends a request and returns the response body.
        ///
        /// Every header is set on the request itself, never on the shared
        /// <see cref="HttpClient"/>: the default headers are instance-wide
        /// state, so changing them while another translation is in flight
        /// would send that translation's API key to the wrong endpoint.
        /// </summary>
        /// <param name="method">The HTTP method.</param>
        /// <param name="url">The target URL.</param>
        /// <param name="content">The request body, or null for a GET.</param>
        /// <param name="configure">
        /// Callback that adds the engine specific headers (authentication).
        /// </param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>
        /// The response body, or a string starting with "[ERROR]" when the
        /// request failed.
        /// </returns>
        private static async Task<string> SendAsync(
            HttpMethod method,
            string url,
            HttpContent? content,
            Action<HttpRequestMessage>? configure,
            CancellationToken token)
        {
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(method, url);
                if (content != null)
                    request.Content = content;
                configure?.Invoke(request);

                response = await client.SendAsync(request, token);
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return TIMEOUT_MESSAGE;
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            using (response)
            {
                string body = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode)
                    return body;

                // The body often carries the reason for the failure, so it
                // is included - but it has to be shortened, otherwise a
                // HTML error page would flood the caption.
                string detail = Shorten(body, 200);
                return string.IsNullOrWhiteSpace(detail)
                    ? $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}"
                    : $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}: {detail}";
            }
        }

        /// <summary>
        /// Shortens a response body so that it can be shown in a caption.
        /// </summary>
        private static string Shorten(string text, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;
            string collapsed = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return collapsed.Length <= maxLength
                ? collapsed
                : collapsed[..maxLength] + "...";
        }

        /// <summary>
        /// Adds a bearer token to the request.
        /// </summary>
        private static void AddBearer(HttpRequestMessage request, string? apiKey)
        {
            if (!string.IsNullOrWhiteSpace(apiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        /// <summary>
        /// Builds the message list for an LLM engine.
        ///
        /// The optional context is inserted before the current sentence, so
        /// the engine sees the previous exchanges in order.
        /// </summary>
        private static List<BaseLLMConfig.Message> BuildLlmMessages(
            string text, string language, bool withContext)
        {
            var messages = new List<BaseLLMConfig.Message>
            {
                new BaseLLMConfig.Message { role = "system", content = string.Format(Prompt, language) },
                new BaseLLMConfig.Message { role = "user", content = $"🔤 {text} 🔤" }
            };

            if (!withContext)
                return messages;

            foreach (var entry in Translator.Caption.AwareContexts)
            {
                string translatedText = entry.TranslatedText;
                if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]"))
                    continue;
                translatedText = RegexPatterns.NoticePrefix().Replace(translatedText, "");

                messages.InsertRange(1, [
                    new BaseLLMConfig.Message { role = "user", content = $"🔤 {entry.SourceText} 🔤" },
                    new BaseLLMConfig.Message { role = "assistant", content = $"{translatedText}" }
                ]);
            }

            return messages;
        }

        /// <summary>
        /// Reads the assistant answer from an OpenAI-compatible response.
        /// </summary>
        private static string ReadChatCompletion(string body)
        {
            var responseObj = JsonSerializer.Deserialize<OpenAIConfig.Response>(body);
            string? content = responseObj?.choices?.FirstOrDefault()?.message?.content;
            if (string.IsNullOrWhiteSpace(content))
                return "[ERROR] Translation Failed: Unexpected response format";
            return RegexPatterns.ModelThinking().Replace(content, "");
        }

        public static async Task<string> OpenAI(string text, CancellationToken token = default)
        {
            var config = GetConfig<OpenAIConfig>("OpenAI");
            if (config == null)
                return MissingConfigMessage("OpenAI");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("OpenAI");

            string language = OpenAIConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;

            var messages = BuildLlmMessages(text, language, setting.ContextAware);

            string body;
            while (true)
            {
                int fallbackIndex;
                lock (fallbackLock)
                    fallbackIndex = openai_fallback_index;

                var requestData = LLMRequestDataFactory.Create(fallbackIndex,
                    config.ModelName, messages, config.Temperature);
                string jsonContent = JsonSerializer.Serialize(requestData, requestData.GetType());
                var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

                body = await SendAsync(HttpMethod.Post,
                    TextUtil.NormalizeUrl(config.ApiUrl), content,
                    request => AddBearer(request, config.ApiKey), token);

                // A rejected request shape is retried with the next
                // fallback. Only an HTTP error is worth retrying.
                if (!body.StartsWith("[ERROR]") || !body.Contains("HTTP Error - BadRequest")
                    && !body.Contains("HTTP Error - UnprocessableEntity"))
                    break;

                lock (fallbackLock)
                {
                    openai_fallback_index++;
                    if (openai_fallback_index >= LLMRequestDataFactory.FallbackCount)
                    {
                        openai_fallback_index = 0;
                        break;
                    }
                }
            }

            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                return ReadChatCompletion(body);
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> Ollama(string text, CancellationToken token = default)
        {
            var config = GetConfig<OllamaConfig>("Ollama");
            if (config == null)
                return MissingConfigMessage("Ollama");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("Ollama");

            string language = OllamaConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl + "/api/chat");

            var messages = BuildLlmMessages(text, language, setting.ContextAware);

            var requestData = LLMRequestDataFactory.Create("Ollama", config.ModelName, messages, config.Temperature);
            requestData.keep_alive = config.keep_alive;
            string jsonContent = JsonSerializer.Serialize(requestData, requestData.GetType());
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            string body = await SendAsync(HttpMethod.Post, apiUrl, content, null, token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var responseObj = JsonSerializer.Deserialize<OllamaConfig.Response>(body);
                string? output = responseObj?.message?.content;
                if (string.IsNullOrWhiteSpace(output))
                    return "[ERROR] Translation Failed: Unexpected response format";
                return RegexPatterns.ModelThinking().Replace(output, "");
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> LMStudio(string text, CancellationToken token = default)
        {
            var config = GetConfig<LMStudioConfig>("LMStudio");
            if (config == null)
                return MissingConfigMessage("LMStudio");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("LMStudio");

            string language = LMStudioConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl) + "/chat";

            string systemPrompt = string.Format(Prompt, language);

            // Build input with optional context
            string input = $"🔤 {text} 🔤";
            if (setting.ContextAware)
            {
                var contextLines = new List<string>();
                foreach (var entry in Translator.Caption.AwareContexts)
                {
                    string translatedText = entry.TranslatedText;
                    if (translatedText.Contains("[ERROR]") || translatedText.Contains("[WARNING]"))
                        continue;
                    translatedText = RegexPatterns.NoticePrefix().Replace(translatedText, "");
                    contextLines.Add($"🔤 {entry.SourceText} 🔤 → {translatedText}");
                }
                if (contextLines.Count > 0)
                    input = string.Join("\n", contextLines) + "\n" + input;
            }

            var requestData = new
            {
                model = config.ModelName,
                system_prompt = systemPrompt,
                input = input,
                temperature = config.Temperature
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            string body = await SendAsync(HttpMethod.Post, apiUrl, content, null, token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;

                // LMStudio native /api/v1/chat response:
                // { "output": [ { "type": "message", "content": "..." }, ... ] }
                if (root.TryGetProperty("output", out var outputArray) &&
                    outputArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in outputArray.EnumerateArray())
                    {
                        if (item.TryGetProperty("type", out var typeProp) &&
                            typeProp.GetString() == "message" &&
                            item.TryGetProperty("content", out var contentProp))
                        {
                            return RegexPatterns.ModelThinking().Replace(contentProp.GetString() ?? "", "");
                        }
                    }
                }

                return "[ERROR] Translation Failed: Unexpected response format";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> OpenRouter(string text, CancellationToken token = default)
        {
            var config = GetConfig<OpenRouterConfig>("OpenRouter");
            if (config == null)
                return MissingConfigMessage("OpenRouter");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("OpenRouter");

            string language = OpenRouterConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;
            string apiUrl = "https://openrouter.ai/api/v1/chat/completions";

            var messages = BuildLlmMessages(text, language, setting.ContextAware);

            var requestData = LLMRequestDataFactory.Create("OpenRouter", config.ModelName, messages, config.Temperature);

            string jsonContent = JsonSerializer.Serialize(requestData, requestData.GetType());
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            string body = await SendAsync(HttpMethod.Post, apiUrl, content,
                request => AddBearer(request, config?.ApiKey), token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var jsonResponse = JsonSerializer.Deserialize<JsonElement>(body);
                string? output = jsonResponse.GetProperty("choices")[0]
                                            .GetProperty("message")
                                            .GetProperty("content")
                                            .GetString();
                if (string.IsNullOrWhiteSpace(output))
                    return "[ERROR] Translation Failed: Unexpected response format";
                return RegexPatterns.ModelThinking().Replace(output, "");
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> Google(string text, CancellationToken token = default)
        {
            var language = Translator.Setting?.TargetLanguage;

            string encodedText = Uri.EscapeDataString(text);
            var url = $"https://clients5.google.com/translate_a/t?" +
                      $"client=dict-chrome-ex&sl=auto&" +
                      $"tl={language}&" +
                      $"q={encodedText}";

            string body = await SendAsync(HttpMethod.Get, url, null, null, token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var responseObj = JsonSerializer.Deserialize<List<List<string>>>(body);
                if (responseObj == null || responseObj.Count == 0
                    || responseObj[0].Count == 0)
                    return "[ERROR] Translation Failed: Unexpected response format";

                return responseObj[0][0];
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> Google2(string text, CancellationToken token = default)
        {
            string apiKey = "AIzaSyA6EEtrDCfBkHV8uU2lgGY-N383ZgAOo7Y";
            var language = Translator.Setting?.TargetLanguage;
            string strategy = "2";

            string encodedText = Uri.EscapeDataString(text);
            string url = $"https://dictionaryextension-pa.googleapis.com/v1/dictionaryExtensionData?" +
                         $"language={language}&" +
                         $"key={apiKey}&" +
                         $"term={encodedText}&" +
                         $"strategy={strategy}";

            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("x-referer", "chrome-extension://mgijmajocgfcbeboacabfgobmjgjcoja");

            string responseBody;
            try
            {
                using (request)
                {
                    using HttpResponseMessage response = await client.SendAsync(request, token);
                    responseBody = await response.Content.ReadAsStringAsync();

                    if (!response.IsSuccessStatusCode)
                        return $"[ERROR] Translation Failed: HTTP Error - {response.StatusCode}";
                }
            }
            catch (OperationCanceledException ex)
            {
                if (ex.Message.StartsWith("The request"))
                    return TIMEOUT_MESSAGE;
                throw;
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }

            try
            {
                using var jsonDoc = JsonDocument.Parse(responseBody);
                var root = jsonDoc.RootElement;

                if (root.TryGetProperty("translateResponse", out JsonElement translateResponse))
                {
                    string? translatedText = translateResponse.GetProperty("translateText").GetString();
                    return translatedText ?? "[ERROR] Translation Failed: Unexpected API response format";
                }
                return "[ERROR] Translation Failed: Unexpected API response format";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> DeepL(string text, CancellationToken token = default)
        {
            var config = GetConfig<DeepLConfig>("DeepL");
            if (config == null)
                return MissingConfigMessage("DeepL");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("DeepL");

            string language = DeepLConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl);

            var requestData = new
            {
                text = new[] { text },
                target_lang = language
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            string body = await SendAsync(HttpMethod.Post, apiUrl, content,
                request => request.Headers.TryAddWithoutValidation(
                    "Authorization", $"DeepL-Auth-Key {config?.ApiKey}"), token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                using var doc = JsonDocument.Parse(body);

                if (doc.RootElement.TryGetProperty("translations", out var translations) &&
                    translations.ValueKind == JsonValueKind.Array && translations.GetArrayLength() > 0)
                {
                    return translations[0].GetProperty("text").GetString()
                           ?? "[ERROR] Translation Failed: No valid feedback";
                }
                return "[ERROR] Translation Failed: No valid feedback";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }


        public static async Task<string> Youdao(string text, CancellationToken token = default)
        {
            var config = GetConfig<YoudaoConfig>("Youdao");
            if (config == null)
                return MissingConfigMessage("Youdao");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("Youdao");

            string language = YoudaoConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;

            string salt = DateTime.Now.Millisecond.ToString();
            string sign = BitConverter.ToString(
                MD5.Create().ComputeHash(
                    Encoding.UTF8.GetBytes($"{config.AppKey}{text}{salt}{config.AppSecret}"))).Replace("-", "").ToLower();

            var parameters = new Dictionary<string, string>
            {
                ["q"] = text,
                ["from"] = "auto",
                ["to"] = language,
                ["appKey"] = config.AppKey,
                ["salt"] = salt,
                ["sign"] = sign
            };

            var content = new FormUrlEncodedContent(parameters);

            string body = await SendAsync(HttpMethod.Post, config.ApiUrl, content, null, token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var responseObj = JsonSerializer.Deserialize<YoudaoConfig.TranslationResult>(body);
                if (responseObj == null)
                    return "[ERROR] Translation Failed: Unexpected response format";

                if (!string.IsNullOrEmpty(responseObj.errorCode) && responseObj.errorCode != "0")
                    return $"[ERROR] Translation Failed: Youdao Error - {responseObj.errorCode}";

                return responseObj.translation?.FirstOrDefault() ?? "[ERROR] Translation Failed: No content";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> MTranServer(string text, CancellationToken token = default)
        {
            var config = GetConfig<MTranServerConfig>("MTranServer");
            if (config == null)
                return MissingConfigMessage("MTranServer");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("MTranServer");

            string targetLanguage = MTranServerConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;
            string sourceLanguage = config.SourceLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl);

            var requestData = new
            {
                text = text,
                to = targetLanguage,
                from = sourceLanguage
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            string body = await SendAsync(HttpMethod.Post, apiUrl, content,
                request => AddBearer(request, config?.ApiKey), token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var responseObj = JsonSerializer.Deserialize<MTranServerConfig.Response>(body);
                return responseObj?.result ?? "[ERROR] Translation Failed: Unexpected response format";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> Baidu(string text, CancellationToken token = default)
        {
            var config = GetConfig<BaiduConfig>("Baidu");
            if (config == null)
                return MissingConfigMessage("Baidu");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("Baidu");

            string language = BaiduConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;

            string salt = DateTime.Now.Millisecond.ToString();
            string sign = BitConverter.ToString(
                MD5.Create().ComputeHash(
                    Encoding.UTF8.GetBytes($"{config.AppId}{text}{salt}{config.AppSecret}"))).Replace("-", "").ToLower();

            var parameters = new Dictionary<string, string>
            {
                ["q"] = text,
                ["from"] = "auto",
                ["to"] = language,
                ["appid"] = config.AppId,
                ["salt"] = salt,
                ["sign"] = sign
            };

            var content = new FormUrlEncodedContent(parameters);

            string body = await SendAsync(HttpMethod.Post, config.ApiUrl, content, null, token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var responseObj = JsonSerializer.Deserialize<BaiduConfig.TranslationResult>(body);
                if (responseObj == null)
                    return "[ERROR] Translation Failed: Unexpected response format";

                if (responseObj.error_code is not null && responseObj.error_code != "0")
                    return $"[ERROR] Translation Failed: Baidu Error - {responseObj.error_code}";

                return responseObj.trans_result?.FirstOrDefault()?.dst ?? "[ERROR] Translation Failed: No content";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }

        public static async Task<string> LibreTranslate(string text, CancellationToken token = default)
        {
            var config = GetConfig<LibreTranslateConfig>("LibreTranslate");
            if (config == null)
                return MissingConfigMessage("LibreTranslate");

            Setting? setting = Translator.Setting;
            if (setting == null)
                return MissingConfigMessage("LibreTranslate");

            string targetLanguage = LibreTranslateConfig.SupportedLanguages.TryGetValue(
                setting.TargetLanguage, out var langValue) ? langValue : setting.TargetLanguage;
            string apiUrl = TextUtil.NormalizeUrl(config.ApiUrl);

            var requestData = new
            {
                q = text,
                target = targetLanguage,
                source = "auto",
                format = "text",
                api_key = config?.ApiKey
            };

            string jsonContent = JsonSerializer.Serialize(requestData);
            var content = new StringContent(jsonContent, Encoding.UTF8, "application/json");

            string body = await SendAsync(HttpMethod.Post, apiUrl, content, null, token);
            if (body.StartsWith("[ERROR]"))
                return body;

            try
            {
                var responseObj = JsonSerializer.Deserialize<LibreTranslateConfig.Response>(body);
                return responseObj?.translatedText ?? "[ERROR] Translation Failed: Unexpected response format";
            }
            catch (Exception ex)
            {
                return $"[ERROR] Translation Failed: {ex.Message}";
            }
        }
    }

    public class ConfigDictConverter : JsonConverter<Dictionary<string, List<TranslateAPIConfig>>>
    {
        public override Dictionary<string, List<TranslateAPIConfig>> Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Expected a StartObject token.");
            var configs = new Dictionary<string, List<TranslateAPIConfig>>();

            reader.Read();
            while (reader.TokenType == JsonTokenType.PropertyName)
            {
                string key = reader.GetString();
                reader.Read();

                var configType = Type.GetType($"LiveCaptionsTranslator.models.{key}Config");
                TranslateAPIConfig config;

                if (reader.TokenType == JsonTokenType.StartArray)
                {
                    var list = new List<TranslateAPIConfig>();
                    reader.Read();

                    while (reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (configType != null && typeof(TranslateAPIConfig).IsAssignableFrom(configType))
                            config = (TranslateAPIConfig)JsonSerializer.Deserialize(ref reader, configType, options);
                        else
                            config = (TranslateAPIConfig)JsonSerializer.Deserialize(ref reader, typeof(TranslateAPIConfig), options);

                        list.Add(config);
                        reader.Read();
                    }
                    configs[key] = list;
                }
                else
                    throw new JsonException("Expected a StartObject token or a StartArray token.");

                reader.Read();
            }

            if (reader.TokenType != JsonTokenType.EndObject)
                throw new JsonException("Expected an EndObject token.");
            return configs;
        }

        public override void Write(
            Utf8JsonWriter writer, Dictionary<string, List<TranslateAPIConfig>> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (var kvp in value)
            {
                writer.WritePropertyName(kvp.Key);
                var configType = Type.GetType($"LiveCaptionsTranslator.models.{kvp.Key}Config");

                if (kvp.Value is IEnumerable<TranslateAPIConfig> configList)
                {
                    writer.WriteStartArray();
                    foreach (var config in configList)
                    {
                        if (configType != null && typeof(TranslateAPIConfig).IsAssignableFrom(configType))
                            JsonSerializer.Serialize(writer, config, configType, options);
                        else
                            JsonSerializer.Serialize(writer, config, typeof(TranslateAPIConfig), options);
                    }
                    writer.WriteEndArray();
                }
                else
                    throw new JsonException($"Unsupported config type: {kvp.Value.GetType()}");
            }
            writer.WriteEndObject();
        }
    }
}
