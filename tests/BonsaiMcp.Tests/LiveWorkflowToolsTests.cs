using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BonsaiMcp.Bridge.Ide;
using BonsaiMcp.Bridge.JsonRpc;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Live;
using BonsaiMcp.Cli.Tools;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Tests;

/// <summary>
/// A stand in for the live bridge the editor plugin hosts: one listener with the live tool route, plus
/// the endpoint file a client discovers it by. The pid is this process, so the endpoint reads as live
/// when the locator is told to expect this process name.
/// </summary>
sealed class FakeLiveEditor : IDisposable
{
    readonly IdeWebSocketHost host;

    public FakeLiveEditor(
        string endpointDirectory,
        string? filePath = null,
        Func<JsonElement?, string>? getLiveWorkflow = null,
        Func<JsonElement?, string>? editWorkflow = null,
        Func<JsonElement?, string>? installPackage = null)
    {
        var registry = new ToolRegistry();
        registry.Add(Tool(LiveProtocol.GetLiveWorkflowTool, getLiveWorkflow));
        registry.Add(Tool(LiveProtocol.EditWorkflowTool, editWorkflow));
        if (installPackage != null)
        {
            // Left out otherwise, so a test can stand in for an editor too old to install packages.
            registry.Add(Tool(LiveProtocol.InstallPackageTool, installPackage));
        }
        host = new IdeWebSocketHost(port: 0, BridgeTestHost.IdeToken, BridgeTestHost.ServerWith());
        host.AddRoute(LiveProtocol.RoutePath, BridgeTestHost.LiveToken, new McpServerCore(registry));
        host.Start();

        Endpoint = new BridgeEndpointFile
        {
            Directory = endpointDirectory,
            Pid = Environment.ProcessId,
            Port = host.Port,
            AuthToken = BridgeTestHost.LiveToken,
            FilePath = filePath ?? string.Empty,
        };
        Endpoint.Write();
    }

    public BridgeEndpointFile Endpoint { get; }

    /// <summary>The arguments of the last call, so a test can check what went over the wire.</summary>
    public JsonElement? LastArguments { get; private set; }

    public void Dispose()
    {
        Endpoint.Delete();
        host.Dispose();
    }

    ToolDefinition Tool(string name, Func<JsonElement?, string>? handler)
    {
        return new ToolDefinition
        {
            Name = name,
            Description = name,
            InputSchemaJson = """{"type":"object","properties":{}}""",
            Handler = (arguments, cancellationToken) =>
            {
                LastArguments = arguments?.Clone();
                return Task.FromResult(handler == null
                    ? throw new ToolException($"{name} is not set up in this test")
                    : handler(arguments));
            },
        };
    }
}

/// <summary>
/// The model facing side of the live bridge: the editor aware <c>getWorkflow</c> and the
/// <c>editWorkflow</c> tool. Every test stands its own bridge up in this process, so no editor and no
/// plugin are needed.
/// </summary>
public class LiveWorkflowToolsTests : IDisposable
{
    const string LiveWorkflow = """
        <?xml version="1.0" encoding="utf-8"?>
        <WorkflowBuilder Version="2.9.0"
                         xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                         xmlns="https://bonsai-rx.org/2018/workflow">
          <Workflow>
            <Nodes>
              <Expression xsi:type="Combinator"><Combinator xsi:type="Timer" /></Expression>
              <Expression xsi:type="Combinator"><Combinator xsi:type="OnlyInTheEditor" /></Expression>
            </Nodes>
            <Edges>
              <Edge From="0" To="1" Label="Source1" />
            </Edges>
          </Workflow>
        </WorkflowBuilder>
        """;

    static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    readonly string directory = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
    readonly string processName;

