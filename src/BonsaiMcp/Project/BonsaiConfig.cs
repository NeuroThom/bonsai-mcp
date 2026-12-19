using System.Xml.Linq;

namespace BonsaiMcp.Project;

/// <summary>
/// The <c>.bonsai/Bonsai.config</c> of a project: installed packages, the assemblies the editor scans
/// for operators, and where every assembly lives. Read at the XML level so no Bonsai dependency is
/// needed; mirrors <c>Bonsai.Configuration.PackageConfiguration</c>.
/// </summary>
public sealed class BonsaiConfig
{
    public const string FileName = "Bonsai.config";
    public const string EnvironmentFolder = ".bonsai";
    public const string PackagesFolder = "Packages";

    BonsaiConfig(string path, XDocument document)
    {
        Path = System.IO.Path.GetFullPath(path);
        Root = System.IO.Path.GetDirectoryName(Path)!;
        var root = document.Root ?? throw new InvalidDataException("empty Bonsai.config");

        Packages = root.Element("Packages")?.Elements("Package")
            .Select(p => new PackageRef((string?)p.Attribute("id") ?? "", (string?)p.Attribute("version") ?? ""))
            .ToList() ?? [];
        AssemblyReferences = root.Element("AssemblyReferences")?.Elements("AssemblyReference")
            .Select(r => (string?)r.Attribute("assemblyName") ?? "")
            .Where(n => n.Length > 0)
            .ToList() ?? [];
        AssemblyLocations = root.Element("AssemblyLocations")?.Elements("AssemblyLocation")
            .Select(l => new AssemblyLocation(
                (string?)l.Attribute("assemblyName") ?? "",
                (string?)l.Attribute("processorArchitecture") ?? "MSIL",
                (string?)l.Attribute("location") ?? ""))
            .ToList() ?? [];
    }

    /// <summary>Absolute path of the config file.</summary>
    public string Path { get; }

    /// <summary>Directory containing the config file (the <c>.bonsai</c> folder); relative locations resolve against it.</summary>
    public string Root { get; }

    /// <summary>
    /// The project directory: parent of the <c>.bonsai</c> folder. A config outside a <c>.bonsai</c>
    /// folder belongs to a global install, which keeps it beside its own executable, so the project
    /// directory is then the folder of the config itself.
    /// </summary>
    public string ProjectRoot => ProjectRootOf(Path);

    public IReadOnlyList<PackageRef> Packages { get; }

    /// <summary>Assemblies the editor scans for workflow elements (library packages and Extensions DLLs).</summary>
    public IReadOnlyList<string> AssemblyReferences { get; }

    public IReadOnlyList<AssemblyLocation> AssemblyLocations { get; }

    /// <summary>The project directory of the config file at <paramref name="configPath"/>, as <see cref="ProjectRoot"/> gives it.</summary>
    public static string ProjectRootOf(string configPath)
    {
        var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(configPath))!;
        return System.IO.Path.GetFileName(root).Equals(EnvironmentFolder, StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.GetDirectoryName(root) ?? root
            : root;
    }

    public static BonsaiConfig Load(string path)
    {
        using var stream = File.OpenRead(path);
        return new BonsaiConfig(path, XDocument.Load(stream));
    }

    /// <summary>
    /// Finds the config governing a workflow or directory: the nearest ancestor containing
    /// <c>.bonsai/Bonsai.config</c>, or null.
    /// </summary>
    public static BonsaiConfig? Find(string workflowOrDirectory)
    {
        var directory = Directory.Exists(workflowOrDirectory)
            ? workflowOrDirectory
            : System.IO.Path.GetDirectoryName(workflowOrDirectory);
        while (directory != null)
        {
            var candidate = System.IO.Path.Combine(directory, EnvironmentFolder, FileName);
            if (File.Exists(candidate))
            {
                return Load(candidate);
            }

            directory = System.IO.Path.GetDirectoryName(directory);
        }

        return null;
    }

    /// <summary>
    /// Absolute path of an assembly, preferring the MSIL entry and falling back to the entry for this
    /// process's architecture, as the editor does (<c>ConfigurationHelper.GetAssemblyLocation</c>).
    /// </summary>
    public string? GetAssemblyPath(string assemblyName)
    {
        var architecture = Environment.Is64BitProcess ? "Amd64" : "X86";
        var location = AssemblyLocations.FirstOrDefault(l => l.AssemblyName == assemblyName && l.ProcessorArchitecture == "MSIL")
            ?? AssemblyLocations.FirstOrDefault(l => l.AssemblyName == assemblyName && l.ProcessorArchitecture == architecture);
        if (location == null)
        {
            return null;
        }

        if (location.Location.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(location.Location, UriKind.Absolute, out var uri))
        {
            return uri.LocalPath;
        }

        return System.IO.Path.IsPathRooted(location.Location)
            ? location.Location
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, location.Location));
    }

    /// <summary>The package an assembly was installed from, inferred from its <c>Packages/&lt;id&gt;.&lt;version&gt;/</c> path.</summary>
    public PackageRef? GetPackage(string assemblyName)
    {
        var location = AssemblyLocations.FirstOrDefault(l => l.AssemblyName == assemblyName)?.Location;
        if (location == null)
        {
            return null;
        }

        var parts = location.Split('/', '\\');
        if (parts.Length < 2 || !parts[0].Equals(PackagesFolder, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var folder = parts[1];
        return Packages.FirstOrDefault(p => folder.Equals(p.Id + "." + p.Version, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed record PackageRef(string Id, string Version);

public sealed record AssemblyLocation(string AssemblyName, string ProcessorArchitecture, string Location);
