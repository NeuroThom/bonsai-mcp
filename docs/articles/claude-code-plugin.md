# Claude Code Plugin

The `Bonsai.ClaudeCode` plugin lets you work with Claude Code without leaving the Bonsai editor. It adds a `Claude Code` command to the `Tools` menu, and a button for the same command at the end of the editor toolbar, beside the watch button. Either one opens a Claude Code session in an editor tool window, docked along the bottom of the workflow by default. The session starts in the folder of the open workflow and connects to an IDE bridge hosted inside the editor, so Claude Code knows which workflow you are working on without any separate process. The panel carries a toolbar of its own, which is where you allow or refuse workflow edits and see what the session is attached to.

> [!WARNING]
> The plugin requires an editor built from the `editor-extensions` branch of the [NeuroThom/bonsai](https://github.com/NeuroThom/bonsai/tree/editor-extensions) fork, which adds the [editor plugin](editor-plugins.md) extension point and the services the panel uses. Released versions of Bonsai do not load it.

## Requirements

- Windows 10 version 1809 or later, for the Windows pseudo console the terminal is built on.
- The Microsoft Edge WebView2 Runtime, which renders the terminal. It is included with current versions of Windows; if it is missing, the panel shows a link to download it.
- The Bonsai editor built from the `editor-extensions` branch of the fork.
- The Claude Code command line interface. The plugin looks for `claude.exe` in this order: the path in the `CLAUDE_EXE` environment variable, the folders on the `PATH`, and the executable bundled with the most recently updated Claude Code extension for VS Code.
- Optionally, the `bonsai` tool server from [bonsai-mcp](bonsai-mcp.md), registered with Claude Code, which gives the session the Bonsai tools. The panel copies that registration into a configuration of its own, so the server you registered is the server the panel session gets. See [What the session loads](#what-the-session-loads). The workflow context does not need it.

## Installation

The plugin is not yet distributed as a package. Build it from source and copy it into the `Extensions` folder of a project.

1. Build the editor from the fork. The first time, build and pack the whole solution so the bootstrapper finds the development packages:

   ```powershell
   dotnet build Bonsai.sln -c Debug
   dotnet pack Bonsai.sln -c Debug --no-build
   ```

   The editor executable is written to `artifacts\bin\Bonsai\debug\Bonsai.exe` in the fork.

2. Build the plugin from the bonsai-mcp repository. The project references the fork's `Bonsai.Core` and `Bonsai.Design` assemblies. By default it expects the fork at `..\..\bonsai-rx\bonsai` relative to the bonsai-mcp repository; pass `BonsaiForkArtifacts` to point at the `artifacts\bin` folder of a clone elsewhere:

   ```powershell
   dotnet build src\Bonsai.ClaudeCode\Bonsai.ClaudeCode.csproj -p:BonsaiForkArtifacts=C:\src\bonsai\artifacts\bin
   ```

   The plugin and its dependencies are written to `src\Bonsai.ClaudeCode\bin\Debug\net472`.

3. Copy the following assemblies from that folder into the `Extensions` folder next to your workflow, creating the folder if needed:

   - `Bonsai.ClaudeCode.dll`
   - `Bonsai.ClaudeCode.Terminal.dll`
   - `BonsaiMcp.Bridge.dll`
   - `System.Text.Json.dll`, `System.Text.Encodings.Web.dll`, `Microsoft.Bcl.AsyncInterfaces.dll`, `System.Threading.Tasks.Extensions.dll` and `System.ValueTuple.dll`

   The editor already ships the WebView2 assemblies, so the `Microsoft.Web.WebView2.*` files and the `runtimes` folder do not need to be copied.

4. Start the editor built from the fork and open the workflow.

> [!NOTE]
> The editor keeps the plugin assemblies open while it runs. Close the editor before replacing them with a new build.

## Using the plugin

Select `Tools` > `Claude Code` in the editor, or press the `Claude Code` button at the end of the editor toolbar, beside the watch button. The `Claude Code` panel opens along the bottom of the workflow, spanning its width, and starts `claude --ide` in the folder of the open workflow. While the editor has no workflow folder yet, for example after it was started on a new workflow, the editor works in `My Documents`, where the Bonsai tools find no packages. The panel then starts the session in the root of the environment instead, which is the folder above the `.bonsai` folder the editor runs from, so the operator catalogue is there from the first prompt. The panel is a tool window like `Find Results` and `Watch`: drag its caption to dock it on another side or to float it in its own window, for example on a second monitor, use the pin button in its caption to auto hide it, or drop it onto another tool window to group them in tabs. The first time you start Claude Code in a folder, it asks whether you trust the files in that folder.

The session connects to the editor automatically. The input line then shows the active workflow, for example `In ticker.bonsai`, and the path of that workflow is attached to every prompt. You can refer to "this workflow" or "the open workflow" without naming the file. When you open another workflow, the context follows it.

### Restarting the editor

The editor restarts itself after the package manager closes and when you reload extensions. The conversation survives that. Each conversation the panel starts has its own id, and when the editor closes in order to restart, the plugin notes the id, the folder of the session and the time in a small file under `%LOCALAPPDATA%\Bonsai.ClaudeCode\Restart`. When the next editor starts in the same folder within five minutes, the panel resumes that conversation with `claude --resume` and, if the panel was showing, shows it again. The note is deleted as soon as it is used, and a note older than five minutes is never used and is deleted the next time one is read or written. Closing the editor for good leaves no note, a conversation in which nothing was said yet starts afresh, and `New session` always starts a fresh conversation.

### Installing packages

When a workflow needs an operator from a package the environment lacks, Claude Code names the package and asks you first. Once you agree it calls `installPackage`, and the editor shows its own dialog naming the package, the version and the package source it comes from. The dialog may take the focus while you are typing in the panel, so no single key installs anything: `Cancel` has the focus, `Enter` and `Esc` both cancel, and neither button has a letter shortcut. Click `Install`, or move the focus to it with `Tab` first. Choosing `Cancel` changes nothing. Choosing `Install` closes the editor the way `Tools` > `Manage Packages` does, so it first asks about unsaved changes, and cancelling that question keeps the editor open with nothing installed. The package and its dependencies are then installed by the same package manager, which records them in `Bonsai.config`, shows its progress window and asks you to accept any licence a dependency carries. The version installed is exactly the one the dialog named, from the package source it named, even when another package source has a different version. The editor then starts again on the same workflow and the conversation carries on, as described above. A failed install leaves its error in the progress window until you close it, and the editor still comes back.

You do not need to tell Claude Code that the install has finished. When you choose `Install`, the plugin adds the package id and version to the note it leaves for the next editor. When the conversation is resumed, the panel looks the package up in the `Bonsai.config` of the environment and starts the session with a first message to Claude Code. If the package is there, the message says that it is installed and asks Claude Code to carry on from where it left off. If it is not, the message says that the install did not succeed, so Claude Code tells you rather than carrying on as if the package were available. A restart for any other reason, an install you cancelled at the question about unsaved changes, and a `Bonsai.config` the panel cannot read all resume the conversation with no message, and Claude Code waits for you as before. The message is passed to `claude` as its prompt argument, after every option, so it is sent as soon as the resumed session starts.

A package whose own licence must be accepted, a package that is already installed, and a change of version are left to `Tools` > `Manage Packages`, and Claude Code is told so. While the dialog is open, or once you chose `Install` and the editor is about to close, a further request is not shown: Claude Code is told to wait for your answer. An editor started without the bootstrapper, for example with `--no-boot`, has nothing to install the package and start it again, so it refuses the request before showing any dialog and Claude Code asks you to use `Tools` > `Manage Packages` instead. The tool needs an editor built with the package install service. An older editor answers that it cannot install packages, and nothing changes.

The install itself is done by the bootstrapper, which starts `Bonsai.exe --install-package:<id>@<version>` once the editor has closed. That switch is the bootstrapper's internal step: it needs both the id and the version, and run directly it installs the package without asking.

### The toolbar button

The plugin adds one button to the editor toolbar, after the editor's own commands, so it sits beside the watch button. Hovering it shows `Claude Code`. Pressing it opens the panel when the panel is hidden and hides it when the panel is showing, which is what the `Tools` menu item does, and the button is drawn pressed exactly while the panel is on screen. The button, the menu item and the panel always agree, however the panel was opened or closed, including when you close it from its own caption and when you switch the editor theme, which rebuilds the whole dock layout. An editor built before the toolbar service existed loads the plugin as before and simply has no button; the `Tools` menu item is then the only way in.

The icon is a neutral placeholder drawn for this project, a console panel with a prompt, and not the Claude mark. It lives at `src\Bonsai.ClaudeCode\Resources\ClaudeCodeToolbarImage.png` and nothing else in the plugin refers to that file, so replacing it is all there is to changing the icon. A replacement must be a 16 by 16 pixel PNG with an alpha channel, which is the size and the kind of image the editor's own toolbar images are, and it must be drawn for the light theme, in dark ink on transparent pixels. The editor inverts every toolbar image it draws on the dark theme, so one light theme image serves both themes and a replacement does not need a dark variant. Rebuild the plugin after replacing the file.

Note that the same inversion rules out putting a brand mark here. The editor repaints every toolbar image for the dark theme, so a mark in its own colours would be drawn in colours that are not its own: the Claude orange `#D97757`, for example, is drawn as `#A84526`. See [TRADEMARKS.md](../../TRADEMARKS.md).

### The panel toolbar

A strip above the terminal carries the controls the session needs, in the colors of the editor theme:

- `Allow workflow edits`: the checkbox which lets Claude Code change the workflow you have open. See [Letting Claude Code edit the workflow](#letting-claude-code-edit-the-workflow) below.
- `New session`: ends the session running in the panel and starts a fresh one in the same folder. Use it when a session has gone wrong, or after `/exit`.
- `Interrupt`: sends the interrupt the keyboard sends with `Ctrl+C`, which stops Claude Code in the middle of what it is doing without ending the session.
- The workflow the session is attached to, for example `ticker.bonsai`, followed by `selection shared` while the nodes you have selected are being sent as context. It names the same workflow and the same selection the session sees, so you can tell at a glance whether Claude Code is looking at what you are looking at. An untitled workflow reads `Untitled workflow`.
- A status indicator: `Connected` once the session has reached the editor, `Busy` while it is writing to the terminal, which is what it does while it works, and `Disconnected` when no session is running or it has not reached the editor yet.

Clicking a control never takes the keyboard away from the terminal, so you can press `Interrupt` and carry on typing. To reach the toolbar from the keyboard press `F6`, which moves the focus between the terminal and the toolbar; the arrow keys move along the toolbar, `Space` or `Enter` presses the control with the focus, and `Esc` returns to the terminal.

### Letting Claude Code edit the workflow

`Allow workflow edits` governs one thing: whether Claude Code may change the workflow you have open in this editor, through the live editing tools the bridge serves. While it is switched off, an attempted edit changes nothing and Claude Code is told that live editing is switched off and that you switch it on with this checkbox.

It does not govern anything else. Claude Code can always read the workflow you have open, selection included, whether the box is ticked or not, because reading changes nothing. It also has no say over the files on disk: Claude Code edits a `.bonsai` file with its ordinary file tools the same way it edits any other file in the folder, and the usual Claude Code permission prompts, not this checkbox, decide whether it may.

The checkbox is ticked the first time you open the panel in an editor, so the tools work without a detour, and it shows the state the editor really holds whenever the panel is shown. Unticking it takes effect at once. The choice belongs to the editor window rather than to the panel, so it survives closing and reopening the panel, and never survives restarting the editor: every editor starts again with edits allowed from the first time its panel is opened.

One live edit also writes a file. When a workflow repeats a section, Claude Code may offer to save one copy as a reusable workflow, and it is told to wait for your agreement. The edit does what `Save As Extension...` does for a selected group, without the file dialog: it writes the group to `Extensions\<Name>.bonsai` in the project folder and replaces the group with an `IncludeWorkflow` node for that file, keeping the group's externalized properties. It refuses to replace an existing file unless Claude Code asks to overwrite it, and it refuses a workflow that has never been saved, which has no project folder yet. The file, and the `Extensions` folder when it is missing, are written only when the edit is applied, so a dry run, or a batch of edits that fails part way, leaves the disk exactly as it was. Undo brings the group back and leaves the file in place, as the menu command does.

### Selecting nodes

Select one or more nodes in the editor, and the workflow XML of those nodes is attached to your next prompt, the way selected text is in VS Code. The input line shows the number of lines of that XML instead of the file name, for example `19 lines selected` for a `Timer` connected to a `PublishSubject`. You can then ask about "the selected nodes" or "this part of the workflow", or ask Claude Code to change them.

Claude Code describes any selection as a range of lines in the file, which this XML is not. The XML therefore opens with a one-line comment saying what it is: how many nodes are selected, in which workflow file, and their node paths in the editor, for example `0, 2, 4.1`, where `4.1` is the second node inside the group at index 4. The rest holds the same content as the editor's `Copy` command: a `WorkflowBuilder` element with the selected nodes, their property values, and the edges between selected nodes. Edges to nodes outside the selection are left out. Selecting a group node includes its whole nested workflow.

The context is updated when the selection has settled for about 300 milliseconds, and again after each edit, so it reflects property values you change while the nodes stay selected. Clicking an empty area of the workflow clears the selection, and the context returns to the workflow file. Large selections are cut at a node boundary so the text, comment included, stays within 16 KB, and an XML comment at the end of the text says how many of the selected nodes are shown.

Claude Code can also read the selection with the `getCurrentSelection` and `getLatestSelection` IDE tools, which return the same XML.

The panel follows the editor theme. Selecting `Tools` > `Dark Theme` switches the tool window caption, the toolbar and the terminal colors together, and the session keeps running across the switch.

If the `bonsai` tool server is registered with Claude Code, the session can also call the Bonsai tools:

- `mcp__bonsai__getOpenWorkflows`: the running editors and the workflow each one has open.
- `mcp__bonsai__getWorkflow`: a compact outline, or the XML, of a workflow, with included workflows expanded.
- `mcp__bonsai__getOperatorCatalogue`: the operators installed in the project.
- `mcp__bonsai__getOperator`: the properties of one operator, its xmlns declaration and the XML to paste into a workflow.
- `mcp__bonsai__openFile`: open a workflow in the editor, or bring the editor that has it open to the front.
- `mcp__bonsai__installPackage`: install a package into the editor's environment once you confirm it in the editor. See [Installing packages](#installing-packages).

For example, you can ask the session to explain what the open workflow does, to list the installed operators that read from a camera, or to show the properties of an operator. See [bonsai-mcp](bonsai-mcp.md#tools) for the arguments of each tool.

Selecting the `Claude Code` command while the panel is showing hides it, and selecting it again shows it where you left it; the close button in the panel caption also hides it. If the panel is behind another tab, the command brings it to the front instead. Hiding the panel keeps the session running. If the session has ended, for example after `/exit`, showing the panel starts a new one. The session ends when the editor closes, and when the editor reloads, for example after `Reload Extensions` or after opening a workflow in a different folder.

### How the session connects

When the editor starts, the plugin starts an IDE bridge inside the editor process. The bridge listens on a free loopback port and writes a lock file named after that port in the `ide` folder of the Claude Code configuration directory (`%USERPROFILE%\.claude\ide`). The lock file announces an IDE named `Bonsai`, with the folder of the open workflow and the enclosing git repository, if any, as workspace folders. The lock file is deleted when the editor closes.

The panel starts Claude Code with `CLAUDE_CODE_SSE_PORT` set to the port of the bridge and `ENABLE_IDE_INTEGRATION` set to `true`, so the session connects to this editor even when Bonsai was started from a VS Code terminal. The panel also removes the session variables a Claude Code session passes on to the processes it starts, such as `CLAUDECODE`, `CLAUDE_CODE_SESSION_ID` and `CLAUDE_CODE_CHILD_SESSION`, so the embedded session always runs as a session of its own and saves its transcript for `--resume`. A Claude Code session started outside the editor, in the workflow folder, can also connect to the bridge with `/ide`.

### What the session loads

A Claude Code session started the ordinary way loads everything you have set up for general work: every tool server synced from your claude.ai account, the instructions each one ships with, and the description of every built-in tool, including the large ones for publishing web pages and running saved workflow scripts. Inside a workflow editor almost none of that is useful, and all of it is paid for in tokens on every request of the session. Measured in a real panel session, it comes to about 147,000 characters, roughly 37,600 tokens, before you have typed anything. The panel therefore starts Claude Code with three arguments of its own, which bring that down to about 82,000 characters, roughly 21,000 tokens, a saving of 44%.

- `--mcp-config` with a small configuration file the panel writes, holding the `bonsai` tool server and nothing else, together with `--strict-mcp-config`, which tells Claude Code to read no other tool server configuration. The definition in that file is copied from wherever you registered the server, in the same order of precedence Claude Code itself uses: the entry for this folder in `%USERPROFILE%\.claude.json`, then `.mcp.json` beside the workflow, then the user wide entry in `%USERPROFILE%\.claude.json`. If the server is registered nowhere, the file holds no server at all and the session simply has no Bonsai tools, as it did before. The copy also carries `"alwaysLoad": true`, so the Bonsai tools load when the session starts. See [Loading the Bonsai tools up front](#loading-the-bonsai-tools-up-front) below.
- `--tools` with the list of built-in tools a workflow editor needs. See [Which tools the panel drops](#which-tools-the-panel-drops) below.
- `--append-system-prompt-file` with the Bonsai primer, which is the same text the `getBonsaiKnowledge` tool returns when it is called with no query. The session therefore starts knowing how a workflow file is shaped, how nodes are addressed, how a type binds through its `xsi:type` prefix, that script extensions compile with a C# 5 compiler, how include paths resolve, and that `getBonsaiKnowledge` is there for anything more specific.

Both files are written to `%LOCALAPPDATA%\Bonsai.ClaudeCode\Session\<editor process id>` when the session starts, so you can read exactly what the panel handed Claude Code. One folder is left there per editor process, two small text files each, and nothing sweeps them; delete the `Session` folder whenever you like, because the files are written again every time a session starts.

What this does not change is the rest of the Claude Code environment. Your skills and slash commands, the agent listing and your `CLAUDE.md` all load as usual, and `/mcp`, `/agents` and the rest work as they always did. The skill listing in particular is about 17,000 characters, and the only way to shrink it is to switch skills off altogether, which would take away commands you may want to type.

#### Loading the Bonsai tools up front

Claude Code normally defers the tools of every tool server behind tool search: the model sees only their names, and has to call `ToolSearch` to load each one before it can use it, which costs the first round trip of a conversation. The panel marks the `bonsai` server in its own configuration file with `alwaysLoad`, the per server field Claude Code reads to exempt a server from deferral, so the Bonsai tools are in the session from the first request. It affects that one server in the panel's session and nothing else: your own registration, your settings and every other session are left as they are. If your registration already sets `alwaysLoad`, the panel keeps your value. `ToolSearch` stays in the panel's tool list, because Claude Code still defers several built-in tools and the tools of the IDE bridge.

#### Which tools the panel drops

The panel keeps the shell, file reading and writing, search, the web tools, subagents, plan mode, skills and tool search, which is everything ordinary work in an editor needs. It leaves out six built-in tools a workflow editor has no use for, and nearly all of the saving is the first of them:

| Tool | Why it is left out |
|---|---|
| `Artifact`, `ArtifactComments`, `ArtifactData` | publishing and commenting on web pages hosted by claude.ai, which is not what a workflow folder is for. `Artifact` alone is about 38,000 characters, a quarter of what an ordinary session carries |
| `Workflow` | running saved Claude Code workflow scripts, which is unrelated to Bonsai workflows despite the name |
| `ReportFindings` | the structured report a code review agent files |
| `SendFeedback` | sending feedback about Claude Code itself |
| `ScheduleWakeup` | waking the session up later on a timer |
| `ShareOnboardingGuide` | sharing a Claude Code onboarding guide |

If something is missing that you need, the list is a single commented constant named `PanelTools` at the top of `ClaudeSessionOptions.cs` in the plugin. Add the tool there and rebuild; nothing else in the file needs reading. The opt out below brings all of them back without a rebuild.

#### Getting your usual environment back

Set the `BONSAI_CLAUDE_FULL_ENVIRONMENT` environment variable before starting the editor, to `1` or to any value other than `0`, `false` or `no`. The panel then starts Claude Code with `--ide` alone, which is what it did before, so every tool server you have configured loads, every built-in tool including `Artifact` comes back, and the primer is not appended. The Bonsai tools are then loaded the way your own registration says, which is behind tool search unless you set `alwaysLoad` there yourself. One switch undoes all three arguments together. Use it when you genuinely want a connector or an artifact in the panel, for example to write a meeting note or publish a page while you work on a workflow.

## Limitations

- The selection is shared only from editors built with the workflow selection service. With an older build of the fork, the context names the active workflow file only.
- Nodes selected in an untitled workflow are not shared, because the context needs a workflow file.
- Opening a workflow whose saved editor layout does not include the panel hides the panel. Select `Tools` > `Claude Code` to show it again; the session keeps running.
- Changes Claude Code makes to the workflow file are not reloaded into the editor automatically. Reopen the workflow to see them.
- Editors without the tool window service show the session in a separate window owned by the editor instead of a docked panel, and editors without the theme service always use the dark terminal colors.
- Editors without the workflow editing service cannot serve the live editing tools at all, so the toolbar of such an editor has no `Allow workflow edits` checkbox.

## Roadmap

The following improvements are planned and not available today:

- Reloading the workflow in the editor when Claude Code changes it.
- Saving the open workflow from Claude Code, including the first save of a new workflow into the project folder. Live edits are left unsaved today, and the user saves them. This needs a new editor service.
- Externalizing a property through the live editing tools, the way the editor's Externalize Property command does. Today the editor refuses the edit, so an included workflow saved by Claude Code exposes no properties unless Claude Code edits the saved file by hand.
- Starting and stopping the open workflow from Claude Code, behind the user's permission. Today the user presses Start. This needs a new editor service.
- Loading the Bonsai tools when the panel session starts. Claude Code defers them today, so the first round trip of every conversation is spent fetching them.
- Sending a warm-up request when the panel opens, so the tools, the primer and the list of installed packages are in the conversation before the first prompt.
- Carrying on automatically after a package install. The conversation is resumed when the editor restarts, but the user has to tell Claude Code that the package is installed before it continues.
- Showing on the strip above the terminal how full the conversation's context is, which model is in use and which permission mode is active, with a picker for the model and one for the mode, as the Claude Code extension for Visual Studio Code does. Today these are reached only through Claude Code's own commands typed into the terminal, such as `/model`.
- Distribution as a Bonsai package, once the editor plugin extension point is available in a Bonsai release.
- Refreshing an include node's properties when its workflow file changes. Today a property newly externalized in the included workflow appears on the include node only after the node is disconnected and connected again.
- A presenter mode that starts the panel session without the user's own `CLAUDE.md` files, auto memory and connectors, and with shell tools turned off, for demonstrations and teaching. Today this needs a settings file in the project folder; without one, a session loads the user's global instructions.
