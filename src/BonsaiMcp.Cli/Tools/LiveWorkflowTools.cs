using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Live;
using BonsaiMcp.Project;
using BonsaiMcp.Workflow;

namespace BonsaiMcp.Cli.Tools;

/// <summary>
/// The tools that work on the workflow a Bonsai editor has open rather than the file on disk: the
/// <c>editWorkflow</c> tool, and the live read behind <c>getWorkflow</c> with source <c>editor</c>.
/// Both call the live bridge of a running editor and render what comes back with the same
/// <see cref="WorkflowOutline"/> the disk path uses, so the model meets one vocabulary of addresses.
/// </summary>
sealed class LiveWorkflowTools
{
    /// <summary>The first sentence is what the user reads in the approval prompt, so it says what changes.</summary>
    const string EditDescription =
        "Change the workflow the user has open in the Bonsai editor. The edits are applied to the live "
        + "document, which is left with unsaved changes for the user to review and save, and the whole "
        + "batch lands as a single undo step. Nodes are named by the dotted zero based addresses "
        + "getWorkflow prints, for example 3 or 2.1.0, and a node created earlier in the same call is "
        + "named by its alias, written $id. Pass dryRun to have the editor check the batch and report "
        + "what it would do without changing anything. Nodes inside an included workflow are read only: "
        + "open that file in the editor and change it there. saveAsWorkflow also writes a file: it saves a "
        + "group as Extensions\\<name>.bonsai in the project folder and replaces the group with an "
        + "IncludeWorkflow node for that file, keeping the group's externalized properties. The workflow "
        + "must already be saved, an existing file is only replaced with overwrite, a dry run leaves no "
        + "file behind, and undo restores the group but keeps the file. The file is written when the call is "
        + "applied, so set properties of the new include node in a later call. Propose it before using it.";

    const string EditSchema = """
        {"type":"object","required":["edits"],"properties":{
          "path":{"type":"string","description":"Path of the .bonsai file to change. Defaults to the editor the user was in last, or the only running editor."},
          "editorPid":{"type":"integer","description":"Process id of the Bonsai editor to change, when several have the same workflow open."},
          "workflowPath":{"type":"string","description":"Dotted address of a nested workflow to edit inside that file, for example 2.1. Omit for the root graph."},
          "dryRun":{"type":"boolean","description":"Check the edits and report what they would do, leaving the workflow untouched (default false)."},
          "description":{"type":"string","description":"Short description of the change, used as the undo entry in the editor."},
          "edits":{"type":"array","minItems":1,"description":"The edits to apply in order, as one undo step. Every address is a dotted zero based node address as getWorkflow prints it (3, 2.1.0), and $id names a node created earlier in the same call. Nodes inside an included workflow are read only and have no address here.","items":{
            "type":"object","required":["kind"],"properties":{
              "kind":{"type":"string","enum":["createNode","createInclude","createSubject","connect","disconnect","delete","setProperty","group","ungroup","enable","disable","saveAsWorkflow"],"description":"createNode adds an operator (operator, optional id, after, branch). createInclude adds an IncludeWorkflow (path, optional id, after). createSubject adds a subject source or sink (name, optional mode, id, after). connect links from to to. disconnect removes that link. delete removes target. setProperty sets name to value on target. group wraps targets in a nested workflow, with an optional name. ungroup inlines the group at target. enable and disable switch target on and off. saveAsWorkflow saves the group at target as Extensions\\<name>.bonsai in the project and replaces it with an IncludeWorkflow node for that file (name, optional overwrite, id)."},
              "operator":{"type":"string","description":"createNode: the operator to add, named the way the editor toolbox names it: the plain name, such as Timer, or the fully qualified name, such as Bonsai.Reactive.Timer. The prefixed form the outline prints is resolved against the namespaces the open workflow declares, so prefer a toolbox name. An ambiguous name comes back with the candidates."},
              "path":{"type":"string","description":"createInclude: the workflow to include, as an IncludeWorkflow Path value."},
              "name":{"type":"string","description":"createSubject: the subject name. setProperty: the property name. group: the name to give the group. saveAsWorkflow: the file name, without folder or extension."},
              "mode":{"type":"string","enum":["subscribe","multicast"],"description":"createSubject: subscribe reads the subject, multicast writes to it (default subscribe)."},
              "id":{"type":"string","description":"An alias for the node this edit creates, named later in the same call as $id."},
              "after":{"type":"string","description":"Address or $alias of the node the new node is connected from, the way dropping a node after the selected one connects it."},
              "branch":{"type":"boolean","description":"With after: start a branch from that node instead of inserting the new node into its chain (default false)."},
              "from":{"type":"string","description":"connect and disconnect: address or $alias of the source node."},
              "to":{"type":"string","description":"connect and disconnect: address or $alias of the target node."},
              "target":{"type":"string","description":"delete, setProperty, ungroup, enable, disable and saveAsWorkflow: address or $alias of the node to act on."},
              "targets":{"type":"array","items":{"type":"string"},"description":"group: addresses or $aliases of the nodes to wrap in a nested workflow."},
              "value":{"type":"string","description":"setProperty: the new value as text, converted by the editor through the property's own type converter."},
              "overwrite":{"type":"boolean","description":"saveAsWorkflow: replace a file of the same name in Extensions (default false, which refuses the edit). Only with the user's agreement."}
            },"additionalProperties":false}}
        },"additionalProperties":false}
        """;

