using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Bonsai.ClaudeCode;
using Bonsai.Design;
using BonsaiMcp.Bridge.Mcp;

[assembly: EditorPlugin(typeof(ClaudeCodePlugin))]

namespace Bonsai.ClaudeCode
{
    /// <summary>
    /// Adds a Claude Code command to the editor Tools menu which toggles a docked panel
    /// running the Claude Code command line interface, and hosts the Claude Code IDE bridge
    /// inside the editor process. The session connects to the bridge, so the open workflow,
    /// and the workflow XML of any selected nodes, is attached to every prompt without any
    /// external daemon.
    /// </summary>
    public class ClaudeCodePlugin : IEditorPlugin
    {
        const string ToolWindowTitle = "Claude Code";

        // Services added to the editor after the plugin extension point are held as delegates
        // and disposables, never as fields of their own types, so this class still loads on
        // editors that predate them.
        Form editorForm;
        Action<string, Control> showToolWindow;
        Action<Control> hideToolWindow;
        IDisposable themeTracker;
        bool darkTheme = true;
        EditorIdeBridge ideBridge;
        IDisposable selectionTracker;
        IDisposable liveWorkflowService;
        IReadOnlyList<ToolDefinition> liveWorkflowTools;
        Func<bool> getAllowEdits;
        Action<bool> setAllowEdits;
        bool allowedEditsOnce;
        bool hasSelection;
        readonly RestartCapture restartCapture = new RestartCapture();
        ClaudePanelToolbar toolbar;
        ToolStripSeparator menuSeparator;
        ToolStripMenuItem claudeMenuItem;
        Action removeToolbarButton;
        Image toolbarImage;
        ClaudePanelCommands commands;
        ClaudeCodeView view;
        Form floatingForm;

