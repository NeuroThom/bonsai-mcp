using BonsaiMcp.Cli.Hosting;

namespace BonsaiMcp.Cli;

static class Program
{
    const string Usage = """
        bonsai-mcp: MCP tool server for the Bonsai editor, with an optional IDE bridge for Claude Code

        usage: bonsai-mcp <command> [options]

        commands
          stdio            run the MCP tool server over stdio (the command to register with your MCP client)
          serve            optional, for Claude Code only: run the IDE bridge daemon (lock file + WebSocket)
                           so that Claude Code detects the Bonsai editor
          list             list running Bonsai editors and their open workflows (--json, --watch, --windows)
          outline <file>   print the outline of a .bonsai workflow
          scan <dir>       print the operator catalogue for a Bonsai project directory
          open <file>      open or focus a workflow in the Bonsai editor
          doctor           report the environment: Bonsai.exe, editors, editor plugin, live bridges,
                           and the lock directory and port of the Claude Code IDE bridge
          deploy-plugin <dir>
                           copy the editor plugin assemblies into a project's Extensions folder

        options
          --port <n>        Claude Code IDE bridge port (default 35701, env BONSAI_MCP_PORT)
          --workspace <dir> extra workspace folder for the IDE lock (serve, repeatable)
          --source <dir>    plugin build output to deploy (deploy-plugin, default from the checkout)
          --verbose         log protocol traffic to stderr (serve, stdio)
          --help            show this message
        """;

    static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        var command = args[0];
        var rest = args.Skip(1).ToArray();
        try
        {
            return command switch
            {
                "doctor" => await DoctorCommand.RunAsync(rest),
                "outline" => OutlineCommand.Run(rest),
                "scan" => ScanCommand.Run(rest),
                "list" => await ListCommand.RunAsync(rest),
                "stdio" => await StdioCommand.RunAsync(rest),
                "serve" => await ServeCommand.RunAsync(rest),
                "open" => OpenCommand.Run(rest),
                "deploy-plugin" => DeployPluginCommand.Run(rest),
                _ => Unknown(command),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"bonsai-mcp {command}: {ex.Message}");
            return 2;
        }
    }

    static int Unknown(string command)
    {
        Console.Error.WriteLine($"bonsai-mcp: unknown command '{command}'");
        Console.Error.WriteLine(Usage);
        return 1;
    }
}
