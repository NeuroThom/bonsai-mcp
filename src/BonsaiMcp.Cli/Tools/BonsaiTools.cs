using System.Text.Json;
using System.Text.Json.Nodes;
using BonsaiMcp.Catalogue;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Live;
using BonsaiMcp.Editors;
using BonsaiMcp.Project;
using BonsaiMcp.Workflow;

namespace BonsaiMcp.Cli.Tools;

/// <summary>
/// The Bonsai MCP tools: the knowledge base, open workflows, workflow outline, operator catalogue,
/// operator detail and the live edit. Defaults resolve against the active editor so "the workflow"
/// and "this project" need no arguments when one editor is in front, and a workflow an editor has
/// open is read from that editor rather than from disk.
/// </summary>
sealed class BonsaiTools
{
    /// <summary>Raw XML beyond this size is refused in favour of the outline.</summary>
    public const int MaxXmlBytes = 200_000;

    readonly Func<IReadOnlyList<EditorInfo>> snapshot;
    readonly CatalogueCache cache = new();
    readonly LiveWorkflowTools live;
    readonly InstallPackageTool install;
    readonly BridgeLocator locator;

    /// <summary>
    /// <paramref name="snapshot"/> supplies the current editors; pass <see cref="EditorMonitor.Refresh"/>
    /// from a long-lived monitor so the sticky active flag survives the terminal taking focus.
    /// <paramref name="bridges"/> finds the editor behind a live call, and defaults to the endpoint
    /// files of the running editors.
    /// </summary>
    public BonsaiTools(Func<IReadOnlyList<EditorInfo>>? snapshot = null, BridgeLocator? bridges = null)
    {
        this.snapshot = snapshot ?? EditorDetector.Snapshot;
        locator = bridges ?? new BridgeLocator(this.snapshot);
        live = new LiveWorkflowTools(locator);
        install = new InstallPackageTool(locator);
    }

    public IEnumerable<ToolDefinition> CreateAll()
    {
        yield return KnowledgeTool.Create();
        yield return new ToolDefinition
        {
            Name = "getOpenWorkflows",
            Description = "List the running Bonsai editors and the workflow each one has open: file path, "
                + "dirty/running/active state, project root, Bonsai.config and git root. Returns a JSON "
                + "array, empty when no editor is running.",
            InputSchemaJson = """{"type":"object","properties":{},"additionalProperties":false}""",
            Handler = (args, ct) => Task.FromResult(GetOpenWorkflows()),
        };
        yield return new ToolDefinition
        {
            Name = "getWorkflow",
            Description = "Read a .bonsai workflow as a compact outline (default) or raw XML. The outline "
                + "prints one node per line with its address, xmlns prefixes, property values, edges and "
                + "expanded IncludeWorkflow targets. When a Bonsai editor has the workflow open the "
                + "content comes from that editor, unsaved edits included, and the first lines say so. "
                + "Without a path it reads the workflow open in the active Bonsai editor.",
            InputSchemaJson = """
                {"type":"object","properties":{
                  "path":{"type":"string","description":"Path of the .bonsai file. Defaults to the active editor's workflow."},
                  "format":{"type":"string","enum":["outline","xml"],"description":"outline (default) or the raw XML file."},
                  "source":{"type":"string","enum":["auto","editor","disk"],"description":"auto (default) reads from the Bonsai editor when one has this workflow open and from disk otherwise; editor insists on the editor's live content; disk reads the saved file."},
                  "editorPid":{"type":"integer","description":"Process id of the Bonsai editor to read from, when several have the same workflow open."},
                  "resolveIncludes":{"type":"boolean","description":"Expand IncludeWorkflow nodes inline (default true)."},
                  "maxDepth":{"type":"integer","description":"How many levels of groups and includes to expand (default 3)."},
                  "includeProperties":{"type":"boolean","description":"Print operator property values (default true)."}
                },"additionalProperties":false}
                """,
            Handler = GetWorkflowAsync,
        };
        yield return live.CreateEditWorkflow();
        yield return install.Create();
        yield return new ToolDefinition
        {
            Name = "getOperatorCatalogue",
            Description = "List the Bonsai operators installed in a project (read from its .bonsai/Bonsai.config "
                + "packages). With no filter it returns a compact namespace index; pass filter, namespace or "
                + "category to list matching operators one per line with their xmlns declaration. The first "
                + "scan of a project takes a few seconds; later calls hit a cache.",
            InputSchemaJson = """
                {"type":"object","properties":{
                  "projectDir":{"type":"string","description":"Project directory (with .bonsai/Bonsai.config at or above it). Defaults to the active editor's project, else the current directory. Outside any project, the environment the running Bonsai editor was started from is used."},
                  "workflowPath":{"type":"string","description":"A workflow whose project to scan; alternative to projectDir."},
                  "filter":{"type":"string","description":"Case-insensitive substring match on operator name, namespace and summary."},
                  "namespace":{"type":"string","description":"Only namespaces containing this text."},
                  "category":{"type":"string","description":"Only operators in this category, for example Source, Transform, Sink, Combinator."},
                  "refresh":{"type":"boolean","description":"Rescan even when a cached catalogue exists."}
                },"additionalProperties":false}
                """,
            Handler = (args, ct) => Task.Run(() => GetOperatorCatalogue(args), ct),
        };
        yield return new ToolDefinition
        {
            Name = "getOperator",
            Description = "Everything about one installed operator: summary, properties with types, defaults "
                + "and enum values, categories, the xmlns declaration and the exact XML form to paste into a "
                + "workflow file.",
            InputSchemaJson = """
                {"type":"object","required":["name"],"properties":{
                  "name":{"type":"string","description":"Operator name, xsi:type name or full type name (case-insensitive)."},
                  "projectDir":{"type":"string","description":"Project directory. Defaults to the active editor's project, else the current directory. Outside any project, the environment the running Bonsai editor was started from is used."},
                  "workflowPath":{"type":"string","description":"A workflow whose project to search; alternative to projectDir."}
                },"additionalProperties":false}
                """,
            Handler = (args, ct) => Task.Run(() => GetOperator(args), ct),
        };
        yield return OpenFileTool.Create(snapshot);
    }

