using System.Net;
using System.Runtime.InteropServices;
using BonsaiMcp.Bridge.Ide;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Ide;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Cli.Hosting;

/// <summary>
/// Runs the IDE bridge daemon: a lock file in Claude Code's ide directory plus a loopback WebSocket
/// server, so `/ide` (or CLAUDE_CODE_SSE_PORT + ENABLE_IDE_INTEGRATION) finds "Bonsai" and receives
/// the active workflow as context. The lock is deleted on every exit path.
/// </summary>
static class ServeCommand
{
    public static async Task<int> RunAsync(string[] args)
    {
        var settings = Settings.Parse(args);
        var verbose = false;
        var detach = false;
        var extraWorkspaces = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port": i++; break;
                case "--verbose": verbose = true; break;
                case "--detach": detach = true; break;
                case "--workspace" when i + 1 < args.Length:
                    extraWorkspaces.Add(Path.GetFullPath(args[++i]));
                    break;
                default: throw new ArgumentException($"unknown option '{args[i]}'");
            }
        }

        if (detach)
        {
            return Detach(args);
        }

        void Log(string line) => Console.Error.WriteLine($"bonsai-mcp serve: {line}");

        using var monitor = new EditorMonitor();
        var ideTools = new IdeTools(() => monitor.Editors, extraWorkspaces);
        var registry = new ToolRegistry();
        registry.AddRange(ideTools.CreateAll());
        registry.Add(Tools.OpenFileTool.Create(() => monitor.Editors));
        var server = new McpServerCore(registry);
        // The CLI announces itself with this notification right after connecting; nothing to do.
        server.Dispatcher.Map("ide_connected", static (_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode?>(null));
        if (verbose)
        {
            server.Dispatcher.Log = Log;
        }

        var lockFile = new IdeLockFile(settings.LockDirectory, settings.Port);
        using var host = new IdeWebSocketHost(settings.Port, lockFile.AuthToken, server);
        if (verbose)
        {
            host.Log = Log;
        }

        // Bind first so a port conflict fails fast, before any lock is touched.
        try
        {
            host.Start();
        }
        catch (HttpListenerException ex)
        {
            Console.Error.WriteLine(
                $"bonsai-mcp serve: cannot listen on 127.0.0.1:{settings.Port} ({ex.Message}); "
                + "pass --port or set BONSAI_MCP_PORT to a free port");
            return 2;
        }

        // A lock whose pid is a live bonsai-mcp means a healthy daemon owns this port's identity.
        if (IdeLockFile.FindLiveOwner(lockFile.Path) is { } owner && owner != Environment.ProcessId)
        {
            Console.Error.WriteLine($"bonsai-mcp serve: already running (pid {owner}, lock {lockFile.Path})");
            return 1;
        }

        // Locks left by a Bonsai editor or bridge that was killed would show Claude Code a dead entry.
        foreach (var stale in IdeLockFile.DeleteStaleLocks(settings.LockDirectory))
        {
            Log($"deleted stale lock {stale}");
        }

        using var notifier = new IdeNotifier(monitor, host, server);
        using var stopped = new CancellationTokenSource();

        // Every exit path deletes the lock; Delete is idempotent so overlapping calls are fine.
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            lockFile.Delete();
            stopped.Cancel();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => lockFile.Delete();
        using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            lockFile.Delete();
            stopped.Cancel();
        });

        try
        {
            var written = WriteLock(lockFile, ideTools, monitor.Refresh());
            monitor.Opened += _ => written = RewriteLockIfChanged(lockFile, ideTools, written);
            monitor.Closed += _ => written = RewriteLockIfChanged(lockFile, ideTools, written);
            monitor.Changed += _ => written = RewriteLockIfChanged(lockFile, ideTools, written);
            monitor.Start();

            Console.Error.WriteLine($"bonsai-mcp serve: listening on ws://127.0.0.1:{host.Port}, lock {lockFile.Path}");
            Console.Error.WriteLine("bonsai-mcp serve: connect with /ide from a Claude Code session (Ctrl+C to stop)");
            try
            {
                await Task.Delay(Timeout.Infinite, stopped.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
        finally
        {
            lockFile.Delete();
        }

        return 0;
    }

    /// <summary>Relaunches this executable as a detached daemon with the same options minus --detach.</summary>
    static int Detach(string[] args)
    {
        var arguments = new List<string> { "serve" };
        arguments.AddRange(args.Where(a => a != "--detach"));
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? "bonsai-mcp",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var daemon = System.Diagnostics.Process.Start(startInfo);
        if (daemon == null)
        {
            Console.Error.WriteLine("bonsai-mcp serve: failed to start the detached daemon");
            return 2;
        }

        Console.Error.WriteLine($"bonsai-mcp serve: daemon started (pid {daemon.Id})");
        return 0;
    }

    static IReadOnlyList<string> WriteLock(IdeLockFile lockFile, IdeTools ideTools, IReadOnlyList<EditorInfo> editors)
    {
        var folders = ideTools.WorkspaceFolders(editors);
        lockFile.Write(folders);
        return folders;
    }

    static IReadOnlyList<string> RewriteLockIfChanged(IdeLockFile lockFile, IdeTools ideTools, IReadOnlyList<string> written)
    {
        var folders = ideTools.WorkspaceFolders();
        if (!folders.SequenceEqual(written, StringComparer.OrdinalIgnoreCase))
        {
            lockFile.Write(folders);
            return folders;
        }

        return written;
    }
}
