# bonsai-mcp

`bonsai-mcp` is a small command line tool for Windows which gives Claude Code access to the Bonsai editor and to Bonsai projects on disk. It works with released versions of Bonsai 2.9.x: nothing is installed into the editor and no code is injected into the editor process.

The same executable runs in two modes, which you register with Claude Code separately:

- **Tool server** (`bonsai-mcp stdio`): an MCP server which Claude Code starts for each session. It provides the Bonsai tools the model can call: the open workflows, a workflow outline, the operator catalogue of a project, the details of one operator, and a way to open a workflow in the editor.
- **IDE bridge** (`bonsai-mcp serve`): a background process which registers with Claude Code the same way the VS Code and JetBrains integrations do. Claude Code can then detect the Bonsai editor, and the workflow open in the active editor is attached to every prompt.

The two modes are independent. The tools work without the bridge, because the tool server detects running editors on its own. Without the bridge you lose only the automatic connection and the active workflow context.

The [Claude Code Plugin](claude-code-plugin.md) hosts the same IDE bridge inside an editor built from the fork, and its embedded session connects to it automatically. `bonsai-mcp serve` is therefore only needed for Claude Code sessions started outside the editor, for example in a separate terminal, and in particular with released versions of Bonsai, which cannot load the plugin.

> [!NOTE]
> Claude Code only exposes the `getDiagnostics` tool of an IDE connection to the model. This is why the Bonsai tools are provided by a separate MCP registration rather than by the IDE bridge.

## Installation

`bonsai-mcp` is a .NET tool. It is not published to nuget.org yet, so build the package from source with the .NET 10 SDK and install it from the local output:

```powershell
dotnet pack src\BonsaiMcp.Cli\BonsaiMcp.Cli.csproj --configuration Release --output artifacts\package
dotnet tool install --global --add-source artifacts\package bonsai-mcp
```

The tool is a framework dependent command named `bonsai-mcp`, it runs on the .NET 8 runtime, and installing it puts it on the `PATH`, so every later command here works from any directory. Continuous integration also builds the same package and publishes it as the `bonsai-mcp-nupkg` artifact of a run, which you can download and install the same way.

To take a newer build, run `dotnet tool update --global --add-source artifacts\package bonsai-mcp`, and to remove it, `dotnet tool uninstall --global bonsai-mcp`. A running `bonsai-mcp stdio` or `bonsai-mcp serve` holds the installed files open, so stop or restart the Claude Code sessions that spawned them first, otherwise the update fails with a file in use error.

To try a build without touching the global installation, install it into a directory of its own with `dotnet tool install --tool-path <dir> --add-source artifacts\package bonsai-mcp` and run `<dir>\bonsai-mcp.exe`.

Run `bonsai-mcp doctor` to check the environment:

```text
lock directory   C:\Users\<user>\.claude\ide  exists
ide port         35701  free
bonsai.exe       C:\Users\<user>\AppData\Local\Bonsai\Bonsai.exe  found
editors          0 running
```

## Registering the tool server

Register the tool server once with `claude mcp add`. User scope makes the tools available in every project:

```powershell
claude mcp add --scope user bonsai -- bonsai-mcp stdio
```

Running `claude mcp list` should then report the `bonsai` server as connected. Inside a session the tools appear to the model with the `mcp__bonsai__` prefix, for example `mcp__bonsai__getOpenWorkflows`, and `/mcp` lists them.

The tool server writes only protocol messages to its standard output. Pass `--verbose` to log the protocol traffic to standard error.

## Tools

All tools are read-only except `editWorkflow` and `installPackage`, which change the workflow or the environment of a running editor through the [Claude Code Plugin](claude-code-plugin.md). Where a tool takes an optional path or project, the default is resolved from the running editors, so questions such as "what does this workflow do" need no arguments when one editor is in front.

### getOpenWorkflows

Lists the running Bonsai editors and the workflow each one has open. Takes no arguments and returns a JSON array, which is empty when no editor is running. Each entry has the following fields:

