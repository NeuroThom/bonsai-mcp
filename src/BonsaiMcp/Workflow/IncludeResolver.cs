using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using BonsaiMcp.Project;

namespace BonsaiMcp.Workflow;

/// <summary>
/// Resolves the <c>Path</c> of an <c>IncludeWorkflow</c> node to the file Bonsai itself would open.
/// Bonsai opens the literal path with a bare <c>File.OpenRead</c> and has no search path at all, so
/// the only base is the process working directory, which the launcher and the editor set to the
/// directory of the top level workflow being loaded. That base holds at every nesting depth: an
/// include inside an included file still resolves against the top level workflow's directory, never
/// against its own. Opening an included file on its own in the editor changes that base, which is
/// why a standalone load reports includes the full project resolves perfectly well.
/// </summary>
public sealed class IncludeResolver
{
    /// <summary>The extension Bonsai appends to an include path that carries none.</summary>
    const string BonsaiExtension = ".bonsai";

    /// <summary>Separates the assembly name from the resource name in an embedded include path.</summary>
    const char AssemblySeparator = ':';

    /// <summary>The environment found for each directory, so one outline reads each config once.</summary>
    readonly Dictionary<string, BonsaiConfig?> configs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Applies the normalisation Bonsai performs when the <c>Path</c> property is assigned: a path
    /// with no extension gains <c>.bonsai</c>, and any other path is left alone.
    /// </summary>
    /// <remarks>
    /// The released editor runs on .NET Framework, whose path functions stop looking for an extension
    /// at a colon as well as at a folder separator. So <c>Bonsai.Harp:Device</c> has no extension
    /// there and becomes <c>Bonsai.Harp:Device.bonsai</c>. Modern .NET reads past the colon and finds
    /// the extension <c>.Harp:Device</c>, so the scan is written out here. An editor built for
    /// net8.0-windows from source therefore differs for extensionless embedded paths: it leaves them
    /// unchanged, and the include names no resource.
    /// </remarks>
    public static string Normalise(string includePath)
    {
        for (var i = includePath.Length - 1; i >= 0; i--)
        {
            var c = includePath[i];
            if (c == '.')
            {
                // A trailing period is an empty extension, which the new extension replaces.
                return i == includePath.Length - 1 ? includePath[..i] + BonsaiExtension : includePath;
            }

            if (c is '\\' or '/' or AssemblySeparator)
            {
                break;
            }
        }

        return includePath.Length == 0 ? includePath : includePath + BonsaiExtension;
    }

    /// <summary>
    /// True for the <c>Assembly:Resource.bonsai</c> form, which names a workflow embedded in a
    /// package rather than a file. Bonsai calls any path that contains a colon and is not rooted an
    /// embedded resource, whatever else the path holds, so a path with folders in it counts too.
    /// </summary>
    public static bool IsEmbedded(string includePath)
    {
        return includePath.IndexOf(':') >= 0 && !Path.IsPathRooted(includePath);
    }

    /// <summary>Returns the file Bonsai would open for this include, or null when there is none.</summary>
    /// <param name="includePath">The <c>Path</c> attribute value.</param>
    /// <param name="rootWorkflowPath">The workflow the editor opened (not the file containing the include).</param>
    public string? Resolve(string includePath, string? rootWorkflowPath)
    {
        var path = Normalise(includePath);
        if (IsEmbedded(path))
        {
            return null;
        }

        // An empty directory name means the root workflow was named without a directory, and
        // combining with it leaves the path relative to the working directory, which is right.
        var baseDirectory = (rootWorkflowPath != null ? Path.GetDirectoryName(rootWorkflowPath) : null)
            ?? Environment.CurrentDirectory;
        try
        {
            var candidate = Path.GetFullPath(Path.Combine(baseDirectory, path));
            return File.Exists(candidate) ? candidate : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Bonsai could not open this path either, so the include does not resolve.
            return null;
        }
    }