        /// <inheritdoc/>
        public void Initialize(IServiceProvider provider)
        {
            if (provider == null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            editorForm = provider.GetService(typeof(ISynchronizeInvoke)) as Form;
            if (editorForm == null)
            {
                return;
            }

            try
            {
                themeTracker = CreateThemeTracker(provider, OnThemeChanged);
            }
            catch (TypeLoadException ex)
            {
                // Editors built before the theme service existed cannot resolve it; the panel
                // then keeps the dark terminal theme.
                Trace.TraceWarning("{0}", ex.Message);
            }

            try
            {
                InitializeToolWindowService(provider);
            }
            catch (TypeLoadException ex)
            {
                // Editors built before the tool window service existed cannot resolve it; the
                // panel then opens in a floating window.
                Trace.TraceWarning("{0}", ex.Message);
            }

            try
            {
                InitializeLiveWorkflowService(provider);
            }
            catch (TypeLoadException ex)
            {
                // Editors built before the workflow editing service existed cannot resolve it; the
                // bridge then serves the IDE protocol alone and live editing is unavailable.
                Trace.TraceWarning("{0}", ex.Message);
            }

            try
            {
                InitializePackageInstaller(provider);
            }
            catch (TypeLoadException ex)
            {
                // Editors built before the package install service existed cannot resolve it, and
                // the bridge then serves no installPackage tool.
                Trace.TraceWarning("{0}", ex.Message);
            }

            try
            {
                ideBridge = new EditorIdeBridge(editorForm, liveWorkflowTools);
            }
            catch (HttpListenerException ex)
            {
                // Without a bridge the terminal still works, only without the editor context.
                Trace.TraceError("{0}", ex);
            }

            if (ideBridge != null)
            {
                try
                {
                    selectionTracker = CreateSelectionTracker(provider, OnSelectionChanged);
                }
                catch (TypeLoadException ex)
                {
                    // Editors built before the selection service existed cannot resolve it;
                    // the bridge then keeps sending the open workflow without a selection.
                    Trace.TraceWarning("{0}", ex.Message);
                }
            }

            // The toolbar model outlives the panel, so the consent state and the context it
            // carries survive closing and reopening the panel.
            toolbar = new ClaudePanelToolbar(getAllowEdits, setAllowEdits);
            editorForm.TextChanged += editorForm_TextChanged;
            UpdateContext();

            // Every command which opens the panel is registered here, so the toolbar button and
            // the menu item are never read for the state of the panel, only drawn from it. The
            // docking system takes the panel off screen without raising anything on it, when the
            // user closes it from its caption and when a theme switch rebuilds the dock layout,
            // so the commands are redrawn whenever the editor goes idle rather than on an event.
            commands = new ClaudePanelCommands(() => IsViewShowing, ShowView, HideView);
            Application.Idle += application_Idle;

            // An editor which closed to restart in this folder a moment ago left its conversation
            // behind, and the panel comes back the way the user left it. Showing it is posted, so
            // it happens once the rest of the plugin, and the editor layout, are in place.
            editorForm.FormClosing += editorForm_FormClosing;
            var restart = SessionRestart.Find(SessionRestart.RecordFolder, SessionDirectory.Resolve(), DateTime.UtcNow);
            if (restart != null && restart.PanelShowing)
            {
                editorForm.BeginInvoke(new Action(ShowRestoredView));
            }

            try
            {
                InitializeToolbarService(provider);
            }
            catch (TypeLoadException ex)
            {
                // Editors built before the toolbar service existed cannot resolve it; the panel
                // is then reached from the Tools menu alone.
                Trace.TraceWarning("{0}", ex.Message);
            }

            var toolsMenu = FindToolsMenu(editorForm);
            if (toolsMenu == null)
            {
                return;
            }

            claudeMenuItem = new ToolStripMenuItem(ToolWindowTitle);
            claudeMenuItem.Click += delegate { commands.Toggle(); };
            menuSeparator = new ToolStripSeparator();
            toolsMenu.DropDownItems.Add(menuSeparator);
            toolsMenu.DropDownItems.Add(claudeMenuItem);
            commands.Add(value => claudeMenuItem.Checked = value);
        }

        // Kept out of line for the same reason as CreateSelectionTracker. The button itself is
        // held as a delegate, never as a field of its own type, for the same reason again.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitializeToolbarService(IServiceProvider provider)
        {
            var toolbarService = provider.GetService(typeof(IEditorToolbarService)) as IEditorToolbarService;
            if (toolbarService == null)
            {
                return;
            }

            toolbarImage = ToolbarIcon.Create();
            var button = toolbarService.AddButton(ToolWindowTitle, toolbarImage, commands.Toggle);
            removeToolbarButton = button.Remove;
            commands.Add(value => button.Checked = value);
        }

        // Kept out of line for the same reason as CreateSelectionTracker.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitializeLiveWorkflowService(IServiceProvider provider)
        {
            var editingService = provider.GetService(typeof(IWorkflowEditingService)) as IWorkflowEditingService;
            if (editingService == null)
            {
                return;
            }

            var service = new LiveWorkflowService(editingService, provider, editorForm);
            liveWorkflowService = service;
            liveWorkflowTools = LiveWorkflowTools.Create(service);
            getAllowEdits = () => service.AllowEdits;
            setAllowEdits = allow => service.AllowEdits = allow;
        }

        // Kept out of line for the same reason as CreateSelectionTracker.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitializePackageInstaller(IServiceProvider provider)
        {
            var installService = provider.GetService(typeof(IPackageInstallService)) as IPackageInstallService;
            if (installService == null)
            {
                return;
            }

            liveWorkflowTools = new LivePackageInstaller(installService, editorForm, restartCapture.OnInstallAgreed)
                .AddTo(liveWorkflowTools);
        }

        /// <summary>
        /// Allows live edits the first time the user opens the panel in this editor, and only then,
        /// so that the choice survives closing the panel but never survives a restart.
        /// </summary>
        void AllowEditsOnce()
        {
            if (setAllowEdits == null || allowedEditsOnce)
            {
                return;
            }

            allowedEditsOnce = true;
            setAllowEdits(true);
        }

        void OnSelectionChanged(string text)
        {
            ideBridge.UpdateSelection(text);
            hasSelection = !string.IsNullOrEmpty(text);
            UpdateContext();
        }

        void editorForm_TextChanged(object sender, EventArgs e)
        {
            UpdateContext();
        }

        /// <summary>
        /// Shows the workflow the session is attached to, and whether a selection is being shared,
        /// in the panel toolbar. This mirrors what the bridge pushes to the session.
        /// </summary>
        void UpdateContext()
        {
            var state = EditorWorkflowState.FromTitle(editorForm.Text, Environment.CurrentDirectory);
            var changed = toolbar.SetContext(state.FileName, hasSelection);
            if (changed != null)
            {
                view?.UpdateToolbarItem(changed);
            }
        }

        // Kept out of line so a missing selection service type surfaces as a TypeLoadException
        // when this method is compiled, inside the caller's try block.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static IDisposable CreateSelectionTracker(IServiceProvider provider, Action<string> selectionChanged)
        {
            var selectionService = provider.GetService(typeof(IWorkflowSelectionService)) as IWorkflowSelectionService;
            if (selectionService == null)
            {
                return null;
            }

            return new WorkflowSelectionTracker(selectionService, provider, selectionChanged);
        }

        // Kept out of line for the same reason as CreateSelectionTracker.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static IDisposable CreateThemeTracker(IServiceProvider provider, Action<bool> themeChanged)
        {
            var themeService = provider.GetService(typeof(IEditorThemeService)) as IEditorThemeService;
            if (themeService == null)
            {
                return null;
            }

            return new EditorThemeTracker(themeService, themeChanged);
        }

        // Kept out of line for the same reason as CreateSelectionTracker.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void InitializeToolWindowService(IServiceProvider provider)
        {
            var toolWindowService = provider.GetService(typeof(IEditorToolWindowService)) as IEditorToolWindowService;
            if (toolWindowService != null)
            {
                showToolWindow = toolWindowService.ShowToolWindow;
                hideToolWindow = toolWindowService.HideToolWindow;
            }
        }

        bool IsSessionConnected()
        {
            return ideBridge != null && ideBridge.ConnectedClientCount > 0;
        }

        void OnThemeChanged(bool dark)
        {
            darkTheme = dark;
            view?.ApplyTheme(dark);
        }

        static ToolStripMenuItem FindToolsMenu(Form form)
        {
            var menuStrip = form.MainMenuStrip;
            if (menuStrip == null)
            {
                menuStrip = form.Controls.OfType<MenuStrip>().FirstOrDefault();
            }

            return menuStrip?.Items.OfType<ToolStripMenuItem>().FirstOrDefault(
                item => item.Text.Replace("&", string.Empty) == "Tools");
        }

        bool IsViewShowing
        {
            get
            {
                // A docked view stays inside its tool window while hidden, or behind another
                // tab, so only its effective visibility tells whether the user can see it.
                return view != null && view.Visible;
            }
        }

        void application_Idle(object sender, EventArgs e)
        {
            commands.Refresh();
        }

        void ShowView()
        {
            AllowEditsOnce();
            // The editor, not the panel, owns the consent state, so the toggle is read back from
            // the service every time the panel is shown rather than assumed.
            var consent = toolbar.Refresh();
            if (view == null)
            {
                view = new ClaudeCodeView(ideBridge?.Port, toolbar, IsSessionConnected);
                view.ApplyTheme(darkTheme);
            }
            else view.UpdateToolbarItem(consent);

            if (!view.IsSessionActive)
            {
                string carryOnPrompt;
                var resumeSessionId = TakeRestartSession(out carryOnPrompt);
                view.StartSession(resumeSessionId, carryOnPrompt);
            }

            if (showToolWindow != null)
            {
                showToolWindow(ToolWindowTitle, view);
            }
            else ShowFloatingForm();

            view.FocusTerminal();
        }

        void ShowRestoredView()
        {
            if (view == null && !editorForm.IsDisposed)
            {
                ShowView();
                commands.Refresh();
            }
        }

        /// <summary>
        /// Returns the conversation the first session of this editor resumes, which is the one an
        /// editor restarting in the same folder left behind, or null to start a fresh one. The
        /// record is used up here, so every later session, the New session button included, is
        /// a fresh conversation.
        /// </summary>
        /// <param name="carryOnPrompt">
        /// The first message of the resumed conversation when the editor restarted to install a
        /// package, which tells Claude Code how the install went, or null.
        /// </param>
        static string TakeRestartSession(out string carryOnPrompt)
        {
            var folder = SessionDirectory.Resolve();
            var now = DateTime.UtcNow;
            var record = SessionRestart.Take(SessionRestart.RecordFolder, folder, now);
            var sessionId = SessionRestart.Decide(record, folder, now, SessionRestart.TranscriptExists);
            carryOnPrompt = sessionId != null
                ? SessionRestart.CarryOnPrompt(record, SessionRestart.ConfigurationPath)
                : null;
            return sessionId;
        }

        void editorForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            // Read here, while the editor and the session are still running. By the time the plugin
            // is disposed the window may already be gone, and the terminal may have reported the end
            // of the session. The editor has already asked about unsaved changes when this runs, so
            // a close the user cancelled is known here and leaves nothing captured.
            restartCapture.OnClosing(
                e.Cancel,
                view != null && view.IsSessionActive,
                view != null ? view.SessionId : null,
                view != null ? view.SessionFolder : null,
                IsViewShowing);
        }

