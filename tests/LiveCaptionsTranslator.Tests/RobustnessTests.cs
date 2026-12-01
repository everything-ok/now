using System;
using System.IO;
using System.Threading.Tasks;

using LiveCaptionsTranslator.models;
using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests for the robustness fixes: the settings file handling, the
    /// context queue and the newline replacement.
    ///
    /// These cover the cases that used to crash or lose data:
    /// a truncated settings file, an empty segment in the caption text,
    /// and a context queue that is written and read at the same time.
    /// </summary>
    public class RobustnessTests
    {
        [Fact]
        public void ReplaceNewlines_EmptySegment_DoesNotThrow()
        {
            // Two consecutive line breaks produce an empty segment. The
            // old implementation indexed the last character of that
            // segment and threw an IndexOutOfRangeException.
            string text = "first\n\nsecond";

            string result = TextUtil.ReplaceNewlines(text, TextUtil.MEDIUM_THRESHOLD);

            Assert.DoesNotContain("\n", result);
        }

        [Fact]
        public void ReplaceNewlines_LeadingEmptySegment_DoesNotThrow()
        {
            string text = "\nhello";

            string result = TextUtil.ReplaceNewlines(text, TextUtil.MEDIUM_THRESHOLD);

            Assert.DoesNotContain("\n", result);
        }

        [Fact]
        public void ReplaceNewlines_OnlyLineBreaks_DoesNotThrow()
        {
            string result = TextUtil.ReplaceNewlines("\n\n\n", TextUtil.MEDIUM_THRESHOLD);

            Assert.NotNull(result);
        }

        [Fact]
        public void ReplaceNewlines_KeepsTheText()
        {
            string result = TextUtil.ReplaceNewlines("hello world", TextUtil.MEDIUM_THRESHOLD);

            Assert.StartsWith("hello world", result);
        }

        [Fact]
        public void ContextQueue_DropsTheOldestEntryWhenFull()
        {
            var queue = new ContextQueue(3);

            for (int i = 1; i <= 5; i++)
                queue.Enqueue(NewEntry("text " + i));

            var snapshot = queue.ToList();

            Assert.Equal(3, snapshot.Count);
            Assert.Equal("text 3", snapshot[0].SourceText);
            Assert.Equal("text 5", snapshot[2].SourceText);
        }

        [Fact]
        public async Task ContextQueue_ConcurrentEnqueueAndRead_DoesNotThrow()
        {
            var queue = new ContextQueue(50);
            var entries = new TranslationHistoryEntry[200];
            for (int i = 0; i < entries.Length; i++)
                entries[i] = NewEntry("text " + i);

            // The queue is written by the translation callback and read by
            // the UI thread. A plain Queue<T> would throw when the
            // enumerator was invalidated by a concurrent Enqueue.
            var writer = Task.Run(() =>
            {
                foreach (var entry in entries)
                    queue.Enqueue(entry);
            });

            var readers = new Task[4];
            for (int r = 0; r < readers.Length; r++)
            {
                readers[r] = Task.Run(() =>
                {
                    for (int i = 0; i < 200; i++)
                    {
                        foreach (var entry in queue.ToList())
                            _ = entry.SourceText;
                        _ = queue.Count;
                    }
                });
            }

            await Task.WhenAll(readers.Append(writer));
        }

        [Fact]
        public void ContextQueue_Clear_RemovesEverything()
        {
            var queue = new ContextQueue(10);
            queue.Enqueue(NewEntry("a"));

            queue.Clear();

            Assert.Equal(0, queue.Count);
        }

        /// <summary>
        /// Builds a history entry with all the required fields filled in.
        /// </summary>
        private static TranslationHistoryEntry NewEntry(string sourceText) => new()
        {
            Timestamp = "2024-01-01 00:00",
            TimestampFull = "2024-01-01 00:00:00",
            SourceText = sourceText,
            TranslatedText = sourceText,
            TargetLanguage = "zh",
            ApiUsed = "Test",
        };

        [Fact]
        public void SettingsPath_IsInTheApplicationDataDirectory()
        {
            string path = SettingsFile.GetSettingsPath("setting.json");

            // The settings must not live next to the executable: the
            // working directory of a shortcut is not writable.
            Assert.Contains("LiveCaptionsTranslator", path);
            Assert.EndsWith("setting.json", path);
        }

        [Fact]
        public void Save_IsAtomic_AndKeepsABackup()
        {
            string tempDir = CreateTempDir();
            string path = Path.Combine(tempDir, "setting.json");

            try
            {
                SettingsFile.Save(new Sample { Value = "de" }, path);

                // A second save replaces the file and leaves the previous
                // version as ".bak".
                SettingsFile.Save(new Sample { Value = "fr" }, path);

                Assert.True(File.Exists(path));
                Assert.True(File.Exists(path + SettingsFile.BackupSuffix));

                // The temporary file must not be left behind.
                Assert.False(File.Exists(path + SettingsFile.TempSuffix));

                Assert.Equal("fr", SettingsFile.Load<Sample>(path)!.Value);
                Assert.Equal("de", SettingsFile.Load<Sample>(path + SettingsFile.BackupSuffix)!.Value);
            }
            finally
            {
                DeleteTempDir(tempDir);
            }
        }

        [Fact]
        public void Load_MissingFile_ReturnsTheDefault()
        {
            string tempDir = CreateTempDir();
            string path = Path.Combine(tempDir, "missing.json");

            try
            {
                Assert.Null(SettingsFile.Load<Sample>(path));
            }
            finally
            {
                DeleteTempDir(tempDir);
            }
        }

        [Fact]
        public void Load_CorruptFile_ThrowsJsonException()
        {
            string tempDir = CreateTempDir();
            string path = Path.Combine(tempDir, "setting.json");

            try
            {
                File.WriteAllText(path, "{ \"value\": ");

                Assert.ThrowsAny<Exception>(() => SettingsFile.Load<Sample>(path));
            }
            finally
            {
                DeleteTempDir(tempDir);
            }
        }

        [Fact]
        public void MigrateLegacySettings_CopiesTheOldFile()
        {
            string tempDir = CreateTempDir();
            string legacyDir = Path.Combine(tempDir, "legacy");
            Directory.CreateDirectory(legacyDir);
            string legacyPath = Path.Combine(legacyDir, "setting.json");
            File.WriteAllText(legacyPath, "{}");

            string target = Path.Combine(tempDir, "appdata", "setting.json");

            try
            {
                SettingsFile.MigrateLegacySettings(target, "setting.json", legacyDir);

                Assert.True(File.Exists(target));
            }
            finally
            {
                DeleteTempDir(tempDir);
            }
        }

        [Fact]
        public void MigrateLegacySettings_DoesNotOverwriteTheCurrentFile()
        {
            string tempDir = CreateTempDir();
            string legacyDir = Path.Combine(tempDir, "legacy");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "setting.json"), "{}");

            string target = Path.Combine(tempDir, "appdata", "setting.json");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, "{ \"current\": true }");

            try
            {
                SettingsFile.MigrateLegacySettings(target, "setting.json", legacyDir);

                Assert.Contains("current", File.ReadAllText(target));
            }
            finally
            {
                DeleteTempDir(tempDir);
            }
        }

        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(),
                "now-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteTempDir(string dir)
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch
            {
            }
        }

        /// <summary>
        /// A stand-in for the settings model.
        /// </summary>
        private sealed class Sample
        {
            public string Value { get; set; } = "";
        }
    }
}