- `pid`: the process id of the editor.
- `fileName`, `filePath`, `directory`: the workflow file and its directory. `filePath` is `null` for an untitled workflow or when the path cannot be determined.
- `isDirty`, `isRunning`: whether the workflow has unsaved changes and whether it is running, read from the editor window title.
- `isActive`: whether this is the active editor (see [Editor detection](#editor-detection)).
- `projectRoot`, `bonsaiConfig`, `gitRoot`: the nearest folder containing `.bonsai\Bonsai.config`, the path of that file, and the root of the enclosing git repository.

### getWorkflow

Reads a `.bonsai` workflow file, either as a compact outline or as the raw XML.

| Argument | Type | Description |
|---|---|---|
| `path` | string | Path of the workflow file. Defaults to the workflow of the active editor, or the only open workflow when exactly one is open. |
| `format` | `outline` or `xml` | The outline (default) or the file contents verbatim. XML larger than 200 KB is refused in favour of the outline. |
| `resolveIncludes` | boolean | Expand `IncludeWorkflow` nodes inline. Default `true`. |
| `maxDepth` | integer | How many levels of nested groups and includes to expand. Default `3`. |
| `includeProperties` | boolean | Print operator property values. Default `true`. |

The outline prints one node per line with its index, its xmlns prefix and type, and selected property values, followed by the edges of each workflow level. It is about 30% of the size of the XML. Included workflows are resolved relative to the root workflow's directory, as the editor does, and are expanded with a cycle guard:

```text
workflow <fixtures>\includes.bonsai  (Bonsai 2.9.0; 1 node, 1 include, 0 groups)
description Exercises include resolution: a file that includes itself, a missing file and an embedded resource.
nodes
  0 IncludeWorkflow Extensions\Cycle.bonsai  -> Extensions\Cycle.bonsai
      0 rx:Timer {DueTime=PT0S, Period=PT1S}
      1 IncludeWorkflow Extensions\Cycle.bonsai  -> Extensions\Cycle.bonsai
          (include cycle, not expanded again)
      2 IncludeWorkflow Extensions\Missing.bonsai  (not found)
      3 IncludeWorkflow Bonsai.Harp:Device.bonsai  (embedded, not expanded)
          (no Bonsai environment to find the assembly in)
      edges 0>1 1>2 2>3
```

An include path of the form `Assembly:Name.bonsai` names a workflow embedded as a resource in a package assembly. Bonsai splits the path at the first colon, loads the assembly the first part names, and reads the manifest resource whose name joins both parts with a period, so `Bonsai.Harp:WithLatestTimestamp.bonsai` is the resource `Bonsai.Harp.WithLatestTimestamp.bonsai` of `Bonsai.Harp.dll`. A path with no extension gains `.bonsai` first, but only when nothing after the colon looks like an extension. The outline finds the assembly in the workflow's Bonsai environment, in the editor's own `.bonsai` folder or else at the location `Bonsai.config` records for it, the order the editor uses, reads the resource without loading the assembly, and expands it like an included file, includes inside it too. The assembly path is printed with the first include from that assembly. The expanded workflow is read only, because it lives inside a package and an edit could never be saved:

```text
  1 IncludeWorkflow Bonsai.Harp:WithLatestTimestamp  (embedded in Bonsai.Harp: <project>\.bonsai\Packages\Bonsai.Harp.3.6.1\lib\net462\Bonsai.Harp.dll)
      (embedded workflow, read only: it lives in a package assembly, and the numbers are positions in that resource, not editable addresses)
      0 WorkflowInput "Source1"
      1 ExternalizedMapping {Name}
      2 SubscribeSubject "Timestamp"
      3 rx:WithLatestFrom
      4 harp:CreateTimestamped
      5 WorkflowOutput
      edges 0>3 1>2 2>3:2 3>4 4>5
  2 IncludeWorkflow BonVision:Primitives.NoSuchThing.bonsai  (embedded, not expanded)
      (no resource BonVision.Primitives.NoSuchThing.bonsai in BonVision.dll)
```

When the assembly or the resource cannot be found, the line below the include says why, and the outline carries on.

### getOperatorCatalogue

Lists the operators installed in a Bonsai project, read from the packages in its `.bonsai\Bonsai.config`.

| Argument | Type | Description |
|---|---|---|
| `projectDir` | string | A folder with `.bonsai\Bonsai.config` at or above it. Defaults to the project of the active editor, else the current directory. |
| `workflowPath` | string | A workflow whose project to scan, as an alternative to `projectDir`. |
| `filter` | string | Case-insensitive substring match on operator name, namespace and summary. |
| `namespace` | string | Only namespaces containing this text. |
| `category` | string | Only operators in this category, for example `Source`, `Transform`, `Sink` or `Combinator`. |
| `refresh` | boolean | Scan again even when a cached catalogue exists. |

Without a filter the result is a compact index of namespaces, because the full list for a typical project runs to tens of thousands of tokens. With `filter`, `namespace` or `category` the matching operators are listed one per line, grouped by namespace with the xmlns declaration of each.

The scanner applies the same rules as the editor toolbox, using metadata-only reflection: no package code is executed. The first scan of a project takes a few seconds. Results are cached in `%LOCALAPPDATA%\bonsai-mcp\catalogue` and reused until the package configuration or one of the referenced assemblies changes.

### getOperator

Returns everything about one installed operator: its kind and categories, the full type name, assembly and package, the summary from the XML documentation, the xmlns declaration, the exact XML element to paste into a workflow file, and each property with its type, enumeration values and default value.

| Argument | Type | Description |
|---|---|---|
| `name` | string | Required. The operator name, its `xsi:type` name or its full type name, matched case-insensitively. |
| `projectDir` | string | The project to search. Same default as `getOperatorCatalogue`. |
| `workflowPath` | string | A workflow whose project to search, as an alternative to `projectDir`. |

When no operator matches, the error lists up to ten operators whose names contain the requested text.

### openFile

Opens a workflow in the Bonsai editor. If an editor already has the file open, its window is brought to the front; otherwise the project's own Bonsai environment is launched on the file. A second editor is never started for the same file.

| Argument | Type | Description |
|---|---|---|
| `filePath` | string | Required. Path of the workflow to open. |
| `makeFrontmost` | boolean | Bring the editor window to the front. Default `true`. |

The result is a JSON object with `success`, `action` (`launched` or `focused`), `pid` and `bonsaiExe`, or a `message` explaining a failure. The executable is chosen in this order: the `BONSAI_EXE` environment variable; a `.bonsai\Bonsai.exe` in the workflow folder or one of its ancestors; the global installation in `%LOCALAPPDATA%\Bonsai\Bonsai.exe`. A `.bonsai\Bonsai.config` without an executable next to it stops the search and selects the global installation, which then picks up the local environment.

### installPackage

Unlike the tools above, this one changes the environment. It asks a running editor, through the live bridge of the Claude Code plugin, to install a package. The editor looks the package up in its package sources and shows the user a dialog naming the package, the version and the package source. If the user agrees, the editor closes, installs the package and its dependencies with its own package manager, which records them in `Bonsai.config`, and starts again on the same workflow.

| Argument | Type | Description |
|---|---|---|
| `packageId` | string | Required. The NuGet package id, for example `Bonsai.Audio`. |
| `version` | string | The version to install. Defaults to the highest stable version, or the highest prerelease when there is no stable one. |
| `path` | string | The workflow whose editor should install the package, when several editors are running. |
| `editorPid` | integer | The process id of that editor, as an alternative to `path`. |

The result says the editor is restarting, or that the user declined, or that the package is already installed, or that the editor is busy because another install dialog is open or the editor is about to close for one. The version installed is exactly the one the dialog named, from the package source it named. A package id or version that is not valid is refused before any package source is asked. A package no source has, a package whose licence must be accepted, an editor started without the bootstrapper, an editor without the live bridge and an editor too old to install packages are errors that say nothing was installed and point the user to `Tools` > `Manage Packages`. The call waits up to ten minutes for the user to answer the dialog.

## Running the IDE bridge

The IDE bridge is a long-running process. Start it in the foreground, or detach it as a background process:

```powershell
bonsai-mcp serve            # foreground, Ctrl+C to stop
bonsai-mcp serve --detach   # background process
```

On start, the bridge listens for WebSocket connections on `127.0.0.1:35701` and writes a lock file named `35701.lock` in the `ide` folder of the Claude Code configuration directory (`%USERPROFILE%\.claude\ide`, or `%CLAUDE_CONFIG_DIR%\ide` when that variable is set). The lock file announces an IDE named `Bonsai`, the workspace folders it covers, and an authentication token which every connection must present. The workspace folders are, for each open editor, the git root of its workflow, else the project root, else the workflow directory. The lock file is rewritten when editors open and close, and deleted when the bridge exits.

### Connecting from Claude Code

From a Claude Code session, type `/ide` and select `Bonsai`, or start the session with `claude --ide`. To connect automatically without `/ide`, set these two environment variables in the shell you start `claude` from, for example in PowerShell:

```powershell
$env:CLAUDE_CODE_SSE_PORT = "35701"
$env:ENABLE_IDE_INTEGRATION = "true"
```

Inside a VS Code terminal these variables already point at VS Code, so use `/ide` there instead.

Once connected, the input line shows the active workflow (for example `In multi-speaker.bonsai`) and the model receives the path of that workflow with each prompt. The context is pushed when the session connects, when a different editor becomes active, and when the active editor opens another file. The bridge also sends the current context again every 10 seconds.

The `serve` bridge cannot see inside the editor, so it always reports an empty selection on the active workflow file. Claude Code presents this as "the user opened this file". The bridge hosted by the [Claude Code Plugin](claude-code-plugin.md#selecting-nodes) also shares the workflow XML of the selected nodes.

## Commands

| Command | Description |
|---|---|
| `bonsai-mcp list [--json] [--watch] [--windows]` | The running Bonsai editors and the workflow, dirty, running and active state of each. `--watch` polls every second and prints open, close, change and activation events. `--windows` also lists every top-level window of each editor. |
| `bonsai-mcp outline <file.bonsai> [--xml] [--no-includes] [--no-props] [--depth n]` | The outline of a workflow, as returned by `getWorkflow`. |
| `bonsai-mcp scan [dir] [--namespace ns] [--filter text] [--category c] [--operator name] [--all] [--refresh] [--errors]` | The operator catalogue of a Bonsai project, as returned by `getOperatorCatalogue` and `getOperator`. `--all` lists every operator instead of the namespace index; `--errors` reports the assemblies that failed to load. The directory defaults to the current directory. |
| `bonsai-mcp open <file.bonsai> [--no-focus] [--bonsai-exe path]` | Focuses the editor that has the file open, or launches the project's Bonsai environment, as `openFile` does. |
| `bonsai-mcp stdio [--verbose]` | The MCP tool server which Claude Code starts. |
| `bonsai-mcp serve [--port n] [--workspace dir] [--verbose] [--detach]` | The IDE bridge. `--workspace` adds a workspace folder to the lock file and can be repeated. |
| `bonsai-mcp doctor` | Reports the lock directory, the bridge port, the global Bonsai installation and the running editors. |

The bridge port defaults to `35701` and can be changed with `--port` or the `BONSAI_MCP_PORT` environment variable. If you change it, change `CLAUDE_CODE_SSE_PORT` to match.

## Editor detection

The Bonsai editor runs as a child process of the Bonsai bootstrapper. It is launched with a `--@pipe` argument and its working directory is the directory of the workflow. `bonsai-mcp` finds these processes and reads the working directory and command line of each one from the process environment block. It then parses the title of the main window, which has the form `<file>.bonsai[*][ (Running)] - Bonsai`, to obtain the file name and the dirty and running flags. The project root is the nearest ancestor folder containing `.bonsai\Bonsai.config`.

The active editor is the one that owns the foreground window. The active flag is sticky: when you switch to the terminal running Claude Code, the editor you last used stays active.

Detection runs every second in the bridge and in the tool server. Reading another process's environment block is implemented for 64-bit processes only.

## Troubleshooting

**`claude mcp list` does not show `bonsai` as connected.**
Check that `bonsai-mcp doctor` runs from a plain terminal, which confirms the tool is installed and on the `PATH`, and that the .NET 8 runtime is installed. Claude Code spawns the command written in the registration, so a registration made against an old build path keeps using that path: remove it with `claude mcp remove bonsai` and add it again as above. Running `bonsai-mcp stdio --verbose` by hand should print nothing to standard output until it receives a request.

**`/ide` does not list Bonsai.**
Check that `bonsai-mcp serve` is running and that `bonsai-mcp doctor` reports the lock directory Claude Code uses. If `CLAUDE_CONFIG_DIR` is set for Claude Code, it must also be set for the bridge. Claude Code offers an IDE only when the session's working directory is inside one of the workspace folders in the lock file, so start `claude` inside the project folder, or add the folder with `--workspace`.

**`bonsai-mcp serve` exits with "cannot listen on 127.0.0.1:35701".**
Another process, usually a bridge that is already running, holds the port. Stop it, or choose another port with `--port` and update `CLAUDE_CODE_SSE_PORT`. If a previous bridge was killed without cleaning up, its lock file is stale; the next `bonsai-mcp serve` on the same port overwrites it.

**`claude -p` never connects to the editor.**
Print mode never attempts an IDE connection, with or without `--ide` and the environment variables. The automatic connection and the workflow context are available only in interactive sessions. The `mcp__bonsai__` tools work in both.

**The workflow path is missing or wrong.**
An untitled workflow has no path. Otherwise the path is taken from the editor's working directory and window title, then from a `.bonsai` file on the editor command line, then from the editor's list of recently used files. Run `bonsai-mcp list` to see what was detected, and `bonsai-mcp list --watch` to follow changes.

### Protocol notes

These notes record behaviour of the Claude Code command line interface (version 2.1.318) that the bridge depends on. They are useful when reading `bonsai-mcp serve --verbose` output or when implementing a similar bridge.

- The client connects with the WebSocket subprotocol `mcp` and aborts the handshake unless the server echoes it back, as RFC 6455 requires. It authenticates with the `X-Claude-Code-Ide-Authorization` header and sends an `ide_connected` notification after connecting.
- A server notification sent before the client's `notifications/initialized` message breaks the connection. The first context push therefore waits for it.
- The client registers its `selection_changed` handler after the connection settles, so a single early push can be lost. The bridge sends the active context again every 10 seconds for this reason.

## Roadmap

The following are planned and not available today:

- Publishing the `bonsai-mcp` package to nuget.org, so that installing it needs no local build.
- Starting the bridge automatically from the tool server.
- Static checks reported through `getDiagnostics`, such as missing include targets and xmlns assemblies absent from `Bonsai.config`.
- Expanding workflows embedded as resources in package assemblies.
- Checking that the workflow builds after `editWorkflow` applies an edit, and returning the build errors in the tool result. Today the tool, dry run included, checks only that the edits apply, so a workflow that cannot start, such as one with a missing operator between two nodes, is found when the user presses Start.
- Falling back to the environment of the running editor when the open workflow has never been saved. Today the catalogue and operator lookups fail with "no .bonsai/Bonsai.config found" in that case, because the editor's folder is not inside a project.
- Removing a package from the Bonsai environment, the counterpart of `installPackage`: uninstalling it the way Tools > Manage Packages does, with its dependencies that nothing else needs, and clearing its package, assembly reference and assembly location entries from `Bonsai.config`. Today a package can only be removed by hand in the package manager.
- Clearer errors from `editWorkflow` for nested addresses and connections, naming the addresses that are valid at that level, so that a failed edit inside a nested workflow is put right in one round trip. In rehearsal, errors such as "node at path '0' does not belong to the workflow at path '14'" and repeated failed disconnects cost several round trips each.
- Returning every match when installed operators share a name, such as `Threshold`, so that the model chooses between them in one call.
- Opening a new workflow in an editor that is already running with an empty workflow, instead of starting a second editor. Today, with a blank editor open, `openFile` on a newly written file starts another editor.
- Keeping file reads within the folders the calling session allows. Today `getWorkflow` reads any `.bonsai` file it is given a path to, even when the session's settings deny reads outside the working folder.
- Failing a package install promptly when a package source cannot be reached, and passing the chosen source to the install. Today an unreachable earlier source fails the install about a minute after the user confirms.
