using System;
using System.Runtime.InteropServices;
using System.Threading;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Reproduces the crash that happens when a second clipboard watcher
    /// is created while the first one is still around.
    ///
    /// The window class is registered under a fixed, global name
    /// ("NowClipboardListener"), but its window procedure is a delegate
    /// that belongs to one particular instance. The second instance
    /// therefore registers a class whose window procedure points into an
    /// instance that may already be gone - and Windows then calls it.
    /// </summary>
    [Collection("Clipboard")]
    public class ClipboardWatcherLifetimeTests
    {
        [Fact]
        public void CreatingASecondWatcher_DoesNotReuseTheFirstInstancesWindowProcedure()
        {
            // Keep the first watcher alive but do not use it, so that the
            // class is already registered when the second one starts.
            using (var first = new ClipboardWatcher())
            {
                first.Start();
                Thread.Sleep(300);

                using var second = new ClipboardWatcher();
                second.Start();
                Thread.Sleep(300);

                // The second watcher must still work.
                bool wrote = ClipboardWatcher.SetClipboardText(
                    "second watcher " + Guid.NewGuid().ToString("N"));
                Assert.True(wrote);

                Thread.Sleep(800);
            }
        }

        [Fact]
        public void StoppingAWatcher_AndStartingANewOne_DoesNotCrash()
        {
            // This is what the application does when the user switches
            // the "copy to translate" feature off and on again.
            for (int i = 0; i < 3; i++)
            {
                var watcher = new ClipboardWatcher();
                watcher.Start();
                Thread.Sleep(200);
                watcher.Stop();
                watcher.Dispose();
                Thread.Sleep(200);
            }

            // Surviving the loop without a crash is the assertion.
            Assert.True(true);
        }
    }
}
