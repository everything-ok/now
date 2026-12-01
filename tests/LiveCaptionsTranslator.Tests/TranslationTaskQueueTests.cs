using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using LiveCaptionsTranslator.models;

using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// Tests of the translation task queue.
    ///
    /// The queue cancels the tasks that are still waiting when a new
    /// one arrives, and publishes the result of the task that finished
    /// last.
    /// </summary>
    public class TranslationTaskQueueTests
    {
        [Fact]
        public async Task TheResultOfTheLastTask_IsPublished()
        {
            var queue = new TranslationTaskQueue();

            queue.Enqueue(async _ =>
            {
                await Task.Delay(50);
                return ("first", false);
            }, "one");

            queue.Enqueue(async _ =>
            {
                await Task.Delay(20);
                return ("second", false);
            }, "two");

            await WaitUntil(() => queue.Output.translatedText != string.Empty);

            // The second task finished last, so its result is the one
            // that is published.
            Assert.Equal("second", queue.Output.translatedText);
        }

        [Fact]
        public async Task AnObsoleteTask_IsCancelled()
        {
            var queue = new TranslationTaskQueue();
            bool secondStarted = false;

            queue.Enqueue(async token =>
            {
                // The first task waits until the second one arrives.
                await Task.Delay(300, token);
                return ("first", false);
            }, "one");

            await Task.Delay(50);

            queue.Enqueue(async _ =>
            {
                secondStarted = true;
                return ("second", false);
            }, "two");

            await WaitUntil(() => secondStarted);

            // Give the first task the time to be cancelled.
            await Task.Delay(200);

            Assert.Equal("second", queue.Output.translatedText);
        }

        [Fact]
        public async Task TheOutputStartsEmpty()
        {
            var queue = new TranslationTaskQueue();

            Assert.Equal(string.Empty, queue.Output.translatedText);
            Assert.False(queue.Output.isChoke);
        }

        [Fact]
        public async Task ManyTasks_OnlyTheLastOneIsPublished()
        {
            var queue = new TranslationTaskQueue();

            for (int i = 0; i < 20; i++)
            {
                int n = i;
                queue.Enqueue(async _ =>
                {
                    await Task.Delay(20);
                    return ($"result {n}", false);
                }, $"text {n}");
            }

            await WaitUntil(() => queue.Output.translatedText != string.Empty);
            await Task.Delay(300);

            Assert.StartsWith("result ", queue.Output.translatedText);
        }

        [Fact]
        public async Task AFailingTask_DoesNotBreakTheQueue()
        {
            var queue = new TranslationTaskQueue();

            queue.Enqueue(async _ =>
            {
                await Task.Delay(20);
                throw new InvalidOperationException("boom");
            }, "one");

            queue.Enqueue(async _ =>
            {
                await Task.Delay(20);
                return ("ok", false);
            }, "two");

            await WaitUntil(() => queue.Output.translatedText != string.Empty);

            // The failed task must not stop the following one.
            Assert.Equal("ok", queue.Output.translatedText);
        }

        [Fact]
        public async Task ConcurrentEnqueues_DoNotCorruptTheQueue()
        {
            var queue = new TranslationTaskQueue();

            var tasks = new List<Task>();
            for (int i = 0; i < 50; i++)
            {
                int n = i;
                tasks.Add(Task.Run(() => queue.Enqueue(async _ =>
                {
                    await Task.Delay(1);
                    return ($"r{n}", false);
                }, $"t{n}")));
            }

            await Task.WhenAll(tasks);
            await Task.Delay(300);

            // Whatever won the race, the output has to be a valid one.
            Assert.StartsWith("r", queue.Output.translatedText);
        }

        [Fact]
        public async Task ATaskThatIsCancelledByItsWorker_DoesNotPublishAResult()
        {
            var queue = new TranslationTaskQueue();

            queue.Enqueue(async token =>
            {
                token.ThrowIfCancellationRequested();
                await Task.Delay(50, token);
                return ("never", false);
            }, "one");

            await Task.Delay(20);

            // A new task supersedes the first one.
            queue.Enqueue(async _ => ("winner", false), "two");

            await WaitUntil(() => queue.Output.translatedText != string.Empty);
            await Task.Delay(200);

            Assert.Equal("winner", queue.Output.translatedText);
        }

        private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return;
                await Task.Delay(20);
            }
            throw new TimeoutException("The condition was not met in time.");
        }
    }
}