    readonly BridgeLocator bridges;

    public LiveWorkflowTools(BridgeLocator bridges)
    {
        this.bridges = bridges;
    }

    /// <summary>The editors offering the live bridge right now.</summary>
    public IReadOnlyList<LiveEditor> Enumerate() => bridges.Enumerate();

    /// <summary>
    /// The editor a read should come from, or null when none has that workflow open. An explicit pid
    /// that names no live editor is an error either way.
    /// </summary>
    public LiveEditor? FindForRead(string? path, int? editorPid, bool required)
    {
        return bridges.Find(path, editorPid, required);
    }

    /// <summary>
    /// The line a disk read carries while an editor is live, so the model can see that what it read is
    /// the saved file and not what the user is looking at. An endpoint whose editor window the detector
    /// cannot see is left out, because naming an editor the user cannot place would confuse more than
    /// it tells.
    /// </summary>
    public string? DiskProvenance(string path)
    {
        var visible = Enumerate().Where(candidate => candidate.Editor != null).ToList();
        if (visible.Count == 0)
        {
            return null;
        }

        return $"source the file on disk as it was last saved; no Bonsai editor has {path} open, so any "
            + "unsaved editor changes are not in this. Editors with a live bridge: "
            + string.Join(", ", visible.Select(candidate => candidate.Describe()));
    }

    /// <summary>
    /// Catches the one mix up the two arguments invite. A model that swaps them would otherwise work
    /// silently on something the caller never named: a file no one asked for, or a nested graph that
    /// does not exist. Both messages name both arguments, so one turn is enough to correct it.
    /// </summary>
    public static void CheckPath(string? path)
    {
        if (!string.IsNullOrEmpty(path) && LooksLikeAddress(path!))
        {
            throw new ToolException($"path '{path}' is a node address, not a file. path is the .bonsai "
                + "file to work on, and a dotted node address such as 2.1 belongs in workflowPath, which "
                + "names a nested graph inside that file");
        }
    }

    /// <summary>The same check the other way round. See <see cref="CheckPath"/>.</summary>
    public static void CheckWorkflowPath(string? workflowPath)
    {
        if (!string.IsNullOrEmpty(workflowPath) && LooksLikeFile(workflowPath!))
        {
            throw new ToolException($"workflowPath '{workflowPath}' is a file, not a node address. "
                + "workflowPath names a nested graph inside the open workflow by its dotted node address, "
                + "such as 2.1, and the .bonsai file belongs in path");
        }
    }

    static bool LooksLikeAddress(string value)
    {
        return value.Any(char.IsAsciiDigit) && value.All(character => char.IsAsciiDigit(character) || character == '.');
    }

    static bool LooksLikeFile(string value)
    {
        return value.EndsWith(".bonsai", StringComparison.OrdinalIgnoreCase)
            || value.Contains('\\', StringComparison.Ordinal)
            || value.Contains('/', StringComparison.Ordinal);
    }

    public ToolDefinition CreateEditWorkflow()
    {
        return new ToolDefinition
        {
            Name = LiveProtocol.EditWorkflowTool,
            Description = EditDescription,
            InputSchemaJson = EditSchema,
            Handler = EditAsync,
        };
    }

