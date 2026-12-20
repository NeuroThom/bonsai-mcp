<#
.SYNOPSIS
Smoke tests a bonsai-mcp executable.

.DESCRIPTION
Runs bonsai-mcp --help, then starts the MCP stdio server and calls getBonsaiKnowledge. The knowledge
base is an embedded resource, so a packaging mistake would lose it and every build check would still
pass. This proves the executable starts, answers over stdio and carries a non-empty knowledge base.
Used by the CI and release workflows for the installed tool package and the standalone executable.

.PARAMETER Path
Path of the bonsai-mcp.exe to test.

.PARAMETER ExpectedVersion
Optional version the server must report in its initialize answer. The server reports the numeric
MAJOR.MINOR.PATCH part only, so a prerelease suffix such as -rc.1 is ignored in the comparison.
#>
param(
    [Parameter(Mandatory = $true)]
    [string]$Path,
    [string]$ExpectedVersion = ''
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "no bonsai-mcp executable at '$Path'" }

& $Path --help | Out-Null
if ($LASTEXITCODE -ne 0) { throw "bonsai-mcp --help exited with $LASTEXITCODE" }
$request = @(
    '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"ci","version":"1"}}}'
    '{"jsonrpc":"2.0","method":"notifications/initialized"}'
    '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"getBonsaiKnowledge","arguments":{"topics":true}}}'
)
$response = $request | & $Path stdio
if ($LASTEXITCODE -ne 0) { throw "bonsai-mcp stdio exited with $LASTEXITCODE" }
$answer = $response | Where-Object { $_ -like '*"id":2*' } | Select-Object -First 1
if (-not $answer) { throw 'the bonsai-mcp server did not answer the getBonsaiKnowledge call' }
if ($answer -notmatch 'bonsai knowledge: (\d+) entries, (\d+) topics') {
    throw "unexpected getBonsaiKnowledge answer: $answer"
}
if ([int]$Matches[1] -lt 1 -or [int]$Matches[2] -lt 1) {
    throw 'the knowledge base embedded in bonsai-mcp is empty'
}
$entries = $Matches[1]
$topics = $Matches[2]

$reported = $null
if ($ExpectedVersion) {
    foreach ($line in $response) {
        $message = $null
        try { $message = $line | ConvertFrom-Json } catch { continue }
        if ($message.id -eq 1 -and $message.result) {
            $reported = $message.result.serverInfo.version
            break
        }
    }
    if (-not $reported) { throw 'the bonsai-mcp server did not report a version in its initialize answer' }
    $expected = ($ExpectedVersion -split '[-+]')[0]
    if ($reported -ne $expected) {
        throw "bonsai-mcp reports version $reported, expected $expected (from $ExpectedVersion)"
    }
}

$summary = "bonsai-mcp answered with $entries knowledge entries in $topics topics"
if ($reported) { $summary += ", version $reported" }
$summary
