using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BonsaiMcp.Bridge.Ide;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Hosting;
using BonsaiMcp.Cli.Ide;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Tests;

/// <summary>
/// Connects to the IDE bridge the way the Claude Code CLI does: a WebSocket on loopback with the
/// auth token in the <c>x-claude-code-ide-authorization</c> header, MCP JSON-RPC inside.
/// </summary>
public class IdeBridgeTests : IDisposable
{
    static readonly EditorInfo Editor = new()
    {
        Pid = 42,
        Title = "x.bonsai - Bonsai",
        FileName = "x.bonsai",
        FilePath = @"C:\lab\examples\x.bonsai",
        Directory = @"C:\lab\examples",
        GitRoot = @"C:\lab",
        IsDirty = true,
        IsActive = true,
    };

    readonly McpServerCore server;
    readonly IdeWebSocketHost host;
    readonly string token = "0123456789abcdef0123456789abcdef";

    public IdeBridgeTests()
    {
        var tools = new IdeTools(() => [Editor]);
        var registry = new ToolRegistry();
        registry.AddRange(tools.CreateAll());
        server = new McpServerCore(registry);
        host = new IdeWebSocketHost(port: 0, token, server);
        host.Start();
    }

    public void Dispose() => host.Dispose();

    async Task<ClientWebSocket> ConnectAsync(string? presentedToken)
    {
        var client = new ClientWebSocket();
        if (presentedToken != null)
        {
            client.Options.SetRequestHeader(IdeLockFile.AuthHeader, presentedToken);
        }

        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{host.Port}/"), CancellationToken.None);
        return client;
    }

    static async Task SendAsync(ClientWebSocket client, string message)
    {
        await client.SendAsync(
            new ArraySegment<byte>(Encoding.UTF8.GetBytes(message)),
            WebSocketMessageType.Text,
            endOfMessage: true,
            CancellationToken.None);
    }