    /// <summary>The live content of the workflow <paramref name="editor"/> has open, as outline or XML.</summary>
    public async Task<string> ReadAsync(
        LiveEditor editor,
        string format,
        OutlineOptions options,
        CancellationToken cancellationToken)
    {
        var parameters = new JsonObject
        {
            [LiveWorkflowContract.GetLiveWorkflowRequest.WorkflowPath] = string.Empty,
        };
        var result = await CallAsync(editor, LiveProtocol.GetLiveWorkflowTool, parameters, cancellationToken);
        var xml = RequireString(editor, result, LiveWorkflowContract.GetLiveWorkflowResult.Xml);
        var filePath = Text(result, LiveWorkflowContract.GetLiveWorkflowResult.FilePath);
        if (format == "xml")
        {
            // A comment before the root element keeps the document valid XML while still saying where
            // the content came from.
            return $"<!-- live content from the Bonsai editor, pid {editor.Pid}, unsaved edits included -->\n{xml}";
        }

        return ReadProvenance(editor, result) + Outline(editor, xml, filePath, options);
    }

    async Task<string> EditAsync(JsonElement? args, CancellationToken cancellationToken)
    {
        var path = GetString(args, "path");
        var workflowPath = GetString(args, LiveWorkflowContract.EditWorkflowRequest.WorkflowPath);
        CheckPath(path);
        CheckWorkflowPath(workflowPath);
        var editor = bridges.Resolve(path, GetInt(args, "editorPid"));
        var dryRun = GetBool(args, LiveWorkflowContract.EditWorkflowRequest.DryRun) ?? false;
        var description = GetString(args, LiveWorkflowContract.EditWorkflowRequest.Description);
        var parameters = new JsonObject
        {
            [LiveWorkflowContract.EditWorkflowRequest.Edits] = ReadEdits(args),
        };
        if (!string.IsNullOrEmpty(workflowPath))
        {
            parameters[LiveWorkflowContract.EditWorkflowRequest.WorkflowPath] = workflowPath;
        }

        if (dryRun)
        {
            parameters[LiveWorkflowContract.EditWorkflowRequest.DryRun] = true;
        }

        if (!string.IsNullOrEmpty(description))
        {
            parameters[LiveWorkflowContract.EditWorkflowRequest.Description] = description;
        }

        var result = await CallAsync(editor, LiveProtocol.EditWorkflowTool, parameters, cancellationToken);
        var xml = RequireString(editor, result, LiveWorkflowContract.EditWorkflowResult.Xml);
        var options = new OutlineOptions();
        return EditProvenance(editor, result, dryRun) + Outline(editor, xml, editor.FilePath ?? string.Empty, options);
    }

    async Task<JsonElement> CallAsync(
        LiveEditor editor,
        string tool,
        JsonObject parameters,
        CancellationToken cancellationToken)
    {
        BridgeToolResult result;
        try
        {
            result = await editor.Connect().CallToolAsync(tool, parameters, cancellationToken);
        }
        catch (BridgeClientException ex)
        {
            throw new ToolException($"could not reach the Bonsai editor (pid {editor.Pid}): {ex.Message}; "
                + "the editor may have closed, or its editor plugin may not be serving the live bridge");
        }

        if (result.IsError)
        {
            throw new ToolException(EditorRefusal(editor, result.Text));
        }

        try
        {
            using var document = JsonDocument.Parse(result.Text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(Unreadable(editor, tool, result.Text));
            }

            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ToolException(Unreadable(editor, tool, result.Text));
        }
    }

    static string Unreadable(LiveEditor editor, string tool, string text)
    {
        return $"the Bonsai editor (pid {editor.Pid}) answered {tool} with something other than a JSON "
            + $"object: {Clip(text)}";
    }

    /// <summary>
    /// The editor's own words, with the next step added when it refused because the target sits inside
    /// an included workflow, which the user fixes by opening that file.
    /// </summary>
    static string EditorRefusal(LiveEditor editor, string text)
    {
        var message = $"the Bonsai editor (pid {editor.Pid}) refused: {text}";
        return text.StartsWith(LiveWorkflowContract.IncludedWorkflowRefusalPrefix, StringComparison.Ordinal)
            ? message + ". The nodes of an included workflow are read only here and are numbered from "
                + "that file's own root, so open the included file in the Bonsai editor and make the "
                + "change there"
            : message;
    }

