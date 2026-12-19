using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Bonsai.ClaudeCode.Terminal;

namespace Bonsai.ClaudeCode
{
    /// <summary>
    /// Represents the Claude Code panel: an embedded terminal running the Claude Code command
    /// line interface under a toolbar, connected to the IDE bridge hosted by the editor and
    /// following the editor color theme.
    /// </summary>
    class ClaudeCodeView : UserControl
    {
        const string SsePortVariable = "CLAUDE_CODE_SSE_PORT";
        const string IdeIntegrationVariable = "ENABLE_IDE_INTEGRATION";
        const string InterruptSequence = "\u0003";
        const int StatusInterval = 500;
        const int BusyInterval = 1000;
        static readonly string[] InheritedSessionVariables = new[]
        {
            "CLAUDECODE",
            "CLAUDE_CODE_SESSION_ID",
            "CLAUDE_CODE_CHILD_SESSION",
            "CLAUDE_CODE_MESSAGING_SOCKET",
            "CLAUDE_CODE_MESSAGING_TOKEN",
            "CLAUDE_CODE_ENTRYPOINT"
        };

        readonly int? bridgePort;
        readonly Func<bool> isConnected;
        readonly ClaudePanelToolbar toolbar;
        readonly TerminalControl terminal;
        readonly Label messageLabel;
        readonly Timer statusTimer;
        int lastOutputTicks;
        bool sessionActive;
        string sessionId;
        string sessionFolder;

        /// <summary>
        /// Initializes a new instance of the <see cref="ClaudeCodeView"/> class, using the dark
        /// theme until <see cref="ApplyTheme"/> is called.
        /// </summary>
        /// <param name="bridgePort">
        /// The port of the IDE bridge hosted by the editor, or <see langword="null"/> if the
        /// bridge is not running.
        /// </param>
        /// <param name="toolbar">The model of the panel toolbar, owned by the plugin.</param>
        /// <param name="isConnected">
        /// Reads whether a Claude Code session is connected to the editor bridge, or
        /// <see langword="null"/> if there is no bridge.
        /// </param>
        public ClaudeCodeView(int? bridgePort, ClaudePanelToolbar toolbar, Func<bool> isConnected)
        {
            this.bridgePort = bridgePort;
            this.toolbar = toolbar ?? throw new ArgumentNullException(nameof(toolbar));
            this.isConnected = isConnected;
            terminal = new TerminalControl();
            terminal.Dock = DockStyle.Fill;
            terminal.Exited += terminal_Exited;
            terminal.OutputWritten += terminal_OutputWritten;
            terminal.ToolbarItemActivated += terminal_ToolbarItemActivated;
            // Set before the terminal is shown, so the page is measured with the toolbar already
            // in place and the session starts at the size the user sees.
            terminal.SetToolbar(toolbar.Items);
            messageLabel = new Label();
            messageLabel.Dock = DockStyle.Fill;
            messageLabel.TextAlign = ContentAlignment.MiddleCenter;
            messageLabel.Padding = new Padding(16);
            messageLabel.Visible = false;
            Controls.Add(terminal);
            Controls.Add(messageLabel);
            statusTimer = new Timer();
            statusTimer.Interval = StatusInterval;
            statusTimer.Tick += statusTimer_Tick;
            statusTimer.Start();
            ApplyTheme(darkTheme: true);
        }

        /// <summary>
        /// Gets a value indicating whether a Claude Code session is starting or running.
        /// </summary>
        public bool IsSessionActive
        {
            get { return sessionActive; }
        }

        /// <summary>
        /// Gets the id of the conversation the panel started last, or <see langword="null"/> if
        /// it has not started one.
        /// </summary>
        public string SessionId
        {
            get { return sessionId; }
        }

        /// <summary>
        /// Gets the folder the panel started its last session in, or <see langword="null"/> if
        /// it has not started one.
        /// </summary>
        public string SessionFolder
        {
            get { return sessionFolder; }
        }

        /// <summary>
        /// Starts a new Claude Code conversation. See <see cref="StartSession(string)"/>.
        /// </summary>
        public void StartSession()
        {
            StartSession(null);
        }

        /// <summary>
        /// Starts a Claude Code session in the current directory of the editor, which is the
        /// folder of the open workflow, or in the environment root while the editor has no
        /// workflow folder yet (see <see cref="SessionDirectory"/>). The session is pointed at the
        /// editor IDE bridge so it connects automatically. Any session already running in the
        /// panel is replaced.
        /// </summary>
        /// <param name="resumeSessionId">
        /// The id of a conversation to resume, which is the one the panel was running before the
        /// editor restarted, or <see langword="null"/> to start a new conversation with a new id.
        /// </param>
        public void StartSession(string resumeSessionId)
        {
            StartSession(resumeSessionId, null);
        }