    public LiveWorkflowToolsTests()
    {
        using var current = Process.GetCurrentProcess();
        processName = current.ProcessName;
        Directory.CreateDirectory(directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    static string Fixture(string name) => Path.Combine(Fixtures, name);

    static EditorInfo Editor(int pid, string? filePath, bool active = false, bool dirty = false)
    {
        return new EditorInfo
        {
            Pid = pid,
            Title = (filePath == null ? "untitled" : Path.GetFileName(filePath)) + " - Bonsai",
            FileName = filePath == null ? null : Path.GetFileName(filePath),
            FilePath = filePath,
            IsActive = active,
            IsDirty = dirty,
        };
    }

    BridgeLocator Locator(params EditorInfo[] editors) => new(() => editors, directory, processName);

    BonsaiTools Tools(params EditorInfo[] editors) => new(() => editors, Locator(editors));

    static Task<string> CallAsync(BonsaiTools tools, string name, object arguments)
    {
        var tool = tools.CreateAll().Single(t => t.Name == name);
        var json = JsonDocument.Parse(JsonSerializer.Serialize(arguments)).RootElement;
        return tool.Handler(json, CancellationToken.None);
    }

    static string LiveResult(string xml, bool dirty = true, bool running = false, bool canEdit = true, bool allowEdits = true)
    {
        return new JsonObject
        {
            [LiveWorkflowContract.GetLiveWorkflowResult.FilePath] = @"C:\lab\live.bonsai",
            [LiveWorkflowContract.GetLiveWorkflowResult.FileName] = "live.bonsai",
            [LiveWorkflowContract.GetLiveWorkflowResult.IsDirty] = dirty,
            [LiveWorkflowContract.GetLiveWorkflowResult.IsRunning] = running,
            [LiveWorkflowContract.GetLiveWorkflowResult.CanEdit] = canEdit,
            [LiveWorkflowContract.GetLiveWorkflowResult.AllowEdits] = allowEdits,
            [LiveWorkflowContract.GetLiveWorkflowResult.SelectedWorkflowPath] = string.Empty,
            [LiveWorkflowContract.GetLiveWorkflowResult.SelectedNodePaths] = new JsonArray("1"),
            [LiveWorkflowContract.GetLiveWorkflowResult.WorkflowPath] = string.Empty,
            [LiveWorkflowContract.GetLiveWorkflowResult.Xml] = xml,
        }.ToJsonString();
    }

    static string EditResult(string xml, int applied, bool dryRun = false, string[]? unconnected = null)
    {
        var result = new JsonObject
        {
            [LiveWorkflowContract.EditWorkflowResult.Applied] = applied,
            [LiveWorkflowContract.EditWorkflowResult.Aliases] = new JsonObject { ["marker"] = "1" },
            [LiveWorkflowContract.EditWorkflowResult.Created] = new JsonArray("1"),
            [LiveWorkflowContract.EditWorkflowResult.DryRun] = dryRun,
            [LiveWorkflowContract.EditWorkflowResult.WorkflowPath] = string.Empty,
            [LiveWorkflowContract.EditWorkflowResult.Xml] = xml,
        };
        if (unconnected != null)
        {
            result[LiveWorkflowContract.EditWorkflowResult.Unconnected] =
                new JsonArray(unconnected.Select(entry => (JsonNode)entry).ToArray());
        }

        return result.ToJsonString();
    }

    static JsonObject CreateNode(string op, string id)
    {
        return new JsonObject
        {
            [LiveWorkflowContract.EditProperties.Kind] = LiveWorkflowContract.EditKinds.CreateNode,
            [LiveWorkflowContract.EditProperties.Operator] = op,
            [LiveWorkflowContract.EditProperties.Id] = id,
        };
    }

    [Fact]
    public async Task SourceAutoReadsTheEditorWhenItHasTheFileOpen()
    {
        var path = Fixture("includes.bonsai");
        using var editor = new FakeLiveEditor(directory, path, _ => LiveResult(LiveWorkflow));
        var text = await CallAsync(Tools(Editor(Environment.ProcessId, path)), "getWorkflow", new { path });

        Assert.StartsWith($"source the Bonsai editor (pid {Environment.ProcessId})", text);
        Assert.Contains("unsaved edits included", text);
        Assert.Contains("state unsaved edits in the editor, the workflow is not running", text);
        Assert.Contains("selection 1 in the root graph", text);
        // The content is the editor's, not the file's: the file has an include and no such operator.
        Assert.Contains("OnlyInTheEditor", text);
        Assert.DoesNotContain("IncludeWorkflow", text);
    }

    [Fact]
    public async Task SourceAutoFallsBackToDiskWithAProvenanceLineWhenNoEditorHasTheFile()
    {
        var path = Fixture("includes.bonsai");
        using var editor = new FakeLiveEditor(directory, @"C:\lab\other.bonsai", _ => LiveResult(LiveWorkflow));
        var text = await CallAsync(
            Tools(Editor(Environment.ProcessId, @"C:\lab\other.bonsai")), "getWorkflow", new { path });

        Assert.StartsWith("source the file on disk as it was last saved", text);
        Assert.Contains($"no Bonsai editor has {path} open", text);
        Assert.Contains($"pid {Environment.ProcessId} C:\\lab\\other.bonsai", text);
        Assert.Contains("IncludeWorkflow", text);
        Assert.DoesNotContain("OnlyInTheEditor", text);
    }

    [Fact]
    public async Task ADiskReadSaysNothingAboutProvenanceWhenNoEditorIsRunning()
    {
        var path = Fixture("includes.bonsai");
        var text = await CallAsync(Tools(), "getWorkflow", new { path });
        Assert.StartsWith("workflow ", text);
    }

    [Fact]
    public async Task SourceDiskIgnoresTheEditorThatHasTheFileOpen()
    {
        var path = Fixture("includes.bonsai");
        using var editor = new FakeLiveEditor(directory, path, _ => LiveResult(LiveWorkflow));
        var text = await CallAsync(
            Tools(Editor(Environment.ProcessId, path)), "getWorkflow", new { path, source = "disk" });
        Assert.Contains("IncludeWorkflow", text);
        Assert.DoesNotContain("OnlyInTheEditor", text);
    }

    [Fact]
    public async Task SourceEditorWithNoBridgeRunningTellsTheUserToOpenTheWorkflow()
    {
        var path = Fixture("includes.bonsai");
        var error = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(Tools(), "getWorkflow", new { path, source = "editor" }));
        Assert.Contains("no Bonsai editor is offering the live bridge", error.Message);
        Assert.Contains($"open {path} in the Bonsai editor", error.Message);
    }

    [Fact]
    public async Task TheEditorXmlIsReturnedWithItsProvenanceInAComment()
    {
        var path = Fixture("includes.bonsai");
        using var editor = new FakeLiveEditor(directory, path, _ => LiveResult(LiveWorkflow));
        var text = await CallAsync(
            Tools(Editor(Environment.ProcessId, path)), "getWorkflow", new { path, format = "xml" });

        Assert.StartsWith("<!-- live content from the Bonsai editor", text);
        Assert.Contains("OnlyInTheEditor", text);
    }

    [Fact]
    public async Task AnUnreachableEditorIsAnActionableToolError()
    {
        var endpoint = new BridgeEndpointFile
        {
            Directory = directory,
            Pid = Environment.ProcessId,
            Port = BridgeTestHost.FreePort(),
            AuthToken = BridgeTestHost.LiveToken,
            FilePath = @"C:\lab\live.bonsai",
        };
        endpoint.Write();
        try
        {
            var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
                Tools(Editor(Environment.ProcessId, @"C:\lab\live.bonsai")),
                "getWorkflow",
                new { path = @"C:\lab\live.bonsai", source = "editor" }));
            Assert.Contains($"could not reach the Bonsai editor (pid {Environment.ProcessId})", error.Message);
            Assert.Contains("editor plugin may not be serving the live bridge", error.Message);
        }
        finally
        {
            endpoint.Delete();
        }
    }

    [Fact]
    public async Task EditWorkflowSendsTheBatchAndOutlinesWhatCameBack()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(directory, path, null, _ => EditResult(LiveWorkflow, applied: 2));
        var text = await CallAsync(Tools(Editor(Environment.ProcessId, path)), LiveProtocol.EditWorkflowTool, new
        {
            path,
            description = "add the marker",
            workflowPath = "2.1",
            edits = new object[]
            {
                new { kind = "createNode", @operator = "rx:Timer", id = "marker" },
                new { kind = "connect", from = "0", to = "$marker" },
            },
        });

        var arguments = editor.LastArguments!.Value;
        Assert.Equal("add the marker", arguments.GetProperty("description").GetString());
        Assert.Equal("2.1", arguments.GetProperty("workflowPath").GetString());
        Assert.False(arguments.TryGetProperty("dryRun", out _));
        var edits = arguments.GetProperty("edits");
        Assert.Equal(2, edits.GetArrayLength());
        Assert.Equal("rx:Timer", edits[0].GetProperty("operator").GetString());
        Assert.Equal("$marker", edits[1].GetProperty("to").GetString());

        Assert.StartsWith($"editWorkflow applied 2 edits to {path}", text);
        Assert.Contains("as one undo step; the workflow now has unsaved edits", text);
        Assert.Contains("aliases $marker is 1", text);
        Assert.Contains("created 1", text);
        Assert.Contains("OnlyInTheEditor", text);
        Assert.DoesNotContain("unconnected", text);
    }

    [Fact]
    public async Task AConnectionTheEditorWouldNotMakeIsPassedOnToTheCaller()
    {
        // The editor creates the node and refuses the edge, so the result has to say so: a caller
        // told only that the node was created would reason about a graph that is not there.
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(directory, path, null, _ => EditResult(
            LiveWorkflow,
            applied: 2,
            unconnected:
            [
                "edit 0 after 1: the new node takes no input, so no connection was made",
                "edit 1 after $marker: the editor did not accept the connection, so no connection was made",
            ]));

        var text = await CallAsync(Tools(Editor(Environment.ProcessId, path)), LiveProtocol.EditWorkflowTool, new
        {
            path,
            edits = new object[]
            {
                new { kind = "createNode", @operator = "Timer", after = "1", id = "marker" },
                new { kind = "createNode", @operator = "Take", after = "$marker" },
            },
        });

        Assert.Contains(
            "unconnected edit 0 after 1: the new node takes no input, so no connection was made; "
            + "edit 1 after $marker: the editor did not accept the connection, so no connection was made",
            text);
    }

    [Fact]
    public async Task ADryRunSaysNothingWasChanged()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(
            directory, path, null, _ => EditResult(LiveWorkflow, applied: 1, dryRun: true));
        var text = await CallAsync(Tools(Editor(Environment.ProcessId, path)), LiveProtocol.EditWorkflowTool, new
        {
            path,
            dryRun = true,
            edits = new object[] { new { kind = "delete", target = "1" } },
        });

        Assert.True(editor.LastArguments!.Value.GetProperty("dryRun").GetBoolean());
        Assert.Contains("dry run: 1 edit would apply", text);
        Assert.Contains("nothing was changed", text);
    }

    [Fact]
    public async Task EditWorkflowWithNoEditorRunningTellsTheUserToOpenTheWorkflow()
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            Tools(), LiveProtocol.EditWorkflowTool, new
            {
                path = @"C:\lab\live.bonsai",
                edits = new object[] { new { kind = "delete", target = "1" } },
            }));
        Assert.Contains("no Bonsai editor is offering the live bridge", error.Message);
        Assert.Contains(@"open C:\lab\live.bonsai in the Bonsai editor", error.Message);
    }

    [Fact]
    public async Task AnEditInsideAnIncludedWorkflowNamesTheFileToOpen()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(directory, path, null, _ => throw new ToolException(
            LiveWorkflowContract.IncludedWorkflowRefusalPrefix
                + @"Extensions\Logger.bonsai is read only in this workflow, so node 1.2 cannot be changed here"));

        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            Tools(Editor(Environment.ProcessId, path)), LiveProtocol.EditWorkflowTool, new
            {
                path,
                edits = new object[] { new { kind = "delete", target = "1.2" } },
            }));

        Assert.Contains(@"Extensions\Logger.bonsai", error.Message);
        Assert.Contains("read only", error.Message);
        Assert.Contains("open the included file in the Bonsai editor", error.Message);
    }

    [Fact]
    public async Task AnEditorToolErrorArrivesAsAnIsErrorResult()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(
            directory, path, null, _ => throw new ToolException("live editing is switched off in the editor"));

        var responses = await RunSessionAsync(
            Tools(Editor(Environment.ProcessId, path)),
            """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""",
            """{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"editWorkflow","arguments":{"edits":[{"kind":"delete","target":"1"}]}}}""");

        var result = responses[1].GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        var text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Contains("live editing is switched off in the editor", text);
        Assert.False(responses[1].TryGetProperty("error", out _));
    }

    [Fact]
    public async Task AMalformedBatchIsRefusedBeforeTheEditorIsCalled()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(directory, path, null, _ => EditResult(LiveWorkflow, applied: 1));
        var tools = Tools(Editor(Environment.ProcessId, path));

        var empty = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(tools, LiveProtocol.EditWorkflowTool, new { path, edits = Array.Empty<object>() }));
        Assert.Contains("non-empty edits array", empty.Message);

        var unknown = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path, edits = new object[] { new { kind = "rename" } } }));
        Assert.Contains("unknown kind 'rename'", unknown.Message);

        var incomplete = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path, edits = new object[] { new { kind = "createNode" } } }));
        Assert.Contains("needs operator", incomplete.Message);

        Assert.Null(editor.LastArguments);
    }

    /// <summary>
    /// Saving a group as a workflow names the group and the file, and passes overwrite on untouched,
    /// because replacing a file is the user's decision and the editor is what enforces it.
    /// </summary>
    [Fact]
    public async Task SaveAsWorkflowNeedsATargetAndANameAndPassesOverwriteOn()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(directory, path, null, _ => EditResult(LiveWorkflow, applied: 1));
        var tools = Tools(Editor(Environment.ProcessId, path));

        var noName = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path, edits = new object[] { new { kind = "saveAsWorkflow", target = "2" } } }));
        Assert.Equal("edit 0 is a saveAsWorkflow and needs name", noName.Message);
        var noTarget = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path, edits = new object[] { new { kind = "saveAsWorkflow", name = "Camera" } } }));
        Assert.Equal("edit 0 is a saveAsWorkflow and needs target", noTarget.Message);
        Assert.Null(editor.LastArguments);

        var text = await CallAsync(tools, LiveProtocol.EditWorkflowTool, new
        {
            path,
            edits = new object[] { new { kind = "saveAsWorkflow", target = "2", name = "Camera", overwrite = true } },
        });

        var edit = editor.LastArguments!.Value.GetProperty("edits")[0];
        Assert.Equal("saveAsWorkflow", edit.GetProperty("kind").GetString());
        Assert.Equal("2", edit.GetProperty("target").GetString());
        Assert.Equal("Camera", edit.GetProperty("name").GetString());
        Assert.True(edit.GetProperty("overwrite").GetBoolean());
        Assert.StartsWith($"editWorkflow applied 1 edit to {path}", text);
    }

    [Fact]
    public void TheEditToolDocumentsSavingAGroupAsAWorkflow()
    {
        var tool = Tools().CreateAll().Single(t => t.Name == LiveProtocol.EditWorkflowTool);
        Assert.Contains(@"Extensions\<name>.bonsai", tool.Description);
        Assert.Contains("only replaced with overwrite", tool.Description);
        Assert.Contains("a dry run leaves no file behind", tool.Description);
        Assert.Contains("set properties of the new include node in a later call", tool.Description);

        using var schema = JsonDocument.Parse(tool.InputSchemaJson);
        var item = schema.RootElement.GetProperty("properties").GetProperty("edits").GetProperty("items");
        var kinds = item.GetProperty("properties").GetProperty("kind").GetProperty("enum")
            .EnumerateArray().Select(kind => kind.GetString()).ToArray();
        Assert.Equal(LiveWorkflowContract.EditKinds.All, kinds);
        Assert.Equal("boolean", item.GetProperty("properties").GetProperty("overwrite").GetProperty("type").GetString());
    }

    [Fact]
    public async Task SourceEditorNeverReturnsAWorkflowTheCallerDidNotAskFor()
    {
        // The whole point of the error: an editor open on another file must never answer for this one.
        var open = @"C:\lab\open.bonsai";
        using var editor = new FakeLiveEditor(directory, open, _ => LiveResult(LiveWorkflow));
        var tools = Tools(Editor(Environment.ProcessId, open, active: true));

        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, "getWorkflow", new { path = Fixture("includes.bonsai"), source = "editor" }));
        Assert.Contains("open", error.Message);
        Assert.DoesNotContain("OnlyInTheEditor", error.Message);

        var edit = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new
            {
                path = @"C:\lab\elsewhere.bonsai",
                edits = new object[] { new { kind = "delete", target = "1" } },
            }));
        Assert.Contains(@"no Bonsai editor offering the live bridge has C:\lab\elsewhere.bonsai open", edit.Message);

        // Auto reads the file instead, which is what the caller named.
        var text = await CallAsync(tools, "getWorkflow", new { path = Fixture("includes.bonsai") });
        Assert.Contains("IncludeWorkflow", text);
        Assert.DoesNotContain("OnlyInTheEditor", text);
    }

    [Fact]
    public async Task AFileInWorkflowPathAndAnAddressInPathAreBothRejected()
    {
        var path = @"C:\lab\live.bonsai";
        using var editor = new FakeLiveEditor(directory, path, _ => LiveResult(LiveWorkflow),
            _ => EditResult(LiveWorkflow, applied: 1));
        var tools = Tools(Editor(Environment.ProcessId, path));
        object[] batch = [new { kind = "delete", target = "1" }];

        var swappedWorkflowPath = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path, workflowPath = @"Extensions\Logger.bonsai", edits = batch }));
        Assert.Equal(
            @"workflowPath 'Extensions\Logger.bonsai' is a file, not a node address. workflowPath names "
            + "a nested graph inside the open workflow by its dotted node address, such as 2.1, and the "
            + ".bonsai file belongs in path",
            swappedWorkflowPath.Message);

        var swappedPath = await Assert.ThrowsAsync<ToolException>(() => CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path = "2.1", edits = batch }));
        Assert.Equal(
            "path '2.1' is a node address, not a file. path is the .bonsai file to work on, and a dotted "
            + "node address such as 2.1 belongs in workflowPath, which names a nested graph inside that file",
            swappedPath.Message);

        // The same two mistakes on the read side, before any editor is called.
        var read = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(tools, "getWorkflow", new { path = "2" }));
        Assert.StartsWith("path '2' is a node address, not a file.", read.Message);
        var readWorkflowPath = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(tools, "getWorkflow", new { workflowPath = "lab/x.bonsai" }));
        Assert.StartsWith("workflowPath 'lab/x.bonsai' is a file, not a node address.", readWorkflowPath.Message);

        Assert.Null(editor.LastArguments);

        // A real dotted address and a real file still go through.
        Assert.Contains("OnlyInTheEditor", await CallAsync(
            tools, LiveProtocol.EditWorkflowTool, new { path, workflowPath = "2.1", edits = batch }));
    }

    [Fact]
    public void TheEditToolTellsTheUserAndTheModelWhatItChanges()
    {
        var tool = Tools().CreateAll().Single(t => t.Name == LiveProtocol.EditWorkflowTool);
        Assert.StartsWith(
            "Change the workflow the user has open in the Bonsai editor.", tool.Description);
        Assert.Contains("single undo step", tool.Description);

        var schema = tool.InputSchemaJson;
        foreach (var kind in LiveWorkflowContract.EditKinds.All)
        {
            Assert.Contains(kind, schema);
        }

        Assert.Contains("dotted zero based node address", schema);
        Assert.Contains("$id names a node created earlier in the same call", schema);
        Assert.Contains("\"dryRun\"", schema);
        Assert.Contains("read only", schema);
        Assert.Equal("object", JsonDocument.Parse(schema).RootElement.GetProperty("type").GetString());

        // The editor toolbox matches a plain or a fully qualified name, never the xmlns prefixed
        // form, so naming that form here sent the model straight into an error.
        Assert.Contains("Bonsai.Reactive.Timer", schema);
        Assert.DoesNotContain("rx:Timer", schema);
    }

    /// <summary>Drives the tools over the stdio protocol, the way <see cref="McpServerTests"/> does.</summary>
    static async Task<List<JsonElement>> RunSessionAsync(BonsaiTools tools, params string[] messages)
    {
        var registry = new ToolRegistry();
        registry.AddRange(tools.CreateAll());
        var server = new McpServerCore(registry);
        var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join("\n", messages) + "\n"));
        var output = new MemoryStream();
        using (var channel = new StdioChannel(input, output))
        {
            await server.RunAsync(channel, CancellationToken.None);
        }

        return Encoding.UTF8.GetString(output.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();
    }
}

