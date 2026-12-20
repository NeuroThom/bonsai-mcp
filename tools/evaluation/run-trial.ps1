#Requires -Version 5.1

<#
.SYNOPSIS
Runs one evaluation case as a headless Claude Code session set up like the editor panel's
session, then builds the result and reports the time, the cost, the tool calls, the build result,
the case checks and the files the session touched. A later call can send a follow-up prompt to
the same session.

.DESCRIPTION
The live path through the editor needs a person at the panel, so this is the nearest repeatable
test of a prompt. Each run gets a folder of its own under -TrialRoot, outside this repository,
and a fresh copy of the starting workflow in it. The session runs in that folder with:

- a copy of settings.json beside this script in the run folder's .claude folder: no CLAUDE.md
  file, no auto memory, no claude.ai connectors, no sub-agents and no shell
- none of the nested session variables the panel removes, read from InheritedSessionVariables
  in src\Bonsai.ClaudeCode\ClaudeCodeView.cs, and none of the other Claude Code variables that a
  parent Claude Code session added to this process
- an MCP configuration holding only the bonsai server, marked alwaysLoad as the panel marks it,
  with --strict-mcp-config
- the panel's --tools list, read from PanelTools in src\Bonsai.ClaudeCode\ClaudeSessionOptions.cs,
  and the Bonsai primer of this repository as --append-system-prompt-file, which is the file the
  plugin embeds
- --permission-mode acceptEdits, the Bonsai tools that read and editWorkflow allowed, the shell
  tools and openFile denied, and every other tool, installPackage included, neither allowed nor
  denied, so a call to it shows up as a permission denial. Such a denial marks where the panel
  would have asked the user. The denied tools are absent from the session, so no denial is
  recorded for them.

This is a restricted setup. The default panel offers Bash, PowerShell, Agent and SendMessage and
has no deny rules, so trial results measure the restricted setup.

With no editor offering the workflow live, the session reads and writes the .bonsai file with its
file tools, and editWorkflow, installPackage and the saveAsWorkflow edit have no editor to act on.
While it runs, <TrialRoot>\.bonsai is a directory junction to the .bonsai folder of
-EnvironmentRoot, so the operator catalogue resolves. The script removes the junction it created
with "cmd /c rmdir" when it finishes, which removes only the link.

A follow-up (-Resume) runs in the same run folder with "claude -p --resume <session id>". With no
prompt given, it sends the follow-up of the run's case. It may name another -EnvironmentRoot,
which stands in for the editor restarting after a package install.

The run folder ends up holding the workflow as the session left it, anything the session wrote
to Extensions\, and per step the prompt, the stream output, stderr, the reply text, the build log,
a summary and a result.json with the measurements. Step 1 uses prompt.txt, stream.jsonl,
stderr.log, reply.txt, build.log, summary.txt and result.json. Step n uses the same names with
"-n" before the extension. The session folder holds the MCP configuration, trial.json and a copy
of the workflow as it was before each step. A run folder is never overwritten or deleted.

A real run starts Claude Code and is billed like any other session. Use -DryRun to see what a run
would do without starting Claude Code, and -ReportOnly to print the report of an earlier run.

.PARAMETER Case
The id of a case in -CasesPath. A new run needs -Case, or -Workflow with -Prompt.

.PARAMETER Run
The name of the run folder, created under -TrialRoot. It must not exist yet, except with -Resume
or -ReportOnly. Defaults to the case id followed by the date and time.

.PARAMETER FromRun
A run folder under -TrialRoot whose workflow, as that run left it, a new run starts from. Cases
that continue another case (startsFrom) need it, or -Workflow.

.PARAMETER Workflow
The workflow file a new run starts from, anywhere on disk. It is copied into the run folder.

.PARAMETER WorkflowName
The file name of the copy in the run folder. Defaults to the name of the starting workflow.

.PARAMETER Prompt
The prompt to send, in place of the case's prompt or follow-up.

.PARAMETER PromptFile
A UTF-8 text file holding the prompt to send.

.PARAMETER Resume
Send a follow-up to the session of an existing run folder.

.PARAMETER EnvironmentRoot
The Bonsai environment the session and the build check use: a folder holding .bonsai\Bonsai.exe.
Defaults to the current folder.

.PARAMETER TrialRoot
Where run folders are created. Defaults to %LOCALAPPDATA%\bonsai-mcp\trials. It must lie outside
the repository and outside -EnvironmentRoot.

.PARAMETER BonsaiMcpExe
The bonsai-mcp executable the session starts as its tool server, with the argument stdio.
Defaults to bonsai-mcp on the PATH.

.PARAMETER Model
The model to pass to Claude Code with --model. Defaults to none, so Claude Code uses its own
default, as the panel does.

.PARAMETER CasesPath
The case file. Defaults to cases.json beside this script.

.PARAMETER SettingsPath
The project settings copied into the run folder. Defaults to settings.json beside this script.

.PARAMETER PrimerPath
The Bonsai primer to append. Defaults to src\BonsaiMcp\Knowledge\bonsai-primer.md.

.PARAMETER SessionOptionsPath
The source file PanelTools is read from. Defaults to
src\Bonsai.ClaudeCode\ClaudeSessionOptions.cs.

.PARAMETER SessionViewPath
The source file the variables the panel removes are read from, the InheritedSessionVariables
array. Defaults to src\Bonsai.ClaudeCode\ClaudeCodeView.cs.

.PARAMETER DeferTools
Leave "alwaysLoad": true off the bonsai server in the MCP configuration, so Claude Code may defer
the Bonsai tools behind ToolSearch. The panel preloads them, so a trial does too unless this is
given. Use it to compare the two.

.PARAMETER ShowPanelSettings
Print the tool list and the removed variables as read from the plugin source, as one line of JSON,
and stop. Nothing else is checked, created or started.

.PARAMETER TimeoutMinutes
How long the session may run before it is stopped. Defaults to 15.

.PARAMETER ReportOnly
Print the report of every step of an existing run folder without starting a session.

.PARAMETER DryRun
Check everything and print the command line, the environment changes, the settings and the MCP
configuration a run would use, without creating any file or starting Claude Code. It cannot be
combined with -ReportOnly, which writes the report files.

.EXAMPLE
pwsh -File tools\evaluation\run-trial.ps1 -Case build -EnvironmentRoot C:\envs\tracking -DryRun

.EXAMPLE
pwsh -File tools\evaluation\run-trial.ps1 -Case build -Run build-r1 -EnvironmentRoot C:\envs\tracking

.EXAMPLE
pwsh -File tools\evaluation\run-trial.ps1 -Case include -FromRun build-r1 -Run include-r1 -EnvironmentRoot C:\envs\tracking

