# Bonsai.ClaudeCode.Tests

Covers `LiveWorkflowService`, the part of the editor plugin that serves the live workflow tools:
the batch interpreter, alias resolution, the refusal rules and the mapping of editor errors to
tool errors. The editor itself is stood in for by a fake editing service which applies the edits
to a real `ExpressionBuilderGraph`, so node addresses renumber the way they do in the editor, and
no editor and no message loop are needed.

## This suite is local only, on purpose

It is not in `bonsai-mcp.ci.slnf` and it must not be added to it. The filter lists the projects
that build from NuGet alone, and continuous integration has no copy of the NeuroThom fork of
bonsai-rx. This project targets net472 and binds to `Bonsai.Core` and `Bonsai.Design` from
`artifacts\bin` of that fork, so continuous integration cannot build it, let alone run it. It is
regression cover for whoever changes the plugin on a machine that has the fork.

## Running it

Build the fork first, the same way the plugin needs it:

```
dotnet build Bonsai\Bonsai.csproj -f net48          # in the fork
dotnet test tests\Bonsai.ClaudeCode.Tests           # here
```

`BonsaiForkArtifacts` overrides where the fork assemblies are read from, and defaults to
`..\..\..\..\bonsai-rx\bonsai\artifacts\bin`, which is what `src\Bonsai.ClaudeCode` uses too.
