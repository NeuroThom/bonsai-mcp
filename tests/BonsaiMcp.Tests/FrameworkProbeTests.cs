using BonsaiMcp.Catalogue;

namespace BonsaiMcp.Tests;

/// <summary>
/// Choice of the .NET directories for a modern .NET project. Every case runs against a temporary
/// folder laid out like a .NET installation, with small text stand-in files for the assemblies.
/// </summary>
public sealed class FrameworkProbeTests : IDisposable
{
    readonly string temp = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
    readonly string programFiles;
    readonly string standalone;

    public FrameworkProbeTests()
    {
        programFiles = Path.Combine(temp, "Program Files");
        // The folder of a self-contained single-file build: the executable and nothing else.
        standalone = Path.Combine(temp, "tools");
        Directory.CreateDirectory(standalone);
        File.WriteAllText(Path.Combine(standalone, "bonsai-mcp.exe"), "exe");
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

    static string Runtime(string root, string version)
    {
        var directory = Path.Combine(root, "shared", "Microsoft.NETCore.App", version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "System.Private.CoreLib.dll"), "core");
        return directory;
    }

    static string Desktop(string root, string version)
    {
        var directory = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "System.Windows.Forms.dll"), "forms");
        return directory;
    }

    [Fact]
    public void RuntimeDirectoryWithTheCoreLibraryIsUsedAsItIs()
    {
        var installed = Path.Combine(temp, "dotnet");
        var runtime = Runtime(installed, "8.0.27");
        var desktop = Desktop(installed, "8.0.27");
        // A newer shared framework elsewhere must not replace the runtime the tool runs on.
        var other = Path.Combine(temp, "other");
        Runtime(other, "10.0.7");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", runtime + Path.DirectorySeparatorChar, other, programFiles);

        Assert.Equal([runtime + Path.DirectorySeparatorChar, desktop], directories);
    }

    [Fact]
    public void StandaloneBuildFallsBackToTheSharedFrameworkInDotnetRoot()
    {
        var installed = Path.Combine(temp, "dotnet");
        var runtime = Runtime(installed, "8.0.27");
        var desktop = Desktop(installed, "8.0.27");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([runtime, desktop], directories);
    }

    [Fact]
    public void StandaloneBuildFallsBackToTheSharedFrameworkWithoutWindowsDesktop()
    {
        var installed = Path.Combine(temp, "dotnet");
        var runtime = Runtime(installed, "8.0.27");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([runtime], directories);
    }

    [Fact]
    public void StandaloneBuildFallsBackToProgramFilesWhenDotnetRootIsNotSet()
    {
        var installed = Path.Combine(programFiles, "dotnet");
        var runtime = Runtime(installed, "8.0.27");
        var desktop = Desktop(installed, "8.0.27");

        Assert.Equal([runtime, desktop], FrameworkProbe.NetCoreDirectories("net8.0", standalone, null, programFiles));
        Assert.Equal([runtime, desktop], FrameworkProbe.NetCoreDirectories("net8.0", standalone, "", programFiles));
    }

    [Fact]
    public void HighestInstalledVersionIsChosen()
    {
        var installed = Path.Combine(temp, "dotnet");
        Runtime(installed, "8.0.27");
        Runtime(installed, "10.0.9");
        Runtime(installed, "10.0.10-preview.1.25080.5");
        Runtime(installed, "9.0.4");
        var highest = Runtime(installed, "10.0.10");
        // A version folder left behind without its files, as an interrupted uninstall can leave.
        Directory.CreateDirectory(Path.Combine(installed, "shared", "Microsoft.NETCore.App", "11.0.0"));
        Desktop(installed, "8.0.27");
        var desktop = Desktop(installed, "10.0.10");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([highest, desktop], directories);
    }

    [Fact]
    public void ReleaseIsPreferredToItsOwnPreview()
    {
        var installed = Path.Combine(temp, "dotnet");
        var release = Runtime(installed, "10.0.0");
        Runtime(installed, "10.0.0-rc.2.25502.107");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([release], directories);
    }

    [Fact]
    public void ReleaseIsPreferredToAPreviewOfAHigherVersion()
    {
        var installed = Path.Combine(temp, "dotnet");
        var release = Runtime(installed, "10.0.7");
        Runtime(installed, "11.0.0-preview.1.25080.5");
        var desktop = Desktop(installed, "10.0.7");
        Desktop(installed, "11.0.0-preview.1.25080.5");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([release, desktop], directories);
    }

    [Fact]
    public void HighestPreviewIsChosenWhenOnlyPreviewsAreInstalled()
    {
        var installed = Path.Combine(temp, "dotnet");
        Runtime(installed, "9.0.0-rc.2.24473.5");
        var highest = Runtime(installed, "11.0.0-preview.1.25080.5");
        Runtime(installed, "10.0.0-rc.2.25502.107");
        var desktop = Desktop(installed, "11.0.0-preview.1.25080.5");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([highest, desktop], directories);
    }

    [Theory]
    [InlineData("11.0.0-rc.1", "11.0.0-rc.2")]
    [InlineData("11.0.0-rc.9", "11.0.0-rc.10")]
    [InlineData("11.0.0-rc.1.25451.107", "11.0.0-rc.2.25502.107")]
    [InlineData("11.0.0-preview.7.25380.108", "11.0.0-rc.1.25451.107")]
    [InlineData("11.0.0-rc.1", "11.0.0-rc.1.25451.107")]
    public void LaterPreviewOfTheSameVersionIsChosen(string earlier, string later)
    {
        var installed = Path.Combine(temp, "dotnet");
        Runtime(installed, earlier);
        var expected = Runtime(installed, later);

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([expected], directories);
    }

    [Fact]
    public void FolderWhoseNameIsNotAVersionIsSkipped()
    {
        var installed = Path.Combine(temp, "dotnet");
        var release = Runtime(installed, "8.0.27");
        // Folders that hold the core library but are not named as a version.
        Runtime(installed, "latest");
        Runtime(installed, "v99.0.0");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([release], directories);
    }

    [Fact]
    public void FourPartVersionFolderIsComparedAsAVersion()
    {
        // 10.0.7.1 parses as a version and its fourth part makes it higher than 10.0.7.
        var installed = Path.Combine(temp, "dotnet");
        Runtime(installed, "10.0.7");
        var fourPart = Runtime(installed, "10.0.7.1");

        var directories = FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles);

        Assert.Equal([fourPart], directories);
    }

    [Fact]
    public void TwoPartVersionFolderIsComparedAsAVersion()
    {
        // 11.0 parses as a version, so it is taken over 10.0.7. Its missing third part sorts below zero,
        // so 11.0.0 would be taken over it.
        var installed = Path.Combine(temp, "dotnet");
        Runtime(installed, "10.0.7");
        var twoPart = Runtime(installed, "11.0");

        Assert.Equal([twoPart], FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles));

        var threePart = Runtime(installed, "11.0.0");

        Assert.Equal([threePart], FrameworkProbe.NetCoreDirectories("net8.0", standalone, installed, programFiles));
    }

    [Fact]
    public void NothingInstalledFailsWithAnActionableMessage()
    {
        var empty = Path.Combine(temp, "empty");
        Directory.CreateDirectory(empty);

        var error = Assert.Throws<FileNotFoundException>(
            () => FrameworkProbe.NetCoreDirectories("net8.0", standalone, empty, programFiles));

        Assert.Contains("net8.0 Bonsai environment", error.Message);
        Assert.Contains(Path.Combine(empty, "shared", "Microsoft.NETCore.App"), error.Message);
        Assert.Contains("Install the .NET Desktop Runtime", error.Message);
        Assert.Contains("DOTNET_ROOT", error.Message);
        Assert.Contains("dotnet tool install", error.Message);
    }
}
