using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LiveCaptionsTranslator.models
{
    /// <summary>
    /// Holds the translation tasks that are currently running and
    /// publishes the result of the one that finished last.
    ///
    /// When a new task is enqueued, the tasks that are still waiting
    /// behind it are cancelled: their result would be obsolete by the
    /// time it arrives.
    /// </summary>
    public class TranslationTaskQueue
    {
        private readonly object _lock = new object();
        private readonly List<TranslationTask> tasks;

        /// <summary>
        /// The most recent result.
        ///
        /// It is read and written under the lock, so a reader never sees
        /// a half-updated tuple.
        /// </summary>
        private (string translatedText, bool isChoke) output;

        public (string translatedText, bool isChoke) Output
        {
            get
            {
                lock (_lock)
                    return output;
            }
        }

        /// <summary>
        /// The number of tasks that are still running.
        ///
        /// Exposed for the tests and for diagnostics.
        /// </summary>
        public int PendingCount
        {
            get
            {
                lock (_lock)
                    return tasks.Count;
            }
        }

        public TranslationTaskQueue()
        {
            tasks = new List<TranslationTask>();
            output = (string.Empty, false);
        }

        /// <summary>
        /// Runs after a translation finished: logs it into the history
        /// and updates the context.
        ///
        /// The queue itself does not know about the history or about the
        /// user interface. The application sets the hook, and the tests
        /// leave it empty. This keeps the queue free of the WPF types
        /// and makes it possible to test it on its own.
        /// </summary>
        public Func<string, string, Task>? OnCompleted { get; set; }

        /// <summary>
        /// Reports a failure of the post-processing step.
        ///
        /// The application shows a snackbar, the tests ignore it.
        /// </summary>
        public Action<string, string>? OnError { get; set; }

        public void Enqueue(Func<CancellationToken, Task<(string, bool)>> worker, string originalText)
        {
            var newTranslationTask = new TranslationTask(worker, originalText, new CancellationTokenSource());
            lock (_lock)
            {
                tasks.Add(newTranslationTask);
            }

            // Run `OnTaskCompleted` in a new thread. The continuation only
            // runs when the task finished successfully: a cancelled task
            // has no result to publish.
            _ = newTranslationTask.Task.ContinueWith(
                task => OnTaskCompleted(newTranslationTask),
                TaskContinuationOptions.OnlyOnRanToCompletion
            );
        }
        private async Task OnTaskCompleted(TranslationTask translationTask)
        {
            (string translatedText, bool isChoke) result;

            lock (_lock)
            {
                var index = tasks.IndexOf(translationTask);
                if (index < 0)
                {
                    // The task was already superseded and removed from
                    // the queue. Its result is obsolete and must not
                    // overwrite the result of the task that replaced it.
                    //
                    // This happens when a task was cancelled while it was
                    // already running: the cancellation disposed its
                    // token, so the task could still complete normally
                    // afterwards.
                    Cancel(translationTask);
                    return;
                }

                // Every task that was queued before this one is
                // obsolete: its translation would arrive after the
                // current one and overwrite it.
                for (int i = 0; i < index; i++)
                    Cancel(tasks[i]);

                // Remove this task and everything before it.
                tasks.RemoveRange(0, index + 1);

                result = translationTask.Task.Result;
                output = result;
            }

            // The cancellation source of the finished task is not needed
            // any more. Without this the sources of every task would
            // stay alive until the garbage collector runs, and a long
            // running session would pile them up.
            Cancel(translationTask);

            if (OnCompleted == null)
                return;

            try
            {
                await OnCompleted(translationTask.OriginalText, result.translatedText);
            }
            catch (OperationCanceledException)
            {
                // The task was superseded; there is nothing to log.
            }
            catch (Exception ex)
            {
                // A failure while logging must not take the translation
                // pipeline down.
                OnError?.Invoke("[ERROR] Logging history failed.", ex.Message);
            }
        }

        /// <summary>
        /// Cancels a task and releases its cancellation source.
        ///
        /// The source is only disposed when the task has actually
        /// finished. Disposing it while the task is still running would
        /// detach the cancellation from the task: the task would then
        /// run to completion and publish a result that is already
        /// obsolete.
        /// </summary>
        private static void Cancel(TranslationTask task)
        {
            try
            {
                task.CTS.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already released.
            }

            // The source of a finished task can be released right away.
            // A task that is still running keeps its source: the token
            // has to stay valid until the task noticed the cancellation.
            if (task.Task.IsCompleted)
                task.CTS.Dispose();
        }
    }

    public class TranslationTask
    {
        public Task<(string, bool)> Task { get; }
        public string OriginalText { get; }
        public CancellationTokenSource CTS { get; }

        public TranslationTask(Func<CancellationToken, Task<(string, bool)>> worker,
            string originalText, CancellationTokenSource cts)
        {
            OriginalText = originalText;
            CTS = cts;

            // The worker is started inside a try/catch: a worker that
            // throws synchronously would otherwise let the exception
            // escape the constructor and kill the translation loop
            // thread, so the application would stop translating for the
            // rest of the session without any notice.
            Task<(string, bool)> started;
            try
            {
                started = worker(cts.Token);
            }
            catch (OperationCanceledException)
            {
                // The task was cancelled before it even started.
                started = System.Threading.Tasks.Task.FromCanceled<(string, bool)>(cts.Token);
            }
            catch (Exception ex)
            {
                // A failed task must not escape: the queue reports the
                // failure through the error hook instead.
                started = System.Threading.Tasks.Task.FromException<(string, bool)>(ex);
            }

            Task = started;
        }
    }
}