    static async Task<(string? Message, WebSocketCloseStatus? Close)> ReceiveAsync(ClientWebSocket client)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var result = await client.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return (null, result.CloseStatus);
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return (Encoding.UTF8.GetString(message.ToArray()), null);
            }
        }
    }

    static async Task<JsonElement> RequestAsync(ClientWebSocket client, string message)
    {
        await SendAsync(client, message);
        var (response, close) = await ReceiveAsync(client);
        Assert.Null(close);
        return JsonDocument.Parse(response!).RootElement.Clone();
    }

    static string ToolText(JsonElement response)
    {
        var result = response.GetProperty("result");
        Assert.False(result.GetProperty("isError").GetBoolean());
        return result.GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    [Fact]
    public async Task MissingTokenIsClosedWithPolicyViolation()
    {
        using var client = await ConnectAsync(presentedToken: null);
        var (message, close) = await ReceiveAsync(client);
        Assert.Null(message);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, close);
    }

    [Fact]
    public async Task WrongTokenIsClosedWithPolicyViolation()
    {
        using var client = await ConnectAsync(new string('f', 32));
        var (_, close) = await ReceiveAsync(client);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, close);
    }

    [Fact]
    public async Task NonWebSocketRequestGets404()
    {
        using var http = new HttpClient();
        var response = await http.GetAsync($"http://127.0.0.1:{host.Port}/");
        Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task InitializeThenIdeToolsWork()
    {
        using var client = await ConnectAsync(token);
        var initialize = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        Assert.Equal("bonsai-mcp", initialize.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());

        var list = await RequestAsync(client, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        var names = list.GetProperty("result").GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString())
            .ToList();
        Assert.Contains("getOpenEditors", names);
        Assert.Contains("getWorkspaceFolders", names);
        Assert.Contains("getCurrentSelection", names);
        Assert.Contains("getDiagnostics", names);
        Assert.Contains("openDiff", names);

        var editors = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"getOpenEditors"}}""");
        var tabs = JsonDocument.Parse(ToolText(editors)).RootElement.GetProperty("tabs");
        Assert.Equal(1, tabs.GetArrayLength());
        Assert.Equal("file:///C:/lab/examples/x.bonsai", tabs[0].GetProperty("uri").GetString());
        Assert.True(tabs[0].GetProperty("isDirty").GetBoolean());

        var folders = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"getWorkspaceFolders"}}""");
        var payload = JsonDocument.Parse(ToolText(folders)).RootElement;
        Assert.True(payload.GetProperty("success").GetBoolean());
        Assert.Equal(@"C:\lab", payload.GetProperty("folders")[0].GetProperty("path").GetString());

        var selection = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"getCurrentSelection"}}""");
        Assert.False(JsonDocument.Parse(ToolText(selection)).RootElement.GetProperty("success").GetBoolean());

        var dirty = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"checkDocumentDirty","arguments":{"filePath":"C:\\lab\\examples\\x.bonsai"}}}""");
        var dirtyPayload = JsonDocument.Parse(ToolText(dirty)).RootElement;
        Assert.True(dirtyPayload.GetProperty("success").GetBoolean());
        Assert.True(dirtyPayload.GetProperty("isDirty").GetBoolean());

        var diff = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"openDiff","arguments":{"tab_name":"t"}}}""");
        Assert.Equal("DIFF_REJECTED", ToolText(diff));

        var diagnostics = await RequestAsync(client,
            """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"getDiagnostics"}}""");
        Assert.Equal("[]", ToolText(diagnostics));
    }

    [Fact]
    public async Task McpSubProtocolIsEchoedWhenRequested()
    {
        // The Claude Code CLI connects with protocols ["mcp"] and RFC 6455 makes the client abort
        // unless the server echoes it; ClientWebSocket enforces the same, so connecting proves it.
        using var client = new ClientWebSocket();
        client.Options.AddSubProtocol("mcp");
        client.Options.SetRequestHeader(IdeLockFile.AuthHeader, token);
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{host.Port}/"), CancellationToken.None);
        Assert.Equal("mcp", client.SubProtocol);

        await SendAsync(client, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        var (message, close) = await ReceiveAsync(client);
        Assert.Null(close);
        Assert.Contains("serverInfo", message);
    }

    [Fact]
    public async Task NothingIsPushedBeforeInitializedAndTheContextArrivesRightAfter()
    {
        // Wire the context push the way IdeNotifier does, to the initialized event, not to connect.
        server.ClientInitialized += channel => channel.WriteAsync(
            """{"jsonrpc":"2.0","method":"selection_changed","params":{"filePath":"C:\\lab\\examples\\x.bonsai"}}""",
            CancellationToken.None);

        using var client = await ConnectAsync(token);

        // Before the handshake the connection must stay silent toward the client.
        var sniff = ReceiveAsync(client);
        await Task.Delay(300);
        Assert.False(sniff.IsCompleted, "server pushed a message before initialize");

        await SendAsync(client, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        var (initialize, _) = await sniff;
        Assert.Contains("\"serverInfo\"", initialize);

        await SendAsync(client, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var (pushed, _) = await ReceiveAsync(client);
        Assert.Contains("selection_changed", pushed);
    }

    [Fact]
    public async Task BroadcastReachesConnectedClients()
    {
        using var client = await ConnectAsync(token);
        await RequestAsync(client, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{}}""");
        await host.BroadcastAsync("""{"jsonrpc":"2.0","method":"selection_changed","params":{"text":""}}""");
        var (message, _) = await ReceiveAsync(client);
        Assert.Contains("selection_changed", message);
    }

    [Fact]
    public async Task InitializedOnlyBroadcastWaitsForTheHandshake()
    {
        using var client = await ConnectAsync(token);
        await RequestAsync(client, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{}}""");
        await host.BroadcastAsync("""{"jsonrpc":"2.0","method":"early"}""", initializedOnly: true);

        var sniff = ReceiveAsync(client);
        await Task.Delay(300);
        Assert.False(sniff.IsCompleted, "a client mid-handshake received an initialized-only broadcast");

        await SendAsync(client, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (host.InitializedClientCount == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, host.InitializedClientCount);
        await host.BroadcastAsync("""{"jsonrpc":"2.0","method":"selection_changed","params":{"text":""}}""", initializedOnly: true);
        var (message, _) = await sniff;
        Assert.Contains("selection_changed", message);
    }

    [Fact]
    public async Task HeartbeatRepushesTheActiveContextToLateSubscribers()
    {
        // The CLI subscribes to notifications after the connection settles, so a client that missed
        // the initialized push must still receive the context from the periodic refresh.
        using var monitor = new EditorMonitor(TimeSpan.FromHours(1));
        using var notifier = new IdeNotifier(
            monitor, host, server,
            refreshInterval: TimeSpan.FromMilliseconds(200),
            activeEditor: () => Editor);

        using var client = await ConnectAsync(token);
        await RequestAsync(client, """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{}}""");

        // Pushes only reach clients that completed the handshake.
        await SendAsync(client, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");

        // Drain until a heartbeat selection_changed arrives (the initialized push may come first).
        for (var i = 0; i < 4; i++)
        {
            var (message, close) = await ReceiveAsync(client);
            Assert.Null(close);
            if (message!.Contains("selection_changed") && message.Contains("x.bonsai"))
            {
                var (again, _) = await ReceiveAsync(client);
                Assert.Contains("selection_changed", again);
                return;
            }
        }

        Assert.Fail("no heartbeat selection_changed arrived");
    }
}

public class IdeLockFileTests
{
    [Fact]
    public void WriteCreatesTheProtocolShapeAndDeleteIsIdempotent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
        var lockFile = new IdeLockFile(directory, 45999);
        try
        {
            lockFile.Write([@"C:\lab"]);
            var json = JsonDocument.Parse(File.ReadAllText(lockFile.Path)).RootElement;
            Assert.Equal(Environment.ProcessId, json.GetProperty("pid").GetInt32());
            Assert.Equal("Bonsai", json.GetProperty("ideName").GetString());
            Assert.Equal("ws", json.GetProperty("transport").GetString());
            Assert.True(json.GetProperty("runningInWindows").GetBoolean());
            Assert.Equal(@"C:\lab", json.GetProperty("workspaceFolders")[0].GetString());
            Assert.Matches("^[0-9a-f]{32}$", json.GetProperty("authToken").GetString());

            lockFile.Write([@"C:\lab", @"C:\other"]);
            json = JsonDocument.Parse(File.ReadAllText(lockFile.Path)).RootElement;
            Assert.Equal(2, json.GetProperty("workspaceFolders").GetArrayLength());

            lockFile.Delete();
            Assert.False(File.Exists(lockFile.Path));
            lockFile.Delete();
        }
        finally
        {
            lockFile.Delete();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void FindLiveOwnerSeesOurOwnProcessAndIgnoresStaleLocks()
    {
        var directory = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
        try
        {
            var ours = new IdeLockFile(directory, 45998);
            ours.Write([]);
            Assert.Equal(Environment.ProcessId, IdeLockFile.FindLiveOwner(ours.Path));

            // A pid that cannot exist (out of range for Windows pids in practice) reads as stale.
            var stale = new IdeLockFile(directory, 45997, pid: int.MaxValue - 1);
            stale.Write([]);
            Assert.Null(IdeLockFile.FindLiveOwner(stale.Path));

            Assert.Null(IdeLockFile.FindLiveOwner(Path.Combine(directory, "missing.lock")));

            File.WriteAllText(Path.Combine(directory, "junk.lock"), "{not json");
            Assert.Null(IdeLockFile.FindLiveOwner(Path.Combine(directory, "junk.lock")));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // Stand in pids for the sweep. The process lookup is injected, so none of them has to exist.
    const int DeadPid = 1001;
    const int EditorPid = 1002;
    const int RecycledPid = 1003;
    const int BridgePid = 1004;
    const int ForeignDeadPid = 1005;

    static string? FakeProcessName(int pid) => pid switch
    {
        EditorPid => "Bonsai",
        RecycledPid => "notepad",
        BridgePid => "bonsai-mcp",
        _ => null,
    };

    /// <summary>
    /// One lock of every kind the sweep must tell apart, in a scratch directory that stands in for
    /// the Claude Code ide folder.
    /// </summary>
    sealed class StaleLockDirectory : IDisposable
    {
        public readonly string Directory = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());

        public StaleLockDirectory()
        {
            new IdeLockFile(Directory, 46001, pid: DeadPid).Write([]);
            new IdeLockFile(Directory, 46002, pid: EditorPid).Write([]);
            new IdeLockFile(Directory, 46003, pid: RecycledPid).Write([]);
            new IdeLockFile(Directory, 46004, pid: BridgePid).Write([]);

            // Our own lock, which the lookup reports as dead, so only the pid check keeps it.
            new IdeLockFile(Directory, 46006).Write([]);

            File.WriteAllText(Lock(46005), ForeignLock);
            File.WriteAllText(Lock(46007), "{not json");
            File.WriteAllText(Lock(46008), "{\"ideName\":\"Bonsai\"}");
        }

        public static string ForeignLock => "{\"pid\":" + ForeignDeadPid + ",\"ideName\":\"Visual Studio Code\",\"transport\":\"ws\"}";

        public string Lock(int port) => Path.Combine(Directory, port + ".lock");

        public void Dispose()
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
    }

    [Fact]
    public void DeleteStaleLocksDeletesOnlyBonsaiLocksWhoseOwnerIsGone()
    {
        using var locks = new StaleLockDirectory();

        var deleted = IdeLockFile.DeleteStaleLocks(locks.Directory, FakeProcessName);

        Assert.Equal([locks.Lock(46001), locks.Lock(46003)], deleted.OrderBy(path => path));
        Assert.False(File.Exists(locks.Lock(46001)), "a Bonsai lock whose pid is dead is deleted");
        Assert.False(File.Exists(locks.Lock(46003)), "a Bonsai lock whose pid was recycled is deleted");
        Assert.True(File.Exists(locks.Lock(46002)), "a lock owned by a live editor is kept");
        Assert.True(File.Exists(locks.Lock(46004)), "a lock owned by a live bridge is kept");
        Assert.True(File.Exists(locks.Lock(46006)), "the lock of this process is kept");

        // Other IDEs share the folder: their locks are left byte for byte, even with a dead pid.
        Assert.Equal(StaleLockDirectory.ForeignLock, File.ReadAllText(locks.Lock(46005)));
        Assert.Equal("{not json", File.ReadAllText(locks.Lock(46007)));
        Assert.Equal("{\"ideName\":\"Bonsai\"}", File.ReadAllText(locks.Lock(46008)));
    }

    [Fact]
    public void DeleteStaleLocksKeepsABridgeRunningUnderTheDotnetHost()
    {
        // The sweeper here is the test host, so like an editor sweeping as Bonsai, only the dotnet
        // owner name can keep this lock, not a match with the sweeper's own name.
        using var current = System.Diagnostics.Process.GetCurrentProcess();
        Assert.NotEqual("dotnet", current.ProcessName, StringComparer.OrdinalIgnoreCase);

        using var locks = new StaleLockDirectory();
        const int DotnetPid = 1006;
        var hosted = new IdeLockFile(locks.Directory, 46009, pid: DotnetPid);
        hosted.Write([]);

        var deleted = IdeLockFile.DeleteStaleLocks(locks.Directory, pid => pid == DotnetPid ? "dotnet" : FakeProcessName(pid));

        Assert.DoesNotContain(hosted.Path, deleted);
        Assert.True(File.Exists(hosted.Path), "a lock owned by a bridge under the dotnet host is kept");
    }

    [Fact]
    public void FindStaleLocksListsWithoutDeletingAndToleratesAMissingDirectory()
    {
        using var locks = new StaleLockDirectory();

        var stale = IdeLockFile.FindStaleLocks(locks.Directory, FakeProcessName);

        Assert.Equal([locks.Lock(46001), locks.Lock(46003)], stale.OrderBy(path => path));
        Assert.True(File.Exists(locks.Lock(46001)));
        Assert.True(File.Exists(locks.Lock(46003)));

        var missing = Path.Combine(locks.Directory, "missing");
        Assert.Empty(IdeLockFile.FindStaleLocks(missing, FakeProcessName));
        Assert.Empty(IdeLockFile.DeleteStaleLocks(missing, FakeProcessName));
    }

    [Fact]
    public void DoctorReportsStaleLocksAndLeavesThemInPlace()
    {
        using var locks = new StaleLockDirectory();

        var output = new StringWriter();
        DoctorCommand.ReportStaleLocks(locks.Directory, output, FakeProcessName);

        var text = output.ToString();
        Assert.Contains("stale locks      2  (left by a Bonsai editor or bridge that was killed", text);
        Assert.Contains($"  {locks.Lock(46001)}", text);
        Assert.Contains($"  {locks.Lock(46003)}", text);
        Assert.DoesNotContain(locks.Lock(46005), text);
        Assert.True(File.Exists(locks.Lock(46001)));

        var clean = new StringWriter();
        DoctorCommand.ReportStaleLocks(Path.Combine(locks.Directory, "missing"), clean, FakeProcessName);
        Assert.Equal("stale locks      0" + Environment.NewLine, clean.ToString());
    }
}
