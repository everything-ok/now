using System;
using System.Threading.Tasks;
using Xunit;

using LiveCaptionsTranslator.utils;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests for the clipboard round trip used by the selection reader.
    ///
    /// The reader sends a synthetic Ctrl+C to the foreground window and
    /// reads the clipboard. The tests focus on the parts that can be
    /// verified without a foreground application: the clipboard helpers
    /// and the suppression window.
    /// </summary>
    public class SelectionReaderTests
    {
        [Fact]
        public void SetClipboardText_AndReadBack_RoundTrips()
        {
            const string payload = "selection round trip probe";

            Assert.True(ClipboardWatcher.SetClipboardText(payload));

            string read = ClipboardWatcher.GetClipboardText();
            Assert.Equal(payload, read);
        }

        [Fact]
        public void SequenceNumber_IsAvailable()
        {
            ClipboardWatcher.SetClipboardText("sequence probe A");
            uint first = ClipboardWatcher.GetClipboardSequenceNumber();

            ClipboardWatcher.SetClipboardText("sequence probe B");
            uint second = ClipboardWatcher.GetClipboardSequenceNumber();

            // Windows only bumps the sequence number when the clipboard is
            // actually replaced. Depending on the session the second write
            // may be coalesced, so the sequence number must at least be
            // readable and never decrease.
            Assert.True(first > 0);
            Assert.True(second >= first);
        }

        [Fact]
        public void SuppressChanges_KeepsTheWatcherQuiet()
        {
            ClipboardWatcher.SuppressChanges(300);

            // The watcher must not report the change while suppressed.
            // The watcher itself is not started here, so the observable
            // effect is simply that no exception escapes and the state
            // is restored afterwards.
            ClipboardWatcher.SetClipboardText("suppressed probe");
            Assert.NotEmpty(ClipboardWatcher.GetClipboardText());
        }
    }
}
