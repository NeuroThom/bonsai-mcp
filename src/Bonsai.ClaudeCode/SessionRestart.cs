using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Bonsai.ClaudeCode
{
    /// <summary>
    /// Carries the Claude Code conversation of the panel across an editor restart, such as the
    /// one the editor makes after installing a package or reloading its extensions.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every conversation the panel starts is given its own id with <c>--session-id</c>. When the
    /// editor closes in order to restart, the plugin writes a record holding that id, the folder
    /// the session ran in, the time and whether the panel was showing. When the next editor starts
    /// in the same folder within <see cref="MaxAge"/>, its first session resumes the conversation
    /// with <c>--resume</c> instead of starting a new one, and the panel is shown again if it was
    /// showing. Any other start, and the New session button, begins a fresh conversation.
    /// </para>
    /// <para>
    /// When the editor restarts to install a package the user agreed to, the record also names
    /// the package and its version. The resumed conversation then starts with a message telling
    /// Claude Code whether the package is now in the environment, so it carries on without the
    /// user having to say that the install finished.
    /// </para>
    /// <para>
    /// A record is one small text file under
    /// <c>%LOCALAPPDATA%\Bonsai.ClaudeCode\Restart</c>, named after the folder, so editors in
    /// different folders never share one. A record is deleted when it is used, when it is found
    /// to be too old, and when any record is written while it is too old, so the folder never
    /// holds more than the editors restarting at that moment.
    /// </para>
    /// </remarks>
    static class SessionRestart
    {
        /// <summary>How long a record waits for the editor to come back.</summary>
        public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

        const string RestartFolderName = "Restart";
        const string RecordExtension = ".txt";
        const string SessionIdKey = "sessionId";
        const string FolderKey = "folder";
        const string SavedKey = "savedUtc";
        const string PanelKey = "panelShowing";
        const string InstallPackageIdKey = "installPackageId";
        const string InstallVersionKey = "installVersion";
        const string InstallPackageResult = "InstallPackage";
        const string ConfigurationFileName = "Bonsai.config";
        const int MaxPackageTextLength = 128;
        const string ConfigDirectoryVariable = "CLAUDE_CONFIG_DIR";
        const string TranscriptExtension = ".jsonl";

        /// <summary>The folder the records are kept in.</summary>
        public static string RecordFolder
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Bonsai.ClaudeCode",
                    RestartFolderName);
            }
        }

        /// <summary>
        /// The package configuration of the running editor, which is where the package manager
        /// records every package installed into the environment.
        /// </summary>
        public static string ConfigurationPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ConfigurationFileName); }
        }

        /// <summary>Creates the id of a new conversation, in the form <c>--session-id</c> accepts.</summary>
        public static string NewSessionId()
        {
            return Guid.NewGuid().ToString("D");
        }

        /// <summary>
        /// Returns whether a closing editor is about to restart rather than exit. The editor says
        /// so in the name of its result, which is <c>Exit</c> only when the user really leaves.
        /// </summary>
        /// <param name="editorResult">The name of the editor result, or null when it is unknown.</param>
        public static bool IsRestart(string editorResult)
        {
            return !string.IsNullOrEmpty(editorResult)
                && !string.Equals(editorResult, "Exit", StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns whether a closing editor is about to install a package, which the editor says
        /// in the name of its result.
        /// </summary>
        /// <param name="editorResult">The name of the editor result, or null when it is unknown.</param>
        public static bool IsInstall(string editorResult)
        {
            return string.Equals(editorResult, InstallPackageResult, StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns whether a package id or version holds only the characters the editor accepts in
        /// one: letters, digits, dots, hyphens, underscores and plus signs. Only such text is read
        /// back from a record, so nothing in a record can change the command line of the resumed
        /// session.
        /// </summary>
        /// <param name="text">The package id or version.</param>
        public static bool IsPackageText(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > MaxPackageTextLength)
            {
                return false;
            }

            foreach (var character in text)
            {
                var allowed = character >= '0' && character <= '9'
                    || character >= 'a' && character <= 'z'
                    || character >= 'A' && character <= 'Z'
                    || character == '.' || character == '-' || character == '_' || character == '+';
                if (!allowed)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Builds the message the resumed conversation starts with after a package install. Returns
        /// null when the restart was not a package install, and when the package configuration
        /// cannot be read, because the outcome of the install is then unknown.
        /// </summary>
        /// <param name="record">The record left by the editor which restarted, or null.</param>
        /// <param name="configurationPath">The package configuration of the editor which started.</param>
        public static string CarryOnPrompt(RestartRecord record, string configurationPath)
        {
            if (record == null || !record.HasInstall)
            {
                return null;
            }

            string installedVersion;
            if (!TryReadInstalledVersion(configurationPath, record.InstallPackageId, out installedVersion))
            {
                return null;
            }

            return CarryOnPrompt(record.InstallPackageId, record.InstallVersion, installedVersion);
        }

        /// <summary>
        /// Builds the message for a package install whose outcome is known.
        /// </summary>
        /// <param name="packageId">The package the user agreed to install.</param>
        /// <param name="version">The version the user agreed to install.</param>
        /// <param name="installedVersion">
        /// The version the environment now holds, or null when the package is not installed. A
        /// version which does not look like one is never repeated to Claude Code, and the package
        /// is then reported as installed.
        /// </param>
        internal static string CarryOnPrompt(string packageId, string version, string installedVersion)
        {
            if (installedVersion == null)
            {
                return "The Bonsai editor has restarted, but the package " + packageId + " " + version +
                    " is not in its environment, so the install did not succeed. The package manager may " +
                    "have shown the error. Tell the user, and do not carry on as if the package were installed.";
            }

            if (!IsPackageText(installedVersion) || SameVersion(installedVersion, version))
            {
                return "The package " + packageId + " " + version + " is now installed, and the Bonsai editor " +
                    "has restarted with the workflow open. Carry on with the task from where you left off.";
            }

            return "The Bonsai editor has restarted after installing " + packageId + " " + version +
                ", and its environment now holds version " + installedVersion + " of that package. " +
                "Carry on with the task from where you left off.";
        }

        /// <summary>
        /// Returns whether two package versions are the same version, the way the package manager
        /// compares them. Missing trailing numbers count as zero, so <c>1.0</c> and <c>1.0.0</c> are
        /// the same. The prerelease label is compared without regard to case, and build metadata
        /// after a plus sign is ignored. Text which is not a version is compared as text.
        /// </summary>
        /// <param name="first">The first version.</param>
        /// <param name="second">The second version.</param>
        internal static bool SameVersion(string first, string second)
        {
            var normalizedFirst = NormalizeVersion(first);
            var normalizedSecond = NormalizeVersion(second);
            if (normalizedFirst == null || normalizedSecond == null)
            {
                return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
            }

            return string.Equals(normalizedFirst, normalizedSecond, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Writes a package version in one form for every way of writing it, or returns null when
        /// the text is not a version.
        /// </summary>
        static string NormalizeVersion(string version)
        {
            if (string.IsNullOrEmpty(version))
            {
                return null;
            }

            var metadata = version.IndexOf('+');
            if (metadata >= 0)
            {
                version = version.Substring(0, metadata);
            }

            var label = string.Empty;
            var prerelease = version.IndexOf('-');
            if (prerelease >= 0)
            {
                label = version.Substring(prerelease + 1);
                version = version.Substring(0, prerelease);
                if (label.Length == 0)
                {
                    return null;
                }
            }

            var parts = version.Split('.');
            if (parts.Length > 4)
            {
                return null;
            }

            var numbers = new long[4];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                {
                    return null;
                }
            }

            var normalized = string.Join(".", numbers);
            return label.Length > 0 ? normalized + "-" + label : normalized;
        }

        /// <summary>
        /// Reads the version of a package from a package configuration file.
        /// </summary>
        /// <param name="configurationPath">The package configuration file.</param>
        /// <param name="packageId">The package to look for, compared without regard to case.</param>
        /// <param name="installedVersion">
        /// The version of the package, or null when the file does not list the package.
        /// </param>
        /// <returns>
        /// <see langword="true"/> if the file was read. <see langword="false"/> if it is missing or
        /// cannot be read, so whether the package is installed is unknown.
        /// </returns>
        internal static bool TryReadInstalledVersion(string configurationPath, string packageId, out string installedVersion)
        {
            installedVersion = null;
            if (string.IsNullOrEmpty(configurationPath) || !File.Exists(configurationPath))
            {
                return false;
            }

            try
            {
                var document = new XmlDocument();
                document.XmlResolver = null;
                document.Load(configurationPath);
                if (document.DocumentElement == null || document.DocumentElement.Name != "PackageConfiguration")
                {
                    return false;
                }

                foreach (XmlElement package in document.SelectNodes("/PackageConfiguration/Packages/Package"))
                {
                    if (string.Equals(package.GetAttribute("id"), packageId, StringComparison.OrdinalIgnoreCase))
                    {
                        installedVersion = package.GetAttribute("version");
                        return true;
                    }
                }

                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (XmlException)
            {
                return false;
            }
        }

        /// <summary>
        /// Decides whether a session starting now in <paramref name="folder"/> resumes the
        /// conversation in <paramref name="record"/>.
        /// </summary>
        /// <param name="record">The record left by the editor which restarted, or null.</param>
        /// <param name="folder">The folder the new session starts in.</param>
        /// <param name="nowUtc">The current time.</param>
        /// <param name="transcriptExists">
        /// Reads whether Claude Code kept a transcript for a session id. A conversation in which
        /// nothing was said has none, and resuming it would fail.
        /// </param>
        /// <returns>The id of the conversation to resume, or null to start a fresh one.</returns>
        public static string Decide(
            RestartRecord record,
            string folder,
            DateTime nowUtc,
            Func<string, bool> transcriptExists)
        {
            if (!IsFresh(record, folder, nowUtc))
            {
                return null;
            }

            return transcriptExists == null || transcriptExists(record.SessionId) ? record.SessionId : null;
        }

        /// <summary>
        /// Returns whether a record was left for <paramref name="folder"/> recently enough to be
        /// used, and names a well formed session id.
        /// </summary>
        public static bool IsFresh(RestartRecord record, string folder, DateTime nowUtc)
        {
            if (record == null || string.IsNullOrEmpty(folder) || string.IsNullOrEmpty(record.Folder))
            {
                return false;
            }

            Guid id;
            if (!Guid.TryParse(record.SessionId, out id))
            {
                return false;
            }

            var age = nowUtc - record.SavedUtc;
            return age >= TimeSpan.Zero
                && age <= MaxAge
                && SessionDirectory.SamePath(SessionDirectory.Normalize(record.Folder), SessionDirectory.Normalize(folder));
        }

        /// <summary>
        /// Writes the record of a restarting editor, replacing any record for the same folder and
        /// deleting records which are too old to be used.
        /// </summary>
        /// <param name="recordFolder">The folder the records are kept in.</param>
        /// <param name="record">The record to write.</param>
        public static void Save(string recordFolder, RestartRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            Directory.CreateDirectory(recordFolder);
            DeleteExpired(recordFolder, record.SavedUtc);
            var text = new StringBuilder();
            text.Append(SessionIdKey).Append('=').AppendLine(record.SessionId);
            text.Append(FolderKey).Append('=').AppendLine(record.Folder);
            text.Append(SavedKey).Append('=').AppendLine(record.SavedUtc.ToString("o", CultureInfo.InvariantCulture));
            text.Append(PanelKey).Append('=').AppendLine(record.PanelShowing ? "true" : "false");
            if (record.HasInstall)
            {
                text.Append(InstallPackageIdKey).Append('=').AppendLine(record.InstallPackageId);
                text.Append(InstallVersionKey).Append('=').AppendLine(record.InstallVersion);
            }

            File.WriteAllText(RecordPath(recordFolder, record.Folder), text.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// Reads the record left for <paramref name="folder"/> without using it up, or returns
        /// null when there is none that is fresh. A record which is too old is deleted.
        /// </summary>
        public static RestartRecord Find(string recordFolder, string folder, DateTime nowUtc)
        {
            var path = RecordPath(recordFolder, folder);
            var record = Read(path);
            if (record != null && !IsFresh(record, folder, nowUtc))
            {
                Delete(path);
                return null;
            }

            return record;
        }

        /// <summary>
        /// Reads and deletes the record left for <paramref name="folder"/>, so that it is used by
        /// one session at most. Returns null when there is none that is fresh.
        /// </summary>
        public static RestartRecord Take(string recordFolder, string folder, DateTime nowUtc)
        {
            var path = RecordPath(recordFolder, folder);
            var record = Read(path);
            Delete(path);
            return record != null && IsFresh(record, folder, nowUtc) ? record : null;
        }

        /// <summary>
        /// Returns whether Claude Code holds a transcript for the specified session, in any of its
        /// project folders. Claude Code writes the transcript only once something has been said.
        /// </summary>
        public static bool TranscriptExists(string sessionId)
        {
            var configDirectory = Environment.GetEnvironmentVariable(ConfigDirectoryVariable);
            if (string.IsNullOrEmpty(configDirectory))
            {
                configDirectory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".claude");
            }

            return TranscriptExists(Path.Combine(configDirectory, "projects"), sessionId);
        }

        /// <summary>The same as <see cref="TranscriptExists(string)"/>, below a given projects folder.</summary>
        internal static bool TranscriptExists(string projectsFolder, string sessionId)
        {
            try
            {
                if (!Directory.Exists(projectsFolder))
                {
                    return false;
                }

                foreach (var project in Directory.EnumerateDirectories(projectsFolder))
                {
                    if (File.Exists(Path.Combine(project, sessionId + TranscriptExtension)))
                    {
                        return true;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (ArgumentException)
            {
            }

            return false;
        }

        /// <summary>
        /// The file holding the record of a folder. The name is a hash of the folder, because a
        /// path cannot be a file name, and the case of the path does not change the name.
        /// </summary>
        internal static string RecordPath(string recordFolder, string folder)
        {
            var key = SessionDirectory.Normalize(folder ?? string.Empty).ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                var name = new StringBuilder();
                for (int i = 0; i < 8; i++)
                {
                    name.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                }

                return Path.Combine(recordFolder, name.ToString() + RecordExtension);
            }
        }

        static RestartRecord Read(string path)
        {
            string[] lines;
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                lines = File.ReadAllLines(path);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                var separator = line.IndexOf('=');
                if (separator > 0)
                {
                    values[line.Substring(0, separator)] = line.Substring(separator + 1);
                }
            }

            string sessionId, folder, saved, panel;
            DateTime savedUtc;
            if (!values.TryGetValue(SessionIdKey, out sessionId) ||
                !values.TryGetValue(FolderKey, out folder) ||
                !values.TryGetValue(SavedKey, out saved) ||
                !DateTime.TryParse(saved, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out savedUtc))
            {
                return null;
            }

            // A record written before installs were noted names no package, and is read as the
            // record of a plain restart.
            string packageId, version;
            values.TryGetValue(PanelKey, out panel);
            values.TryGetValue(InstallPackageIdKey, out packageId);
            values.TryGetValue(InstallVersionKey, out version);
            return new RestartRecord(
                sessionId,
                folder,
                savedUtc.ToUniversalTime(),
                string.Equals(panel, "true", StringComparison.OrdinalIgnoreCase),
                packageId,
                version);
        }

        static void DeleteExpired(string recordFolder, DateTime nowUtc)
        {
            try
            {
                foreach (var path in Directory.GetFiles(recordFolder, "*" + RecordExtension))
                {
                    var record = Read(path);
                    if (record == null || nowUtc - record.SavedUtc > MaxAge)
                    {
                        Delete(path);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        static void Delete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Holds the conversation of the panel as it was when the editor began to close. The record is
    /// written later, when the plugin is disposed, and by then the terminal may already have
    /// reported that the session ended, so nothing is read from the panel at that point.
    /// </summary>
    sealed class RestartCapture
    {
        string sessionId;
        string folder;
        bool panelShowing;
        string installPackageId;
        string installVersion;

        /// <summary>Gets a value indicating whether a conversation was captured.</summary>
        public bool HasConversation
        {
            get { return sessionId != null; }
        }

        /// <summary>
        /// Notes the package the user has just agreed to install, which closes the editor a moment
        /// later. Only a close whose result is a package install carries it into the record.
        /// </summary>
        /// <param name="packageId">The package the user agreed to install.</param>
        /// <param name="version">The version the user agreed to install.</param>
        public void OnInstallAgreed(string packageId, string version)
        {
            installPackageId = packageId;
            installVersion = version;
        }

        /// <summary>
        /// Captures the conversation while the editor is closing. A close which was cancelled, for
        /// example by answering Cancel when the editor asks about unsaved changes, forgets anything
        /// captured before, so a later close starts from nothing. That includes a package the user
        /// agreed to install, because the editor then installs nothing.
        /// </summary>
        /// <param name="cancelled">Whether the close has been cancelled.</param>
        /// <param name="sessionActive">Whether the panel is running a session.</param>
        /// <param name="sessionId">The id of the conversation of that session.</param>
        /// <param name="sessionFolder">The folder the session runs in.</param>
        /// <param name="showing">Whether the panel is on screen.</param>
        public void OnClosing(bool cancelled, bool sessionActive, string sessionId, string sessionFolder, bool showing)
        {
            if (cancelled || !sessionActive || string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(sessionFolder))
            {
                Clear();
                return;
            }

            this.sessionId = sessionId;
            folder = sessionFolder;
            panelShowing = showing;
        }

        /// <summary>Forgets the captured conversation.</summary>
        public void Clear()
        {
            sessionId = null;
            folder = null;
            panelShowing = false;
            installPackageId = null;
            installVersion = null;
        }

        /// <summary>
        /// Returns the record to leave for the next editor, or null when no conversation was captured
        /// or the editor is leaving for good rather than restarting.
        /// </summary>
        /// <param name="editorResult">The name of the editor result, or null when it is unknown.</param>
        /// <param name="nowUtc">The current time.</param>
        public RestartRecord CreateRecord(string editorResult, DateTime nowUtc)
        {
            if (!HasConversation || !SessionRestart.IsRestart(editorResult))
            {
                return null;
            }

            return SessionRestart.IsInstall(editorResult)
                ? new RestartRecord(sessionId, folder, nowUtc, panelShowing, installPackageId, installVersion)
                : new RestartRecord(sessionId, folder, nowUtc, panelShowing);
        }
    }

    /// <summary>
    /// What a restarting editor leaves for the editor which replaces it.
    /// </summary>
    sealed class RestartRecord
    {
        /// <summary>
        /// Initializes the record of an editor which closed to restart for any reason but a
        /// package install.
        /// </summary>
        public RestartRecord(string sessionId, string folder, DateTime savedUtc, bool panelShowing)
            : this(sessionId, folder, savedUtc, panelShowing, null, null)
        {
        }

        /// <summary>
        /// Initializes the record of an editor which closed to install a package. A package id or
        /// version which is missing, or which holds a character no package id or version can,
        /// leaves the record without a package.
        /// </summary>
        public RestartRecord(
            string sessionId,
            string folder,
            DateTime savedUtc,
            bool panelShowing,
            string installPackageId,
            string installVersion)
        {
            SessionId = sessionId;
            Folder = folder;
            SavedUtc = savedUtc;
            PanelShowing = panelShowing;
            if (SessionRestart.IsPackageText(installPackageId) && SessionRestart.IsPackageText(installVersion))
            {
                InstallPackageId = installPackageId;
                InstallVersion = installVersion;
            }
        }

        /// <summary>Gets the id of the conversation to resume.</summary>
        public string SessionId { get; private set; }

        /// <summary>Gets the folder the conversation ran in.</summary>
        public string Folder { get; private set; }

        /// <summary>Gets the time the editor closed.</summary>
        public DateTime SavedUtc { get; private set; }

        /// <summary>Gets a value indicating whether the panel was showing when the editor closed.</summary>
        public bool PanelShowing { get; private set; }

        /// <summary>
        /// Gets the package the editor closed to install, or null when it closed for another reason.
        /// </summary>
        public string InstallPackageId { get; private set; }

        /// <summary>Gets the version of the package the editor closed to install, or null.</summary>
        public string InstallVersion { get; private set; }

        /// <summary>Gets a value indicating whether the editor closed to install a package.</summary>
        public bool HasInstall
        {
            get { return InstallPackageId != null; }
        }
    }
}