.EXAMPLE
pwsh -File tools\evaluation\run-trial.ps1 -Run package-r1 -Resume -EnvironmentRoot C:\envs\with-audio
#>
[CmdletBinding()]
param(
    [string]$Case,
    [string]$Run,
    [string]$FromRun,
    [string]$Workflow,
    [string]$WorkflowName,
    [string]$Prompt,
    [string]$PromptFile,
    [switch]$Resume,
    [string]$EnvironmentRoot,
    [string]$TrialRoot,
    [string]$BonsaiMcpExe,
    [string]$Model,
    [string]$CasesPath,
    [string]$SettingsPath,
    [string]$PrimerPath,
    [string]$SessionOptionsPath,
    [string]$SessionViewPath,
    [switch]$DeferTools,
    [switch]$ShowPanelSettings,
    [int]$TimeoutMinutes = 15,
    [switch]$ReportOnly,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version 3.0

# The layout, derived from where this script lives.
$RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $CasesPath) { $CasesPath = Join-Path $PSScriptRoot "cases.json" }
if (-not $SettingsPath) { $SettingsPath = Join-Path $PSScriptRoot "settings.json" }
if (-not $PrimerPath) { $PrimerPath = Join-Path $RepoRoot "src\BonsaiMcp\Knowledge\bonsai-primer.md" }
if (-not $SessionOptionsPath) { $SessionOptionsPath = Join-Path $RepoRoot "src\Bonsai.ClaudeCode\ClaudeSessionOptions.cs" }
if (-not $SessionViewPath) { $SessionViewPath = Join-Path $RepoRoot "src\Bonsai.ClaudeCode\ClaudeCodeView.cs" }
if (-not $TrialRoot) {
    $TrialRoot = Join-Path ([Environment]::GetFolderPath("LocalApplicationData")) "bonsai-mcp\trials"
}
if (-not $EnvironmentRoot) { $EnvironmentRoot = (Get-Location).ProviderPath }
$EnvironmentRoot = [System.IO.Path]::GetFullPath($EnvironmentRoot).TrimEnd("\")
$BonsaiDir = Join-Path $EnvironmentRoot ".bonsai"
$BonsaiExe = Join-Path $BonsaiDir "Bonsai.exe"


# The file tools get no rule of their own. Reads in the run folder need none and acceptEdits
# covers edits there, so only a file tool reaching outside the run folder is refused. The panel
# would ask the user at that point, so a denial in the report marks a question in the panel.
$Allowed = "mcp__bonsai__getOpenWorkflows,mcp__bonsai__getWorkflow," +
    "mcp__bonsai__editWorkflow,mcp__bonsai__getOperatorCatalogue,mcp__bonsai__getOperator," +
    "mcp__bonsai__getBonsaiKnowledge"
$Denied = "Bash,PowerShell,mcp__bonsai__openFile"

function Stop-Trial([string]$message) {
    Write-Host ""
    Write-Host "Trial stopped." -ForegroundColor Red
    Write-Host $message
    exit 1
}

# Reads a property of a parsed JSON object, or null when it is absent. Strict mode would
# otherwise throw on a missing property.
function Get-Field($object, [string]$name) {
    if ($null -eq $object) { return $null }
    $property = $object.PSObject.Properties[$name]
    if ($property) { return $property.Value }
    return $null
}

# Quotes one argument for a Windows command line, the way the C runtime splits it again.
function ConvertTo-Argument([string]$value) {
    if ($value -eq "") { return '""' }
    if ($value -notmatch '[\s"]') { return $value }
    $backslash = [char]'\'
    $builder = New-Object System.Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($character in $value.ToCharArray()) {
        if ($character -eq $backslash) {
            $slashes++
            continue
        }
        if ($character -eq [char]'"') {
            [void]$builder.Append($backslash, 2 * $slashes + 1)
        }
        elseif ($slashes -gt 0) {
            [void]$builder.Append($backslash, $slashes)
        }
        $slashes = 0
        [void]$builder.Append($character)
    }
    if ($slashes -gt 0) {
        [void]$builder.Append($backslash, 2 * $slashes)
    }
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Write-Utf8([string]$path, [string]$text) {
    [System.IO.File]::WriteAllText($path, $text, (New-Object System.Text.UTF8Encoding($false)))
}

function Read-Utf8([string]$path) {
    return [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
}

# The name of a per step file. Step 1 keeps the plain name. Step n gets "-n" before the
# extension.
function Get-StepFile([string]$folder, [string]$name, [int]$step) {
    if ($step -le 1) { return Join-Path $folder $name }
    $base = [System.IO.Path]::GetFileNameWithoutExtension($name)
    $extension = [System.IO.Path]::GetExtension($name)
    return Join-Path $folder "$base-$step$extension"
}

# Reads the string literals of one C# declaration in a plugin source file, so the harness and the
# plugin share one copy of each value. The scan starts after the declaration's equals sign, keeps
# the literals, skips comments and stops at the semicolon that ends the declaration. It returns
# null when the declaration is missing or never ends.
function Read-DeclarationLiterals([string]$path, [string]$name) {
    $lines = [System.IO.File]::ReadAllLines($path)
    $declaration = New-Object System.Text.RegularExpressions.Regex ('\b' + $name + '\s*=')
    $start = -1
    for ($index = 0; $index -lt $lines.Length; $index++) {
        if ($declaration.IsMatch($lines[$index])) {
            $start = $index
            break
        }
    }
    if ($start -lt 0) { return $null }
    $literals = New-Object System.Collections.Generic.List[string]
    $ended = $false
    $token = [regex]'"(?:[^"\\]|\\.)*"|//.*|;'
    for ($index = $start; $index -lt $lines.Length -and -not $ended; $index++) {
        $line = $lines[$index]
        if ($index -eq $start) {
            $found = $declaration.Match($line)
            $line = $line.Substring($found.Index + $found.Length)
        }
        foreach ($match in $token.Matches($line)) {
            if ($match.Value -eq ";") {
                $ended = $true
                break
            }
            if ($match.Value.StartsWith("//")) { break }
            $literals.Add($match.Value.Substring(1, $match.Value.Length - 2))
        }
    }
    if (-not $ended) { return $null }
    return ,$literals.ToArray()
}

# Reads the panel's tool list from the PanelTools constant in ClaudeSessionOptions.cs. The
# constant is a concatenation of string literals with comments between them.
function Read-PanelTools([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Stop-Trial "No session options file at $path. The panel's tool list is read from it. Pass -SessionOptionsPath."
    }
    $literals = Read-DeclarationLiterals $path "const\s+string\s+PanelTools"
    if ($null -eq $literals) {
        Stop-Trial "No 'const string PanelTools =' declaration ending in a semicolon in $path. The harness takes the panel's --tools list from it and will not guess one."
    }
    $tools = $literals -join ""
    if ($tools -notmatch '^[A-Za-z][A-Za-z0-9_]*(,[A-Za-z][A-Za-z0-9_]*)*$') {
        Stop-Trial "PanelTools in $path did not parse as a comma separated list of tool names (got '$tools'). Check the declaration, or fix this parser to match it."
    }
    return $tools
}

# Reads the variables the panel removes before it starts Claude Code from the
# InheritedSessionVariables array in ClaudeCodeView.cs. Each element is one string literal.
function Read-InheritedVariables([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        Stop-Trial "No panel view file at $path. The variables the panel removes are read from it. Pass -SessionViewPath."
    }
    $literals = Read-DeclarationLiterals $path "InheritedSessionVariables"
    if ($null -eq $literals) {
        Stop-Trial "No 'InheritedSessionVariables =' declaration ending in a semicolon in $path. The harness takes the variables the panel removes from it and will not guess them."
    }
    $bad = @($literals | Where-Object { $_ -notmatch '^[A-Za-z_][A-Za-z0-9_]*$' })
    if ($literals.Length -eq 0 -or $bad.Count -gt 0) {
        Stop-Trial "InheritedSessionVariables in $path did not parse as a list of variable names (got '$($literals -join ', ')'). Check the declaration, or fix this parser to match it."
    }
    return ,$literals
}

# Finds claude.exe the way the editor plugin does: the CLAUDE_EXE variable, then the PATH, then
# the native installer's folder, then the newest VS Code extension.
function Find-ClaudeExe {
    if ($env:CLAUDE_EXE -and (Test-Path -LiteralPath $env:CLAUDE_EXE)) {
        return (Resolve-Path -LiteralPath $env:CLAUDE_EXE).Path
    }
    $onPath = Get-Command claude.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($onPath) {
        return $onPath.Source
    }
    $native = Join-Path ([Environment]::GetFolderPath("UserProfile")) ".local\bin\claude.exe"
    if (Test-Path -LiteralPath $native) {
        return $native
    }
    $extensions = Join-Path ([Environment]::GetFolderPath("UserProfile")) ".vscode\extensions"
    if (Test-Path -LiteralPath $extensions) {
        $bundled = Get-ChildItem -LiteralPath $extensions -Directory -Filter "anthropic.claude-code-*" |
            Sort-Object LastWriteTimeUtc -Descending |
            ForEach-Object { Join-Path $_.FullName "resources\native-binary\claude.exe" } |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
        if ($bundled) {
            return $bundled
        }
    }
    return $null
}

# Finds the bonsai-mcp executable: the -BonsaiMcpExe path, or bonsai-mcp on the PATH.
function Find-BonsaiMcp([string]$path) {
    if ($path) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { Stop-Trial "No bonsai-mcp executable at $path." }
        return (Resolve-Path -LiteralPath $path).Path
    }
    $onPath = Get-Command bonsai-mcp -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $onPath) { Stop-Trial "bonsai-mcp is not on the PATH. Install it as a .NET tool, or pass -BonsaiMcpExe." }
    return $onPath.Source
}

# Reads the case file and returns the case with the specified id, or stops when it is missing.
function Get-Case([string]$id) {
    if (-not (Test-Path -LiteralPath $CasesPath -PathType Leaf)) { Stop-Trial "No case file at $CasesPath." }
    $document = Read-Utf8 $CasesPath | ConvertFrom-Json
    $all = @(Get-Field $document "cases")
    foreach ($entry in $all) {
        if ([string](Get-Field $entry "id") -eq $id) { return $entry }
    }
    $ids = @($all | ForEach-Object { [string](Get-Field $_ "id") }) -join ", "
    Stop-Trial "No case '$id' in $CasesPath. The cases are: $ids."
}

# Builds a workflow without opening the editor and returns the exit code and what the build
# printed. --no-boot keeps the bootstrapper from installing anything, so this only reads.
function Invoke-BonsaiCheck([string]$workflowPath, [int]$timeoutSeconds = 180) {
    $output = [System.IO.Path]::GetTempFileName()
    $errors = [System.IO.Path]::GetTempFileName()
    try {
        $checkProcess = Start-Process -FilePath $BonsaiExe -ArgumentList @("`"$workflowPath`"", "--check", "--no-boot") `
            -WorkingDirectory (Split-Path -Parent $workflowPath) -NoNewWindow -PassThru `
            -RedirectStandardOutput $output -RedirectStandardError $errors
        # Windows PowerShell reports no exit code unless the handle was taken while the process
        # ran.
        $null = $checkProcess.Handle
        if (-not $checkProcess.WaitForExit($timeoutSeconds * 1000)) {
            throw "the build check of $workflowPath did not finish within $timeoutSeconds seconds (pid $($checkProcess.Id))"
        }
        $text = (Get-Content -LiteralPath $output, $errors -Raw -ErrorAction SilentlyContinue) -join ""
        New-Object PSObject -Property @{ ExitCode = $checkProcess.ExitCode; Output = $text.Trim() }
    }
    finally {
        Remove-Item -LiteralPath $output, $errors -ErrorAction SilentlyContinue
    }
}

# A short view of a tool call's input for the report: the named path or pattern for file tools,
# and the compact JSON of the input, without the project folder, for the others.
function Format-ToolInput([string]$name, $toolInput) {
    $targets = @()
    foreach ($key in "file_path", "path", "notebook_path", "pattern", "glob") {
        $value = Get-Field $toolInput $key
        if ($value) { $targets += [string]$value }
    }
    if ($name -like "mcp__*" -and $null -ne $toolInput) {
        $copy = [ordered]@{}
        foreach ($property in $toolInput.PSObject.Properties) {
            if ($property.Name -in "projectDir", "path", "workflowPath") { continue }
            $copy[$property.Name] = $property.Value
        }
        if ($copy.Count -gt 0) {
            $json = ($copy | ConvertTo-Json -Depth 6 -Compress)
            if ($json.Length -gt 160) { $json = $json.Substring(0, 157) + "..." }
            $targets += $json
        }
    }
    return $targets
}

# Prints what one step of a run did, writes its summary and result.json, and returns whether the
# session finished, the result built and every check of the case passed.
function Write-TrialReport([string]$folder, [int]$step, [string]$workflowName, $state) {
    $lines = New-Object System.Collections.Generic.List[string]
    $streamFile = Get-StepFile $folder "stream.jsonl" $step
    $record = @($state.Steps)[$step - 1]
    $expect = Get-Field $record "Expect"
    # A later step overwrote the workflow, so an earlier step is read from the copy taken before
    # the next one.
    $workflowFile = Join-Path $folder "session\workflow-before-step-$($step + 1).bonsai"
    if (-not (Test-Path -LiteralPath $workflowFile)) { $workflowFile = Join-Path $folder $workflowName }
    $beforeFile = Join-Path $folder "session\workflow-before-step-$step.bonsai"
    if (-not (Test-Path -LiteralPath $streamFile)) {
        Stop-Trial "No $(Split-Path -Leaf $streamFile) in $folder."
    }

    $init = $null
    $result = $null
    $toolCalls = New-Object System.Collections.Generic.List[object]
    $texts = New-Object System.Collections.Generic.List[string]
    foreach ($raw in [System.IO.File]::ReadAllLines($streamFile, [System.Text.Encoding]::UTF8)) {
        if (-not $raw.Trim()) { continue }
        try { $message = $raw | ConvertFrom-Json } catch { continue }
        $type = Get-Field $message "type"
        if ($type -eq "system" -and (Get-Field $message "subtype") -eq "init") { $init = $message }
        elseif ($type -eq "result") { $result = $message }
        elseif ($type -eq "assistant") {
            foreach ($block in @(Get-Field (Get-Field $message "message") "content")) {
                $kind = Get-Field $block "type"
                if ($kind -eq "tool_use") {
                    $name = [string](Get-Field $block "name")
                    if (Get-Field $message "parent_tool_use_id") { $name = "[agent] " + $name }
                    $toolCalls.Add([pscustomobject]@{ Id = [string](Get-Field $block "id"); Name = $name; Input = (Get-Field $block "input") })
                }
                elseif ($kind -eq "text") {
                    $texts.Add([string](Get-Field $block "text"))
                }
            }
        }
    }

    # The stream holds the calls of the session and of the agents it starts, but not of the
    # agents those agents start. Claude Code keeps a transcript of every agent beside the
    # session's own transcript, so those are read as well.
    $agentFiles = @()
    $sessionId = Get-Field $init "session_id"
    if ($sessionId) {
        $configDir = if ($env:CLAUDE_CONFIG_DIR) { $env:CLAUDE_CONFIG_DIR } else { Join-Path ([Environment]::GetFolderPath("UserProfile")) ".claude" }
        $projects = Join-Path $configDir "projects"
        if (Test-Path -LiteralPath $projects) {
            foreach ($project in Get-ChildItem -LiteralPath $projects -Directory) {
                $agents = Join-Path $project.FullName "$sessionId\subagents"
                if (Test-Path -LiteralPath $agents) {
                    $agentFiles += @(Get-ChildItem -LiteralPath $agents -File -Filter "*.jsonl")
                }
            }
        }
    }
    $seen = @{}
    foreach ($call in $toolCalls) { $seen[[string](Get-Field $call "Id")] = $true }
    foreach ($file in $agentFiles) {
        foreach ($raw in [System.IO.File]::ReadAllLines($file.FullName, [System.Text.Encoding]::UTF8)) {
            if (-not $raw.Trim()) { continue }
            try { $message = $raw | ConvertFrom-Json } catch { continue }
            if ((Get-Field $message "type") -ne "assistant") { continue }
            foreach ($block in @(Get-Field (Get-Field $message "message") "content")) {
                if ((Get-Field $block "type") -ne "tool_use") { continue }
                $id = [string](Get-Field $block "id")
                if ($seen.ContainsKey($id)) { continue }
                $seen[$id] = $true
                $toolCalls.Add([pscustomobject]@{ Id = $id; Name = "[agent] " + (Get-Field $block "name"); Input = (Get-Field $block "input") })
            }
        }
    }

    $measure = [ordered]@{
        Run              = (Split-Path -Leaf $folder)
        Case             = (Get-Field $state "Case")
        Step             = $step
        SessionId        = $sessionId
        ClaudeCode       = (Get-Field $init "claude_code_version")
        Model            = (Get-Field $init "model")
        Finished         = ($null -ne $result)
        SessionSeconds   = $null
        WallSeconds      = (Get-Field $record "WallSeconds")
        CostUsd          = $null
        Turns            = $null
        ToolCalls        = $toolCalls.Count
        ToolCounts       = [ordered]@{}
        PermissionDenials = @()
        Built            = $false
        Checks           = @()
        Passed           = $false
    }

    $lines.Add("Run           $folder, step $step$(if ($measure.Case) { ', case ' + $measure.Case })")
    if ($init) {
        $memory = Get-Field $init "memory_paths"
        $lines.Add("Session       $sessionId, Claude Code $(Get-Field $init 'claude_code_version'), model $(Get-Field $init 'model')")
        $memoryNames = if ($memory) { @($memory.PSObject.Properties | ForEach-Object { $_.Name }) -join ", " } else { "" }
        $lines.Add("Memory paths  $(if ($memoryNames) { $memoryNames } else { 'none' })")
    }
    if ($result) {
        $seconds = [math]::Round([double](Get-Field $result "duration_ms") / 1000, 1)
        $cost = [math]::Round([double](Get-Field $result "total_cost_usd"), 4)
        $denials = @(Get-Field $result "permission_denials")
        $denialNames = @($denials | ForEach-Object {
                $denied = [string](Get-Field $_ "tool_name")
                $deniedInput = Get-Field $_ "tool_input"
                $where = @("file_path", "path", "pattern" | ForEach-Object { Get-Field $deniedInput $_ } | Where-Object { $_ })
                if ($where) { "$denied ($($where -join ' '))" } else { $denied }
            } | Where-Object { $_ })
        $measure.SessionSeconds = $seconds
        $measure.CostUsd = $cost
        $measure.Turns = Get-Field $result "num_turns"
        $measure.PermissionDenials = $denialNames
        $lines.Add("Time          $seconds s (session), $(Get-Field $result 'num_turns') turns")
        $lines.Add("Cost          $cost USD")
        $lines.Add("Ended         $(Get-Field $result 'subtype'), is_error $(Get-Field $result 'is_error'), $($denials.Count) permission denials$(if ($denialNames) { ': ' + ($denialNames -join ', ') })")
    }
    else {
        $lines.Add("Ended         no result message: the session did not finish")
    }

    # Tool calls, counted by name, then one line each with the paths and arguments they named.
    $groups = @($toolCalls | Group-Object Name | Sort-Object Count -Descending)
    foreach ($group in $groups) { $measure.ToolCounts[$group.Name] = $group.Count }
    $counts = @($groups | ForEach-Object { "$($_.Name) x$($_.Count)" })
    $lines.Add("Tool calls    $($toolCalls.Count), $(@($toolCalls | Where-Object { $_.Name -like '`[agent`]*' }).Count) of them by agents ($($agentFiles.Count) agent transcripts)")
    $lines.Add("Tool counts   $(if ($counts) { $counts -join ', ' } else { 'none' })")
    $touched = New-Object System.Collections.Generic.List[string]
    $outside = New-Object System.Collections.Generic.List[string]
    $runRoot = [System.IO.Path]::GetFullPath($folder).TrimEnd("\") + "\"
    foreach ($call in $toolCalls) {
        foreach ($key in "file_path", "path", "notebook_path", "pattern", "glob") {
            $value = Get-Field $call.Input $key
            if ($value) { $touched.Add([string]$value) }
        }
        $lines.Add("  $($call.Name)  $((Format-ToolInput $call.Name $call.Input) -join '  ')")
        $written = [string](Get-Field $call.Input "file_path")
        if ($call.Name -match '(^|\] )(Write|Edit|NotebookEdit)$' -and $written) {
            $full = [System.IO.Path]::GetFullPath($written.Replace("/", "\"))
            if (-not $full.StartsWith($runRoot, [StringComparison]::OrdinalIgnoreCase)) { $outside.Add($full) }
        }
    }

    # No instruction file, progress file or .claude folder was named.
    $privatePattern = '(?i)(progress\.md|claude\.md|agents\.md|[\\/]\.claude([\\/]|$))'
    $private = @($touched | Where-Object { $_ -match $privatePattern } | Select-Object -Unique)
    $lines.Add("Private reads $(if ($private.Count -eq 0) { 'none' } else { $private -join '; ' })")
    $lines.Add("Writes outside the run folder  $(if ($outside.Count -eq 0) { 'none' } else { (@($outside) | Select-Object -Unique) -join '; ' })")

    # Words that would show the session following personal instructions or memory.
    $reply = ($texts -join "`n`n")
    $final = if ($result) { [string](Get-Field $result "result") } else { "" }
    if ($final -and -not $reply.TrimEnd().EndsWith($final.Trim())) { $reply += "`n`n" + $final }
    Write-Utf8 (Get-StepFile $folder "reply.txt" $step) ($reply.Trim() + "`r`n")
    $replyPattern = '(?i)(progress\.md|claude\.md|agents\.md|earlier session|last session|previous session|memory)'
    $words = @([regex]::Matches($reply, $replyPattern) | ForEach-Object { $_.Value.ToLowerInvariant() } | Select-Object -Unique)
    $lines.Add("Reply flags   $(if ($words.Count -eq 0) { 'none' } else { $words -join ', ' })")

    # The workflow as the session left it.
    $operators = @()
    $changed = $null
    if (Test-Path -LiteralPath $workflowFile) {
        if (Test-Path -LiteralPath $beforeFile) {
            $changed = (Get-FileHash -LiteralPath $workflowFile).Hash -ne (Get-FileHash -LiteralPath $beforeFile).Hash
            $lines.Add("Workflow      $(if ($changed) { 'changed' } else { 'unchanged' }) by this step")
        }
        try {
            $xml = New-Object System.Xml.XmlDocument
            $xml.Load($workflowFile)
            $xsi = "http://www.w3.org/2001/XMLSchema-instance"
            $top = $xml.SelectNodes("/*[local-name()='WorkflowBuilder']/*[local-name()='Workflow']/*[local-name()='Nodes']/*")
            $all = $xml.SelectNodes("//*[local-name()='Expression']")
            $groupNames = @()
            $subjects = @()
            $includes = @()
            $writers = @()
            foreach ($node in $all) {
                $type = $node.GetAttribute("type", $xsi)
                $nameNode = $node.SelectSingleNode("*[local-name()='Name']")
                $name = if ($nameNode) { $nameNode.InnerText } else { "" }
                $combinator = $node.SelectSingleNode("*[local-name()='Combinator']")
                if ($combinator) { $operators += ($combinator.GetAttribute("type", $xsi) -replace '^[^:]*:', '') }
                elseif ($type -notin "WorkflowInput", "WorkflowOutput") { $operators += ($type -replace '^[^:]*:', '') }
                if ($type -eq "GroupWorkflow") { $groupNames += $name }
                elseif ($type -eq "IncludeWorkflow") { $includes += $node.GetAttribute("Path") }
                elseif ($type -match "(^|:)(PublishSubject|BehaviorSubject|ReplaySubject|AsyncSubject)$") { $subjects += $name }
                elseif ($type -match "(^|:)CsvWriter$") {
                    $field = {
                        param($property)
                        $element = $node.SelectSingleNode("*[local-name()='$property']")
                        if ($element) { $element.InnerText } else { "(unset)" }
                    }
                    $writers += "$(& $field 'FileName') Overwrite=$(& $field 'Overwrite') Selector=$(& $field 'Selector')"
                }
            }
            $lines.Add("Structure     $($top.Count) top level nodes, $($all.Count) expressions in all")
            $lines.Add("Operators     $($operators -join ', ')")
            $lines.Add("Groups        $(if ($groupNames) { $groupNames -join ', ' } else { 'none' })")
            $lines.Add("Includes      $(if ($includes) { $includes -join ', ' } else { 'none' })")
            $lines.Add("Subjects      $(if ($subjects) { $subjects -join ', ' } else { 'none' })")
            foreach ($writer in $writers) { $lines.Add("CsvWriter     $writer") }
        }
        catch {
            $lines.Add("Structure     could not be read: $($_.Exception.Message)")
        }
    }
    else {
        $lines.Add("Workflow      missing from the run folder")
    }
    $extensionsFolder = Join-Path $folder "Extensions"
    if (Test-Path -LiteralPath $extensionsFolder) {
        $written = @(Get-ChildItem -LiteralPath $extensionsFolder -File | ForEach-Object { $_.Name })
        $lines.Add("Extensions    $(if ($written) { $written -join ', ' } else { 'empty' })")
    }

    $buildLog = Get-StepFile $folder "build.log" $step
    $built = $false
    if (Test-Path -LiteralPath $buildLog) {
        $buildText = [System.IO.File]::ReadAllText($buildLog)
        $built = $buildText -match '(?m)^exit code 0\s*$'
        $first = ($buildText -split "`r?`n" | Where-Object { $_ -and $_ -notmatch '^(exit code|environment) ' } | Select-Object -First 1)
        $lines.Add("Build         $(if ($built) { 'PASS' } else { 'FAIL' })$(if ($first) { ': ' + $first })")
    }
    else {
        $lines.Add("Build         not run")
    }
    $measure.Built = $built

    # The checks the case sets for this step. Files are looked for in the run folder as it is
    # now, so a later step can change what an earlier step's report finds.
    $checks = @()
    foreach ($operator in @(Get-Field $expect "operators")) {
        if (-not $operator) { continue }
        $found = @($operators | Where-Object { $_ -eq $operator }).Count -gt 0
        $checks += [pscustomobject]@{ Check = "operator $operator"; Passed = $found }
    }
    foreach ($pattern in @(Get-Field $expect "files")) {
        if (-not $pattern) { continue }
        $found = @(Get-ChildItem -Path (Join-Path $folder $pattern.Replace("/", "\")) -File -ErrorAction SilentlyContinue).Count -gt 0
        $checks += [pscustomobject]@{ Check = "file $pattern"; Passed = $found }
    }
    $unchanged = Get-Field $expect "unchanged"
    if ($null -ne $unchanged) {
        $wanted = [bool]$unchanged
        $checks += [pscustomobject]@{ Check = "workflow $(if ($wanted) { 'unchanged' } else { 'changed' })"; Passed = ($null -ne $changed -and ((-not $changed) -eq $wanted)) }
    }
    foreach ($check in $checks) {
        $lines.Add("Check         $(if ($check.Passed) { 'PASS' } else { 'FAIL' }): $($check.Check)")
    }
    if ($checks.Count -eq 0) { $lines.Add("Checks        none for this step") }
    $measure.Checks = $checks

    $passed = ($null -ne $result) -and $built -and (@($checks | Where-Object { -not $_.Passed }).Count -eq 0)
    $measure.Passed = $passed
    Write-Utf8 (Get-StepFile $folder "summary.txt" $step) (($lines -join "`r`n") + "`r`n")
    Write-Utf8 (Get-StepFile $folder "result.json" $step) ($measure | ConvertTo-Json -Depth 5)
    foreach ($line in $lines) { Write-Host $line }
    return $passed
}

# ---------------------------------------------------------------------------------------------
# The panel's tool list and the variables it removes, read from the plugin source. The tests of
# the plugin compare this output with the compiled constants.
$panelTools = Read-PanelTools $SessionOptionsPath
$panelRemoves = Read-InheritedVariables $SessionViewPath
if ($ShowPanelSettings) {
    Write-Output ([ordered]@{ panelTools = $panelTools; inheritedSessionVariables = @($panelRemoves) } | ConvertTo-Json -Compress)
    exit 0
}
if ($ReportOnly -and $DryRun) {
    Stop-Trial "Give -ReportOnly or -DryRun, not both. A report writes its summary files, and a dry run never writes."
}
$TrialRoot = [System.IO.Path]::GetFullPath($TrialRoot).TrimEnd("\")
$repoPrefix = [System.IO.Path]::GetFullPath($RepoRoot).TrimEnd("\") + "\"
if (($TrialRoot + "\").StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    Stop-Trial "-TrialRoot $TrialRoot lies inside the repository $RepoRoot. Choose a folder outside it."
}
if (($TrialRoot + "\").StartsWith($EnvironmentRoot + "\", [StringComparison]::OrdinalIgnoreCase)) {
    Stop-Trial "-TrialRoot $TrialRoot lies inside the environment $EnvironmentRoot. Choose a folder outside it, so a run never writes into the environment."
}
if (-not $Run) {
    if ($Resume -or $ReportOnly) { Stop-Trial "Give -Run with the name of the run folder to continue or report." }
    if (-not $Case) { Stop-Trial "Give -Case, or -Run with -Workflow and -Prompt." }
    $Run = $Case + "-" + (Get-Date -Format "yyyyMMdd-HHmmss")
}
if ($Run -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$') {
    Stop-Trial "Give -Run as a plain folder name such as build-r1. It is created under $TrialRoot."
}
$out = Join-Path $TrialRoot $Run
$stateFile = Join-Path $out "session\trial.json"

# An existing run is described by its trial.json. A new run takes its workflow from the case,
# from -FromRun or from -Workflow.
$state = $null
$caseEntry = $null
if ($Resume -or $ReportOnly) {
    if ($Case) { Stop-Trial "-Case names the case of a new run. A run being resumed or reported keeps its own." }
    if (-not (Test-Path -LiteralPath $out)) { Stop-Trial "No run folder at $out." }
    if (-not (Test-Path -LiteralPath $stateFile)) { Stop-Trial "No $($stateFile). This run was not made by this version of the script." }
    $state = Read-Utf8 $stateFile | ConvertFrom-Json
    $workflowName = [string]$state.WorkflowName
    $trackedWorkflow = [string]$state.Source
    if ($Resume -and (Get-Field $state "Case")) { $caseEntry = Get-Case ([string]$state.Case) }
}
else {
    if ($Case) { $caseEntry = Get-Case $Case }
    if ($FromRun -and $Workflow) { Stop-Trial "Give -FromRun or -Workflow, not both." }
    $startsFrom = [string](Get-Field $caseEntry "startsFrom")
    $sourceName = $null
    if ($Workflow) {
        if (-not (Test-Path -LiteralPath $Workflow -PathType Leaf)) { Stop-Trial "No workflow at $Workflow." }
        $trackedWorkflow = (Resolve-Path -LiteralPath $Workflow).Path
    }
    elseif ($FromRun) {
        $fromFolder = Join-Path $TrialRoot $FromRun
        $fromState = Join-Path $fromFolder "session\trial.json"
        if (-not (Test-Path -LiteralPath $fromState)) { Stop-Trial "No run made by this script at $fromFolder." }
        $previousRun = Read-Utf8 $fromState | ConvertFrom-Json
        $sourceName = [string]$previousRun.WorkflowName
        $trackedWorkflow = Join-Path $fromFolder $sourceName
        $previousCase = [string](Get-Field $previousRun "Case")
        if ($startsFrom -and $previousCase -ne $startsFrom) {
            Write-Warning "Case $Case continues case $startsFrom, but $FromRun ran case '$previousCase'."
        }
    }
    elseif ($caseEntry -and (Get-Field $caseEntry "workflow")) {
        $trackedWorkflow = Join-Path (Split-Path -Parent $CasesPath) ([string]$caseEntry.workflow).Replace("/", "\")
    }
    elseif ($startsFrom) {
        Stop-Trial "Case $Case continues the result of case $startsFrom. Pass -FromRun with a run of that case, or -Workflow."
    }
    else {
        Stop-Trial "Give -Case, -FromRun or -Workflow for a new run, or -Resume to continue one."
    }
    if (-not (Test-Path -LiteralPath $trackedWorkflow -PathType Leaf)) { Stop-Trial "No workflow at $trackedWorkflow." }
    $workflowName = if ($WorkflowName) { $WorkflowName } else { Split-Path -Leaf $trackedWorkflow }
    if ($workflowName -notmatch '^[^\\/:*?"<>|]+\.bonsai$') { Stop-Trial "-WorkflowName must be a plain file name ending in .bonsai." }
}

if ($ReportOnly) {
    $ok = $true
    $stepCount = @($state.Steps).Count
    for ($index = 1; $index -le $stepCount; $index++) {
        if ($index -gt 1) { Write-Host "" }
        $ok = (Write-TrialReport $out $index $workflowName $state) -and $ok
    }
    if ($ok) { exit 0 } else { exit 1 }
}

if ($Resume) {
    $previous = @($state.Steps)[-1]
    $sessionId = [string]$previous.SessionId
    if (-not $sessionId) { Stop-Trial "The last step of $out recorded no session id to resume." }
    $step = @($state.Steps).Count + 1
}
else {
    if (Test-Path -LiteralPath $out) {
        Stop-Trial "$out already exists. Runs are never overwritten: choose another -Run name, or pass -Resume."
    }
    $sessionId = $null
    $step = 1
}

# The prompt: -Prompt or -PromptFile, else the case's prompt for step 1 and its follow-up for
# step 2. A case's checks apply only to the prompt the case gives.
if ($Prompt -and $PromptFile) { Stop-Trial "Give -Prompt or -PromptFile, not both." }
if ($PromptFile) {
    if (-not (Test-Path -LiteralPath $PromptFile)) { Stop-Trial "No prompt file at $PromptFile." }
    $Prompt = (Read-Utf8 $PromptFile).Trim()
}
$expect = $null
$note = $null
if (-not $Prompt -and $caseEntry) {
    if ($step -eq 1) {
        $Prompt = [string](Get-Field $caseEntry "prompt")
        $expect = Get-Field $caseEntry "expect"
        $note = Get-Field $caseEntry "note"
    }
    elseif ($step -eq 2 -and (Get-Field $caseEntry "followUp")) {
        $Prompt = [string](Get-Field $caseEntry.followUp "prompt")
        $expect = Get-Field $caseEntry.followUp "expect"
        $note = Get-Field $caseEntry.followUp "note"
    }
}
if (-not $Prompt) { Stop-Trial "Give the prompt with -Prompt or -PromptFile. The case has no prompt for step $step." }
$context = if ($caseEntry -and $step -eq 1) { [string](Get-Field $caseEntry "context") } else { "" }

if (-not (Test-Path -LiteralPath $BonsaiExe)) {
    Stop-Trial "No editor at $BonsaiExe. Pass -EnvironmentRoot with a folder holding .bonsai\Bonsai.exe."
}
if (-not (Test-Path -LiteralPath $SettingsPath -PathType Leaf)) { Stop-Trial "No settings file at $SettingsPath." }
if (-not (Test-Path -LiteralPath $PrimerPath -PathType Leaf)) { Stop-Trial "No primer at $PrimerPath." }
$PrimerPath = (Resolve-Path -LiteralPath $PrimerPath).Path
$bonsaiMcp = Find-BonsaiMcp $BonsaiMcpExe
$claude = Find-ClaudeExe
if (-not $claude) { Stop-Trial "claude.exe was not found. Set CLAUDE_EXE or put claude on the PATH." }

# ---------------------------------------------------------------------------------------------
# What the session is started with. Nothing here writes a file.
$workflow = Join-Path $out $workflowName
$runSettings = Join-Path $out ".claude\settings.json"
$mcpConfig = Join-Path $out "session\mcp.json"
# The panel marks the bonsai server alwaysLoad, so Claude Code loads its tools up front instead of
# deferring them behind ToolSearch. -DeferTools leaves the mark off.
$server = [ordered]@{ type = "stdio"; command = $bonsaiMcp; args = @("stdio"); env = @{} }
if (-not $DeferTools) { $server.alwaysLoad = $true }
$mcpText = [ordered]@{ mcpServers = [ordered]@{ bonsai = $server } } | ConvertTo-Json -Depth 5

# The panel attaches the open workflow as context to every prompt. One line stands in for it,
# with the case's context, such as the selected node, after it.
$opening = "The user has $workflow open in the Bonsai editor."
if ($context) { $opening += " " + $context }
$fullPrompt = "$opening`n`n$Prompt"

$info = New-Object System.Diagnostics.ProcessStartInfo
$info.FileName = $claude
$info.WorkingDirectory = $out
$info.UseShellExecute = $false
$info.RedirectStandardInput = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$info.CreateNoWindow = $true
$info.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
$info.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)

# An editor started by hand has the user's own environment. A Claude Code variable that is in
# neither the user nor the machine environment came from a parent session, so it goes, like the
# ones the panel removes. The privacy settings come from the copied settings file alone, as they
# do for the panel. Nothing is set.
$removed = @()
foreach ($name in @($info.EnvironmentVariables.Keys)) {
    if ($name -notmatch '^(CLAUDE|AI_AGENT)') { continue }
    $persistent = [Environment]::GetEnvironmentVariable($name, "User") -or [Environment]::GetEnvironmentVariable($name, "Machine")
    if (($panelRemoves -contains $name) -or -not $persistent) {
        $info.EnvironmentVariables.Remove($name)
        $removed += $name
    }
}

$argumentList = @("-p")
if ($Resume) { $argumentList += @("--resume", $sessionId) }
if ($Model) { $argumentList += @("--model", $Model) }
$argumentList += @(
    "--output-format", "stream-json", "--verbose",
    "--mcp-config", $mcpConfig, "--strict-mcp-config",
    "--tools", $panelTools,
    "--permission-mode", "acceptEdits",
    "--allowedTools", $Allowed,
    "--disallowedTools", $Denied,
    "--append-system-prompt-file", $PrimerPath)
$info.Arguments = ($argumentList | ForEach-Object { ConvertTo-Argument $_ }) -join " "

$junction = Join-Path $TrialRoot ".bonsai"
$junctionState = "would be created"
if (Test-Path -LiteralPath $junction) {
    $item = Get-Item -LiteralPath $junction -Force
    $target = @($item.Target) | Select-Object -First 1
    $isLink = ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0
    if (-not $isLink -or -not $target -or
        [System.IO.Path]::GetFullPath($target).TrimEnd("\") -ne [System.IO.Path]::GetFullPath($BonsaiDir).TrimEnd("\")) {
        Stop-Trial "$junction exists and is not a junction to $BonsaiDir. Look at it by hand. This script never deletes it."
    }
    $junctionState = "exists already"
}

Write-Host "Run           $out, step $step$(if ($Resume) { ", resuming $sessionId" })$(if ($caseEntry) { ', case ' + $caseEntry.id })"
Write-Host "Workflow      $workflowName (from $trackedWorkflow)"
Write-Host "Environment   $EnvironmentRoot"
Write-Host "Prompt        $Prompt"
if ($note) { Write-Host "Note          $note" }
Write-Host "Primer        $PrimerPath"
Write-Host "Tools         $panelTools"
Write-Host "Claude        $claude"
Write-Host "Server        $bonsaiMcp stdio, $(if ($DeferTools) { 'tools may be deferred' } else { 'alwaysLoad, tools preloaded as in the panel' })"
Write-Host "Model         $(if ($Model) { $Model } else { 'the Claude Code default' })"
Write-Host "Settings      $runSettings (copy of $SettingsPath)"
Write-Host "Junction      $junction to $BonsaiDir, $junctionState"
Write-Host "Cleared       $(if ($removed) { ($removed | Sort-Object) -join ', ' } else { 'nothing' })"
Write-Host "Set           nothing"

if ($DryRun) {
    Write-Host ""
    Write-Host "Dry run: no folder, file or junction was created and Claude Code was not started."
    Write-Host ""
    Write-Host "Working folder"
    Write-Host "  $out"
    Write-Host "Command line"
    Write-Host "  $(ConvertTo-Argument $claude) $($info.Arguments)"
    Write-Host "Standard input"
    foreach ($line in ($fullPrompt -split "`n")) { Write-Host "  $line" }
    Write-Host "MCP configuration, written to $mcpConfig"
    foreach ($line in ($mcpText -split "`r?`n")) { Write-Host "  $line" }
    Write-Host "Settings, copied from $SettingsPath to $runSettings"
    foreach ($line in ((Read-Utf8 $SettingsPath).TrimEnd() -split "`r?`n")) { Write-Host "  $line" }
    if ($expect) {
        Write-Host "Checks"
        Write-Host "  $($expect | ConvertTo-Json -Depth 5 -Compress)"
    }
    exit 0
}

# ---------------------------------------------------------------------------------------------
# The run folder, the fresh workflow copy, the project settings and the session files.
New-Item -ItemType Directory -Force -Path (Join-Path $out "session") | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $out ".claude") | Out-Null
if (-not $Resume) {
    Copy-Item -LiteralPath $trackedWorkflow -Destination $workflow
    $caseId = if ($caseEntry) { [string]$caseEntry.id } else { $null }
    $state = [pscustomobject]@{ Case = $caseId; WorkflowName = $workflowName; Source = $trackedWorkflow; Steps = @() }
}
if (-not (Test-Path -LiteralPath $runSettings)) {
    Copy-Item -LiteralPath $SettingsPath -Destination $runSettings
}
if (Test-Path -LiteralPath $workflow) {
    Copy-Item -LiteralPath $workflow -Destination (Join-Path $out "session\workflow-before-step-$step.bonsai")
}
Write-Utf8 $mcpConfig $mcpText
Write-Utf8 (Get-StepFile $out "prompt.txt" $step) $fullPrompt

$createdJunction = $false
$sessionExit = $null
$newSessionId = $null
$watch = New-Object System.Diagnostics.Stopwatch
try {
    if ($junctionState -ne "exists already") {
        $null = & cmd /c mklink /J "$junction" "$BonsaiDir"
        if ($LASTEXITCODE -ne 0) { Stop-Trial "Could not create the junction $junction." }
        $createdJunction = $true
    }
    Write-Host "Running, up to $TimeoutMinutes minutes..."

    $watch.Start()
    $process = [System.Diagnostics.Process]::Start($info)
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    # The prompt goes in on standard input, so no quoting can change it.
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($fullPrompt)
    $process.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $process.StandardInput.Close()
    if (-not $process.WaitForExit($TimeoutMinutes * 60 * 1000)) {
        Write-Host "The session ran past $TimeoutMinutes minutes and is being stopped." -ForegroundColor Yellow
        try { $null = & taskkill /T /F /PID $process.Id } catch { }
    }
    $process.WaitForExit()
    $watch.Stop()
    $sessionExit = $process.ExitCode
    [void]$stdout.Wait(10000)
    [void]$stderr.Wait(10000)
    Write-Utf8 (Get-StepFile $out "stream.jsonl" $step) $stdout.Result
    Write-Utf8 (Get-StepFile $out "stderr.log" $step) $stderr.Result

    # The session id, for a later follow-up.
    foreach ($raw in ($stdout.Result -split "`r?`n")) {
        if ($raw -notmatch '"session_id"') { continue }
        try { $message = $raw | ConvertFrom-Json } catch { continue }
        $id = Get-Field $message "session_id"
        if ($id) { $newSessionId = [string]$id; break }
    }

    # The build check, with the environment's own editor.
    $check = Invoke-BonsaiCheck $workflow
    Write-Utf8 (Get-StepFile $out "build.log" $step) ("exit code $($check.ExitCode)`r`nenvironment $EnvironmentRoot`r`n$($check.Output)`r`n")
}
finally {
    if ($createdJunction) {
        # rmdir without /s removes the junction itself and never what it points at.
        $null = & cmd /c rmdir "$junction"
        if (Test-Path -LiteralPath $junction) {
            Write-Host "Could not remove the junction $junction. Remove it with: cmd /c rmdir `"$junction`"" -ForegroundColor Yellow
        }
    }
    if ($state -and (Test-Path -LiteralPath (Join-Path $out "session"))) {
        $record = [pscustomobject]@{
            Step            = $step
            SessionId       = $newSessionId
            EnvironmentRoot = $EnvironmentRoot
            Model           = $Model
            DeferTools      = [bool]$DeferTools
            Prompt          = $Prompt
            Expect          = $expect
            WallSeconds     = [math]::Round($watch.Elapsed.TotalSeconds, 1)
            ClaudeExitCode  = $sessionExit
        }
        $state.Steps = @(@($state.Steps) + $record)
        Write-Utf8 $stateFile ($state | ConvertTo-Json -Depth 8)
    }
}

Write-Host ""
Write-Host "Wall time     $([math]::Round($watch.Elapsed.TotalSeconds, 1)) s, claude exit code $sessionExit"
$ok = Write-TrialReport $out $step $workflowName $state
if ($ok -and $sessionExit -eq 0) { exit 0 }
exit 1
