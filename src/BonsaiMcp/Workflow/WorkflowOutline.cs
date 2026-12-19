using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace BonsaiMcp.Workflow;

public sealed record OutlineOptions
{
    /// <summary>
    /// Follow <c>IncludeWorkflow</c> nodes to files on disk, and to workflows embedded in package
    /// assemblies, and outline them inline.
    /// </summary>
    public bool ResolveIncludes { get; init; } = true;

    /// <summary>How many levels of nested workflows (groups and includes) to expand below the root.</summary>
    public int MaxDepth { get; init; } = 3;

    /// <summary>Print node property values in braces after the operator name.</summary>
    public bool IncludeProperties { get; init; } = true;

    /// <summary>
    /// Values longer than this are clipped. Generous by default: in the lab corpus only one value in
    /// forty exceeds 40 characters, and those are mostly expressions, scripts and file paths that are
    /// worth more whole than clipped.
    /// </summary>
    public int MaxValueLength { get; init; } = 200;

    public int MaxAnnotationLength { get; init; } = 80;

    /// <summary>Wrap the <c>edges</c> line at roughly this width.</summary>
    public int EdgeLineWidth { get; init; } = 100;
}

/// <summary>
/// Writes a compact text outline of a workflow: one line per node with its operator, name and key
/// properties, nested workflows indented, and the edge list as <c>from&gt;to</c> pairs. Meant to be
/// read by a language model in place of the raw XML, at a fraction of the tokens.
/// </summary>
/// <remarks>
/// Every node line opens with the node address the Bonsai editor uses, zero-based node indices with
/// nested workflows separated by periods, and the edges of a graph name the same addresses, so an
/// address read here can be handed straight back to the editor. An included file is numbered from its
/// own root, because the editor holds that subtree read only and takes no addresses into it.
/// </remarks>
public sealed class WorkflowOutline
{
    const int Indent = 4;

    /// <summary>
    /// The one line that teaches the address printed before each node and on both ends of each edge.
    /// The wording matches the header the editor selection carries, so the model meets one vocabulary
    /// for node addresses.
    /// </summary>
    const string PathsHeader = "paths node addresses are zero-based node indices, nested workflows separated by periods, and edges name the same addresses";

    /// <summary>Printed above the nodes of an expanded include, which the editor refuses to edit.</summary>
    const string ReadOnlyInclude = "(included workflow, read only: the numbers are positions in that file, not editable addresses)";

    /// <summary>
    /// Printed above the nodes of an expanded embedded include. The workflow lives inside a package
    /// assembly, so an edit to it could never be saved.
    /// </summary>
    const string ReadOnlyEmbedded = "(embedded workflow, read only: it lives in a package assembly, and the numbers are positions in that resource, not editable addresses)";

    readonly OutlineOptions options;
    readonly IncludeResolver resolver;
    readonly StringBuilder output = new();

    /// <summary>Assemblies whose path the outline has printed, so each path appears once.</summary>
    readonly HashSet<string> shownAssemblies = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// An include the outline can expand. <paramref name="Key"/> identifies the workflow for the cycle
    /// guard, and <paramref name="Load"/> reads it when the depth limit allows.
    /// </summary>
    sealed record IncludeTarget(string Key, Func<WorkflowDocument> Load, string Header);

    public WorkflowOutline(OutlineOptions? options = null, IncludeResolver? resolver = null)
    {
        this.options = options ?? new OutlineOptions();
        this.resolver = resolver ?? new IncludeResolver();
    }

    public static string Write(WorkflowDocument document, OutlineOptions? options = null, IncludeResolver? resolver = null)
    {
        var outline = new WorkflowOutline(options, resolver);
        outline.WriteDocument(document);
        return outline.output.ToString();
    }