    static string ReadProvenance(LiveEditor editor, JsonElement result)
    {
        var file = Text(result, LiveWorkflowContract.GetLiveWorkflowResult.FilePath);
        var lines = new StringBuilder();
        lines.Append("source the Bonsai editor (pid ").Append(editor.Pid).Append(") has ")
            .Append(file.Length > 0 ? file : "an unsaved workflow")
            .AppendLine(" open; this is its live content, unsaved edits included");
        lines.Append("state ")
            .Append(Flag(result, LiveWorkflowContract.GetLiveWorkflowResult.IsDirty, false)
                ? "unsaved edits in the editor"
                : "no unsaved edits")
            .AppendLine(Flag(result, LiveWorkflowContract.GetLiveWorkflowResult.IsRunning, false)
                ? ", the workflow is running"
                : ", the workflow is not running");
        if (!Flag(result, LiveWorkflowContract.GetLiveWorkflowResult.AllowEdits, true))
        {
            lines.AppendLine("edits live editing is switched off in the editor, so editWorkflow is "
                + "refused until the user switches it on");
        }
        else if (!Flag(result, LiveWorkflowContract.GetLiveWorkflowResult.CanEdit, true))
        {
            lines.AppendLine("edits the editor cannot apply edits at the moment, for example while the "
                + "workflow is running");
        }

        var selection = Strings(result, LiveWorkflowContract.GetLiveWorkflowResult.SelectedNodePaths);
        if (selection.Count > 0)
        {
            var graph = Text(result, LiveWorkflowContract.GetLiveWorkflowResult.SelectedWorkflowPath);
            lines.Append("selection ").Append(string.Join(", ", selection))
                .AppendLine(graph.Length > 0 ? " in workflow " + graph : " in the root graph");
        }

        return lines.ToString();
    }

    static string EditProvenance(LiveEditor editor, JsonElement result, bool dryRun)
    {
        var applied = Number(result, LiveWorkflowContract.EditWorkflowResult.Applied);
        var where = editor.FilePath ?? "the unsaved workflow";
        var graph = Text(result, LiveWorkflowContract.EditWorkflowResult.WorkflowPath);
        if (graph.Length > 0)
        {
            where += ", workflow " + graph;
        }

        var lines = new StringBuilder();
        lines.Append(LiveProtocol.EditWorkflowTool).Append(' ')
            .Append(dryRun || Flag(result, LiveWorkflowContract.EditWorkflowResult.DryRun, false)
                ? $"dry run: {applied} {(applied == 1 ? "edit" : "edits")} would apply to {where} in the "
                    + $"Bonsai editor (pid {editor.Pid}); nothing was changed"
                : $"applied {applied} {(applied == 1 ? "edit" : "edits")} to {where} in the Bonsai editor "
                    + $"(pid {editor.Pid}) as one undo step; the workflow now has unsaved edits")
            .AppendLine();

        var aliases = Map(result, LiveWorkflowContract.EditWorkflowResult.Aliases);
        if (aliases.Count > 0)
        {
            lines.Append("aliases ")
                .AppendLine(string.Join(", ", aliases.Select(pair =>
                    LiveWorkflowContract.AliasPrefix + pair.Key + " is " + pair.Value)));
        }

        var created = Strings(result, LiveWorkflowContract.EditWorkflowResult.Created);
        if (created.Count > 0)
        {
            lines.Append("created ").AppendLine(string.Join(", ", created));
        }

        // The node was made and the edge was not, so this says plainly what is missing. Without the
        // line the caller would go on believing the graph is wired the way it asked for.
        var unconnected = Strings(result, LiveWorkflowContract.EditWorkflowResult.Unconnected);
        if (unconnected.Count > 0)
        {
            lines.Append("unconnected ").AppendLine(string.Join("; ", unconnected));
        }

        return lines.ToString();
    }

    static string Outline(LiveEditor editor, string xml, string filePath, OutlineOptions options)
    {
        WorkflowDocument document;
        try
        {
            document = WorkflowDocument.Parse(xml, filePath.Length > 0 ? filePath : null);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            throw new ToolException($"the Bonsai editor (pid {editor.Pid}) returned a workflow that could "
                + $"not be read: {ex.Message}");
        }

        return WorkflowOutline.Write(document, options);
    }

    static JsonArray ReadEdits(JsonElement? args)
    {
        if (args is not { ValueKind: JsonValueKind.Object } a
            || !a.TryGetProperty(LiveWorkflowContract.EditWorkflowRequest.Edits, out var edits)
            || edits.ValueKind != JsonValueKind.Array
            || edits.GetArrayLength() == 0)
        {
            throw new ToolException($"{LiveProtocol.EditWorkflowTool} needs a non-empty edits array; each "
                + $"edit is an object with a kind field, one of {string.Join(", ", LiveWorkflowContract.EditKinds.All)}");
        }

        var validated = new JsonArray();
        var index = 0;
        foreach (var edit in edits.EnumerateArray())
        {
            Validate(edit, index++);
            validated.Add(JsonNode.Parse(edit.GetRawText()));
        }

        return validated;
    }

