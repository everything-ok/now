using System.Collections.Generic;

using LiveCaptionsTranslator.models;

namespace LiveCaptionsTranslator.models
{
    /// <summary>
    /// A bounded, thread-safe queue.
    ///
    /// It is used for the translation context, which is written by the
    /// translation callback and read by the UI thread. Every operation
    /// takes a snapshot under the lock, so an enumeration never sees a
    /// queue that is being modified at the same time.
    ///
    /// A plain Queue&lt;T&gt; would not be safe here: Enqueue replaces the
    /// internal array when the queue grows, which invalidates a
    /// concurrent enumerator.
    /// </summary>
    public sealed class ContextQueue
    {
        private readonly Queue<TranslationHistoryEntry> queue = new();
        private readonly int capacity;
        private readonly object gate = new object();

        public ContextQueue(int capacity)
        {
            this.capacity = Math.Max(1, capacity);
        }

        public int Count
        {
            get
            {
                lock (gate)
                    return queue.Count;
            }
        }

        /// <summary>
        /// Appends an entry and drops the oldest one when the queue is
        /// full.
        /// </summary>
        public void Enqueue(TranslationHistoryEntry entry)
        {
            if (entry == null)
                return;

            lock (gate)
            {
                queue.Enqueue(entry);
                while (queue.Count > capacity)
                    queue.Dequeue();
            }
        }

        /// <summary>
        /// Removes the oldest entry and returns it.
        /// </summary>
        public TranslationHistoryEntry? Dequeue()
        {
            lock (gate)
                return queue.Count > 0 ? queue.Dequeue() : null;
        }

        public void Clear()
        {
            lock (gate)
                queue.Clear();
        }

        /// <summary>
        /// A snapshot of the queue, oldest first.
        /// </summary>
        public List<TranslationHistoryEntry> ToList()
        {
            lock (gate)
                return new List<TranslationHistoryEntry>(queue);
        }
    }
}
