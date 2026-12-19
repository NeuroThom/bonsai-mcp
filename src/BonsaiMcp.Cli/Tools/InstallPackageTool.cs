using System.Text.Json;
using System.Text.Json.Nodes;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Live;

namespace BonsaiMcp.Cli.Tools;

/// <summary>
/// The <c>installPackage</c> tool: asks a running Bonsai editor to install a package into its
/// environment. The editor looks the package up, shows the user a dialog naming the package, version
/// and package source, and when the user agrees closes, installs the package the way its package
/// manager does and starts again with the same workflow open.
/// </summary>
sealed class InstallPackageTool
{
    /// <summary>The first sentence is what the user reads in the approval prompt, so it says what changes.</summary>
    public const string Description =
        "Install a NuGet package into the Bonsai environment of the open editor, the way Tools > Manage "
        + "Packages does: the package and its dependencies are installed and added to Bonsai.config. The "
        + "user confirms in a dialog in the editor that names the package, version and package source. If "
        + "they agree, the editor closes, installs the package and restarts with the workflow reopened, and "
        + "a session running in the editor's own panel carries on in the restarted editor's panel. "
        + "Use it only after the user has "
        + "agreed to add the package, for example when an operator they want is not in getOperatorCatalogue. "
        + "Omit version for the highest stable version.";

    const string Schema = """
        {"type":"object","required":["packageId"],"properties":{
          "packageId":{"type":"string","description":"The NuGet package id, for example Bonsai.Audio."},
          "version":{"type":"string","description":"The version to install. Omit for the highest stable version."},
          "path":{"type":"string","description":"Path of the .bonsai file the editor has open, to choose among several editors. Defaults to the editor the user was in last, or the only running editor."},
          "editorPid":{"type":"integer","description":"Process id of the Bonsai editor, when several are running."}
        },"additionalProperties":false}
        """;

    const string ManagePackages = "Tools > Manage Packages";

    readonly BridgeLocator bridges;

    public InstallPackageTool(BridgeLocator bridges)
    {
        this.bridges = bridges;
    }

    public ToolDefinition Create()
    {
        return new ToolDefinition
        {
            Name = LiveProtocol.InstallPackageTool,
            Description = Description,
            InputSchemaJson = Schema,
            Handler = InstallAsync,
        };
    }

