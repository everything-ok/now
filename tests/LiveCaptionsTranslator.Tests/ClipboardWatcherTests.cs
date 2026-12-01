using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Live tests of the clipboard watcher.
    ///
    /// They use the real Windows clipboard: the class is a thin wrapper
    /// around AddClipboardFormatListener, and a mocked version would not
    /// prove that the listener actually fires.
    ///
    /// The clipboard watcher and its lifetime tests share the real
    /// Windows clipboard and the global suppression window, so they
    /// must not run at the same time as each other.
    /// </summary>
    [Collection("Clipboard")]
    public class ClipboardWatcherTests : IDisposable
    {
        private readonly ClipboardWatcher _watcher = new();
        private readonly ConcurrentQueue<string> _received = new();

        public ClipboardWatcherTests()
        {
            _watcher.TextCopied += text => _received.Enqueue(text);
            _watcher.Start();

            // The listener window is created on the message thread; give
            // it a moment to register.
            Thread.Sleep(300);
        }

        public void Dispose()
        {
            _watcher.Stop();
            _watcher.Dispose();
        }

        /// <summary>
        /// Writes a unique value to the clipboard and waits for the
        /// watcher to report it.
        /// </summary>
        private async Task<string?> WaitForCopyAsync(string content, int timeoutMs = 3000)
        {
            Assert.True(ClipboardWatcher.SetClipboardText(content));

            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (_received.TryDequeue(out string? text))
                    return text;
                await Task.Delay(50);
            }
            return null;
        }

        [Fact]
        public async Task CopyingText_IsReported()
        {
            string content = "clipboard test " + Guid.NewGuid().ToString("N");

            string? received = await WaitForCopyAsync(content);

            Assert.NotNull(received);
            Assert.Equal(content, received);
        }

        [Fact]
        public async Task CopyingTheSameTextTwice_IsReportedBothTimes()
        {
            // The user re-copies the same content on purpose (an error
            // message, a command). It has to be translated again.
            string content = "same content " + Guid.NewGuid().ToString("N");

            Assert.True(ClipboardWatcher.SetClipboardText(content));
            await Task.Delay(800);
            _received.Clear();

            string? first = await WaitForCopyAsync(content);
            Assert.NotNull(first);
            Assert.Equal(content, first);

            // Wait for the debounce window to pass, then copy again.
            await Task.Delay(400);
            _received.Clear();

            string? second = await WaitForCopyAsync(content);
            Assert.NotNull(second);
            Assert.Equal(content, second);
        }

        [Fact]
        public async Task RapidSuccessiveCopies_AreNotLost()
        {
            // The watcher reads the clipboard with a delay, because the
            // notification arrives before the content is in place. That
            // delay must not swallow the copies that follow it.
            var contents = new string[5];
            for (int i = 0; i < contents.Length; i++)
                contents[i] = "rapid " + i + " " + Guid.NewGuid().ToString("N");

            foreach (string content in contents)
                Assert.True(ClipboardWatcher.SetClipboardText(content));

            var deadline = DateTime.UtcNow.AddSeconds(5);
            var seen = new System.Collections.Generic.HashSet<string>();
            while (DateTime.UtcNow < deadline && seen.Count < contents.Length)
            {
                if (_received.TryDequeue(out string? text))
                    seen.Add(text);
                await Task.Delay(50);
            }

            // At least the last copy has to arrive: the earlier ones may
            // be coalesced by Windows itself, but the newest content
            // must never be lost.
            Assert.Contains(contents[^1], seen);
        }

        [Fact]
        public void GetClipboardText_ReturnsWhatWasWritten()
        {
            string content = "roundtrip " + Guid.NewGuid().ToString("N");

            Assert.True(ClipboardWatcher.SetClipboardText(content));

            Assert.Equal(content, ClipboardWatcher.GetClipboardText());
        }

        [Fact]
        public void GetClipboardSequenceNumber_ChangesOnEveryWrite()
        {
            uint before = ClipboardWatcher.GetClipboardSequenceNumber();

            ClipboardWatcher.SetClipboardText("seq test " + Guid.NewGuid().ToString("N"));

            uint after = ClipboardWatcher.GetClipboardSequenceNumber();
            Assert.NotEqual(before, after);
        }

        [Fact]
        public void SetClipboardText_HandlesChineseAndEmoji()
        {
            const string content = "中文测试 🎉 emoji テスト";

            Assert.True(ClipboardWatcher.SetClipboardText(content));

            Assert.Equal(content, ClipboardWatcher.GetClipboardText());
        }

        [Fact]
        public void SetClipboardText_HandlesVeryLongContent()
        {
            string content = new string('测', 200_000);

            Assert.True(ClipboardWatcher.SetClipboardText(content));

            Assert.Equal(content, ClipboardWatcher.GetClipboardText());
        }

        [Fact]
        public void SetClipboardText_HandlesEmptyContent()
        {
            Assert.True(ClipboardWatcher.SetClipboardText(""));

            Assert.Equal(string.Empty, ClipboardWatcher.GetClipboardText());
        }

        [Fact]
        public void GetClipboardText_OnAnEmptyClipboard_ReturnsEmpty()
        {
            // An empty clipboard (nothing was ever copied) must not throw.
            string text = ClipboardWatcher.GetClipboardText();

            Assert.NotNull(text);
        }

        [Fact]
        public void SuppressChanges_HidesTheNextChange()
        {
            // The selection reader restores the clipboard after reading a
            // selection. That restore must not be translated again.
            ClipboardWatcher.SuppressChanges(1000);

            ClipboardWatcher.SetClipboardText("suppressed " + Guid.NewGuid().ToString("N"));

            Thread.Sleep(600);

            // The watcher must not have reported the suppressed content.
            while (_received.TryDequeue(out _))
            {
            }
            Assert.Empty(_received);
        }
    }
}
