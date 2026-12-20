using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BonsaiMcp.Bridge.Live;
using BonsaiMcp.Bridge.Mcp;
using BonsaiMcp.Cli.Live;
using BonsaiMcp.Cli.Tools;
using BonsaiMcp.Editors;

namespace BonsaiMcp.Tests;

/// <summary>
/// The model facing side of <c>installPackage</c>: the editor's answer turned into what the model
/// should do next, and the clear refusals when the package cannot be installed from here. Every test
/// stands its own bridge up in this process, so no editor is needed.
/// </summary>
public class InstallPackageToolTests : IDisposable
{
    readonly string directory = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
    readonly string processName;

    public InstallPackageToolTests()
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

    BonsaiTools Tools()
    {
        var editors = new[]
        {
            new EditorInfo { Pid = Environment.ProcessId, Title = "live.bonsai - Bonsai", FilePath = @"C:\lab\live.bonsai", IsActive = true },
        };
        return new BonsaiTools(() => editors, new BridgeLocator(() => editors, directory, processName));
    }

    static Task<string> CallAsync(BonsaiTools tools, object arguments)
    {
        var tool = tools.CreateAll().Single(t => t.Name == LiveProtocol.InstallPackageTool);
        var json = JsonDocument.Parse(JsonSerializer.Serialize(arguments)).RootElement;
        return tool.Handler(json, CancellationToken.None);
    }

    static string Answer(string status, string? installedVersion = null)
    {
        var result = new JsonObject
        {
            [PackageInstallContract.Result.Status] = status,
            [PackageInstallContract.Result.PackageId] = "Bonsai.Audio",
            [PackageInstallContract.Result.Version] = "2.9.0",
            [PackageInstallContract.Result.SourceName] = "nuget.org",
            [PackageInstallContract.Result.Source] = "https://api.nuget.org/v3/index.json",
        };
        if (installedVersion != null)
        {
            result[PackageInstallContract.Result.InstalledVersion] = installedVersion;
        }

        return result.ToJsonString();
    }

    [Fact]
    public async Task AnAgreedInstallSaysTheEditorIsRestarting()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => Answer(PackageInstallContract.Statuses.Restarting));
        var text = await CallAsync(Tools(), new { packageId = "bonsai.audio" });

        Assert.StartsWith("The user agreed.", text);
        Assert.Contains("is restarting to install Bonsai.Audio 2.9.0 from nuget.org (https://api.nuget.org/v3/index.json)", text);
        Assert.Contains("open the workflow again", text);
        Assert.Contains("unsaved changes", text);
        Assert.Equal("bonsai.audio", editor.LastArguments!.Value.GetProperty(PackageInstallContract.Request.PackageId).GetString());
        Assert.False(editor.LastArguments!.Value.TryGetProperty(PackageInstallContract.Request.Version, out _));
    }

    [Fact]
    public async Task TheVersionIsPassedOnOnlyWhenGiven()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => Answer(PackageInstallContract.Statuses.Declined));
        var text = await CallAsync(Tools(), new { packageId = "Bonsai.Audio", version = " 2.9.0 " });

        Assert.Equal("2.9.0", editor.LastArguments!.Value.GetProperty(PackageInstallContract.Request.Version).GetString());
        Assert.StartsWith("The user declined to install Bonsai.Audio 2.9.0", text);
        Assert.Contains("Nothing was installed", text);
    }

    [Fact]
    public async Task ABusyEditorIsAnOrdinaryAnswerToWaitOn()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => Answer(PackageInstallContract.Statuses.Busy));
        var text = await CallAsync(Tools(), new { packageId = "Bonsai.Audio" });

        Assert.Contains("is already asking the user to confirm a package install", text);
        Assert.Contains("did not ask about Bonsai.Audio 2.9.0", text);
        Assert.Contains("Nothing was installed by this call", text);
        Assert.Contains("do not call installPackage again until they have", text);
    }

    [Fact]
    public async Task AnInstalledPackageIsReportedWithItsVersion()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => Answer(PackageInstallContract.Statuses.AlreadyInstalled, "2.8.0"));
        var text = await CallAsync(Tools(), new { packageId = "Bonsai.Audio" });

        Assert.StartsWith("Bonsai.Audio is already installed in this Bonsai environment, version 2.8.0.", text);
        Assert.Contains("Tools > Manage Packages", text);
    }

    [Fact]
    public async Task AMissingPackageIsAToolError()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => new JsonObject
            {
                [PackageInstallContract.Result.Status] = PackageInstallContract.Statuses.NotFound,
                [PackageInstallContract.Result.PackageId] = "Bonsai.Audoi",
            }.ToJsonString());
        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(Tools(), new { packageId = "Bonsai.Audoi" }));

        Assert.StartsWith("no package source of the Bonsai editor has Bonsai.Audoi.", error.Message);
        Assert.Contains("Nothing was installed", error.Message);
    }

    [Fact]
    public async Task APackageNeedingALicenceIsSentToThePackageManager()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => Answer(PackageInstallContract.Statuses.LicenseRequired));
        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(Tools(), new { packageId = "Bonsai.Audio" }));

        Assert.Contains("requires the user to accept its licence", error.Message);
        Assert.Contains("Tools > Manage Packages", error.Message);
    }

    [Fact]
    public async Task AnEditorErrorSaysNothingWasInstalled()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai",
            installPackage: _ => throw new ToolException("'x.y' is not a valid package version."));
        var error = await Assert.ThrowsAsync<ToolException>(
            () => CallAsync(Tools(), new { packageId = "Bonsai.Audio", version = "x.y" }));

        Assert.Contains("could not install Bonsai.Audio: 'x.y' is not a valid package version.", error.Message);
        Assert.Contains("Nothing was installed", error.Message);
        Assert.DoesNotContain("..", error.Message);
    }

    [Fact]
    public async Task NoEditorRunningAsksTheUserToUseThePackageManager()
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(Tools(), new { packageId = "Bonsai.Audio" }));

        Assert.StartsWith("no Bonsai editor offering the live bridge is running", error.Message);
        Assert.Contains("Tools > Manage Packages", error.Message);
        Assert.Contains("wait for the editor to restart", error.Message);
    }

    [Fact]
    public async Task AnEditorWithoutTheToolIsTooOld()
    {
        using var editor = new FakeLiveEditor(directory, @"C:\lab\live.bonsai");
        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(Tools(), new { packageId = "Bonsai.Audio" }));

        Assert.Contains("cannot install packages through the live bridge", error.Message);
        Assert.Contains("too old", error.Message);
    }

    [Fact]
    public async Task APackageIdIsRequired()
    {
        var error = await Assert.ThrowsAsync<ToolException>(() => CallAsync(Tools(), new { version = "1.0.0" }));
        Assert.StartsWith("packageId is required", error.Message);
    }

    [Fact]
    public void TheToolSaysTheUserConfirmsAndTheEditorRestarts()
    {
        var tool = Tools().CreateAll().Single(t => t.Name == LiveProtocol.InstallPackageTool);

        Assert.StartsWith("Install a NuGet package into the Bonsai environment of the open editor", tool.Description);
        Assert.Contains("confirms in a dialog", tool.Description);
        Assert.Contains("restarts with the workflow reopened", tool.Description);
        using var schema = JsonDocument.Parse(tool.InputSchemaJson);
        Assert.Equal("packageId", schema.RootElement.GetProperty("required")[0].GetString());
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("version", out _));
    }
}
