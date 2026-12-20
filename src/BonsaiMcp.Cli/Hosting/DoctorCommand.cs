using System.Net;
using System.Net.Sockets;
using BonsaiMcp.Bridge.Ide;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Deployment;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Cli.Hosting;

/// <summary>
/// Reports the pieces of the environment the other commands depend on, so a user can see at a glance
/// why auto-detection or a tool is not working.
/// </summary>
static class DoctorCommand
{
    /// <summary>Long enough for a loopback handshake, short enough that a dead editor does not hold up the report.</summary>
    static readonly TimeSpan BridgeTimeout = TimeSpan.FromSeconds(5);

    public static async Task<int> RunAsync(string[] args)
    {
        var settings = Settings.Parse(args);

        Console.WriteLine($"lock directory   {settings.LockDirectory}  {(Directory.Exists(settings.LockDirectory) ? "exists" : "missing")}"
            + "  (Claude Code IDE bridge only)");
        ReportStaleLocks(settings.LockDirectory, Console.Out);
        Console.WriteLine($"ide port         {settings.Port}  {(IsPortFree(settings.Port) ? "free" : "in use")}"
            + "  (Claude Code IDE bridge only)");

        var globalBonsai = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bonsai", "Bonsai.exe");
        Console.WriteLine($"bonsai.exe       {globalBonsai}  {(File.Exists(globalBonsai) ? "found" : "missing")}");

        var editors = EditorDetector.Snapshot();
        Console.WriteLine($"editors          {editors.Count} running");
        foreach (var editor in editors)
        {
            Console.WriteLine($"  pid {editor.Pid}  {editor.FilePath ?? editor.FileName ?? "(untitled)"}{(editor.IsDirty ? "  dirty" : "")}{(editor.IsRunning ? "  running" : "")}{(editor.IsActive ? "  active" : "")}");
        }

        ReportDeployments(editors, Console.Out, PluginDeployment.FindBuildOutput(AppContext.BaseDirectory));
        await ReportBridgesAsync();
        return 0;
    }

    /// <summary>
    /// The deployed plugin in each project an editor has open, compared with the current build. One line
    /// per project, whether the plugin matches, is stale, or was never deployed, because a missing
    /// deployment is why the editor shows no Claude Code panel. One file per project is read, so the
    /// check costs nothing next to the editor snapshot it reuses.
    /// </summary>
    internal static void ReportDeployments(IReadOnlyList<EditorInfo> editors, TextWriter output, string? source)
    {
        var built = source != null && File.Exists(Path.Combine(source, PluginDeployment.PluginAssemblyName));
        output.WriteLine($"plugin build     {source ?? "(not a bonsai-mcp checkout)"}  "
            + $"{(built ? "built" : "not built")}");
        if (source == null || !built)
        {
            return;
        }

        var roots = editors
            .Select(editor => editor.ProjectRoot)
            .Where(root => root != null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var deployments = roots.Select(root => PluginDeployment.Check(root!, source)).ToList();
        var matching = deployments.Count(deployed => deployed?.State == DeployedState.Identical);
        output.WriteLine($"deployed plugins {matching} of {roots.Count} open project "
            + $"{(roots.Count == 1 ? "directory" : "directories")} match this build");
        foreach (var deployed in deployments)
        {
            if (deployed == null)
            {
                continue;
            }

            var state = deployed.State switch
            {
                DeployedState.Identical => "matches the current build",
                DeployedState.Missing => "NO plugin deployed, deploy with bonsai-mcp deploy-plugin",
                _ => $"STALE, deployed {Stamp(deployed.WriteTimeUtc)} against build {Stamp(deployed.SourceWriteTimeUtc)}"
                    + ", redeploy with bonsai-mcp deploy-plugin",
            };
            output.WriteLine($"  {deployed.ProjectRoot}  {state}");
        }
    }

    /// <summary>
    /// The Bonsai locks left behind by an editor or bridge that was killed. They are listed and never
    /// deleted, because the doctor only reads. The next editor or bridge to start deletes them.
    /// </summary>
    internal static void ReportStaleLocks(string lockDirectory, TextWriter output, Func<int, string?>? processName = null)
    {
        var stale = IdeLockFile.FindStaleLocks(lockDirectory, processName);
        output.WriteLine($"stale locks      {stale.Count}"
            + (stale.Count == 0 ? "" : "  (left by a Bonsai editor or bridge that was killed, deleted by the next one to start)"));
        foreach (var path in stale)
        {
            output.WriteLine($"  {path}");
        }
    }

    static string Stamp(DateTime? utc)
    {
        return utc is DateTime value ? value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") : "unknown";
    }

    /// <summary>
    /// The live bridges on this machine, each one called once. This is how a user finds out why the agent
    /// cannot see the workflow they have open: no endpoint file means no plugin, and an endpoint that
    /// does not answer means the editor is wedged or was killed without cleaning up.
    /// </summary>
    static async Task ReportBridgesAsync()
    {
        var directory = BridgeEndpointFile.DefaultDirectory();
        Console.WriteLine($"bridge directory {directory}  {(Directory.Exists(directory) ? "exists" : "missing")}");

        var endpoints = BridgeEndpointFile.Enumerate();
        Console.WriteLine($"live bridges     {endpoints.Count} running");
        if (endpoints.Count == 0)
        {
            Console.WriteLine("  no running editor is offering the live bridge; open a workflow in a "
                + "Bonsai editor running the Claude Code plugin (Bonsai.ClaudeCode), which provides it");
            return;
        }

        foreach (var endpoint in endpoints)
        {
            var client = new BridgeClient(endpoint, BridgeTimeout);
            string state;
            try
            {
                var tools = await client.ListToolsAsync();
                var names = tools.Select(tool => tool?["name"]?.GetValue<string>() ?? "?");
                state = "answers with " + string.Join(", ", names);
            }
            catch (BridgeClientException ex)
            {
                state = "not answering: " + ex.Message;
            }

            Console.WriteLine($"  pid {endpoint.Pid}  {client.Address}  protocol {endpoint.ProtocolVersion}"
                + $"  {(endpoint.FilePath.Length > 0 ? endpoint.FilePath : "(untitled)")}");
            Console.WriteLine($"    {state}");
        }
    }

    static bool IsPortFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
