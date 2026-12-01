using System.IO;
using System.Text;
using System.Globalization;
using Microsoft.Data.Sqlite;
using CsvHelper;

using LiveCaptionsTranslator.models;

namespace LiveCaptionsTranslator.utils
{
    public static class SQLiteHistoryLogger
    {
        /// <summary>
        /// The directory that holds the history database.
        ///
        /// The logger uses <see cref="SettingsFile.AppDataDirectory"/>
        /// instead of the setting model, so that it can be tested
        /// without pulling in the translation engines and the WPF types.
        /// </summary>
        public static string AppDataDirectory => SettingsFile.AppDataDirectory;

        /// <summary>
        /// The history database lives in the application data directory,
        /// not next to the executable: the current working directory is
        /// not predictable when the program is started from a shortcut or
        /// a taskbar entry, and it may not even be writable.
        /// </summary>
        public static readonly string CONNECTION_STRING =
            $"Data Source={Path.Combine(AppDataDirectory, "translation_history.db")};";

        /// <summary>
        /// The name of the database file inside the application data
        /// directory.
        ///
        /// The tests use a separate file so that they never touch the
        /// history of the user who is running them.
        /// </summary>
        private static string _databaseFileName = "translation_history.db";

        /// <summary>
        /// Points the logger at a different database file. Only meant for
        /// the tests.
        /// </summary>
        public static void UseDatabaseFile(string fileName)
        {
            _databaseFileName = fileName;
            lock (_connectionLock)
            {
                _sharedConnection?.Dispose();
                _sharedConnection = null;
            }
        }

        private static string ConnectionString =>
            $"Data Source={Path.Combine(AppDataDirectory, _databaseFileName)};";

        private static SqliteConnection? _sharedConnection;
        private static readonly object _connectionLock = new object();

        /// <summary>
        /// Serialises the database access.
        ///
        /// A single SqliteConnection cannot execute two commands at the
        /// same time: the reader of one command and the writer of
        /// another would interleave on the same connection and corrupt
        /// the result. The history is written by the translation pipeline
        /// and read by the history page at the same time, so all access
        /// goes through this gate.
        /// </summary>
        private static readonly SemaphoreSlim _databaseGate = new(1, 1);

        static SQLiteHistoryLogger()
        {
            InitializeDatabase();
        }