        /// <summary>
        /// Starts a Claude Code session as <see cref="StartSession(string)"/> does, with a first
        /// message which Claude Code sends as soon as the session starts.
        /// </summary>
        /// <param name="resumeSessionId">The id of a conversation to resume, or <see langword="null"/>.</param>
        /// <param name="initialPrompt">
        /// The first message of the session, such as the news that a package install has finished,
        /// or <see langword="null"/> to wait for the user.
        /// </param>
        public void StartSession(string resumeSessionId, string initialPrompt)
        {
            var claudePath = ClaudeLocator.FindClaude();
            if (claudePath == null)
            {
                terminal.Visible = false;
                messageLabel.Text = "claude.exe was not found. Install Claude Code or set the " +
                    ClaudeLocator.ExeEnvironmentVariable + " environment variable.";
                messageLabel.Visible = true;
                return;
            }

            // Without a bridge the inherited port is removed, so the session never connects
            // to another IDE, for example a VS Code instance that launched the editor.
            var environment = new Dictionary<string, string>();
            environment[SsePortVariable] = bridgePort.HasValue
                ? bridgePort.Value.ToString(CultureInfo.InvariantCulture)
                : null;
            environment[IdeIntegrationVariable] = "true";

            // A session inheriting these from a Claude Code session that started the editor
            // believes it is a nested child session and, among other things, turns transcript
            // saving off (the CLAUDE_CODE_CHILD_SESSION marker), so they are removed.
            foreach (var variable in InheritedSessionVariables)
            {
                environment[variable] = null;
            }

            messageLabel.Visible = false;
            terminal.Visible = true;
            var workingDirectory = SessionDirectory.Resolve();
            var resume = !string.IsNullOrEmpty(resumeSessionId);
            var id = resume ? resumeSessionId : SessionRestart.NewSessionId();
            var arguments = ClaudeSessionOptions.WithPrompt(
                ClaudeSessionOptions.WithSession(ClaudeSessionOptions.BuildArguments(workingDirectory), id, resume),
                initialPrompt);
            terminal.StartProcess(claudePath, arguments, workingDirectory, environment);
            sessionActive = true;
            sessionId = id;
            sessionFolder = workingDirectory;
        }

        /// <summary>
        /// Shows the new state of one toolbar item.
        /// </summary>
        /// <param name="item">The item to update, or <see langword="null"/> to do nothing.</param>
        public void UpdateToolbarItem(TerminalToolbarItem item)
        {
            if (item != null)
            {
                terminal.SetToolbarItem(item);
            }
        }

        /// <summary>
        /// Moves the keyboard focus into the terminal.
        /// </summary>
        public void FocusTerminal()
        {
            terminal.FocusTerminal();
        }

        /// <summary>
        /// Applies the dark or light terminal theme to match the editor color theme. The toolbar
        /// colors are derived from the terminal colors, so it follows the same switch.
        /// </summary>
        /// <param name="darkTheme">
        /// <see langword="true"/> to apply the dark theme; <see langword="false"/> to apply the
        /// light theme.
        /// </param>
        public void ApplyTheme(bool darkTheme)
        {
            var theme = darkTheme ? TerminalTheme.Dark : TerminalTheme.Light;
            terminal.ApplyTheme(theme);
            BackColor = Color.FromArgb(byte.MaxValue, theme.Background);
            ForeColor = Color.FromArgb(byte.MaxValue, theme.Foreground);
            messageLabel.BackColor = BackColor;
            messageLabel.ForeColor = ForeColor;
        }

        void terminal_ToolbarItemActivated(object sender, TerminalToolbarItemEventArgs e)
        {
            switch (e.Id)
            {
                case ClaudePanelToolbar.NewSessionId:
                    StartSession();
                    break;
                case ClaudePanelToolbar.InterruptId:
                    terminal.SendInput(InterruptSequence);
                    break;
                default:
                    toolbar.Activate(e.Id, e.Checked);
                    break;
            }
        }

        void terminal_OutputWritten(object sender, EventArgs e)
        {
            lastOutputTicks = Environment.TickCount;
        }

        /// <summary>
        /// Follows the state of the session for the status indicator. A session which is working
        /// redraws its spinner continuously, so recent output is what tells the panel it is busy;
        /// nothing else the session does is visible from here.
        /// </summary>
        void statusTimer_Tick(object sender, EventArgs e)
        {
            ClaudeSessionStatus status;
            if (!terminal.IsProcessRunning || isConnected == null || !isConnected())
            {
                status = ClaudeSessionStatus.Disconnected;
            }
            else
            {
                status = Environment.TickCount - lastOutputTicks < BusyInterval
                    ? ClaudeSessionStatus.Busy
                    : ClaudeSessionStatus.Connected;
            }

            UpdateToolbarItem(toolbar.SetStatus(status));
        }

        void terminal_Exited(object sender, EventArgs e)
        {
            sessionActive = false;
        }

        /// <inheritdoc/>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                statusTimer.Stop();
                statusTimer.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