    async Task<string> InstallAsync(JsonElement? args, CancellationToken cancellationToken)
    {
        var packageId = GetString(args, PackageInstallContract.Request.PackageId)?.Trim();
        if (string.IsNullOrEmpty(packageId))
        {
            throw new ToolException("packageId is required: the NuGet id of the package to install, for example Bonsai.Audio");
        }

        var version = GetString(args, PackageInstallContract.Request.Version)?.Trim();
        var path = GetString(args, "path");
        LiveWorkflowTools.CheckPath(path);
        if (bridges.Enumerate().Count == 0)
        {
            throw new ToolException(NoEditor(packageId));
        }

        var editor = bridges.Resolve(path, GetInt(args, "editorPid"));

        var parameters = new JsonObject { [PackageInstallContract.Request.PackageId] = packageId };
        if (!string.IsNullOrEmpty(version))
        {
            parameters[PackageInstallContract.Request.Version] = version;
        }

        BridgeToolResult result;
        try
        {
            var client = new BridgeClient(editor.Endpoint, PackageInstallContract.CallTimeout);
            result = await client.CallToolAsync(LiveProtocol.InstallPackageTool, parameters, cancellationToken);
        }
        catch (BridgeClientException ex) when (ex.Message.Contains("Unknown tool", StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException($"the Bonsai editor (pid {editor.Pid}) cannot install packages through the "
                + $"live bridge, because its Bonsai or its Claude Code plugin (Bonsai.ClaudeCode) is too old. "
                + $"Nothing was installed. Ask the user to install {packageId} with {ManagePackages} in the editor");
        }
        catch (BridgeClientException ex)
        {
            throw new ToolException($"could not reach the Bonsai editor (pid {editor.Pid}): {ex.Message}. "
                + "Nothing was installed. The editor may have closed, or its editor plugin may not be serving "
                + "the live bridge");
        }

        if (result.IsError)
        {
            throw new ToolException($"the Bonsai editor (pid {editor.Pid}) could not install {packageId}: "
                + $"{result.Text.TrimEnd().TrimEnd('.')}. Nothing was installed");
        }

        JsonElement answer;
        try
        {
            using var document = JsonDocument.Parse(result.Text);
            answer = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ToolException($"the Bonsai editor (pid {editor.Pid}) answered installPackage with "
                + "something other than a JSON object");
        }

        if (answer.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException($"the Bonsai editor (pid {editor.Pid}) answered installPackage with "
                + "something other than a JSON object");
        }

        return Describe(editor, answer, packageId, version);
    }

    /// <summary>Turns the editor's answer into what the model should know and do next.</summary>
    internal static string Describe(LiveEditor editor, JsonElement answer, string packageId, string? version)
    {
        var status = GetString(answer, PackageInstallContract.Result.Status);
        var id = GetString(answer, PackageInstallContract.Result.PackageId) ?? packageId;
        var chosen = GetString(answer, PackageInstallContract.Result.Version) ?? version;
        var sourceName = GetString(answer, PackageInstallContract.Result.SourceName);
        var source = GetString(answer, PackageInstallContract.Result.Source);
        var package = chosen == null ? id : $"{id} {chosen}";
        var from = sourceName == null ? string.Empty : $" from {sourceName}" + (source == null ? string.Empty : $" ({source})");
        switch (status)
        {
            case PackageInstallContract.Statuses.Restarting:
                return $"The user agreed. The Bonsai editor (pid {editor.Pid}) is restarting to install {package}{from} "
                    + "and its dependencies, the way the package manager does, and will open the workflow again. "
                    + "A session running in the editor's own panel ends when the editor closes and continues in the "
                    + "restarted editor's panel. If "
                    + "the user cancels the editor's prompt about unsaved changes, the editor stays open and nothing "
                    + "is installed. After the restart, getOperatorCatalogue lists the new operators. Do not call installPackage again for this package.";
            case PackageInstallContract.Statuses.Declined:
                return $"The user declined to install {package}{from} in the Bonsai editor. Nothing was installed "
                    + "and the editor is unchanged. Do not ask again unless the user brings it up.";
            case PackageInstallContract.Statuses.Busy:
                return $"The Bonsai editor (pid {editor.Pid}) is already asking the user to confirm a package install, "
                    + $"or is about to close for one, so it did not ask about {package}. Nothing was installed by this "
                    + "call. Wait for the user to answer the dialog that is open, and do not call installPackage again "
                    + "until they have.";
            case PackageInstallContract.Statuses.AlreadyInstalled:
                var installed = GetString(answer, PackageInstallContract.Result.InstalledVersion);
                return $"{id} is already installed in this Bonsai environment"
                    + (string.IsNullOrEmpty(installed) ? string.Empty : $", version {installed}")
                    + $". Nothing was changed. To change its version, ask the user to use {ManagePackages}.";
            case PackageInstallContract.Statuses.NotFound:
                throw new ToolException($"no package source of the Bonsai editor has {package}. Nothing was installed. "
                    + "Check the package id and version, for example on nuget.org, or ask the user which package "
                    + "they mean");
            case PackageInstallContract.Statuses.LicenseRequired:
                throw new ToolException($"{package}{from} requires the user to accept its licence, which only the "
                    + $"package manager can ask for. Nothing was installed. Ask the user to install it with {ManagePackages}");
            default:
                throw new ToolException($"the Bonsai editor (pid {editor.Pid}) answered installPackage with an "
                    + $"unknown status '{status}'");
        }
    }

    static string NoEditor(string packageId)
    {
        return $"no Bonsai editor offering the live bridge is running, so {packageId} cannot be installed from "
            + $"here. Nothing was installed. Ask the user to install it in the Bonsai editor with {ManagePackages}, "
            + "and to wait for the editor to restart before its operators are used";
    }

    static string? GetString(JsonElement? args, string name)
    {
        return args is { ValueKind: JsonValueKind.Object } a
            && a.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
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
