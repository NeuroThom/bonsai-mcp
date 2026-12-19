using System.Globalization;
using System.Runtime.InteropServices;
using BonsaiMcp.Project;

namespace BonsaiMcp.Catalogue;

/// <summary>
/// Picks the set of core assemblies a <c>MetadataLoadContext</c> needs to read a project's packages.
/// The editor uses its own runtime directory for this, which works because the editor runs on the
/// same framework as the packages. This tool runs on .NET 8 while lab packages are net472 builds that
/// reference <c>mscorlib</c>, so the core set is chosen from the target framework folder of the
/// project's <c>Bonsai.Core</c> package instead.
/// </summary>
public sealed class FrameworkProbe
{
    const string CoreLibrary = "System.Private.CoreLib";

    FrameworkProbe(string moniker, string coreAssemblyName, IReadOnlyList<string> directories)
    {
        Moniker = moniker;
        CoreAssemblyName = coreAssemblyName;
        Directories = directories;
    }

    /// <summary>The <c>lib/&lt;tfm&gt;</c> folder name the choice was made from.</summary>
    public string Moniker { get; }

    /// <summary>The assembly that defines <c>System.Object</c> for this framework.</summary>
    public string CoreAssemblyName { get; }

    /// <summary>Directories whose <c>*.dll</c> files seed the resolver.</summary>
    public IReadOnlyList<string> Directories { get; }

    public IEnumerable<string> AssemblyPaths =>
        Directories.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.dll"));

    public static FrameworkProbe ForConfig(BonsaiConfig config)
    {
        var corePath = config.GetAssemblyPath("Bonsai.Core") ?? config.GetAssemblyPath("Bonsai");
        var moniker = corePath != null ? MonikerFromPath(corePath) : null;
        return moniker != null && moniker.StartsWith("net4", StringComparison.OrdinalIgnoreCase)
            ? NetFramework(moniker)
            : NetCore(moniker ?? "net8.0");
    }

    static string? MonikerFromPath(string assemblyPath)
    {
        // .../lib/net472/Bonsai.Core.dll -> net472
        var parts = assemblyPath.Split('\\', '/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].Equals("lib", StringComparison.OrdinalIgnoreCase))
            {
                return parts[i + 1];
            }
        }

        return null;
    }

    static FrameworkProbe NetFramework(string moniker)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var runtime = Path.Combine(windows, "Microsoft.NET", "Framework64", "v4.0.30319");
        var directories = new List<string> { runtime, Path.Combine(runtime, "WPF") };

        // Reference assemblies, when a targeting pack is installed, carry the facades too.
        var referenceRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Reference Assemblies", "Microsoft", "Framework", ".NETFramework");
        if (Directory.Exists(referenceRoot))
        {
            var best = Directory.EnumerateDirectories(referenceRoot, "v4.*").OrderDescending().FirstOrDefault();
            if (best != null)
            {
                directories.Add(best);
                directories.Add(Path.Combine(best, "Facades"));
            }
        }

