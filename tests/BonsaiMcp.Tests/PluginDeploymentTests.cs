using BonsaiMcp.Cli.Hosting;
using BonsaiMcp.Deployment;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Tests;

/// <summary>
/// Deployment of the editor plugin into a scratch project. Every case runs against temporary
/// directories holding stand in assemblies, so nothing here touches a real Bonsai project.
/// </summary>
public sealed class PluginDeploymentTests : IDisposable
{
    readonly string temp = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
    readonly string source;
    readonly string project;

    public PluginDeploymentTests()
    {
        source = Path.Combine(temp, "build", "net472");
        project = Path.Combine(temp, "project");
        Directory.CreateDirectory(source);

        // The build output of the plugin: its own assemblies, the dependencies the editor does not
        // ship, the WebView2 assemblies it does, and the native loader under runtimes.
        Write(Path.Combine(source, "Bonsai.ClaudeCode.dll"), "plugin");
        Write(Path.Combine(source, "Bonsai.ClaudeCode.Terminal.dll"), "terminal");
        Write(Path.Combine(source, "BonsaiMcp.Bridge.dll"), "bridge");
        Write(Path.Combine(source, "System.Text.Json.dll"), "json");
        Write(Path.Combine(source, "Microsoft.Web.WebView2.Core.dll"), "webview2 core");
        Write(Path.Combine(source, "System.Buffers.dll"), "buffers");
        Write(Path.Combine(source, "Bonsai.ClaudeCode.pdb"), "symbols");
        Directory.CreateDirectory(Path.Combine(source, "runtimes", "win-x64", "native"));
        Write(Path.Combine(source, "runtimes", "win-x64", "native", "WebView2Loader.dll"), "native");

        // The project's Bonsai environment: what the editor already loads.
        var environment = Path.Combine(project, ".bonsai");
        Directory.CreateDirectory(environment);
        File.WriteAllText(Path.Combine(environment, "Bonsai.config"), "<PackageConfiguration />");
        Write(Path.Combine(environment, "Microsoft.Web.WebView2.Core.dll"), "webview2 core");
        Write(Path.Combine(environment, "System.Buffers.dll"), "buffers");
        Write(Path.Combine(environment, "Bonsai.Core.dll"), "core");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(temp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    static void Write(string path, string content) => File.WriteAllText(path, content);

    string Extension(string name) => Path.Combine(project, "Extensions", name);

    static IReadOnlyList<EditorInfo> NoEditors(string projectRoot) => [];

    int Deploy(StringWriter output, StringWriter error, Func<string, IReadOnlyList<EditorInfo>>? editors = null)
    {
        return DeployPluginCommand.Run(
            [project, "--source", source], output, error, editors ?? NoEditors);
    }

    [Fact]
    public void ClosureLeavesOutWhatTheEnvironmentAlreadyShips()
    {
        var plan = PluginDeployment.CreatePlan(project, source);
        Assert.Equal(
            ["Bonsai.ClaudeCode.dll", "Bonsai.ClaudeCode.Terminal.dll", "BonsaiMcp.Bridge.dll", "System.Text.Json.dll"],
            plan.Files.Select(file => file.Name).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["Microsoft.Web.WebView2.Core.dll", "System.Buffers.dll"], plan.Excluded);
    }

    [Fact]
    public void DeploymentCreatesTheExtensionsFolderAndCopiesTheClosure()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, Deploy(output, error));

        Assert.True(Directory.Exists(Path.Combine(project, "Extensions")));
        Assert.Equal("plugin", File.ReadAllText(Extension("Bonsai.ClaudeCode.dll")));
        Assert.False(File.Exists(Extension("Microsoft.Web.WebView2.Core.dll")));
        Assert.False(File.Exists(Extension("Bonsai.ClaudeCode.pdb")));
        Assert.False(Directory.Exists(Path.Combine(project, "Extensions", "runtimes")));
        Assert.Contains("4 assemblies: 4 copied, 0 already identical", output.ToString());
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public void IdenticalFilesAreSkippedOnASecondDeployment()
    {
        Assert.Equal(0, Deploy(new StringWriter(), new StringWriter()));
        var stamp = File.GetLastWriteTimeUtc(Extension("Bonsai.ClaudeCode.dll"));

        var output = new StringWriter();
        Assert.Equal(0, Deploy(output, new StringWriter()));

        Assert.Contains("skipped  Bonsai.ClaudeCode.dll", output.ToString());
        Assert.Contains("4 assemblies: 0 copied, 4 already identical, 0 stale copies replaced", output.ToString());
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Extension("Bonsai.ClaudeCode.dll")));
    }

    [Fact]
    public void StaleDeployedAssemblyIsReportedAndReplaced()
    {
        Directory.CreateDirectory(Path.Combine(project, "Extensions"));
        Write(Extension("Bonsai.ClaudeCode.dll"), "an older plugin");
        File.SetLastWriteTimeUtc(Extension("Bonsai.ClaudeCode.dll"), DateTime.UtcNow.AddDays(-2));

        var plan = PluginDeployment.CreatePlan(project, source);
        var stale = plan.Files.Single(file => file.Name == "Bonsai.ClaudeCode.dll");
        Assert.Equal(DeployedState.Stale, stale.State);
        Assert.True(stale.TargetIsOlder);
        Assert.Equal(1, plan.StaleCount);

        var output = new StringWriter();
        Assert.Equal(0, Deploy(output, new StringWriter()));
        Assert.Contains("stale, deployed copy older than this build", output.ToString());
        Assert.Contains("1 stale copy replaced", output.ToString());
        Assert.Contains("the project was running a stale plugin", output.ToString());
        Assert.Equal("plugin", File.ReadAllText(Extension("Bonsai.ClaudeCode.dll")));
    }

    [Fact]
    public void StalenessSurvivesAMatchingFileSize()
    {
        Directory.CreateDirectory(Path.Combine(project, "Extensions"));
        Write(Extension("BonsaiMcp.Bridge.dll"), "BRIDGE");
        var plan = PluginDeployment.CreatePlan(project, source);
        Assert.Equal(DeployedState.Stale, plan.Files.Single(file => file.Name == "BonsaiMcp.Bridge.dll").State);
    }

    [Fact]
    public void DeploymentIsRefusedWhileAnEditorHoldsTheProject()
    {
        var editor = new EditorInfo
        {
            Pid = 4242,
            Title = "ticker - Bonsai",
            FileName = "ticker.bonsai",
            FilePath = Path.Combine(project, "ticker.bonsai"),
            Directory = project,
            ProjectRoot = project,
        };

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(1, Deploy(output, error, _ => [editor]));

        Assert.Contains("locks the plugin assemblies", error.ToString());
        Assert.Contains("pid 4242", error.ToString());
        Assert.False(Directory.Exists(Path.Combine(project, "Extensions")));
    }

    [Fact]
    public void AnEditorElsewhereDoesNotBlockTheDeployment()
    {
        var elsewhere = new EditorInfo
        {
            Pid = 99,
            Title = "other - Bonsai",
            Directory = Path.Combine(temp, "other"),
            ProjectRoot = Path.Combine(temp, "other"),
        };
        Assert.False(PluginDeployment.Holds(elsewhere, project));
    }

    [Fact]
    public void UnbuiltPluginIsReportedWithTheBuildCommand()
    {
        var empty = Path.Combine(temp, "empty");
        Directory.CreateDirectory(empty);
        var ex = Assert.Throws<FileNotFoundException>(() => PluginDeployment.CreatePlan(project, empty));
        Assert.Contains("the plugin is not built", ex.Message);
        Assert.Contains("dotnet build", ex.Message);
        Assert.Contains("Bonsai.ClaudeCode.csproj", ex.Message);
    }

    [Fact]
    public void ADirectoryWithoutABonsaiEnvironmentIsRefused()
    {
        var plain = Path.Combine(temp, "plain");
        Directory.CreateDirectory(plain);
        var ex = Assert.Throws<FileNotFoundException>(() => PluginDeployment.CreatePlan(plain, source));
        Assert.Contains("not a Bonsai project directory", ex.Message);
    }

    [Fact]
    public void BuildOutputIsFoundFromTheRepositoryLayout()
    {
        var repository = Path.Combine(temp, "checkout");
        var output = Path.Combine(repository, "src", "Bonsai.ClaudeCode", "bin", "Debug", "net472");
        Directory.CreateDirectory(output);
        Directory.CreateDirectory(Path.Combine(repository, "src", "BonsaiMcp.Cli", "bin", "Debug", "net8.0"));
        Write(Path.Combine(repository, "src", "Bonsai.ClaudeCode", "Bonsai.ClaudeCode.csproj"), "<Project />");
        Write(Path.Combine(output, "Bonsai.ClaudeCode.dll"), "plugin");

        var start = Path.Combine(repository, "src", "BonsaiMcp.Cli", "bin", "Debug", "net8.0");
        Assert.Equal(output, PluginDeployment.FindBuildOutput(start));
        Assert.Null(PluginDeployment.FindBuildOutput(Path.Combine(temp, "project")));
    }

    [Fact]
    public void DoctorReportsOneLinePerOpenProjectIncludingProjectsWithNoPlugin()
    {
        var other = Path.Combine(temp, "other");
        Directory.CreateDirectory(Path.Combine(other, ".bonsai"));
        var editors = new[]
        {
            new EditorInfo { Pid = 1, Title = "ticker - Bonsai", ProjectRoot = project },
            new EditorInfo { Pid = 2, Title = "other - Bonsai", ProjectRoot = other },
        };

        var missing = new StringWriter();
        DoctorCommand.ReportDeployments(editors, missing, source);
        Assert.Contains("deployed plugins 0 of 2 open project directories match this build", missing.ToString());
        Assert.Contains($"  {project}  NO plugin deployed, deploy with bonsai-mcp deploy-plugin", missing.ToString());
        Assert.Contains($"  {other}  NO plugin deployed", missing.ToString());

        Deploy(new StringWriter(), new StringWriter());
        var deployed = new StringWriter();
        DoctorCommand.ReportDeployments(editors, deployed, source);
        Assert.Contains("deployed plugins 1 of 2 open project directories match this build", deployed.ToString());
        Assert.Contains($"  {project}  matches the current build", deployed.ToString());

        Write(Extension("Bonsai.ClaudeCode.dll"), "an older plugin");
        var stale = new StringWriter();
        DoctorCommand.ReportDeployments(editors, stale, source);
        Assert.Contains($"  {project}  STALE, deployed ", stale.ToString());
        Assert.Contains("redeploy with bonsai-mcp deploy-plugin", stale.ToString());
    }

    [Fact]
    public void DoctorSaysSoWhenThePluginIsNotBuilt()
    {
        var output = new StringWriter();
        DoctorCommand.ReportDeployments([], output, null);
        Assert.Contains("plugin build     (not a bonsai-mcp checkout)  not built", output.ToString());
    }

    [Fact]
    public void CheckComparesOnlyTheDeployedPluginAssembly()
    {
        Assert.Null(PluginDeployment.Check(project, Path.Combine(temp, "empty")));

        var missing = PluginDeployment.Check(project, source);
        Assert.Equal(DeployedState.Missing, missing!.State);

        Deploy(new StringWriter(), new StringWriter());
        Assert.Equal(DeployedState.Identical, PluginDeployment.Check(project, source)!.State);

        Write(Extension("Bonsai.ClaudeCode.dll"), "something else");
        Assert.Equal(DeployedState.Stale, PluginDeployment.Check(project, source)!.State);
    }
}