    void WriteDocument(WorkflowDocument document)
    {
        var all = document.Root.Descendants().ToList();
        var includes = all.Count(n => n.Kind == "IncludeWorkflow");
        var groups = all.Count(n => n.Nested != null);
        output.Append("workflow ").Append(document.Path ?? "(text)")
            .Append("  (Bonsai ").Append(document.Version ?? "?")
            .Append("; ").Append(all.Count).Append(all.Count == 1 ? " node, " : " nodes, ")
            .Append(includes).Append(includes == 1 ? " include, " : " includes, ")
            .Append(groups).Append(groups == 1 ? " group)" : " groups)")
            .AppendLine();
        if (!string.IsNullOrWhiteSpace(document.Description))
        {
            output.Append("description ").AppendLine(Collapse(document.Description, 200));
        }

        if (document.Namespaces.Count > 0)
        {
            output.Append("xmlns");
            foreach (var (prefix, value) in document.Namespaces)
            {
                output.Append(' ').Append(prefix).Append('=').Append(FormatNamespace(value));
            }

            output.AppendLine();
        }

        var chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (document.Path != null)
        {
            chain.Add(document.Path);
        }

        output.AppendLine(PathsHeader);
        output.AppendLine("nodes");
        WriteGraph(document.Root, document.Path, depth: 0, indent: Indent / 2, chain, pathPrefix: "");
    }

    static string FormatNamespace(string declaration)
    {
        // clr-namespace:Bonsai.Dsp;assembly=Bonsai.Dsp  ->  Bonsai.Dsp
        // clr-namespace:;assembly=Extensions            ->  ;assembly=Extensions
        const string prefix = "clr-namespace:";
        if (!declaration.StartsWith(prefix, StringComparison.Ordinal))
        {
            return declaration;
        }

        var body = declaration[prefix.Length..];
        var parts = body.Split(";assembly=", 2);
        return parts.Length == 2 && parts[0] == parts[1] ? parts[0] : body;
    }

    // rootPath is the workflow the editor opened: the editor resolves every include, at any nesting
    // depth and inside included files, against that workflow's directory.
    // pathPrefix is the address of the workflow being written, empty at the root and empty again at the
    // root of an included file, which is numbered from itself because the editor takes no addresses
    // into a read only subtree.
    void WriteGraph(WorkflowGraph graph, string? rootPath, int depth, int indent, HashSet<string> chain, string pathPrefix)
    {
        foreach (var node in graph.Nodes)
        {
            var path = NodePath(pathPrefix, node.Index);
            output.Append(' ', indent).Append(path).Append(' ')
                .Append(DescribeNode(node, rootPath, out var include, out var note));
            output.AppendLine();
            if (note != null)
            {
                output.Append(' ', indent + Indent).Append('(').Append(note).AppendLine(")");
            }

            if (node.Nested != null)
            {
                if (depth + 1 >= options.MaxDepth)
                {
                    output.Append(' ', indent + Indent).Append("(nested workflow with ")
                        .Append(node.Nested.Descendants().Count()).AppendLine(" nodes, depth limit reached)");
                }
                else
                {
                    WriteGraph(node.Nested, rootPath, depth + 1, indent + Indent, chain, path);
                }
            }
            else if (include != null)
            {
                WriteInclude(include, rootPath, depth, indent + Indent, chain);
            }
        }

        WriteEdges(graph, indent, pathPrefix);
    }

    /// <summary>The address of a node: the address of its graph, then its own index.</summary>
    static string NodePath(string pathPrefix, int index)
    {
        var text = index.ToString(CultureInfo.InvariantCulture);
        return pathPrefix.Length == 0 ? text : pathPrefix + "." + text;
    }

    void WriteInclude(IncludeTarget include, string? rootPath, int depth, int indent, HashSet<string> chain)
    {
        if (!chain.Add(include.Key))
        {
            output.Append(' ', indent).AppendLine("(include cycle, not expanded again)");
            return;
        }

        try
        {
            if (depth + 1 >= options.MaxDepth)
            {
                output.Append(' ', indent).AppendLine("(included workflow, depth limit reached)");
                return;
            }

            WorkflowDocument included;
            try
            {
                included = include.Load();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException)
            {
                output.Append(' ', indent).Append("(include could not be read: ").Append(ex.Message).AppendLine(")");
                return;
            }

            output.Append(' ', indent).AppendLine(include.Header);
            WriteGraph(included.Root, rootPath, depth + 1, indent, chain, pathPrefix: "");
        }
        finally
        {
            chain.Remove(include.Key);
        }
    }