/// <summary>
/// Two pids of one running process name. An endpoint file reads as live only while its pid is a
/// running process of the expected name, so two editors can be stood in for by two instances of a name
/// this machine already runs several of, with nothing started and nothing killed.
/// </summary>
static class LiveProcessPair
{
    /// <summary>The busiest process name with at least two live pids, or null on a machine with none.</summary>
    public static (string Name, int First, int Second)? Find()
    {
        var processes = Process.GetProcesses();
        try
        {
            var group = processes
                .GroupBy(process => process.ProcessName, StringComparer.OrdinalIgnoreCase)
                .Where(candidates => candidates.Count() >= 2)
                .OrderByDescending(candidates => candidates.Count())
                .FirstOrDefault();
            if (group == null)
            {
                return null;
            }

            var pids = group.Select(process => process.Id).Take(2).ToArray();
            return (group.Key, pids[0], pids[1]);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}

/// <summary>
/// A test that needs two live pids of one process name. Skipped where this machine runs no name twice,
/// so the suite stays green rather than failing on an assumption about the machine.
/// </summary>
public sealed class LiveProcessPairFactAttribute : FactAttribute
{
    public LiveProcessPairFactAttribute()
    {
        if (LiveProcessPair.Find() == null)
        {
            Skip = "no process name on this machine runs twice, so two live editors cannot be stood in for";
        }
    }
}

/// <summary>
/// Choosing the editor a live call goes to: the explicit pid, then the workflow path, then the active
/// editor, then the only editor, and a listing of the candidates when none of those settles it.
/// </summary>
public class BridgeLocatorTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());

