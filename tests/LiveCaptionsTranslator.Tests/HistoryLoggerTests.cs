using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.utils;

using Microsoft.Data.Sqlite;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the SQLite history logger.
    ///
    /// They use a database file of their own, so the history of the
    /// user who runs the tests is never touched.
    /// </summary>
    [Collection("HistoryDatabase")]
    public class HistoryLoggerTests : IDisposable
    {
        private readonly string _fileName = "test_history_" + Guid.NewGuid().ToString("N") + ".db";

        public HistoryLoggerTests()
        {
            SQLiteHistoryLogger.UseDatabaseFile(_fileName);
        }

        public void Dispose()
        {
            string path = Path.Combine(SQLiteHistoryLogger.AppDataDirectory, _fileName);
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // The file is locked by the connection: it is a test
                // artefact and will be cleaned up on the next run.
            }
        }

        [Fact]
        public async Task LogTranslation_StoresTheEntry()
        {
            await SQLiteHistoryLogger.LogTranslation(
                "hello", "你好", "中文", "DeepL");

            var (history, maxPage) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");

            Assert.Single(history);
            Assert.Equal("hello", history[0].SourceText);
            Assert.Equal("你好", history[0].TranslatedText);
            Assert.Equal(1, maxPage);
        }

        [Fact]
        public async Task LoadHistoryAsync_FindsTheEntriesBySearchText()
        {
            await SQLiteHistoryLogger.LogTranslation("apple", "苹果", "中文", "DeepL");
            await SQLiteHistoryLogger.LogTranslation("banana", "香蕉", "中文", "DeepL");

            var (bySource, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "apple");
            Assert.Single(bySource);
            Assert.Equal("apple", bySource[0].SourceText);

            var (byTranslation, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "香蕉");
            Assert.Single(byTranslation);
            Assert.Equal("banana", byTranslation[0].SourceText);
        }

        [Fact]
        public async Task LoadHistoryAsync_Paginates()
        {
            for (int i = 0; i < 25; i++)
                await SQLiteHistoryLogger.LogTranslation($"text {i}", $"翻译 {i}", "中文", "DeepL");

            var (page1, maxPage) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");
            Assert.Equal(10, page1.Count);
            Assert.Equal(3, maxPage);

            var (page3, _) = await SQLiteHistoryLogger.LoadHistoryAsync(3, 10, "");
            Assert.Equal(5, page3.Count);
        }

        [Fact]
        public async Task LoadHistoryAsync_WithAPageBeyondTheEnd_ReturnsNothingAndDoesNotThrow()
        {
            await SQLiteHistoryLogger.LogTranslation("only one", "一个", "中文", "DeepL");

            var (history, maxPage) = await SQLiteHistoryLogger.LoadHistoryAsync(99, 10, "");

            Assert.Empty(history);
            Assert.Equal(1, maxPage);
        }

        [Fact]
        public async Task LoadHistoryAsync_WithPageZeroOrNegative_DoesNotThrow()
        {
            await SQLiteHistoryLogger.LogTranslation("a", "b", "中文", "DeepL");

            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(0, 10, "");

            // The offset is clamped, so the first page is returned.
            Assert.Single(history);
        }

        [Fact]
        public async Task LoadHistoryAsync_WithASearchTextThatContainsSqlWildcards_DoesNotCrash()
        {
            await SQLiteHistoryLogger.LogTranslation("100% done", "完成", "中文", "DeepL");

            // A percent sign is a LIKE wildcard. The search text is
            // passed to SQLite as a parameter, so it must be escaped -
            // otherwise the search matches far more than the user wanted.
            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "100%");

            Assert.NotNull(history);
        }

        [Fact]
        public async Task LoadHistoryAsync_WithAnEmptyDatabase_ReturnsAnEmptyResult()
        {
            var (history, maxPage) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");

            Assert.Empty(history);
            Assert.Equal(1, maxPage);
        }

        [Fact]
        public async Task ClearHistory_RemovesEverything()
        {
            await SQLiteHistoryLogger.LogTranslation("a", "b", "中文", "DeepL");
            await SQLiteHistoryLogger.ClearHistory();

            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");

            Assert.Empty(history);
        }

        [Fact]
        public async Task LoadLastTranslation_ReturnsTheNewestEntry()
        {
            await SQLiteHistoryLogger.LogTranslation("first", "第一", "中文", "DeepL");
            await SQLiteHistoryLogger.LogTranslation("second", "第二", "中文", "DeepL");

            var entry = await SQLiteHistoryLogger.LoadLastTranslation();

            Assert.NotNull(entry);
            Assert.Equal("second", entry!.SourceText);
        }

        [Fact]
        public async Task LoadLastTranslation_OnAnEmptyDatabase_ReturnsNull()
        {
            Assert.Null(await SQLiteHistoryLogger.LoadLastTranslation());
        }

        [Fact]
        public async Task DeleteLastTranslation_RemovesOnlyTheNewestEntry()
        {
            await SQLiteHistoryLogger.LogTranslation("first", "第一", "中文", "DeepL");
            await SQLiteHistoryLogger.LogTranslation("second", "第二", "中文", "DeepL");

            await SQLiteHistoryLogger.DeleteLastTranslation();

            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");
            Assert.Single(history);
            Assert.Equal("first", history[0].SourceText);
        }

        [Fact]
        public async Task DeleteLastTranslation_OnAnEmptyDatabase_DoesNotThrow()
        {
            await SQLiteHistoryLogger.DeleteLastTranslation();
        }

        // -------------------------------------------------------------
        // Concurrency
        // -------------------------------------------------------------

        [Fact]
        public async Task ConcurrentWrites_AreAllStored()
        {
            // The translation pipeline writes while the history page
            // reads. The database gate has to serialise them.
            var tasks = new List<Task>();
            for (int i = 0; i < 30; i++)
            {
                int n = i;
                tasks.Add(Task.Run(async () =>
                    await SQLiteHistoryLogger.LogTranslation(
                        $"text {n}", $"翻译 {n}", "中文", "DeepL")));
            }

            await Task.WhenAll(tasks);

            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 100, "");
            Assert.Equal(30, history.Count);
        }

        [Fact]
        public async Task ConcurrentReadsAndWrites_DoNotDeadlockOrCorrupt()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

            var writer = Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await SQLiteHistoryLogger.LogTranslation(
                        $"w {i}", $"写 {i}", "中文", "DeepL", cts.Token);
                    await Task.Delay(5, cts.Token);
                }
            });

            var reader = Task.Run(async () =>
            {
                for (int i = 0; i < 20; i++)
                {
                    await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "", cts.Token);
                    await Task.Delay(5, cts.Token);
                }
            });

            // A deadlock would hang here until the cancellation fires.
            await Task.WhenAll(writer, reader);
        }

        [Fact]
        public async Task LoadHistoryAsync_WithAnOldTimestampFormat_MigratesAndDoesNotDeadlock()
        {
            // The old format stored the timestamp as a readable date
            // string. Reading it triggered a migration, and that
            // migration used the same database gate that the reader
            // was already holding - a SemaphoreSlim cannot be taken
            // twice, so the application deadlocked.
            await SQLiteHistoryLogger.LogTranslation("a", "b", "中文", "DeepL");

            // Rewrite the timestamp into the old format.
            string path = Path.Combine(SQLiteHistoryLogger.AppDataDirectory, _fileName);
            using (var connection = new SqliteConnection(
                $"Data Source={path};"))
            {
                connection.Open();
                using var command = new SqliteCommand(
                    "UPDATE TranslationHistory SET Timestamp = '2024-01-15 10:30:00'", connection);
                await command.ExecuteNonQueryAsync();
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            // Without the fix this call never returns.
            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "", cts.Token);

            Assert.Single(history);

            // The migration has to have replaced the readable date with
            // a unix timestamp. The displayed value looks the same
            // either way, so the stored value is checked directly.
            using (var connection = new SqliteConnection($"Data Source={path};"))
            {
                connection.Open();
                using var command = new SqliteCommand(
                    "SELECT Timestamp FROM TranslationHistory", connection);
                string stored = (string)(await command.ExecuteScalarAsync())!;

                Assert.NotEqual("2024-01-15 10:30:00", stored);
                Assert.True(long.TryParse(stored, out long unixTime),
                    $"The stored timestamp is still not a unix timestamp: {stored}");
                Assert.True(unixTime > 1_600_000_000 && unixTime < 2_000_000_000,
                    $"The stored timestamp is not a plausible unix time: {stored}");
            }
        }

        [Fact]
        public async Task ExportToCSV_WritesAReadableFile()
        {
            await SQLiteHistoryLogger.LogTranslation("hello", "你好", "中文", "DeepL");

            string path = Path.Combine(Path.GetTempPath(), $"export_{Guid.NewGuid():N}.csv");
            try
            {
                await SQLiteHistoryLogger.ExportToCSV(path);

                Assert.True(File.Exists(path));
                string content = await File.ReadAllTextAsync(path);
                Assert.Contains("hello", content);
                Assert.Contains("你好", content);
            }
            finally
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        }

        [Fact]
        public async Task LogTranslation_WithAVeryLongText_IsStored()
        {
            string longText = new string('长', 100_000);

            await SQLiteHistoryLogger.LogTranslation(longText, longText, "中文", "DeepL");

            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");
            Assert.Single(history);
            Assert.Equal(100_000, history[0].SourceText.Length);
        }

        [Fact]
        public async Task LogTranslation_WithAnEmptyText_IsStored()
        {
            await SQLiteHistoryLogger.LogTranslation("", "", "中文", "DeepL");

            var (history, _) = await SQLiteHistoryLogger.LoadHistoryAsync(1, 10, "");
            Assert.Single(history);
        }
    }
}
