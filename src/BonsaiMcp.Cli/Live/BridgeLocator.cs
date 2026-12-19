using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Cli.Live;

/// <summary>
/// One running editor that offers the live bridge: the endpoint file it advertises, joined by pid to
/// the editor snapshot when the detector also sees its window. The endpoint is the stronger signal, so
/// a bridge with no matching window is still usable, it is only described in less detail.
/// </summary>
sealed record LiveEditor(BridgeEndpointFile Endpoint, EditorInfo? Editor)
{
    /// <summary>The process id of the editor, the one an <c>editorPid</c> argument names.</summary>
    public int Pid => Endpoint.Pid;

    /// <summary>
    /// The workflow the editor has open, from the window snapshot when there is one, else from the
    /// endpoint file. Null for an unsaved workflow.
    /// </summary>
    public string? FilePath
    {
        get
        {
            var path = Editor?.FilePath;
            if (!string.IsNullOrEmpty(path))
            {
                return path;
            }

            return string.IsNullOrEmpty(Endpoint.FilePath) ? null : Endpoint.FilePath;
        }
    }

    /// <summary>True for the editor the user was in last, which is never true without a window snapshot.</summary>
    public bool IsActive => Editor?.IsActive ?? false;

    /// <summary>The editor as a user would recognise it, for the lists in an ambiguity message.</summary>
    public string Describe() => $"pid {Pid} {FilePath ?? "(untitled)"}";

    /// <summary>A client for this endpoint. Each call connects on its own, so this holds nothing open.</summary>
    public BridgeClient Connect() => new(Endpoint);
}

/// <summary>
/// Finds the editor a live tool call should go to. Candidates are the endpoint files of running
/// editors, joined to the editor snapshot by pid; the choice follows the explicit pid, then the
/// workflow path, then the active editor, then the only editor, and anything less certain is an error
/// listing the candidates.
/// </summary>
sealed class BridgeLocator
{
    readonly Func<IReadOnlyList<EditorInfo>> snapshot;
    readonly string? endpointDirectory;
    readonly string? editorProcessName;

    /// <summary>
    /// <paramref name="snapshot"/> supplies the editor windows, normally <see cref="EditorMonitor.Refresh"/>.
    /// The directory and process name are for tests, which stand a bridge up in their own process.
    /// </summary>
    public BridgeLocator(
        Func<IReadOnlyList<EditorInfo>>? snapshot = null,
        string? endpointDirectory = null,
        string? editorProcessName = null)
    {
        this.snapshot = snapshot ?? EditorDetector.Snapshot;
        this.endpointDirectory = endpointDirectory;
        this.editorProcessName = editorProcessName;
    }

    /// <summary>The editors offering the live bridge right now, the active one first.</summary>
    public IReadOnlyList<LiveEditor> Enumerate()
    {
        var endpoints = BridgeEndpointFile.Enumerate(endpointDirectory, editorProcessName);
        if (endpoints.Count == 0)
        {
            return Array.Empty<LiveEditor>();
        }

        var editors = snapshot().ToDictionary(e => e.Pid, e => e);
        return endpoints
            .Select(endpoint => new LiveEditor(endpoint, editors.TryGetValue(endpoint.Pid, out var editor) ? editor : null))
            .OrderByDescending(candidate => candidate.IsActive)
            .ThenBy(candidate => candidate.Pid)
            .ToList();
    }

    /// <summary>The editor to call, or a <see cref="ToolException"/> naming what to do instead.</summary>
    public LiveEditor Resolve(string? workflowPath, int? editorPid)
    {
        return Find(workflowPath, editorPid, required: true)!;
    }

    /// <summary>
    /// The editor to call, or null when none is certain enough to use. A pid that names no live bridge
    /// is always an error, because the caller asked for that one editor.
    /// </summary>
    public LiveEditor? Find(string? workflowPath, int? editorPid, bool required = false)
    {
        var candidates = Enumerate();
        if (candidates.Count == 0)
        {
            return required ? throw new ToolException(NothingRunning(workflowPath)) : null;
        }

        if (editorPid is int pid)
        {
            return candidates.FirstOrDefault(candidate => candidate.Pid == pid)
                ?? throw new ToolException($"no Bonsai editor with pid {pid} is offering the live bridge; "
                    + $"these are: {Listing(candidates)}");
        }

        if (!string.IsNullOrEmpty(workflowPath))
        {
            var full = FullPath(workflowPath!);
            var matches = candidates.Where(candidate => SamePath(candidate.FilePath, full)).ToList();
            var chosen = matches.FirstOrDefault(candidate => candidate.IsActive)
                ?? (matches.Count == 1 ? matches[0] : null);
            if (chosen != null || !required)
            {
                // A path that names no live editor never falls through to another one: reading or
                // editing a workflow the caller did not ask for would be worse than an error.
                return chosen;
            }

            throw new ToolException(matches.Count > 0
                ? $"several Bonsai editors have {full} open; pass editorPid to choose one: {Listing(matches)}"
                : $"no Bonsai editor offering the live bridge has {full} open; open it in the Bonsai "
                    + $"editor, or work with one of these instead: {Listing(candidates)}");
        }

        var active = candidates.FirstOrDefault(candidate => candidate.IsActive);
        if (active != null)
        {
            return active;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        return required
            ? throw new ToolException("no workflow given and several Bonsai editors are open; "
                + $"pass path or editorPid to choose one: {Listing(candidates)}")
            : null;
    }

    static string NothingRunning(string? workflowPath)
    {
        var what = string.IsNullOrEmpty(workflowPath) ? "the workflow" : FullPath(workflowPath!);
        return $"no Bonsai editor is offering the live bridge; open {what} in the Bonsai editor, "
            + "with the Claude Code plugin (Bonsai.ClaudeCode) loaded to provide it, and try again";
    }

    static string Listing(IReadOnlyList<LiveEditor> candidates)
    {
        return string.Join(", ", candidates.Select(candidate => candidate.Describe()));
    }

    static string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    static bool SamePath(string? left, string? right)
    {
        return left != null && right != null && string.Equals(FullPath(left), right, StringComparison.OrdinalIgnoreCase);
    }
}