    /// <summary>One live editor is stood in for by this process, which is always available.</summary>
    readonly string processName;
    readonly int firstPid = Environment.ProcessId;

    /// <summary>Set only where a second live pid of one name exists; the pair tests are skipped without it.</summary>
    readonly (string Name, int First, int Second)? pair = LiveProcessPair.Find();

    public BridgeLocatorTests()
    {
        using var current = Process.GetCurrentProcess();
        processName = current.ProcessName;
        Directory.CreateDirectory(directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    void Endpoint(int pid, string filePath)
    {
        new BridgeEndpointFile
        {
            Directory = directory,
            Pid = pid,
            Port = 54321,
            AuthToken = BridgeTestHost.LiveToken,
            FilePath = filePath,
        }.Write();
    }

    BridgeLocator Locator(params EditorInfo[] editors) => new(() => editors, directory, processName);

    static EditorInfo Editor(int pid, string filePath, bool active = false)
    {
        return new EditorInfo
        {
            Pid = pid,
            Title = Path.GetFileName(filePath) + " - Bonsai",
            FileName = Path.GetFileName(filePath),
            FilePath = filePath,
            IsActive = active,
        };
    }

    [LiveProcessPairFact]
    public void ThePidThenThePathThenTheActiveEditorDecides()
    {
        var (name, first, second) = pair!.Value;
        Endpoint(first, @"C:\lab\first.bonsai");
        Endpoint(second, @"C:\lab\second.bonsai");
        var locator = new BridgeLocator(
            () => new[] { Editor(first, @"C:\lab\first.bonsai"), Editor(second, @"C:\lab\second.bonsai", active: true) },
            directory,
            name);

        Assert.Equal(first, locator.Resolve(null, first).Pid);
        Assert.Equal(first, locator.Resolve(@"C:\lab\first.bonsai", null).Pid);
        // The path wins over the active editor, and the active editor wins when no path is given.
        Assert.Equal(second, locator.Resolve(null, null).Pid);
    }

    [Fact]
    public void TheOnlyEditorIsUsedWhenNoneIsActive()
    {
        Endpoint(firstPid, @"C:\lab\first.bonsai");
        var locator = Locator(Editor(firstPid, @"C:\lab\first.bonsai"));
        Assert.Equal(firstPid, locator.Resolve(null, null).Pid);

        // An endpoint whose window the detector cannot see is still usable, with less detail.
        var blind = Locator();
        Assert.Equal(@"C:\lab\first.bonsai", blind.Resolve(null, null).FilePath);
        Assert.Equal($"pid {firstPid} C:\\lab\\first.bonsai", blind.Resolve(null, null).Describe());
    }

    [LiveProcessPairFact]
    public void AnAmbiguousRequestListsTheCandidates()
    {
        var (name, first, second) = pair!.Value;
        Endpoint(first, @"C:\lab\first.bonsai");
        Endpoint(second, @"C:\lab\second.bonsai");
        var locator = new BridgeLocator(
            () => new[] { Editor(first, @"C:\lab\first.bonsai"), Editor(second, @"C:\lab\second.bonsai") },
            directory,
            name);

        var error = Assert.Throws<ToolException>(() => locator.Resolve(null, null));
        Assert.Contains("several Bonsai editors are open", error.Message);
        Assert.Contains($"pid {first} C:\\lab\\first.bonsai", error.Message);
        Assert.Contains($"pid {second} C:\\lab\\second.bonsai", error.Message);

        // Without a certain answer the live path is simply not taken, so a read can fall back to disk.
        Assert.Null(locator.Find(null, null));
    }

    [Fact]
    public void APathNoEditorHasOpenNeverFallsThroughToAnotherEditor()
    {
        Endpoint(firstPid, @"C:\lab\first.bonsai");
        var locator = Locator(Editor(firstPid, @"C:\lab\first.bonsai", active: true));

        Assert.Null(locator.Find(@"C:\lab\elsewhere.bonsai", null));
        var error = Assert.Throws<ToolException>(() => locator.Resolve(@"C:\lab\elsewhere.bonsai", null));
        Assert.Contains(@"no Bonsai editor offering the live bridge has C:\lab\elsewhere.bonsai open", error.Message);
        Assert.Contains($"pid {firstPid} C:\\lab\\first.bonsai", error.Message);
    }

    [Fact]
    public void AnUnknownPidIsAnErrorEvenWhenAnEditorIsOpen()
    {
        Endpoint(firstPid, @"C:\lab\first.bonsai");
        var locator = Locator(Editor(firstPid, @"C:\lab\first.bonsai", active: true));

        foreach (var required in new[] { true, false })
        {
            var error = Assert.Throws<ToolException>(() => locator.Find(null, int.MaxValue - 1, required));
            Assert.Contains($"no Bonsai editor with pid {int.MaxValue - 1} is offering the live bridge", error.Message);
            Assert.Contains($"pid {firstPid} C:\\lab\\first.bonsai", error.Message);
        }
    }

    [Fact]
    public void NoBridgeAtAllIsAnActionableError()
    {
        var locator = Locator();
        Assert.Empty(locator.Enumerate());
        Assert.Null(locator.Find(@"C:\lab\first.bonsai", null));

        var error = Assert.Throws<ToolException>(() => locator.Resolve(@"C:\lab\first.bonsai", null));
        Assert.Contains(@"open C:\lab\first.bonsai in the Bonsai editor", error.Message);
        Assert.Contains("Claude Code plugin (Bonsai.ClaudeCode)", error.Message);
    }
}
