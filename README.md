# bonsai-mcp

Claude Code integration for [Bonsai](https://bonsai-rx.org), the visual reactive programming
language whose workflows are `.bonsai` XML files. It gives a Claude Code session access to the
workflows open in the Bonsai editor and to the operators installed in a Bonsai project, and lets it
change the open workflow through the editor's own undo history.

## Overview

The project has two parts: `bonsai-mcp`, a Windows command line tool whose main job is an MCP tool
server that Claude Code starts for each session, and `Bonsai.ClaudeCode`, an editor plugin that
docks a Claude Code session in a panel inside the Bonsai editor. Together they let Claude Code:

- See what is open: the running editors, the workflow each one has open, and whether it is unsaved
  or running. Through an IDE bridge the active workflow is attached to every prompt, and with the
  plugin so is the XML of the selected nodes.
- Read workflows and operators at low token cost: a workflow comes back as a compact outline, one
  line per node, rather than its XML, and a project's operator catalogue as a namespace index or a
  filtered list. A curated knowledge base of verified Bonsai behaviour answers short queries.
- Edit the open workflow live: a batch of edits is applied in the editor as a single undo step and
  left unsaved, for the user to review, undo or save.

Listing the open editors, reading workflow files, the catalogue and the knowledge base, and opening
a workflow all work with a released Bonsai 2.9.x editor and need no changes to it. Reading the live
content of the open workflow, editing it and installing packages need the plugin, which runs only
in an editor built from the `editor-extensions` branch of the
[NeuroThom/bonsai](https://github.com/NeuroThom/bonsai/tree/editor-extensions) fork: the editor
plugin extension point it uses is not yet part of a Bonsai release.

Status: early development. Neither part is published as a package yet, so both are built from
source.

## Requirements

- Windows, .NET 8 runtime or later (the .NET 10 SDK to build; `global.json` pins it).
- Bonsai 2.9.x, either the global install (`%LOCALAPPDATA%\Bonsai\Bonsai.exe`) or per-project
  `.bonsai` environments. The plugin needs an editor built from the fork instead.
- Claude Code: the CLI, the VS Code extension or the desktop app.

## Install and set up

`bonsai-mcp` is a .NET tool, not yet on nuget.org, so clone this repository, build the package and
install it from the local output, then register the tool server with Claude Code once (user scope
makes it available in every project):

```
dotnet pack src\BonsaiMcp.Cli\BonsaiMcp.Cli.csproj --configuration Release --output artifacts\package
dotnet tool install --global --add-source artifacts\package bonsai-mcp
claude mcp add --scope user bonsai -- bonsai-mcp stdio
```

`bonsai-mcp doctor` reports the environment, and `claude mcp list` should report `bonsai` as
connected. Update with `dotnet tool update` and the same arguments, after stopping the Claude Code
sessions that spawned `bonsai-mcp`, because a running instance holds the installed files open.

The plugin panel connects to its editor on its own. For a session started in a terminal against a
released editor, run the IDE bridge daemon with `bonsai-mcp serve` (add `--detach` to run it in the
background), then type `/ide` in the session and pick `Bonsai`, or set `CLAUDE_CODE_SSE_PORT=35701`
and `ENABLE_IDE_INTEGRATION=true` before starting `claude`. The input line then shows the active
workflow, for example `In main.bonsai`. Claude Code exposes only `getDiagnostics` from an IDE
connection to the model, which is why the Bonsai tools live on the separate `stdio` registration.

## MCP tools

The model sees these as `mcp__bonsai__<name>`. Defaults resolve against the active editor, so "this
workflow" needs no arguments when one editor is in front. The last two need the editor plugin.

- `getBonsaiKnowledge {query?, limit?, topics?}`: the curated knowledge base, about 120 entries
  with sources. No arguments returns a primer and the topic list; a query returns the best matches,
  five by default and at most ten.
- `getOpenWorkflows`: the running editors as JSON: workflow path, dirty, running and active state,
  project root, `Bonsai.config` and git root.
- `getWorkflow {path?, format?, source?, editorPid?, ...}`: a compact outline with includes
  expanded (default), or the raw XML of a workflow. When an editor with the plugin has the workflow
  open, the content comes from that editor, unsaved edits included; otherwise from disk.
- `getOperatorCatalogue {projectDir?, filter?, namespace?, category?, ...}`: a namespace index when
  unfiltered, matching operators with their xmlns otherwise. Cached per project.
- `getOperator {name, projectDir?}`: one operator's properties, defaults, enum values, xmlns and the
  XML to paste into a workflow.
- `openFile {filePath, makeFrontmost?}`: focus the editor that has the workflow open, or launch the
  project's Bonsai environment on it. Never starts a second editor for the same file.
- `editWorkflow {edits, path?, workflowPath?, dryRun?, description?, ...}`: change the workflow
  open in the editor, as described below.
- `installPackage {packageId, version?, ...}`: install a NuGet package into the editor's
  environment. The user confirms in an editor dialog naming the package, version and source; the
  editor then installs it the way `Tools > Manage Packages` does and restarts on the same workflow.

`editWorkflow` names nodes by the dotted addresses the outline prints (`3`, `2.1.0`), or by an
alias (`$id`) for a node created earlier in the same call. Edits can create nodes, includes and
subjects, connect and disconnect, delete, set properties, group and ungroup, enable and disable,
and save a group as a workflow file. The editor applies the batch in one edit transaction, so it is
one undo entry, and a batch that fails part way is rolled back; `dryRun` reports the result and
rolls it back. Edits are refused while the workflow runs, while the editor shows a dialog, inside an
included workflow, and while `Allow workflow edits` is unticked in the panel. `editWorkflow` never
saves the workflow. The one edit that writes a file, `saveAsWorkflow`, saves a group as
`Extensions\<name>.bonsai` and replaces an existing file only when asked to overwrite.

## Commands

- `bonsai-mcp stdio [--verbose]`: the MCP tool server Claude Code spawns.
- `bonsai-mcp serve [--port n] [--workspace dir] [--verbose] [--detach]`: the IDE bridge daemon.
- `bonsai-mcp list [--json] [--watch] [--windows]`: the running editors and their workflow state.
- `bonsai-mcp outline <file.bonsai> [--xml] [--no-includes] [--no-props] [--depth n]`: the outline
  of a workflow file.
- `bonsai-mcp scan [dir] [--namespace ns] [--filter text] [--category c] [--operator name] [--all]
  [--refresh] [--no-cache] [--errors]`: the operator catalogue of a project.
- `bonsai-mcp open <file.bonsai> [--no-focus] [--bonsai-exe path]`: open or focus a workflow.
- `bonsai-mcp doctor`: environment report: lock directory, port, Bonsai.exe, running editors, the
  plugin build and its deployments, and the live bridges.
- `bonsai-mcp deploy-plugin <project-dir> [--source dir]`: copy the plugin build into a project's
  `Extensions` folder. Refuses while an editor has the project open.

## The editor plugin

`Bonsai.ClaudeCode` adds a `Claude Code` command to the `Tools` menu and a button to the editor
toolbar, which toggle a docked panel running `claude` in the folder of the open workflow. The plugin
hosts the IDE bridge inside the editor and serves the live tools behind `getWorkflow`,
`editWorkflow` and `installPackage`. The panel toolbar holds `Allow workflow edits`, `New session`,
`Interrupt`, the attached workflow and a connection status. The panel session loads only the
`bonsai` tool server and the built-in tools a workflow editor needs, with the Bonsai primer appended
to the system prompt; set `BONSAI_CLAUDE_FULL_ENVIRONMENT=1` for an ordinary session. When the
editor restarts itself, for example after installing a package, the conversation is resumed.

The plugin needs Windows 10 version 1809 or later, the WebView2 runtime and the `claude` CLI. Build
the fork, then build the plugin against it and deploy it into a project:

```
dotnet build src\Bonsai.ClaudeCode\Bonsai.ClaudeCode.csproj -p:BonsaiForkArtifacts=<fork>\artifacts\bin
bonsai-mcp deploy-plugin <project> --source src\Bonsai.ClaudeCode\bin\Debug\net472
```

## How detection works

The Bonsai editor UI is a child process launched with `--@pipe` whose working directory is the
workflow directory. `bonsai-mcp` finds those processes, reads their working directory and command
line from the process environment block, and parses the main window title
(`<file>.bonsai[*][ (Running)] - Bonsai`) for the file name and the dirty and running flags. The
project root is the nearest ancestor with a `.bonsai\Bonsai.config`. Editors running the plugin
also advertise a loopback endpoint in `%LOCALAPPDATA%\bonsai-mcp\editors` for the live tools.

## Build, test and documentation

The plugin needs a local build of the fork, so CI builds and tests everything else through a
solution filter; with the fork built, `dotnet build` and `dotnet test` cover the whole solution.

```
dotnet build bonsai-mcp.ci.slnf
dotnet test bonsai-mcp.ci.slnf
```

- [bonsai-mcp](docs/articles/bonsai-mcp.md): the tool server, the IDE bridge and the commands.
- [Claude Code Plugin](docs/articles/claude-code-plugin.md): the editor panel, its build and setup.
- [Editor Plugins](docs/articles/editor-plugins.md): the editor extension point the plugin uses.
- [Evaluation trials](tools/evaluation/README.md): run a prompt headless as the panel would and measure it.

MIT licence, see [LICENSE](LICENSE). [TRADEMARKS.md](TRADEMARKS.md) covers the Claude names.
