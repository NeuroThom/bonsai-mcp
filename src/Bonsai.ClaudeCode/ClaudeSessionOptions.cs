using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace Bonsai.ClaudeCode
{
    /// <summary>
    /// Builds the command line the panel starts Claude Code with, so the session carries the
    /// Bonsai tools and the Bonsai primer and nothing else.
    /// </summary>
    /// <remarks>
    /// A Claude Code session started the ordinary way loads everything the user has set up for
    /// general work: every tool server synced from their account, the instructions those servers
    /// come with, and the tool schemas of each one. None of that is useful inside a workflow
    /// editor, and all of it is paid for in tokens on every request. The panel therefore starts
    /// its session with a tool server configuration of its own and keeps Claude Code from reading
    /// any other, and appends the Bonsai primer to the system prompt so the session starts
    /// knowing how a workflow file is shaped. The Bonsai tool server is marked to load its tools
    /// when the session starts, rather than leaving them behind tool search. Set the
    /// <c>BONSAI_CLAUDE_FULL_ENVIRONMENT</c> environment variable to get the ordinary session back.
    /// </remarks>
    static class ClaudeSessionOptions
    {
        /// <summary>
        /// The environment variable which turns the focused session off, so the panel starts
        /// Claude Code the way a terminal would.
        /// </summary>
        public const string FullEnvironmentVariable = "BONSAI_CLAUDE_FULL_ENVIRONMENT";

        /// <summary>The arguments the panel has always passed, and still passes.</summary>
        public const string IdeArgument = "--ide";

        // ---------------------------------------------------------------------------------------
        // The built-in Claude Code tools the panel keeps. This is the one list to edit, and the
        // only part of this file worth reading, when Claude Code gains a tool or when something
        // turns out to be missing from the panel. A tool not named here is simply absent from the
        // session, so when in doubt add it: a missing tool is a visible failure, while an extra
        // one costs only its description. Names are the ones the session reports for itself.
        //
        // Left out on purpose, each because a workflow editor has no use for it:
        //   Artifact, ArtifactComments, ArtifactData  publishing web pages to claude.ai
        //   Workflow                                  running saved Claude Code workflow scripts
        //   ReportFindings                            the structured report of a review agent
        //   SendFeedback                              sending feedback about Claude Code itself
        //   ScheduleWakeup                            waking the session up later on a timer
        //   ShareOnboardingGuide                      sharing a Claude Code onboarding guide
        //
        // Dropping those takes about 56 KB of tool descriptions out of every request, nearly all
        // of it Artifact. Setting BONSAI_CLAUDE_FULL_ENVIRONMENT brings them all back.
        // ---------------------------------------------------------------------------------------
        public const string PanelTools =
            // the shell, on both the Windows and the POSIX side
            "Bash,PowerShell," +
            // reading and writing the files of the project
            "Read,Write,Edit,NotebookEdit," +
            // finding things in them
            "Glob,Grep," +
            // the web, for Bonsai documentation and package pages
            "WebFetch,WebSearch," +
            // subagents, and the messages which steer and stop them
            "Agent,ListAgents,SendMessage,TaskStop,Monitor," +
            // asking the user, planning with them, and the skills they invoke
            "AskUserQuestion,EnterPlanMode,ExitPlanMode,Skill," +
            // loading the schema of a deferred tool before it is called. The Bonsai tools load up
            // front, but several built-in tools and the tools of the IDE bridge are still deferred
            "ToolSearch," +
            // git worktrees, scheduled agents and ending an unattended session
            "EnterWorktree,ExitWorktree,CronCreate,CronDelete,CronList,EndConversation," +
            // the remaining session plumbing, kept because its absence would surprise
            "DesignSync,PublishPlugin,PushNotification,RemoteTrigger";

        const string PrimerResource = "Bonsai.ClaudeCode.bonsai-primer.md";
        const string SessionFolderName = "Session";
        const string McpConfigFileName = "mcp.json";
        const string PrimerFileName = "bonsai-primer.md";
        const string AlwaysLoadProperty = "alwaysLoad";

        static string primer;

        /// <summary>
        /// Gets the Bonsai primer, which is the same file the knowledge assembly embeds and the
        /// <c>getBonsaiKnowledge</c> tool returns, linked into this assembly so the two cannot
        /// drift apart.
        /// </summary>
        public static string Primer
        {
            get
            {
                if (primer == null)
                {
                    primer = ReadPrimer();
                }

                return primer;
            }
        }

        /// <summary>
        /// Returns whether the value of <see cref="FullEnvironmentVariable"/> asks for the
        /// ordinary session. Anything but an empty value, a zero or a no turns the focusing off,
        /// so a user who sets the variable at all gets what they asked for.
        /// </summary>
        /// <param name="value">The value of the environment variable, which may be null.</param>
        public static bool IsFullEnvironment(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            value = value.Trim();
            return !string.Equals(value, "0", StringComparison.Ordinal)
                && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(value, "no", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Builds the command line for a session started in the specified folder, writing the
        /// tool server configuration and the primer the command line points at. A failure to
        /// write either file leaves the ordinary command line, because a session which starts
        /// without the primer is better than a panel which does not start.
        /// </summary>
        /// <param name="workingDirectory">The folder the session starts in.</param>
        public static string BuildArguments(string workingDirectory)
        {
            if (IsFullEnvironment(Environment.GetEnvironmentVariable(FullEnvironmentVariable)))
            {
                return IdeArgument;
            }

            try
            {
                return WriteSessionFiles(SessionFolder(), BonsaiMcpRegistration.Find(workingDirectory));
            }
            catch (IOException ex)
            {
                Trace.TraceError("{0}", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                Trace.TraceError("{0}", ex);
            }

            return IdeArgument;
        }

        /// <summary>
        /// Writes the tool server configuration and the primer to the specified folder, and
        /// returns the command line which points at them.
        /// </summary>
        /// <param name="folder">The folder to write the two files to.</param>
        /// <param name="server">The definition of the Bonsai tool server, or null if it is registered nowhere.</param>
        internal static string WriteSessionFiles(string folder, JsonNode server)
        {
            Directory.CreateDirectory(folder);
            var mcpConfig = Path.Combine(folder, McpConfigFileName);
            File.WriteAllText(
                mcpConfig,
                BonsaiMcpRegistration.BuildConfiguration(LoadUpFront(server)),
                new UTF8Encoding(false));
            var primerPath = Path.Combine(folder, PrimerFileName);
            File.WriteAllText(primerPath, Primer, new UTF8Encoding(false));
            return BuildArguments(mcpConfig, primerPath);
        }

        /// <summary>
        /// Marks the Bonsai tool server to load its tools when the session starts. Claude Code
        /// otherwise defers the tools of every tool server behind tool search, and the first
        /// request of a conversation is spent fetching them. The mark is the <c>alwaysLoad</c>
        /// field of the server definition, which affects this one server and nothing else. A
        /// definition which already sets the field keeps the value the user gave it.
        /// </summary>
        /// <param name="server">The server definition, or null.</param>
        /// <returns>The same definition, marked when it is an object.</returns>
        internal static JsonNode LoadUpFront(JsonNode server)
        {
            var definition = server as JsonObject;
            if (definition != null && !definition.ContainsKey(AlwaysLoadProperty))
            {
                definition[AlwaysLoadProperty] = true;
            }

            return server;
        }

        /// <summary>
        /// Builds the command line from the paths of the two files it points at.
        /// </summary>
        /// <param name="mcpConfigPath">The tool server configuration to load.</param>
        /// <param name="primerPath">The file holding the text appended to the system prompt.</param>
        public static string BuildArguments(string mcpConfigPath, string primerPath)
        {
            var arguments = new StringBuilder(IdeArgument);
            arguments.Append(" --mcp-config ").Append(Quote(mcpConfigPath));
            arguments.Append(" --strict-mcp-config");
            arguments.Append(" --tools ").Append(Quote(PanelTools));
            // Last, because it takes exactly one value. Both of the options before it accept a
            // list, so a later argument would be read as another item of that list.
            arguments.Append(" --append-system-prompt-file ").Append(Quote(primerPath));
            return arguments.ToString();
        }

        /// <summary>
        /// Adds the conversation id to a command line, right after <see cref="IdeArgument"/>, so
        /// it never follows an option which takes a list of values.
        /// </summary>
        /// <param name="arguments">The command line built by <see cref="BuildArguments(string)"/>.</param>
        /// <param name="sessionId">The id of the conversation, or null to leave the line as it is.</param>
        /// <param name="resume">
        /// <see langword="true"/> to resume the conversation with that id;
        /// <see langword="false"/> to start a new conversation under that id.
        /// </param>
        public static string WithSession(string arguments, string sessionId, bool resume)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return arguments;
            }

            var session = (resume ? "--resume " : "--session-id ") + sessionId;
            if (string.IsNullOrEmpty(arguments))
            {
                return session;
            }

            return arguments.StartsWith(IdeArgument, StringComparison.Ordinal)
                ? IdeArgument + " " + session + arguments.Substring(IdeArgument.Length)
                : session + " " + arguments;
        }

        /// <summary>
        /// Adds a first message to a command line, which Claude Code sends as soon as the session
        /// starts. The message is the last argument and the only one without an option name, and
        /// every command line this class builds ends with an option which takes exactly one value
        /// or none, so the message is never read as one more item of a list.
        /// </summary>
        /// <param name="arguments">The command line built by <see cref="WithSession"/>.</param>
        /// <param name="prompt">The message, or null to leave the line as it is.</param>
        public static string WithPrompt(string arguments, string prompt)
        {
            if (string.IsNullOrEmpty(prompt))
            {
                return arguments;
            }

            var quoted = QuoteArgument(prompt);
            return string.IsNullOrEmpty(arguments) ? quoted : arguments + " " + quoted;
        }

        /// <summary>
        /// Quotes one argument for the Windows command line, so that the program receives it as
        /// one argument exactly as written. A quote inside the text is escaped with a backslash,
        /// and so is every backslash which comes right before a quote, the closing one included.
        /// </summary>
        /// <param name="text">The argument to quote.</param>
        internal static string QuoteArgument(string text)
        {
            var quoted = new StringBuilder("\"");
            var backslashes = 0;
            foreach (var character in text)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }

                if (character == '"')
                {
                    quoted.Append('\\', backslashes * 2 + 1);
                }
                else quoted.Append('\\', backslashes);

                backslashes = 0;
                quoted.Append(character);
            }

            quoted.Append('\\', backslashes * 2);
            quoted.Append('"');
            return quoted.ToString();
        }

        /// <summary>
        /// The folder the session files are written to, one per editor process so two editors
        /// never overwrite each other's files while their sessions are starting.
        /// </summary>
        static string SessionFolder()
        {
            using (var process = Process.GetCurrentProcess())
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Bonsai.ClaudeCode",
                    SessionFolderName,
                    process.Id.ToString(CultureInfo.InvariantCulture));
            }
        }

        static string Quote(string path)
        {
            return "\"" + path + "\"";
        }

        static string ReadPrimer()
        {
            var assembly = typeof(ClaudeSessionOptions).Assembly;
            using (var stream = assembly.GetManifestResourceStream(PrimerResource))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("missing embedded resource " + PrimerResource);
                }

                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd().Trim();
                }
            }
        }
    }
}
