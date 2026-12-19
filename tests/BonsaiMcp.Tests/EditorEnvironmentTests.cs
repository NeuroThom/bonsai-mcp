using System.Diagnostics;
using System.Text.Json;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Live;
using BonsaiMcp.Cli.Tools;
using BonsaiMcp.Editors;
using BonsaiMcp.Project;

namespace BonsaiMcp.Tests;

/// <summary>
/// The catalogue and operator lookups for a workflow outside any project, such as one that has never
/// been saved. They fall back to the environment the running editor was started from. The editors
/// are injected and the environments are folders in a temporary directory, so no editor is needed.
/// </summary>
public class EditorEnvironmentTests : IDisposable
{
    const string FallbackNote = "using the environment of the running Bonsai editor";

    readonly string root = Directory.CreateTempSubdirectory("bonsai-mcp-environment").FullName;
    readonly string endpoints;
    readonly string processName;

    public EditorEnvironmentTests()
    {
        endpoints = Path.Combine(root, "endpoints");
        Directory.CreateDirectory(endpoints);
        using var current = Process.GetCurrentProcess();
        processName = current.ProcessName;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>An environment folder with an empty package configuration; returns its Bonsai.exe path.</summary>
    string MakeEnvironment(string name, bool config = true)
    {
        var environment = Path.Combine(root, name, BonsaiConfig.EnvironmentFolder);
        Directory.CreateDirectory(environment);
        if (config)
        {
            File.WriteAllText(Path.Combine(environment, BonsaiConfig.FileName), "<PackageConfiguration />");
        }

        var exe = Path.Combine(environment, "Bonsai.exe");
        File.WriteAllText(exe, "");
        return exe;
    }

    /// <summary>A folder outside any project, where an editor on an unsaved workflow sits.</summary>
    string Documents()
    {
        var documents = Path.Combine(root, "Documents");
        Directory.CreateDirectory(documents);
        return documents;
    }

    static EditorInfo Untitled(int pid, string bonsaiExe, string directory, bool active = false)
    {
        return new EditorInfo
        {
            Pid = pid,
            Title = "Bonsai",
            Directory = directory,
            BonsaiExe = bonsaiExe,
            IsActive = active,
        };
    }

    /// <summary>
    /// Tools over the given editors. With <paramref name="bridgedPid"/> one of them offers the live
    /// bridge, through an endpoint file whose pid is this process, so the locator sees it as alive.
    /// </summary>
    BonsaiTools Tools(IReadOnlyList<EditorInfo> editors, int? bridgedPid = null)
    {
        if (bridgedPid != null)
        {
            new BridgeEndpointFile
            {
                Directory = endpoints,
                Pid = bridgedPid.Value,
                Port = 1,
                AuthToken = "token",
            }.Write();
        }

        return new BonsaiTools(() => editors, new BridgeLocator(() => editors, endpoints, processName));
    }

    static Task<string> CallAsync(BonsaiTools tools, string name, object arguments)
    {
        var tool = tools.CreateAll().Single(t => t.Name == name);
        var json = JsonDocument.Parse(JsonSerializer.Serialize(arguments)).RootElement;
        return tool.Handler(json, CancellationToken.None);
    }

    [Fact]
    public async Task ASavedWorkflowInsideAProjectUsesThatProject()
    {
        MakeEnvironment("project");
        var workflow = Path.Combine(root, "project", "main.bonsai");
        File.WriteAllText(workflow, "<WorkflowBuilder />");
        var editors = new[]
        {
            new EditorInfo
            {
                Pid = 7,
                Title = "main.bonsai - Bonsai",
                FileName = "main.bonsai",
                FilePath = workflow,
                Directory = Path.GetDirectoryName(workflow),
                BonsaiExe = MakeEnvironment("other"),
                IsActive = true,
            },
        };

        var text = await CallAsync(Tools(editors), "getOperatorCatalogue", new { });

        Assert.StartsWith("catalogue " + Path.Combine(root, "project") + " ", text);
        Assert.DoesNotContain(FallbackNote, text);
    }

    [Fact]
    public async Task AnUnsavedWorkflowUsesTheEnvironmentOfTheOnlyEditor()
    {
        var editors = new[] { Untitled(7, MakeEnvironment("demo"), Documents()) };

        var text = await CallAsync(Tools(editors), "getOperatorCatalogue", new { });

        var lines = text.Split(Environment.NewLine);
        Assert.Equal(
            $"{FallbackNote} (pid 7): {Path.Combine(root, "demo")}, because '{Documents()}' is not inside a Bonsai project",
            lines[0]);
        Assert.StartsWith("catalogue " + Path.Combine(root, "demo") + " ", lines[1]);
    }

    [Fact]
    public async Task AProjectDirOutsideAnyProjectAlsoFallsBack()
    {
        var editors = new[] { Untitled(7, MakeEnvironment("demo"), Documents()) };

        var text = await CallAsync(Tools(editors), "getOperatorCatalogue", new { projectDir = Documents() });

        Assert.StartsWith($"{FallbackNote} (pid 7): {Path.Combine(root, "demo")}", text);
    }

    [Fact]
    public async Task TheBridgedEditorIsChosenAmongSeveral()
    {
        var bridged = Environment.ProcessId;
        var editors = new[]
        {
            Untitled(bridged + 1, MakeEnvironment("first"), Documents()),
            Untitled(bridged, MakeEnvironment("bridged"), Documents()),
            Untitled(bridged + 2, MakeEnvironment("third"), Documents()),
        };

        var text = await CallAsync(Tools(editors, bridgedPid: bridged), "getOperatorCatalogue", new { });

        Assert.StartsWith($"{FallbackNote} (pid {bridged}): {Path.Combine(root, "bridged")},", text);
    }

    [Fact]
    public async Task TheActiveEditorIsChosenWhenNoneIsBridged()
    {
        var editors = new[]
        {
            Untitled(7, MakeEnvironment("first"), Documents()),
            Untitled(8, MakeEnvironment("active"), Documents(), active: true),
        };

        var text = await CallAsync(Tools(editors), "getOperatorCatalogue", new { });

        Assert.StartsWith($"{FallbackNote} (pid 8): {Path.Combine(root, "active")},", text);
    }

    [Fact]
    public async Task SeveralEditorsNoneSingledOutIsAnErrorListingThem()
    {
        var editors = new[]
        {
            Untitled(7, MakeEnvironment("first"), Documents()),
            Untitled(8, MakeEnvironment("second"), Documents()),
        };

        var error = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(Tools(editors), "getOperatorCatalogue", new { }));

        Assert.StartsWith($"no .bonsai/Bonsai.config found at or above '{Documents()}', and several Bonsai editors", error.Message);
        Assert.Contains($"pid 7 {Path.Combine(root, "first")}, pid 8 {Path.Combine(root, "second")}", error.Message);
        Assert.EndsWith("pass projectDir pointing into a Bonsai project", error.Message);
    }