        /// <summary>
        /// Creates the table if it does not exist yet.
        ///
        /// The schema is created together with the connection, so that a
        /// new database file is always usable. Doing it only once in the
        /// static constructor left a freshly opened file without any
        /// table, and the first write failed with "no such table".
        ///
        /// The caller has to hold the connection lock.
        /// </summary>
        private static void EnsureSchema(SqliteConnection connection)
        {
            using var command = new SqliteCommand(@"
                CREATE TABLE IF NOT EXISTS TranslationHistory (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp TEXT,
                    SourceText TEXT,
                    TranslatedText TEXT,
                    TargetLanguage TEXT,
                    ApiUsed TEXT
                );", connection);
            command.ExecuteNonQuery();
        }

        private static void InitializeDatabase()
        {
            GetConnection();
        }

        private static SqliteConnection GetConnection()
        {
            lock (_connectionLock)
            {
                if (_sharedConnection == null)
                {
                    // The database file lives in the application data
                    // directory, which may not exist yet.
                    Directory.CreateDirectory(AppDataDirectory);
                    _sharedConnection = new SqliteConnection(ConnectionString);
                    _sharedConnection.Open();
                    EnsureSchema(_sharedConnection);
                }
                else if (_sharedConnection.State != System.Data.ConnectionState.Open)
                {
                    try
                    {
                        _sharedConnection.Open();
                    }
                    catch
                    {
                        _sharedConnection.Dispose();
                        _sharedConnection = new SqliteConnection(ConnectionString);
                        _sharedConnection.Open();
                        EnsureSchema(_sharedConnection);
                    }
                }

                return _sharedConnection;
            }
        }

        /// <summary>
        /// Runs a database operation while holding the database gate.
        /// </summary>
        private static async Task<T> ExecuteAsync<T>(
            Func<SqliteConnection, Task<T>> operation, CancellationToken token)
        {
            await _databaseGate.WaitAsync(token);
            try
            {
                return await operation(GetConnection());
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task LogTranslation(string sourceText, string translatedText,
            string targetLanguage, string apiUsed, CancellationToken token = default)
        {
            string insertQuery = @"
                INSERT INTO TranslationHistory (Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed)
                VALUES (@Timestamp, @SourceText, @TranslatedText, @TargetLanguage, @ApiUsed)";

            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand(insertQuery, GetConnection()))
                {
                    command.Parameters.AddWithValue("@Timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    command.Parameters.AddWithValue("@SourceText", sourceText);
                    command.Parameters.AddWithValue("@TranslatedText", translatedText);
                    command.Parameters.AddWithValue("@TargetLanguage", targetLanguage);
                    command.Parameters.AddWithValue("@ApiUsed", apiUsed);
                    await command.ExecuteNonQueryAsync(token);
                }
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task<(List<TranslationHistoryEntry>, int)> LoadHistoryAsync(
            int page, int maxRow, string searchText, CancellationToken token = default)
        {
            // The migration of the old timestamp format needs the
            // database gate, so it must never run while the gate is
            // held. The query is therefore split into two steps: the
            // inner one runs under the gate and reports whether a
            // migration is needed, the outer one performs it and then
            // repeats the query.
            var result = await LoadHistoryCoreAsync(page, maxRow, searchText, token);
            if (!result.NeedsMigration)
                return (result.History, result.MaxPage);

            await MigrateOldTimestampFormat(token);

            result = await LoadHistoryCoreAsync(page, maxRow, searchText, token);
            return (result.History, result.MaxPage);
        }

        /// <summary>
        /// Builds the LIKE pattern for the search box.
        ///
        /// The search text is used literally: the LIKE wildcards ("%"
        /// and "_") in the text would otherwise match far more than the
        /// user asked for. A search for "100%" has to find the literal
        /// text "100%" and not "100" followed by anything.
        ///
        /// The escape character is a backslash, and it is declared in the
        /// query with "ESCAPE '\'".
        /// </summary>
        private static string BuildLikePattern(string searchText)
        {
            if (string.IsNullOrEmpty(searchText))
                return "%";

            var escaped = new System.Text.StringBuilder(searchText.Length + 2);
            foreach (char c in searchText)
            {
                if (c == '%' || c == '_' || c == '\\')
                    escaped.Append('\\');
                escaped.Append(c);
            }
            return "%" + escaped + "%";
        }

        /// <summary>
        /// The result of one pass over the history.
        /// </summary>
        private readonly struct HistoryQueryResult
        {
            public HistoryQueryResult(List<TranslationHistoryEntry> history, int maxPage, bool needsMigration)
            {
                History = history;
                MaxPage = maxPage;
                NeedsMigration = needsMigration;
            }

            public List<TranslationHistoryEntry> History { get; }
            public int MaxPage { get; }
            public bool NeedsMigration { get; }
        }

        private static async Task<HistoryQueryResult> LoadHistoryCoreAsync(
            int page, int maxRow, string searchText, CancellationToken token)
        {
            bool needMigration = false;
            await _databaseGate.WaitAsync(token);
            try
            {
                var history = new List<TranslationHistoryEntry>();
                int totalCount = 0;

                // The page size comes from the user interface, but it
                // must not be able to break the query: a page size of
                // zero divided the row count by zero, and the
                // conversion of the resulting infinity into an integer
                // threw an OverflowException that emptied the history
                // page.
                int pageSize = Math.Max(1, maxRow);

                using (var command = new SqliteCommand(@"
                    SELECT COUNT(*)
                    FROM TranslationHistory
                    WHERE SourceText LIKE @search ESCAPE '\' OR TranslatedText LIKE @search ESCAPE '\'", GetConnection()))

                {
                    command.Parameters.AddWithValue("@search", BuildLikePattern(searchText));
                    totalCount = Convert.ToInt32(await command.ExecuteScalarAsync(token));
                }

                // 计算最大页数，至少为 1
                int maxPage = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
                int offset = Math.Max(0, (page - 1) * pageSize);

                using (var command = new SqliteCommand(@"
                    SELECT Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed
                    FROM TranslationHistory
                    WHERE SourceText LIKE @search ESCAPE '\' OR TranslatedText LIKE @search ESCAPE '\'
                    ORDER BY Timestamp DESC
                    LIMIT @maxRow OFFSET @offset", GetConnection()))

                {
                    command.Parameters.AddWithValue("@search", BuildLikePattern(searchText));
                    command.Parameters.AddWithValue("@maxRow", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    using (var reader = await command.ExecuteReaderAsync(token))
                    {
                        while (await reader.ReadAsync(token))
                        {
                            string unixTime = reader.GetString(reader.GetOrdinal("Timestamp"));
                            DateTime localTime;
                            try
                            {
                                localTime = DateTimeOffset.FromUnixTimeSeconds((long)Convert.ToDouble(unixTime)).LocalDateTime;
                            }
                            catch (Exception)
                            {
                                // The timestamp is in the old format and has
                                // to be migrated.
                                //
                                // The migration needs the database gate
                                // itself, so it must not run while the
                                // gate is held: a SemaphoreSlim cannot be
                                // taken twice, and waiting for it here
                                // would deadlock the application for
                                // good. The gate is therefore released
                                // first, the migration runs, and the query
                                // is then repeated.
                                needMigration = true;
                                break;
                            }
                            history.Add(new TranslationHistoryEntry
                            {
                                Timestamp = localTime.ToString("yyyy-MM-dd HH:mm"),
                                TimestampFull = localTime.ToString("yyyy-MM-dd HH:mm:ss"),
                                SourceText = reader.GetString(reader.GetOrdinal("SourceText")),
                                TranslatedText = reader.GetString(reader.GetOrdinal("TranslatedText")),
                                TargetLanguage = reader.GetString(reader.GetOrdinal("TargetLanguage")),
                                ApiUsed = reader.GetString(reader.GetOrdinal("ApiUsed"))
                            });
                        }
                    }
                }
                return new HistoryQueryResult(history, maxPage, needMigration);
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task ClearHistory(CancellationToken token = default)
        {
            string selectQuery = "DELETE FROM TranslationHistory; DELETE FROM sqlite_sequence WHERE NAME='TranslationHistory'";
            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand(selectQuery, GetConnection()))
                {
                    await command.ExecuteNonQueryAsync(token);
                }
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task<string> LoadLastSourceText(CancellationToken token = default)
        {
            string selectQuery = @"
                SELECT SourceText
                FROM TranslationHistory
                ORDER BY Id DESC
                LIMIT 1";

            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand(selectQuery, GetConnection()))
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    if (await reader.ReadAsync(token))
                        return reader.GetString(reader.GetOrdinal("SourceText"));
                    else
                        return string.Empty;
                }
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task<TranslationHistoryEntry?> LoadLastTranslation(CancellationToken token = default)
        {
            string selectQuery = @"
                SELECT Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed
                FROM TranslationHistory
                ORDER BY Id DESC
                LIMIT 1";

            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand(selectQuery, GetConnection()))
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    if (await reader.ReadAsync(token))
                    {
                        string unixTime = reader.GetString(reader.GetOrdinal("Timestamp"));
                        DateTime localTime = DateTimeOffset.FromUnixTimeSeconds((long)Convert.ToDouble(unixTime)).LocalDateTime;
                        return new TranslationHistoryEntry
                        {
                            Timestamp = localTime.ToString("yyyy-MM-dd HH:mm"),
                            TimestampFull = localTime.ToString("yyyy-MM-dd HH:mm:ss"),
                            SourceText = reader.GetString(reader.GetOrdinal("SourceText")),
                            TranslatedText = reader.GetString(reader.GetOrdinal("TranslatedText")),
                            TargetLanguage = reader.GetString(reader.GetOrdinal("TargetLanguage")),
                            ApiUsed = reader.GetString(reader.GetOrdinal("ApiUsed"))
                        };
                    }
                    return null;
                }
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task DeleteLastTranslation(CancellationToken token = default)
        {
            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand(@"
                    DELETE FROM TranslationHistory
                    WHERE Id IN (SELECT Id FROM TranslationHistory ORDER BY Id DESC LIMIT 1)",
                    GetConnection()))
                {
                    await command.ExecuteNonQueryAsync(token);
                }
            }
            finally
            {
                _databaseGate.Release();
            }
        }

        public static async Task ExportToCSV(string filePath, CancellationToken token = default)
        {
            var history = new List<TranslationHistoryEntry>();

            string selectQuery = @"
                SELECT Timestamp, SourceText, TranslatedText, TargetLanguage, ApiUsed
                FROM TranslationHistory
                ORDER BY Timestamp DESC";

            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand(selectQuery, GetConnection()))
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        string unixTime = reader.GetString(reader.GetOrdinal("Timestamp"));
                        DateTime localTime = DateTimeOffset.FromUnixTimeSeconds((long)Convert.ToDouble(unixTime)).LocalDateTime;
                        history.Add(new TranslationHistoryEntry
                        {
                            Timestamp = localTime.ToString("yyyy-MM-dd HH:mm:ss"),
                            TimestampFull = localTime.ToString("yyyy-MM-dd HH:mm:ss"),
                            SourceText = reader.GetString(reader.GetOrdinal("SourceText")),
                            TranslatedText = reader.GetString(reader.GetOrdinal("TranslatedText")),
                            TargetLanguage = reader.GetString(reader.GetOrdinal("TargetLanguage")),
                            ApiUsed = reader.GetString(reader.GetOrdinal("ApiUsed"))
                        });
                    }
                }
            }
            finally
            {
                _databaseGate.Release();
            }

            using var writer = new StreamWriter(filePath, false, new UTF8Encoding(true));
            using var csvWriter = new CsvWriter(writer, CultureInfo.InvariantCulture);
            await csvWriter.WriteRecordsAsync(history, token);
        }

        /// <summary>
        /// Converts the old, human readable timestamps into the unix
        /// timestamps the rest of the code expects.
        ///
        /// The whole migration runs under the database gate, because the
        /// update statements use the same shared connection as the
        /// readers. Running them outside the gate would let a reader
        /// and a writer interleave on one connection.
        /// </summary>
        private static async Task MigrateOldTimestampFormat(CancellationToken token = default)
        {
            var records = new List<(long id, string timestamp)>();
            await _databaseGate.WaitAsync(token);
            try
            {
                using (var command = new SqliteCommand("SELECT Id, Timestamp FROM TranslationHistory", GetConnection()))
                using (var reader = await command.ExecuteReaderAsync(token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        long id = reader.GetInt64(reader.GetOrdinal("Id"));
                        string timestamp = reader.GetString(reader.GetOrdinal("Timestamp"));
                        records.Add((id, timestamp));
                    }
                }

                foreach (var (id, timestamp) in records)
                {
                    if (DateTime.TryParse(timestamp, out DateTime dt))
                    {
                        long unixTime = ((DateTimeOffset)dt).ToUnixTimeSeconds();
                        using var updateCommand = new SqliteCommand(
                            "UPDATE TranslationHistory SET Timestamp = @Timestamp WHERE Id = @Id",
                            GetConnection());
                        updateCommand.Parameters.AddWithValue("@Id", id);
                        updateCommand.Parameters.AddWithValue("@Timestamp", unixTime.ToString());
                        await updateCommand.ExecuteNonQueryAsync(token);
                    }
                }
            }
            finally
            {
                _databaseGate.Release();
            }
        }
    }
}