    // note is a line to print below the node, used to say why an embedded include was not expanded.
    string DescribeNode(WorkflowNode node, string? workflowPath, out IncludeTarget? include, out string? note)
    {
        include = null;
        note = null;
        var text = new StringBuilder();
        if (node.IsDisabled)
        {
            text.Append("Disable(");
        }

        text.Append(node.Operator);
        if (node.TypeArguments != null)
        {
            text.Append('<').Append(node.TypeArguments).Append('>');
        }

        if (node.IsDisabled)
        {
            text.Append(')');
        }

        if (node.Name != null)
        {
            // Names identify subjects and groups across the workflow, so they are never clipped.
            text.Append(" \"").Append(Collapse(node.Name, int.MaxValue)).Append('"');
        }

        if (node.IncludePath != null)
        {
            text.Append(' ').Append(node.IncludePath);
            if (IncludeResolver.IsEmbedded(node.IncludePath))
            {
                if (options.ResolveIncludes)
                {
                    text.Append(DescribeEmbedded(node.IncludePath, workflowPath, out include, out note));
                }
                else
                {
                    text.Append("  (embedded, not expanded)");
                }
            }
            else if (options.ResolveIncludes)
            {
                var resolved = resolver.Resolve(node.IncludePath, workflowPath);
                text.Append(resolved != null ? "  -> " + RelativeTo(resolved, workflowPath) : "  (not found)");
                if (resolved != null)
                {
                    include = new IncludeTarget(resolved, () => WorkflowDocument.Load(resolved), ReadOnlyInclude);
                }
            }
        }

        if (options.IncludeProperties)
        {
            var properties = DescribeProperties(node);
            if (properties.Count > 0)
            {
                text.Append(" {").Append(string.Join(", ", properties)).Append('}');
            }
        }

        return text.ToString();
    }

    static string RelativeTo(string path, string? workflowPath)
    {
        var baseDirectory = workflowPath != null ? Path.GetDirectoryName(workflowPath) : null;
        return baseDirectory != null ? Path.GetRelativePath(baseDirectory, path) : path;
    }

    /// <summary>
    /// Describes an embedded include and, when its workflow could be read, sets the include to expand.
    /// Otherwise the note says why it was not expanded. The first include from an assembly prints the
    /// assembly's path. Later ones print only its name, because the path is long and the same every time.
    /// </summary>
    string DescribeEmbedded(string includePath, string? workflowPath, out IncludeTarget? include, out string? note)
    {
        include = null;
        note = null;
        var embedded = resolver.ResolveEmbedded(includePath, workflowPath);
        if (embedded.Xml == null || embedded.AssemblyPath == null)
        {
            note = embedded.Problem;
            return "  (embedded, not expanded)";
        }

        var xml = embedded.Xml;
        include = new IncludeTarget(
            embedded.AssemblyPath + ":" + embedded.ResourceName,
            () => WorkflowDocument.Parse(xml),
            ReadOnlyEmbedded);
        return shownAssemblies.Add(embedded.AssemblyPath)
            ? "  (embedded in " + embedded.AssemblyName + ": " + embedded.AssemblyPath + ")"
            : "  (embedded in " + embedded.AssemblyName + ")";
    }