        return new FrameworkProbe(moniker, "mscorlib", directories);
    }

    static FrameworkProbe NetCore(string moniker)
    {
        var directories = NetCoreDirectories(
            moniker,
            RuntimeEnvironment.GetRuntimeDirectory(),
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        return new FrameworkProbe(moniker, CoreLibrary, directories);
    }

    /// <summary>
    /// Chooses the .NET directories for a modern .NET project. The runtime this tool runs on is used
    /// when its directory holds the core library, which is always the case for the .NET tool. A
    /// self-contained single-file build keeps the framework inside the executable, so its runtime
    /// directory has no core library and an installed shared framework is used instead.
    /// </summary>
    internal static IReadOnlyList<string> NetCoreDirectories(string moniker, string runtime, string? dotnetRoot, string programFiles)
    {
        if (File.Exists(Path.Combine(runtime, CoreLibrary + ".dll")))
        {
            return WithWindowsDesktop(runtime);
        }

        var root = string.IsNullOrEmpty(dotnetRoot) ? Path.Combine(programFiles, "dotnet") : dotnetRoot;
        var sharedFramework = Path.Combine(root, "shared", "Microsoft.NETCore.App");
        var installed = HighestSharedFramework(sharedFramework);
        if (installed == null)
        {
            throw new FileNotFoundException(
                $"scanning a {moniker} Bonsai environment needs an installed .NET runtime, and none was found: "
                + $"there is no {CoreLibrary}.dll in '{runtime}' and no shared framework in '{sharedFramework}'. "
                + "Install the .NET Desktop Runtime from https://dotnet.microsoft.com/download, set DOTNET_ROOT "
                + "if .NET is installed in another folder, or install bonsai-mcp as a .NET tool with dotnet tool install.");
        }

        return WithWindowsDesktop(installed);
    }

    static IReadOnlyList<string> WithWindowsDesktop(string runtime)
    {
        var directories = new List<string> { runtime };
        // shared/Microsoft.NETCore.App/<ver> -> shared/Microsoft.WindowsDesktop.App/<ver>
        var shared = Path.GetDirectoryName(Path.GetDirectoryName(runtime.TrimEnd('\\', '/')));
        var version = Path.GetFileName(runtime.TrimEnd('\\', '/'));
        if (shared != null)
        {
            var desktop = Path.Combine(shared, "Microsoft.WindowsDesktop.App", version);
            if (Directory.Exists(desktop))
            {
                directories.Add(desktop);
            }
        }

        return directories;
    }

    // The highest installed release is taken, whatever the project's moniker. A metadata read only needs
    // the referenced types to exist. The .NET tool rolls forward to the latest major version but not to
    // a preview, so with a release installed both builds read a project against the same framework.
    // Previews are taken only when no release is installed. Then the highest version wins, and previews
    // of the same version are ordered by their labels, so rc.10 is taken over rc.9. Folders whose names
    // are not versions are skipped, and so are version folders without the core library.
    static string? HighestSharedFramework(string sharedFramework)
    {
        if (!Directory.Exists(sharedFramework))
        {
            return null;
        }

        return Directory.EnumerateDirectories(sharedFramework)
            .Where(d => File.Exists(Path.Combine(d, CoreLibrary + ".dll")))
            .Select(d => (Directory: d, Name: Path.GetFileName(d)))
            .Select(d => (d.Directory, Number: NumericVersion(d.Name), Label: PrereleaseLabel(d.Name)))
            .Where(d => d.Number != null)
            .OrderBy(d => d.Label != null)
            .ThenByDescending(d => d.Number)
            .ThenByDescending(d => d.Label, Comparer<string?>.Create(ComparePrereleaseLabels))
            .Select(d => d.Directory)
            .FirstOrDefault();
    }

    // 10.0.0-preview.1.25080.5 -> 10.0.0
    static Version? NumericVersion(string name) =>
        Version.TryParse(name.Split('-')[0], out var version) ? version : null;

    // 10.0.0-preview.1.25080.5 -> preview.1.25080.5, and a release such as 10.0.0 has no label.
    static string? PrereleaseLabel(string name)
    {
        var dash = name.IndexOf('-');
        return dash < 0 ? null : name[(dash + 1)..];
    }

    // Labels are compared identifier by identifier. Two numbers compare numerically and anything else
    // compares as an ordinal string. When one label starts with all of the other, the longer one is later.
    // A release has no label and sorts after every preview.
    static int ComparePrereleaseLabels(string? x, string? y)
    {
        if (x == null || y == null)
        {
            return (x == null).CompareTo(y == null);
        }

        var left = x.Split('.');
        var right = y.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var order =
                ulong.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out var a)
                && ulong.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out var b)
                    ? a.CompareTo(b)
                    : string.CompareOrdinal(left[i], right[i]);
            if (order != 0)
            {
                return order;
            }
        }

        return left.Length.CompareTo(right.Length);
    }
}