    /// <summary>
    /// Reads the workflow an embedded include names, as Bonsai would. Bonsai splits the path at its
    /// first colon, loads the assembly the first part names, and asks it for the manifest resource
    /// whose name joins both parts with a period. So <c>Bonsai.Harp:Device.bonsai</c> is the resource
    /// <c>Bonsai.Harp.Device.bonsai</c> of the assembly <c>Bonsai.Harp</c>. The assembly is looked up
    /// in the Bonsai environment of the top level workflow and read as a file, never loaded.
    /// </summary>
    /// <param name="includePath">The <c>Path</c> attribute value.</param>
    /// <param name="rootWorkflowPath">The workflow the editor opened, whose environment holds the assembly.</param>
    public EmbeddedInclude ResolveEmbedded(string includePath, string? rootWorkflowPath)
    {
        var path = Normalise(includePath);
        var parts = path.Split(AssemblySeparator, 2);
        var assemblyName = parts[0];
        var resourceName = string.Join('.', parts);
        if (assemblyName.Length == 0)
        {
            return EmbeddedInclude.Failed(assemblyName, resourceName, "the path names no assembly");
        }

        BonsaiConfig? config;
        try
        {
            config = FindConfig(rootWorkflowPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            return EmbeddedInclude.Failed(assemblyName, resourceName, "Bonsai.config could not be read: " + ex.Message);
        }

        if (config == null)
        {
            return EmbeddedInclude.Failed(assemblyName, resourceName, "no Bonsai environment to find the assembly in");
        }

        string? assemblyPath;
        try
        {
            assemblyPath = LocateAssembly(config, assemblyName);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException or InvalidOperationException)
        {
            // A location in Bonsai.config, or the assembly name itself, that is not a usable path.
            return EmbeddedInclude.Failed(assemblyName, resourceName, $"assembly {assemblyName} could not be located: {ex.Message}");
        }

        if (assemblyPath == null)
        {
            return EmbeddedInclude.Failed(assemblyName, resourceName, $"assembly {assemblyName} is not in the Bonsai environment");
        }

        string? xml;
        try
        {
            xml = ReadManifestResource(assemblyPath, resourceName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
            return EmbeddedInclude.Failed(assemblyName, resourceName, $"{Path.GetFileName(assemblyPath)} could not be read: {ex.Message}");
        }

        return xml == null
            ? EmbeddedInclude.Failed(assemblyName, resourceName, $"no resource {resourceName} in {Path.GetFileName(assemblyPath)}")
            : new EmbeddedInclude(assemblyName, resourceName, assemblyPath, xml, null);
    }

    BonsaiConfig? FindConfig(string? rootWorkflowPath)
    {
        // With no top level workflow the working directory stands in, as it does for file includes.
        var start = rootWorkflowPath ?? Environment.CurrentDirectory;
        var directory = Directory.Exists(start) ? start : Path.GetDirectoryName(start) ?? start;
        if (!configs.TryGetValue(directory, out var config))
        {
            config = BonsaiConfig.Find(directory);
            configs[directory] = config;
        }

        return config;
    }

    /// <summary>
    /// Finds an assembly in the order the editor's <c>Assembly.Load</c> does. The runtime first probes
    /// the editor's own folder, which is the application base of the editor process. Only when that
    /// fails does Bonsai's resolve handler look up the location <c>Bonsai.config</c> records.
    /// </summary>
    static string? LocateAssembly(BonsaiConfig config, string assemblyName)
    {
        // The probe order of .NET Framework within the application base.
        var probes = new[]
        {
            Path.Combine(config.Root, assemblyName + ".dll"),
            Path.Combine(config.Root, assemblyName, assemblyName + ".dll"),
            Path.Combine(config.Root, assemblyName + ".exe"),
            Path.Combine(config.Root, assemblyName, assemblyName + ".exe"),
        };
        foreach (var candidate in probes)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var recorded = config.GetAssemblyPath(assemblyName);
        return recorded != null && File.Exists(recorded) ? recorded : null;
    }

    /// <summary>
    /// Returns the text of a manifest resource stored in an assembly file, or null when the assembly
    /// holds no such resource. Only the metadata is read, so an assembly built for .NET Framework
    /// reads as well as any other. Resource names match case sensitively, as they do in Bonsai.
    /// </summary>
    static string? ReadManifestResource(string assemblyPath, string resourceName)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
        {
            return null;
        }

        var metadata = pe.GetMetadataReader();
        foreach (var handle in metadata.ManifestResources)
        {
            var resource = metadata.GetManifestResource(handle);
            // A resource with an implementation lives in another file or assembly, not in this one.
            if (!resource.Implementation.IsNil || !metadata.StringComparer.Equals(resource.Name, resourceName))
            {
                continue;
            }

            var directory = pe.PEHeaders.CorHeader?.ResourcesDirectory
                ?? throw new BadImageFormatException("the assembly has no CLR header");
            var reader = pe.GetSectionData(directory.RelativeVirtualAddress).GetReader();
            // Each resource is a four byte length followed by its bytes, at an offset into the
            // resources directory. Both come from the file, so both are checked before use.
            var size = Math.Min(reader.Length, directory.Size);
            if (resource.Offset < 0 || resource.Offset > size - sizeof(int))
            {
                throw new BadImageFormatException($"resource {resourceName} lies outside the resources directory");
            }

            reader.Offset = (int)resource.Offset;
            var length = reader.ReadInt32();
            if (length < 0 || length > size - reader.Offset)
            {
                throw new BadImageFormatException($"resource {resourceName} runs past the resources directory");
            }

            var bytes = reader.ReadBytes(length);
            using var text = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
            return text.ReadToEnd();
        }

        return null;
    }
}

/// <summary>
/// The outcome of resolving an embedded include: the assembly file and the workflow XML it holds, or
/// the reason the workflow could not be read.
/// </summary>
/// <param name="AssemblyName">The assembly the include path names.</param>
/// <param name="ResourceName">The manifest resource name Bonsai asks that assembly for.</param>
/// <param name="AssemblyPath">The assembly file, or null when it was not found.</param>
/// <param name="Xml">The workflow XML, or null when it could not be read.</param>
/// <param name="Problem">Why the workflow could not be read, or null when it was.</param>
public sealed record EmbeddedInclude(string AssemblyName, string ResourceName, string? AssemblyPath, string? Xml, string? Problem)
{
    internal static EmbeddedInclude Failed(string assemblyName, string resourceName, string problem)
    {
        return new EmbeddedInclude(assemblyName, resourceName, null, null, problem);
    }
}