    List<string> DescribeProperties(WorkflowNode node)
    {
        var result = new List<string>();
        var ns = WorkflowDocument.Ns;
        switch (node.Kind)
        {
            case "ExternalizedMapping":
                foreach (var property in node.Builder.Elements(ns + "Property"))
                {
                    var name = (string?)property.Attribute("Name");
                    var display = (string?)property.Attribute("DisplayName");
                    result.Add(display != null && display != name ? $"{name} as {display}" : name ?? "?");
                }

                return result;

            case "PropertyMapping":
            case "InputMapping":
                var mappings = node.Builder.Element(ns + "PropertyMappings");
                if (mappings != null)
                {
                    foreach (var property in mappings.Elements(ns + "Property"))
                    {
                        var name = (string?)property.Attribute("Name");
                        var selector = (string?)property.Attribute("Selector");
                        result.Add(selector != null ? $"{name}<-{selector}" : name ?? "?");
                    }
                }

                var inputSelector = (string?)node.Builder.Element(ns + "Selector");
                if (!string.IsNullOrEmpty(inputSelector))
                {
                    result.Add("Selector=" + Collapse(inputSelector, options.MaxValueLength));
                }

                return result;

            case "Annotation":
                var annotation = (string?)node.Builder.Element(ns + "Text");
                if (!string.IsNullOrWhiteSpace(annotation))
                {
                    result.Add('"' + Collapse(annotation, options.MaxAnnotationLength) + '"');
                }

                return result;
        }

        foreach (var child in node.Builder.Elements())
        {
            var local = child.Name.LocalName;
            if (local == "Name" && child.Value == node.Name || local == "Workflow")
            {
                continue;
            }

            var formatted = FormatValue(child, depth: 0);
            if (formatted != null)
            {
                result.Add(local + "=" + formatted);
            }
        }

        return result;
    }

    string? FormatValue(XElement element, int depth)
    {
        if ((bool?)element.Attribute(WorkflowDocument.Xsi + "nil") == true)
        {
            return null;
        }

        if (!element.HasElements)
        {
            var text = element.Value.Trim();
            return text.Length == 0 ? null : Collapse(text, options.MaxValueLength);
        }

        var children = element.Elements().ToList();
        var typeName = (string?)element.Attribute(WorkflowDocument.Xsi + "type");
        // XmlSerializer writes collections as repeated elements named after the item type (int, double,
        // string). A typed element, or a lone child with a property-like name, is an object instead.
        var isCollection = typeName == null
            && children.All(c => c.Name == children[0].Name && !c.HasElements)
            && (children.Count > 1 || char.IsLower(children[0].Name.LocalName[0]));
        if (isCollection)
        {
            // Short collections of scalars are worth showing in full.
            if (children.Count <= 4)
            {
                return "[" + string.Join(", ", children.Select(c => Collapse(c.Value.Trim(), options.MaxValueLength))) + "]";
            }

            return $"[{children.Count}]";
        }

        if (depth >= 2)
        {
            return "{...}";
        }

        var parts = new List<string>();
        foreach (var child in children)
        {
            var value = FormatValue(child, depth + 1);
            if (value != null)
            {
                parts.Add(child.Name.LocalName + "=" + value);
            }
        }

        return (typeName ?? "") + "{" + string.Join(", ", parts) + "}";
    }

    void WriteEdges(WorkflowGraph graph, int indent, string pathPrefix)
    {
        if (graph.Edges.Count == 0)
        {
            return;
        }

        var line = new StringBuilder();
        line.Append(' ', indent).Append("edges");
        foreach (var edge in graph.Edges)
        {
            // Both ends carry the address of the node line above, so an edge can be read without
            // working out which graph its indices belong to.
            var from = NodePath(pathPrefix, edge.From);
            var to = NodePath(pathPrefix, edge.To);
            var token = edge.Slot is int slot ? $"{from}>{to}:{slot}"
                : edge.Label.Length == 0 || edge.Label == "Source1" ? $"{from}>{to}"
                : $"{from}>{to}:{edge.Label}";
            if (line.Length + 1 + token.Length > options.EdgeLineWidth)
            {
                output.AppendLine(line.ToString());
                line.Clear().Append(' ', indent + Indent);
            }

            line.Append(' ').Append(token);
        }

        output.AppendLine(line.ToString());
    }

    static string Collapse(string text, int maxLength)
    {
        var collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= maxLength ? collapsed : collapsed[..(maxLength - 1)] + "…";
    }
}