    /// <summary>
    /// Checks what can be checked here, so an obvious mistake comes back without an editor round trip.
    /// The editor checks the rest, addresses and operator names above all.
    /// </summary>
    static void Validate(JsonElement edit, int index)
    {
        if (edit.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException($"edit {index} is not an object; each edit is an object with a kind field");
        }

        var all = string.Join(", ", LiveWorkflowContract.EditKinds.All);
        var kind = GetString(edit, LiveWorkflowContract.EditProperties.Kind)
            ?? throw new ToolException($"edit {index} has no kind; use one of {all}");
        string[] required = kind switch
        {
            LiveWorkflowContract.EditKinds.CreateNode => [LiveWorkflowContract.EditProperties.Operator],
            LiveWorkflowContract.EditKinds.CreateInclude => [LiveWorkflowContract.EditProperties.Path],
            LiveWorkflowContract.EditKinds.CreateSubject => [LiveWorkflowContract.EditProperties.Name],
            LiveWorkflowContract.EditKinds.Connect or LiveWorkflowContract.EditKinds.Disconnect =>
                [LiveWorkflowContract.EditProperties.From, LiveWorkflowContract.EditProperties.To],
            LiveWorkflowContract.EditKinds.SetProperty =>
            [
                LiveWorkflowContract.EditProperties.Target,
                LiveWorkflowContract.EditProperties.Name,
                LiveWorkflowContract.EditProperties.Value,
            ],
            LiveWorkflowContract.EditKinds.Group => [LiveWorkflowContract.EditProperties.Targets],
            LiveWorkflowContract.EditKinds.SaveAsWorkflow =>
                [LiveWorkflowContract.EditProperties.Target, LiveWorkflowContract.EditProperties.Name],
            LiveWorkflowContract.EditKinds.Delete
                or LiveWorkflowContract.EditKinds.Ungroup
                or LiveWorkflowContract.EditKinds.Enable
                or LiveWorkflowContract.EditKinds.Disable => [LiveWorkflowContract.EditProperties.Target],
            _ => throw new ToolException($"edit {index} has unknown kind '{kind}'; use one of {all}"),
        };
        foreach (var field in required)
        {
            if (!Has(edit, field))
            {
                throw new ToolException($"edit {index} is a {kind} and needs {field}");
            }
        }
    }

    static bool Has(JsonElement edit, string name)
    {
        if (!edit.TryGetProperty(name, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => false,
            JsonValueKind.String => value.GetString()!.Length > 0,
            JsonValueKind.Array => value.GetArrayLength() > 0,
            _ => true,
        };
    }

    static string RequireString(LiveEditor editor, JsonElement result, string name)
    {
        return result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : throw new ToolException($"the Bonsai editor (pid {editor.Pid}) answered without {name}");
    }

    static string Text(JsonElement result, string name)
    {
        return result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : string.Empty;
    }

    static bool Flag(JsonElement result, string name, bool fallback)
    {
        return result.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : fallback;
    }

    static int Number(JsonElement result, string name)
    {
        return result.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : 0;
    }

    static IReadOnlyList<string> Strings(JsonElement result, string name)
    {
        var values = new List<string>();
        if (result.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    values.Add(item.GetString()!);
                }
            }
        }

        return values;
    }

    static IReadOnlyList<KeyValuePair<string, string>> Map(JsonElement result, string name)
    {
        var values = new List<KeyValuePair<string, string>>();
        if (result.TryGetProperty(name, out var map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in map.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    values.Add(new KeyValuePair<string, string>(property.Name, property.Value.GetString()!));
                }
            }
        }

        return values;
    }

    static string Clip(string text)
    {
        var collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 200 ? collapsed : collapsed[..199] + "…";
    }

    static string? GetString(JsonElement? args, string name)
    {
        return args is { ValueKind: JsonValueKind.Object } a ? GetString(a, name) : null;
    }

    static string? GetString(JsonElement args, string name)
    {
        return args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    static bool? GetBool(JsonElement? args, string name)
    {
        return args is { ValueKind: JsonValueKind.Object } a
            && a.TryGetProperty(name, out var value)
            && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
    }

    static int? GetInt(JsonElement? args, string name)
    {
        return args is { ValueKind: JsonValueKind.Object } a
            && a.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : null;
    }
}
