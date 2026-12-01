using System;
using System.Threading;

using LiveCaptionsTranslator.utils;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the global hotkey.
    ///
    /// The hotkey uses the same message-only window mechanism as the
    /// clipboard watcher, so it is exposed to the same class of bugs:
    /// a globally registered window class whose window procedure belongs
    /// to one instance, and a delegate that the garbage collector may
    /// take away while Windows still holds its address.
    /// </summary>
    public class GlobalHotkeyTests
    {
        [Fact]
        public void CreatingSeveralHotkeys_DoesNotCrash()
        {
            // Registering the same class twice must not make the second
            // hotkey reuse the window procedure of the first one.
            for (int i = 0; i < 5; i++)
            {
                using var hotkey = new GlobalHotkey(
                    GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VK_D);
                hotkey.Start();
                Thread.Sleep(150);
            }
        }

        [Fact]
        public void StopAndDispose_LeavesNoWindowBehind()
        {
            var hotkey = new GlobalHotkey(
                GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VK_D);
            hotkey.Start();

            hotkey.Stop();
            hotkey.Dispose();

            Assert.False(hotkey.IsRunning);
        }

        [Fact]
        public void Start_AfterStop_ReturnsFalse()
        {
            var hotkey = new GlobalHotkey(
                GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VK_D);
            hotkey.Start();
            hotkey.Stop();

            // A thread can only be started once, so the caller has to be
            // told instead of getting an exception.
            Assert.False(hotkey.Start());
        }

        [Fact]
        public void Stop_Twice_IsHarmless()
        {
            var hotkey = new GlobalHotkey(
                GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VK_D);
            hotkey.Start();

            hotkey.Stop();
            hotkey.Stop();
            hotkey.Dispose();
        }

        [Fact]
        public void Dispose_WithoutStart_IsHarmless()
        {
            var hotkey = new GlobalHotkey(
                GlobalHotkey.ModControl | GlobalHotkey.ModAlt, GlobalHotkey.VK_D);
            hotkey.Dispose();
        }
    }
}
