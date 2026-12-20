using BonsaiMcp.Bridge.JsonRpc;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Tools;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Cli.Hosting;

/// <summary>
/// Runs the MCP tool server over stdio; this is the process an MCP client spawns, for example Claude
/// Code after `claude mcp add --scope user bonsai -- bonsai-mcp stdio`. Stdout carries only JSON-RPC;
/// everything human goes to stderr.
/// </summary>
static class StdioCommand
{
    const string Instructions = "Tools for Bonsai (bonsai-rx.org) visual reactive programming projects. "
        + "Call getBonsaiKnowledge before writing or editing a workflow or a script extension: it holds "
        + "verified Bonsai behaviour, and with no arguments it returns a short primer that applies to "
        + "every Bonsai task. "
        + "Call getOpenWorkflows to see what the user has open in the Bonsai editor, getWorkflow for a "
        + "compact outline of a .bonsai file, getOperatorCatalogue to find installed operators and "
        + "getOperator for one operator's properties and the XML to paste into a workflow. "
        + "When the Bonsai editor has a workflow open, getWorkflow reads that editor's live content, "
        + "unsaved edits included, and editWorkflow changes the open workflow in place as one undo step, "
        + "leaving it unsaved for the user to review.";

    public static async Task<int> RunAsync(string[] args)
    {
        var verbose = false;
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--verbose": verbose = true; break;
                default: throw new ArgumentException($"unknown option '{arg}'");
            }
        }

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        // The monitor keeps the active editor sticky while the user is in the terminal or IDE.
        using var monitor = new EditorMonitor();
        monitor.Start();
        var tools = new BonsaiTools(monitor.Refresh);
        var registry = new ToolRegistry();
        registry.AddRange(tools.CreateAll());

        var server = new McpServerCore(registry, Instructions);
        if (verbose)
        {
            server.Dispatcher.Log = line => Console.Error.WriteLine($"bonsai-mcp stdio: {line}");
        }

        using var channel = new StdioChannel(
            Console.OpenStandardInput(),
            Console.OpenStandardOutput());
        await server.RunAsync(channel, cancellation.Token);
        return 0;
    }
}
