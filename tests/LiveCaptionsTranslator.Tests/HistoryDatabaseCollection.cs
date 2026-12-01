using Xunit;

namespace LiveCaptionsTranslator.Tests
{
    /// <summary>
    /// The history database tests share one static connection, so they
    /// must not run at the same time.
    ///
    /// Without this definition, xUnit treats the collection name as an
    /// unknown collection and still runs the classes in parallel - and
    /// the parallel run made the tests interfere with each other: one
    /// class pointed the logger at its own database file while the
    /// other one was writing to it.
    /// </summary>
    [CollectionDefinition("HistoryDatabase", DisableParallelization = true)]
    public class HistoryDatabaseCollection
    {
    }

    /// <summary>
    /// The clipboard tests share one real Windows clipboard and one set
    /// of global static states (the sequence number and the suppression
    /// window), so they must not run at the same time either.
    ///
    /// The clipboard test "CopyingTheSameTextTwice_IsReportedBothTimes"
    /// failed intermittently: the suppression window that
    /// "SuppressChanges_HidesTheNextChange" sets is global and static,
    /// so a parallel run of the two classes made one test swallow the
    /// other's copy.
    /// </summary>
    [CollectionDefinition("Clipboard", DisableParallelization = true)]
    public class ClipboardCollection
    {
    }
}