    [Fact]
    public async Task SeveralEditorsFromOneEnvironmentAreNotAmbiguous()
    {
        var exe = MakeEnvironment("shared");
        var editors = new[] { Untitled(7, exe, Documents()), Untitled(8, exe, Documents()) };

        var text = await CallAsync(Tools(editors), "getOperatorCatalogue", new { });

        Assert.StartsWith($"{FallbackNote} (pid 7): {Path.Combine(root, "shared")},", text);
    }

    [Fact]
    public async Task AnEditorWithoutAConfigBesideItsExeIsAClearError()
    {
        var exe = MakeEnvironment("bare", config: false);
        var editors = new[] { Untitled(7, exe, Documents()) };

        var error = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(Tools(editors), "getOperator", new { name = "Timer" }));

        Assert.Contains($"the Bonsai editor (pid 7) runs {exe}, which has no Bonsai.config beside it", error.Message);
        Assert.EndsWith("pass projectDir pointing into a Bonsai project", error.Message);
    }

    [Fact]
    public async Task NoEditorRunningKeepsTheOriginalError()
    {
        var error = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(Tools([]), "getOperatorCatalogue", new { projectDir = Documents() }));

        Assert.Equal(
            $"no .bonsai/Bonsai.config found at or above '{Documents()}'; pass projectDir pointing into a Bonsai project",
            error.Message);
    }

    [Fact]
    public void AGlobalInstallConfigIsItsOwnProjectRoot()
    {
        var install = Path.Combine(root, "Bonsai");
        Directory.CreateDirectory(install);
        var config = Path.Combine(install, BonsaiConfig.FileName);
        File.WriteAllText(config, "<PackageConfiguration />");
        var editor = Untitled(7, Path.Combine(install, "Bonsai.exe"), Documents());

        var environment = EditorEnvironment.Choose([editor]);

        Assert.Equal(install, environment.Config.ProjectRoot);
        Assert.Equal(Path.Combine(root, "project"), BonsaiConfig.ProjectRootOf(Path.Combine(root, "project", ".bonsai", "Bonsai.config")));
    }

    [Fact]
    public void NoBonsaiExeHasNoConfig()
    {
        Assert.Null(EditorEnvironment.FindConfig(null));
        Assert.Null(EditorEnvironment.FindConfig(""));
    }

    /// <summary>
    /// A real scan through the fallback: an unsaved workflow in an editor that runs from the installed
    /// environment's own Bonsai.exe. The editor is described, not started. Plain boolean assertions
    /// keep the environment path out of the test output.
    /// </summary>
    [InstalledProjectFact]
    public async Task AnInstalledEnvironmentIsScannedThroughTheFallback()
    {
        var project = Path.GetFullPath(InstalledProjectFactAttribute.ProjectRoot!);
        var exe = Path.Combine(project, BonsaiConfig.EnvironmentFolder, "Bonsai.exe");
        var editors = new[] { Untitled(7, exe, Documents(), active: true) };

        var text = await CallAsync(Tools(editors), "getOperator", new { name = "Timer" });

        var namesTheEnvironment = text.StartsWith($"{FallbackNote} (pid 7): {project.TrimEnd('\\')},", StringComparison.Ordinal);
        var findsTheOperator = text.Contains("Bonsai.Reactive.Timer", StringComparison.Ordinal);
        Assert.True(namesTheEnvironment, "the result names the environment of the editor");
        Assert.True(findsTheOperator, "the operator is found in the environment");
    }
}