        /// <summary>
        /// Leaves the conversation captured when the editor began to close behind for the next
        /// editor, when this one is closing in order to restart, which the editor tells apart from
        /// leaving by its result.
        /// </summary>
        void RecordRestart()
        {
            var record = restartCapture.CreateRecord(ReadEditorResult(editorForm), DateTime.UtcNow);
            restartCapture.Clear();
            if (record == null)
            {
                return;
            }

            try
            {
                SessionRestart.Save(SessionRestart.RecordFolder, record);
            }
            catch (IOException ex)
            {
                Trace.TraceError("{0}", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                Trace.TraceError("{0}", ex);
            }
        }

        /// <summary>
        /// The name of the editor result, read by name because the editor assembly is not one the
        /// plugin references, or null for an editor which does not have one.
        /// </summary>
        static string ReadEditorResult(Form form)
        {
            if (form == null)
            {
                return null;
            }

            var property = form.GetType().GetProperty("EditorResult", BindingFlags.Public | BindingFlags.Instance);
            var value = property != null ? property.GetValue(form, null) : null;
            return value != null ? value.ToString() : null;
        }

        void HideView()
        {
            if (floatingForm != null)
            {
                floatingForm.Hide();
            }
            else hideToolWindow(view);
        }

        /// <summary>
        /// Editors without the tool window service host the view in a floating window owned
        /// by the editor, which hides instead of closing so the session survives.
        /// </summary>
        void ShowFloatingForm()
        {
            if (floatingForm == null)
            {
                floatingForm = new Form();
                floatingForm.Text = ToolWindowTitle;
                floatingForm.ClientSize = new Size(960, 600);
                floatingForm.MinimumSize = new Size(400, 300);
                floatingForm.ShowInTaskbar = false;
                view.Dock = DockStyle.Fill;
                floatingForm.Controls.Add(view);
                floatingForm.FormClosing += floatingForm_FormClosing;
                floatingForm.Show(editorForm);
            }
            else
            {
                floatingForm.Show();
                floatingForm.Activate();
            }
        }

        void floatingForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                floatingForm.Hide();
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (floatingForm != null)
            {
                floatingForm.FormClosing -= floatingForm_FormClosing;
                floatingForm.Dispose();
                floatingForm = null;
            }

            Application.Idle -= application_Idle;
            RecordRestart();
            view?.Dispose();
            view = null;
            if (editorForm != null)
            {
                editorForm.TextChanged -= editorForm_TextChanged;
                editorForm.FormClosing -= editorForm_FormClosing;
            }

            if (removeToolbarButton != null)
            {
                removeToolbarButton();
                removeToolbarButton = null;
            }

            if (toolbarImage != null)
            {
                toolbarImage.Dispose();
                toolbarImage = null;
            }

            claudeMenuItem?.Dispose();
            menuSeparator?.Dispose();
            themeTracker?.Dispose();
            themeTracker = null;
            selectionTracker?.Dispose();
            selectionTracker = null;
            ideBridge?.Dispose();
            ideBridge = null;
            liveWorkflowService?.Dispose();
            liveWorkflowService = null;
        }
    }
}