    string GetOpenWorkflows()
    {
        var editors = snapshot();
        var result = new JsonArray();
        foreach (var editor in editors)
        {
            result.Add(new JsonObject
            {
                ["pid"] = editor.Pid,
                ["fileName"] = editor.FileName,
                ["filePath"] = editor.FilePath,
                ["directory"] = editor.Directory,
                ["isDirty"] = editor.IsDirty,
                ["isRunning"] = editor.IsRunning,
                ["isActive"] = editor.IsActive,
                ["projectRoot"] = editor.ProjectRoot,
                ["bonsaiConfig"] = editor.BonsaiConfig,
                ["gitRoot"] = editor.GitRoot,
            });
        }

        return result.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    async Task<string> GetWorkflowAsync(JsonElement? args, CancellationToken cancellationToken)
    {
        var source = GetString(args, "source") ?? "auto";
        if (source is not ("auto" or "editor" or "disk"))
        {
            throw new ToolException($"unknown source '{source}'; use \"auto\", \"editor\" or \"disk\"");
        }

        var format = GetString(args, "format") ?? "outline";
        if (format is not ("outline" or "xml"))
        {
            throw new ToolException($"unknown format '{format}'; use \"outline\" or \"xml\"");
        }

        var options = new OutlineOptions
        {
            ResolveIncludes = GetBool(args, "resolveIncludes") ?? true,
            MaxDepth = GetInt(args, "maxDepth") ?? 3,
            IncludeProperties = GetBool(args, "includeProperties") ?? true,
        };
        var requested = GetString(args, "path");
        LiveWorkflowTools.CheckPath(requested);
        LiveWorkflowTools.CheckWorkflowPath(GetString(args, "workflowPath"));
        var editorPid = GetInt(args, "editorPid");
        if (source != "disk")
        {
            // In auto the live path is taken only when an editor really has this workflow open, or the
            // caller named one; anything less certain reads the file, which is what the caller asked for.
            var editor = source == "editor"
                ? live.FindForRead(requested, editorPid, required: true)
                : live.FindForRead(requested, editorPid, required: false);
            if (editor != null)
            {
                return await live.ReadAsync(editor, format, options, cancellationToken);
            }
        }

        return GetWorkflowFromDisk(requested, format, options);
    }

    string GetWorkflowFromDisk(string? requested, string format, OutlineOptions options)
    {
        var path = Path.GetFullPath(requested ?? ActiveWorkflowPath());
        if (!File.Exists(path))
        {
            throw new ToolException($"workflow not found: {path}");
        }

        if (format == "xml")
        {
            var length = new FileInfo(path).Length;
            if (length > MaxXmlBytes)
            {
                throw new ToolException(
                    $"{path} is {length / 1024} KB of XML; use format \"outline\" for a readable summary");
            }

            return File.ReadAllText(path);
        }

        var document = WorkflowDocument.Load(path);
        var outline = WorkflowOutline.Write(document, options);
        var provenance = live.DiskProvenance(path);
        return provenance == null ? outline : provenance + Environment.NewLine + outline;
    }

    string GetOperatorCatalogue(JsonElement? args)
    {
        var (catalogue, note) = LoadCatalogue(args);
        var list = CatalogueFormatter.FormatList(
            catalogue,
            GetString(args, "filter"),
            GetString(args, "namespace"),
            GetString(args, "category"));
        return note == null ? list : note + Environment.NewLine + list;
    }

    string GetOperator(JsonElement? args)
    {
        var name = GetString(args, "name")
            ?? throw new ToolException("getOperator needs a name");
        var (catalogue, note) = LoadCatalogue(args);
        var matches = catalogue.Operators
            .Where(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
                || o.XmlName.Equals(name, StringComparison.OrdinalIgnoreCase)
                || o.TypeFullName.Equals(name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
        {
            var near = catalogue.Operators
                .Where(o => o.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                .Select(o => o.Namespace.Length > 0 ? o.Namespace + "." + o.Name : o.Name)
                .Distinct()
                .Take(10)
                .ToList();
            throw new ToolException(near.Count == 0
                ? $"no operator named '{name}' in {catalogue.ProjectRoot}"
                : $"no operator named '{name}' in {catalogue.ProjectRoot}; close matches: {string.Join(", ", near)}");
        }

        var detail = string.Join("\n", matches.Select(CatalogueFormatter.FormatOperator));
        return note == null ? detail : note + Environment.NewLine + detail;
    }

    /// <summary>
    /// The catalogue of the project at or above the target, else of the environment a running editor
    /// was started from. The note is one line naming that environment when the fallback applied, and
    /// null otherwise.
    /// </summary>
    (Catalogue.Catalogue Catalogue, string? Note) LoadCatalogue(JsonElement? args)
    {
        var target = GetString(args, "projectDir")
            ?? GetString(args, "workflowPath")
            ?? ActiveProjectAnchor()
            ?? Environment.CurrentDirectory;
        var config = BonsaiConfig.Find(target);
        string? note = null;
        if (config == null)
        {
            var environment = FindEditorEnvironment(target);
            config = environment.Config;
            note = $"using the environment of the running Bonsai editor (pid {environment.Editor.Pid}): "
                + $"{config.ProjectRoot}, because '{target}' is not inside a Bonsai project";
        }

        return (cache.GetOrScan(config, GetBool(args, "refresh") ?? false), note);
    }

    /// <summary>
    /// The environment of a running editor, for a target outside any project, such as the folder of
    /// an editor whose workflow has never been saved. The editor the live bridge would call is
    /// preferred, because its workflow is the one being worked on.
    /// </summary>
    EditorEnvironment FindEditorEnvironment(string target)
    {
        var missing = $"no .bonsai/Bonsai.config found at or above '{target}'";
        const string advice = "; pass projectDir pointing into a Bonsai project";
        var editors = snapshot();
        if (editors.Count == 0)
        {
            throw new ToolException(missing + advice);
        }

        try
        {
            return EditorEnvironment.Choose(editors, locator.Find(null, null)?.Pid);
        }
        catch (InvalidOperationException ex)
        {
            throw new ToolException(missing + ", and " + ex.Message + advice);
        }
    }

    /// <summary>The active editor's workflow, else the only open workflow, else a clear error.</summary>
    string ActiveWorkflowPath()
    {
        var editors = snapshot();
        var active = editors.FirstOrDefault(e => e.IsActive && e.FilePath != null);
        if (active != null)
        {
            return active.FilePath!;
        }

        var open = editors.Where(e => e.FilePath != null).ToList();
        return open switch
        {
            [] => throw new ToolException("no path given and no Bonsai editor has a workflow open"),
            [var only] => only.FilePath!,
            _ => throw new ToolException("no path given and several workflows are open: "
                + string.Join(", ", open.Select(e => e.FilePath))),
        };
    }

    string? ActiveProjectAnchor()
    {
        var editors = snapshot();
        var active = editors.FirstOrDefault(e => e.IsActive) ?? editors.FirstOrDefault();
        return active?.FilePath ?? active?.Directory;
    }

    static string? GetString(JsonElement? args, string name)
    {
        return args is { ValueKind: JsonValueKind.Object } a
            && a.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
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
