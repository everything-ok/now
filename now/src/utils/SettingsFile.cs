using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// Reads and writes the settings file.
    ///
    /// The logic lives in its own class so that it can be tested without
    /// pulling in the whole application (the settings model depends on
    /// the translation engines and on the WPF types).
    ///
    /// The write is atomic: the file is written to a temporary file first
    /// and then moved into place. A crash halfway through therefore
    /// cannot leave a truncated - and unreadable - settings file behind.
    /// </summary>
    public static class SettingsFile
    {
        /// <summary>
        /// The name of the temporary file used during a write.
        /// </summary>
        public const string TempSuffix = ".tmp";

        /// <summary>
        /// The name of the backup file.
        ///
        /// It holds the previous version of the settings file and is
        /// used to recover from a corrupted file.
        /// </summary>
        public const string BackupSuffix = ".bak";

        /// <summary>
        /// The directory that holds the settings file, the history
        /// database and the downloaded speech recognition model.
        ///
        /// The files must not live next to the executable: the program is
        /// often started from a shortcut, a taskbar entry or a file
        /// manager, and the current working directory is then something
        /// entirely different (often C:\Windows\System32, which is not
        /// writable by a normal user).
        /// </summary>
        public static string AppDataDirectory =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LiveCaptionsTranslator");

        /// <summary>
        /// The full path of the settings file.
        /// </summary>
        public static string GetSettingsPath(string fileName) =>
            Path.Combine(AppDataDirectory, fileName);

        /// <summary>
        /// Writes the object to the file, atomically.
        /// </summary>
        /// <param name="value">The object to write.</param>
        /// <param name="jsonPath">The target path.</param>
        /// <param name="options">
        /// The serialiser options. When null, the default options are
        /// used.
        /// </param>
        public static void Save<T>(T value, string jsonPath, JsonSerializerOptions? options = null)
        {
            string? directory = Path.GetDirectoryName(jsonPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string tempPath = jsonPath + TempSuffix;
            try
            {
                using (FileStream fileStream = File.Open(
                           tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(fileStream, value, options);
                    fileStream.Flush(true);
                }

                // File.Replace keeps the old file as ".bak" and is atomic,
                // but it only works when the target already exists.
                if (File.Exists(jsonPath))
                    File.Replace(tempPath, jsonPath, jsonPath + BackupSuffix, ignoreMetadataErrors: true);
                else
                    File.Move(tempPath, jsonPath);
            }
            catch
            {
                // A leftover temporary file would otherwise be picked up by
                // a later migration.
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                }
                throw;
            }
        }

        /// <summary>
        /// Reads the object from the file.
        /// </summary>
        /// <returns>
        /// The deserialised object, or the default value when the file
        /// does not exist.
        /// </returns>
        public static T? Load<T>(string jsonPath, JsonSerializerOptions? options = null)
        {
            if (!File.Exists(jsonPath))
                return default;

            using FileStream fileStream = File.Open(
                jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return JsonSerializer.Deserialize<T>(fileStream, options);
        }

        /// <summary>
        /// Moves a settings file from an old location into the application
        /// data directory.
        ///
        /// The migration only runs when there is no settings file yet, so
        /// it never overwrites the current settings.
        /// </summary>
        /// <param name="jsonPath">The target path in the app data directory.</param>
        /// <param name="fileName">The file name.</param>
        /// <param name="extraCandidates">
        /// Additional locations to look in. A candidate may be a file
        /// path or a directory; a directory is combined with the file
        /// name. The directory of the executable and the working
        /// directory are always checked.
        /// </param>
        public static void MigrateLegacySettings(
            string jsonPath, string fileName, params string[] extraCandidates)
        {
            if (File.Exists(jsonPath))
                return;

            var candidates = new List<string>
            {
                Path.Combine(AppContext.BaseDirectory, fileName),
                Path.Combine(Directory.GetCurrentDirectory(), fileName),
            };

            foreach (string candidate in extraCandidates)
            {
                if (string.IsNullOrEmpty(candidate))
                    continue;

                // A directory is combined with the file name; a file path
                // is used as it is.
                candidates.Add(Directory.Exists(candidate)
                    ? Path.Combine(candidate, fileName)
                    : candidate);
            }

            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate))
                    continue;

                try
                {
                    // The target directory is derived from the target path,
                    // so a caller can migrate into a directory of its own
                    // (the tests do exactly that).
                    string? targetDirectory = Path.GetDirectoryName(jsonPath);
                    if (!string.IsNullOrEmpty(targetDirectory))
                        Directory.CreateDirectory(targetDirectory);

                    File.Copy(candidate, jsonPath, overwrite: true);

                    // The old file is kept: the user may still be running
                    // an older version, and a failed migration is
                    // recoverable that way.
                    return;
                }
                catch
                {
                    // Try the next candidate.
                }
            }
        }
    }
}
