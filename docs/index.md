# bonsai-mcp

bonsai-mcp connects [Claude Code](https://code.claude.com/docs) to the [Bonsai](https://bonsai-rx.org) visual programming editor. A Claude Code session can see which workflows are open in the editor, read a compact outline of any workflow file, look up the operators installed in a Bonsai project, consult a curated knowledge base of verified Bonsai behaviour, and open a workflow in the editor. With the editor plugin it can also read the open workflow with its unsaved edits, change it in place as a single undo step that the user reviews, undoes or saves, and install packages once the user confirms.

The project has two parts:

- **bonsai-mcp**: a Windows command line tool. It provides a Model Context Protocol (MCP) tool server which Claude Code starts for each session, and an IDE bridge which lets a Claude Code session started in a terminal detect running Bonsai editors and attach the active workflow to every prompt. Its file, catalogue and knowledge tools work with released versions of Bonsai 2.9.x and require no changes to the editor; its live editing and package tools call the editor plugin. See [bonsai-mcp](articles/bonsai-mcp.md).
- **Bonsai.ClaudeCode**: an editor plugin which adds a `Claude Code` command to the `Tools` menu and to the editor toolbar, and opens a Claude Code session in a panel docked in the editor. It hosts the IDE bridge inside the editor, shares the selected nodes with the session, and serves the live workflow to the tool server so that Claude Code can read and edit the open workflow. See [Claude Code Plugin](articles/claude-code-plugin.md).

The plugin is built on a new editor plugin extension point, described in [Editor Plugins](articles/editor-plugins.md). That extension point is not yet part of a Bonsai release: it currently lives on the `editor-extensions` branch of the [NeuroThom/bonsai](https://github.com/NeuroThom/bonsai/tree/editor-extensions) fork, pending an upstream proposal.

> [!NOTE]
> bonsai-mcp is in early development, and neither part is published as a package yet. Live edits to the open workflow go through the editor plugin: each call is one undo step, the workflow is left unsaved for the user to review, and the `Allow workflow edits` checkbox in the panel switches them off. Installing a package changes the project's Bonsai environment, so the editor asks the user to confirm it in a dialog first.

## Requirements

- Windows, with the .NET 8 runtime or later. Building from source needs the .NET 10 SDK, which `global.json` pins.
- Bonsai 2.9.x, either the global installation (`%LOCALAPPDATA%\Bonsai\Bonsai.exe`) or a per-project `.bonsai` environment. The plugin needs an editor built from the fork.
- Claude Code: the command line interface, the VS Code extension or the desktop app.

## Quick start

1. Build the command line tool and install it. It is a .NET tool, not yet published to nuget.org, so the package comes from a local build:

   ```powershell
   dotnet pack src\BonsaiMcp.Cli\BonsaiMcp.Cli.csproj --configuration Release --output artifacts\package
   dotnet tool install --global --add-source artifacts\package bonsai-mcp
   ```

   `bonsai-mcp` is then on the `PATH`.

2. Register the tool server with Claude Code. User scope makes it available in every project:

   ```powershell
   claude mcp add --scope user bonsai -- bonsai-mcp stdio
   ```

   Running `claude mcp list` should report `bonsai` as connected.

3. With a released Bonsai editor, start the IDE bridge in a separate terminal. With the plugin, skip this step: the bridge runs inside the editor.

   ```powershell
   bonsai-mcp serve
   ```

4. Open a workflow in the Bonsai editor. Start `claude` from a terminal in the project folder, type `/ide` and select `Bonsai`, or with the plugin open the `Claude Code` panel from the `Tools` menu. The input line shows the name of the active workflow, and the model can call the Bonsai tools, for example to describe what the open workflow does.

The [bonsai-mcp](articles/bonsai-mcp.md) article describes each step, the tools and the commands in detail, and the [Claude Code Plugin](articles/claude-code-plugin.md) article covers building and deploying the plugin.
