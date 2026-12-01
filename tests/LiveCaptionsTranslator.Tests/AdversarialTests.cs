using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Adversarial tests: they try to break the application the way a
    /// confused user, a corrupted file or a hostile local process would.
    ///
    /// Every test here documents a real defect that was found and fixed;
    /// the comments explain why the expectation is what it is.
    ///
    /// The class is in the "HistoryDatabase" collection: the history
    /// logger keeps a single static connection and the tests point it at
    /// their own database file, so two classes that do that at the same
    /// time would make the tests interfere with each other.
    /// </summary>
    [Collection("HistoryDatabase")]
    public class AdversarialTests
    {        // ---------------------------------------------------------------
        // Settings file: a corrupted or hand-edited file must not crash
        // the application at start-up.
        // ---------------------------------------------------------------

        /// <summary>
        /// A settings file with "Configs": null used to throw a
        /// NullReferenceException while the settings were loaded. The
        /// exception was not a JsonException, so the recovery path in
        /// Setting.Load() never ran and the application died on start.
        /// </summary>
        [Fact]
        public void Setting_WithANullConfigsSection_DoesNotCrashOnLoad()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"Configs\": null }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.NotNull(setting.Configs);
                Assert.NotEmpty(setting.Configs);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Fact]
        public void Setting_WithANullConfigIndicesSection_DoesNotCrashOnLoad()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"ConfigIndices\": null }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.NotNull(setting.ConfigIndices);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Fact]
        public void Setting_WithANullWindowBoundsSection_DoesNotCrashOnLoad()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"WindowBounds\": null }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.NotNull(setting.WindowBounds);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        /// <summary>
        /// A settings file without any window bounds used to make the
        /// window position lookup throw a KeyNotFoundException, which
        /// killed the main window during its construction.
        /// </summary>
        [Fact]
        public void Setting_WithoutWindowBounds_FallsBackToTheDefaultBounds()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"WindowBounds\": {} }");

            try
            {
                Setting setting = Setting.Load(path);

                // Every window that the application opens has to have a
                // stored position, otherwise the lookup throws.
                Assert.True(setting.WindowBounds.ContainsKey("MainWindow"));
                Assert.True(setting.WindowBounds.ContainsKey("OverlayWindow"));
                Assert.True(setting.WindowBounds.ContainsKey("FloatingBallWindow"));
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        /// <summary>
        /// A settings file whose window bounds are not a valid rectangle
        /// used to throw a FormatException from Rect.Parse and killed the
        /// application on start.
        /// </summary>
        [Fact]
        public void Setting_WithGarbageWindowBounds_DoesNotCrashOnLoad()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"WindowBounds\": { \"MainWindow\": \"not-a-rect\" } }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.NotNull(setting.WindowBounds);
                Assert.True(setting.WindowBounds.ContainsKey("MainWindow"));
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        /// <summary>
        /// A configuration index that points outside of the configuration
        /// list used to throw an ArgumentOutOfRangeException when the
        /// settings window showed the configuration.
        /// </summary>
        [Fact]
        public void Setting_WithAnOutOfRangeConfigIndex_IsRepaired()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"ConfigIndices\": { \"OpenAI\": 99 } }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.Equal(0, setting.ConfigIndices["OpenAI"]);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        /// <summary>
        /// "Copy = translate" is on for every installation. A settings
        /// file that predates the feature has no opinion about it, so
        /// the migration turns the watcher on instead of leaving the
        /// feature hidden forever.
        /// </summary>
        [Fact]
        public void Setting_WithoutAClipboardWatchKey_MigratesToEnabled()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"TargetLanguage\": \"zh-CN\" }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.True(setting.ClipboardWatchEnabled);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        /// <summary>
        /// The migration must not fight the user: an explicit "off" in
        /// the settings file is kept.
        /// </summary>
        [Fact]
        public void Setting_WithAnExplicitClipboardWatchKey_KeepsTheDecision()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path, "{ \"ClipboardWatchEnabled\": false }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.False(setting.ClipboardWatchEnabled);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        /// <summary>
        /// The speech engine and accent settings fall back to a sane
        /// value when a hand-edited file holds garbage: an unknown
        /// engine would otherwise silently disable the spoken output.
        /// </summary>
        [Fact]
        public void Setting_WithAnUnknownSpeechEngineOrAccent_FallsBack()
        {
            string dir = CreateTempDir();
            string path = Path.Combine(dir, "setting.json");
            File.WriteAllText(path,
                "{ \"SpeechEngine\": \"Watson\", \"SpeechAccent\": \"AU\" }");

            try
            {
                Setting setting = Setting.Load(path);

                Assert.Equal("Local", setting.SpeechEngine);
                Assert.Equal("US", setting.SpeechAccent);
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        [Fact]
        public void Setting_SpeechEngineAndAccentDefaults()
        {
            var setting = new Setting();

            Assert.Equal("Edge", setting.SpeechEngine);
            Assert.Equal("US", setting.SpeechAccent);

            setting.SpeechEngine = "Local";
            setting.SpeechAccent = "GB";
            Assert.Equal("Local", setting.SpeechEngine);
            Assert.Equal("GB", setting.SpeechAccent);

            // Writing the accepted value back keeps the value.
            setting.SpeechEngine = "Edge";
            Assert.Equal("Edge", setting.SpeechEngine);
        }

        // ---------------------------------------------------------------
        // History database: the paging parameters come from the user
        // interface, but they must not be able to break the query.
        // ---------------------------------------------------------------

        /// <summary>
        /// A page size of zero divided the row count by zero. The
        /// conversion of the resulting infinity to an integer threw an
        /// OverflowException and the history page showed nothing.
        /// </summary>
        [Fact]
        public async Task LoadHistoryAsync_WithAPageSizeOfZero_DoesNotThrow()
        {
            var file = "adv_history_" + Guid.NewGuid().ToString("N") + ".db";
            SQLiteHistoryLogger.UseDatabaseFile(file);
            try
            {
                await SQLiteHistoryLogger.LogTranslation("a", "b", "zh-CN", "DeepL");

                var (history, maxPage) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 0, "");

                Assert.NotNull(history);
                Assert.True(maxPage >= 1);
            }
            finally
            {
                DeleteDatabase(file);
            }
        }

        [Fact]
        public async Task LoadHistoryAsync_WithANegativePageSize_DoesNotThrow()
        {
            var file = "adv_history_" + Guid.NewGuid().ToString("N") + ".db";
            SQLiteHistoryLogger.UseDatabaseFile(file);
            try
            {
                await SQLiteHistoryLogger.LogTranslation("a", "b", "zh-CN", "DeepL");

                var (history, maxPage) = await SQLiteHistoryLogger.LoadHistoryAsync(1, -5, "");

                Assert.NotNull(history);
                Assert.True(maxPage >= 1);
            }
            finally
            {
                DeleteDatabase(file);
            }
        }

        /// <summary>
        /// A search text with a quote used to be a SQL injection risk.
        /// The value is passed as a parameter, so it has to be treated as
        /// plain text.
        /// </summary>
        [Fact]
        public async Task LoadHistoryAsync_WithAQuoteInTheSearchText_DoesNotInject()
        {
            var file = "adv_history_" + Guid.NewGuid().ToString("N") + ".db";
            SQLiteHistoryLogger.UseDatabaseFile(file);
            try
            {
                await SQLiteHistoryLogger.LogTranslation("safe", "安全", "zh-CN", "DeepL");

                var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(
                    1, 10, "'; DROP TABLE TranslationHistory; --");

                Assert.Empty(history);

                // The table must still be there.
                var (after, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");
                Assert.Single(after);
            }
            finally
            {
                DeleteDatabase(file);
            }
        }

        /// <summary>
        /// A search text with the LIKE wildcards must be escaped: "100%"
        /// has to match the literal text and not "100" followed by
        /// anything.
        /// </summary>
        [Fact]
        public async Task LoadHistoryAsync_WithALikeWildcardInTheSearchText_IsEscaped()
        {
            var file = "adv_history_" + Guid.NewGuid().ToString("N") + ".db";
            SQLiteHistoryLogger.UseDatabaseFile(file);
            try
            {
                await SQLiteHistoryLogger.LogTranslation("100% done", "完成", "zh-CN", "DeepL");
                await SQLiteHistoryLogger.LogTranslation("100 percent", "百分比", "zh-CN", "DeepL");

                var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "100%");

                // Without the escaping the wildcard would match both
                // rows.
                Assert.Single(history);
                Assert.Equal("100% done", history[0].SourceText);
            }
            finally
            {
                DeleteDatabase(file);
            }
        }

        // ---------------------------------------------------------------
        // The task queue must survive a worker that throws.
        // ---------------------------------------------------------------

        /// <summary>
        /// A worker that threw synchronously took the whole translation
        /// loop down: the exception escaped Enqueue() and killed the
        /// thread that runs the loop, so the application stopped
        /// translating for the rest of the session without any notice.
        /// </summary>
        [Fact]
        public void TranslationTaskQueue_AWorkerThatThrowsSynchronously_DoesNotEscapeEnqueue()
        {
            var queue = new TranslationTaskQueue();

            Exception? escaped = null;
            try
            {
                queue.Enqueue(_ => throw new InvalidOperationException("boom"), "text");
            }
            catch (Exception ex)
            {
                escaped = ex;
            }

            Assert.Null(escaped);
        }

        [Fact]
        public async Task TranslationTaskQueue_AfterAFailedWorker_TheNextTaskStillRuns()
        {
            var queue = new TranslationTaskQueue();
            var completed = new TaskCompletionSource<string>();

            queue.OnCompleted = (original, translated) =>
            {
                completed.TrySetResult(translated);
                return Task.CompletedTask;
            };

            queue.Enqueue(_ => throw new InvalidOperationException("boom"), "first");

            // The queue must still accept and complete the next task.
            queue.Enqueue(_ => Task.FromResult(("second", false)), "second");

            string result = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("second", result);
        }

        // ---------------------------------------------------------------
        // The translator must survive degenerate input.
        // ---------------------------------------------------------------

        /// <summary>
        /// Translating an empty string indexed the last character of the
        /// text and threw an IndexOutOfRangeException.
        /// </summary>
        [Fact]
        public void Translator_Translate_WithAnEmptyString_DoesNotThrow()
        {
            var task = Translator.Translate("");

            Assert.NotNull(task);
        }

        [Fact]
        public async Task TranslationService_Translate_WithAnEmptyString_ReturnsEmpty()
        {
            string result = await TranslationService.Translate("");

            Assert.Equal(string.Empty, result);
        }

        // ---------------------------------------------------------------
        // The local API must not be usable to exhaust the memory.
        // ---------------------------------------------------------------

        /// <summary>
        /// The request body was read into a string without any limit. A
        /// local process (or a web page that reached the server through
        /// DNS rebinding) could send a body of arbitrary size and make
        /// the application allocate it all.
        /// </summary>
        [Fact]
        public async Task LocalApiServer_RejectsAnOversizedBody()
        {
            using var server = new LocalApiServer();
            server.TranslateRequested += _ => Task.FromResult("ok");
            Assert.True(server.Start(61900));

            using var client = new System.Net.Http.HttpClient();
            client.DefaultRequestHeaders.Add(LocalApiServer.TokenHeader, server.AccessToken);

            string huge = new string('x', 4 * 1024 * 1024);
            var content = new System.Net.Http.StringContent(huge);
            var response = await client.PostAsync($"http://127.0.0.1:{server.Port}/translate", content);

            // The server has to refuse the request instead of accepting
            // an unbounded amount of data.
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        /// <summary>
        /// The read-only endpoints are exempt from the token check. The
        /// state endpoint returns the text the user is currently looking
        /// at, so it must not leak it to every local process.
        /// </summary>
        [Fact]
        public async Task LocalApiServer_TheStateEndpointDoesNotLeakTheCaption()
        {
            using var server = new LocalApiServer();
            LocalApiServer.StateProvider = () => "{\"caption\":\"secret sentence\"}";
            Assert.True(server.Start(61901));

            using var client = new System.Net.Http.HttpClient();
            // No token: an unauthenticated caller.
            var response = await client.GetAsync($"http://127.0.0.1:{server.Port}/state");
            string body = await response.Content.ReadAsStringAsync();

            Assert.DoesNotContain("secret sentence", body);
        }

        /// <summary>
        /// The token must not be accepted through the query string: it
        /// would end up in every proxy log and in the browser history.
        /// </summary>
        [Fact]
        public async Task LocalApiServer_TheTokenIsNotAcceptedInTheQueryString()
        {
            using var server = new LocalApiServer();
            server.TranslateRequested += _ => Task.FromResult("ok");
            Assert.True(server.Start(61902));

            using var client = new System.Net.Http.HttpClient();
            var response = await client.PostAsync(
                $"http://127.0.0.1:{server.Port}/translate?token={server.AccessToken}",
                new System.Net.Http.StringContent("hello"));

            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // ---------------------------------------------------------------
        // The clipboard watcher must survive a hostile clipboard.
        // ---------------------------------------------------------------

        /// <summary>
        /// A clipboard with a huge amount of text must not make the
        /// application allocate without a limit.
        /// </summary>
        [Fact]
        public void ClipboardWatcher_SetClipboardText_WithAHugeText_DoesNotThrow()
        {
            string huge = new string('a', 2 * 1024 * 1024);

            // The call must either succeed or fail cleanly.
            _ = ClipboardWatcher.SetClipboardText(huge);
        }

        // ---------------------------------------------------------------
        // Helper
        // ---------------------------------------------------------------

        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "now-adv-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteTempDir(string dir)
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        private static void DeleteDatabase(string fileName)
        {
            string path = Path.Combine(SQLiteHistoryLogger.AppDataDirectory, fileName);
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
