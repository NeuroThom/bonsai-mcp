# Evaluation trials

`run-trial.ps1` runs one prompt as a headless Claude Code session set up the way the editor panel
sets up its session, then builds the workflow the session left behind and reports what happened.
It is the repeatable check for changes that should make the panel faster, cheaper or more
reliable: a shorter primer, a new knowledge entry, a different model.

**Cost.** A real trial starts Claude Code with `claude -p` and is billed like any other Claude Code
session, to whatever account `claude` is logged in to. A follow-up is billed again. Use `-DryRun`
to check a trial without starting Claude Code.

## What a trial measures

Per step, the report and `result.json` in the run folder give:

- time: the session's own duration and the wall time of the whole step
- cost: the `total_cost_usd` Claude Code reports, and the number of turns
- tool calls: the total, a count per tool, and one line per call with the paths and arguments it named
- permission denials: tools the session tried that the panel would have asked the user about
- build: whether `Bonsai.exe --check --no-boot` builds the workflow in the chosen environment
- checks: the case's expectations, such as operators that must appear in the result
- privacy: reads of instruction or settings files, writes outside the run folder, and reply text
  that suggests the session followed personal instructions or memory

A step passes when the session finished, the workflow built and every check passed. The script
exits with 0 only then.

## How it mirrors the panel

The panel builds its command line in `src/Bonsai.ClaudeCode/ClaudeSessionOptions.cs`. The script
reads the same sources rather than copies of them:

- `--tools` is the `PanelTools` constant, parsed from that file on every run. If the constant
  cannot be found or does not parse as a list of tool names, the script stops.
- `--append-system-prompt-file` is `src/BonsaiMcp/Knowledge/bonsai-primer.md`, the file the plugin
  embeds and the `getBonsaiKnowledge` tool returns. It is read from the repository source, so a
  trial can run a primer that the installed panel does not have yet. `-PrimerPath` points at
  another file.
- `--mcp-config` holds only the `bonsai` server, with `--strict-mcp-config`, so no other tool
  server is loaded. The panel copies the `bonsai` server registered with Claude Code. The harness
  uses `bonsai-mcp` on the `PATH`, or the executable `-BonsaiMcpExe` names.
- The `bonsai` server entry carries `"alwaysLoad": true`, as the panel writes it, so Claude Code
  loads the Bonsai tools up front instead of deferring them behind ToolSearch. `-DeferTools` leaves
  it off, so a trial can compare the two.
- The variables the panel removes before it starts Claude Code are the `InheritedSessionVariables`
  array, parsed from `src/Bonsai.ClaudeCode/ClaudeCodeView.cs` on every run. They are removed,
  along with any other Claude Code variable a parent session added. If the array cannot be found
  or parsed, the script stops.

`-ShowPanelSettings` prints the parsed tool list and variables as one line of JSON and stops. A
test in `tests/Bonsai.ClaudeCode.Tests` runs it and compares the output with the compiled
constants, so the parser and the plugin cannot drift apart unnoticed.

A headless session differs from the panel in these ways:

- It runs `claude -p` with `--output-format stream-json` instead of `--ide`, and sends the prompt on
  standard input after one line naming the open workflow. There is no editor, so the session reads
  and writes the `.bonsai` file with its file tools, and `editWorkflow` and `installPackage` have
  nothing to act on.
- While the session runs, `<TrialRoot>\.bonsai` is a directory junction to the environment's
  `.bonsai` folder, so the operator catalogue resolves. The script removes the junction it
  created, and only the link.

A trial also runs a restricted setup, which is a choice and not something a headless session
needs. The default panel offers Bash, PowerShell, Agent and SendMessage through `PanelTools` and
has no deny rules. A trial does not, so its results measure the restricted setup:

- `settings.json` is copied into the run folder's `.claude` folder. It keeps instruction files,
  auto memory and claude.ai connectors out of the session, denies Bash, PowerShell, Agent,
  SendMessage and Workflow, and blocks reads outside the run folder.
- `--disallowedTools` removes Bash, PowerShell and `openFile` from the session.
- `--permission-mode acceptEdits` runs with the reading Bonsai tools and `editWorkflow` allowed. A
  tool that is neither allowed nor denied, such as `installPackage`, shows up as a permission
  denial, which marks where the panel would have asked the user. A tool in `--disallowedTools` is
  absent from the session, so no denial is recorded for it.

## Cases

`cases.json` holds the cases. Each has an `id`, a `title`, a `prompt` and either a starting
`workflow` (a path relative to `cases.json`) or `startsFrom`, the id of the case whose result it
continues. Optional fields:

- `context`: text added after the line naming the open workflow, such as the selected node
- `note`: printed before the run, for anything a person running the case needs to know
- `expect`: checks after the prompt. `operators` must all appear in the workflow, `files` are
  patterns relative to the run folder that must each match a file, and `unchanged` says whether the
  workflow must be left as it was.
- `followUp`: a second prompt, with its own `expect`, sent by `-Resume`

The five cases follow one session building a webcam tracker: `build` starts from an empty
workflow, `package`, `explain` and `include` continue it, and `extend` continues `include`.

## Running a trial

The environment is any Bonsai environment folder holding `.bonsai\Bonsai.exe` with the packages
the cases need (Bonsai.Vision for `build`). The script needs `claude` and `bonsai-mcp` installed,
and works in PowerShell 7 and Windows PowerShell 5.1.

```
pwsh -File tools\evaluation\run-trial.ps1 -Case build -EnvironmentRoot C:\envs\tracking -DryRun
pwsh -File tools\evaluation\run-trial.ps1 -Case build -Run build-r1 -EnvironmentRoot C:\envs\tracking
pwsh -File tools\evaluation\run-trial.ps1 -Case include -FromRun build-r1 -Run include-r1 -EnvironmentRoot C:\envs\tracking
pwsh -File tools\evaluation\run-trial.ps1 -Run package-r1 -Resume -EnvironmentRoot C:\envs\with-audio
pwsh -File tools\evaluation\run-trial.ps1 -Run build-r1 -ReportOnly
```

In Windows PowerShell 5.1, which may refuse unsigned scripts:

```
powershell.exe -ExecutionPolicy Bypass -File tools\evaluation\run-trial.ps1 -Case build -EnvironmentRoot C:\envs\tracking -DryRun
```

`-DryRun` does every check a real run does, then prints the working folder, the full command line,
the prompt, the environment variables it clears, the MCP configuration and the settings, and
stops. It creates no folder, file or junction.

Useful parameters, each with a default:

- `-EnvironmentRoot`: the Bonsai environment, by default the current folder
- `-TrialRoot`: where run folders go, by default `%LOCALAPPDATA%\bonsai-mcp\trials`. It must lie
  outside the repository and outside the environment.
- `-BonsaiMcpExe`: the tool server, by default `bonsai-mcp` on the `PATH`. Point it at a local build
  to measure a change before installing it.
- `-Model`: passed to Claude Code as `--model`, by default none, as in the panel
- `-DeferTools`: leave `alwaysLoad` off the `bonsai` server, by default it is on, as in the panel
- `-Run`: the run folder name, by default the case id and the time
- `-Workflow`, `-Prompt`, `-PromptFile`: a run outside the case file
- `-TimeoutMinutes`: how long a session may run, 15 by default

`Get-Help tools\evaluation\run-trial.ps1 -Full` describes every parameter. Run folders are never
overwritten or deleted, so give each new run a new name.
