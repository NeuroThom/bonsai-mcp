using System.Diagnostics;
using System.Reflection;
using System.Xml;
using BonsaiMcp.Project;

namespace BonsaiMcp.Catalogue;

/// <summary>
/// Finds the operators a project's installed packages contribute to the editor toolbox, the way the
/// editor's own <c>WorkflowElementLoader</c> does: a metadata-only read of every assembly in the
/// config's <c>AssemblyReferences</c>. No package code is executed. All type and attribute checks
/// compare names rather than runtime types, because the scanned assemblies live in a separate
/// metadata context.
/// </summary>
public sealed class OperatorScanner
{
    const string ExpressionBuilderType = "Bonsai.Expressions.ExpressionBuilder";
    const string WorkflowExpressionBuilderType = "Bonsai.Expressions.WorkflowExpressionBuilder";
    const string SubjectExpressionBuilderType = "Bonsai.Expressions.SubjectExpressionBuilder";
    const string DefaultXmlNamespaceClrNamespace = "Bonsai.Expressions";

    static readonly string[] IgnoredTypes =
    [
        "Bonsai.Expressions.SourceBuilder",
        "Bonsai.Expressions.CombinatorBuilder",
        "Bonsai.Expressions.InspectBuilder",
        "Bonsai.Expressions.ExternalizedProperty",
        "Bonsai.Expressions.DisableBuilder",
    ];

    // ElementCategory in Bonsai.Core, by ordinal; the attribute stores the enum as an int.
    static readonly string[] CategoryNames =
        ["Source", "Condition", "Transform", "Sink", "Nested", "Property", "Combinator", "Workflow"];

    readonly BonsaiConfig config;
    readonly FrameworkProbe framework;
    readonly List<string> errors = [];
    readonly List<string> scanned = [];

    public OperatorScanner(BonsaiConfig config, FrameworkProbe? framework = null)
    {
        this.config = config;
        this.framework = framework ?? FrameworkProbe.ForConfig(config);
    }

    public Catalogue Scan()
    {
        var stopwatch = Stopwatch.StartNew();
        var operators = new List<OperatorInfo>();
        using (var context = new MetadataLoadContext(new PackageMetadataResolver(config, framework), framework.CoreAssemblyName))
        {
            foreach (var assemblyName in config.AssemblyReferences)
            {
                try
                {
                    var assembly = context.LoadFromAssemblyName(assemblyName);
                    scanned.Add(assemblyName);
                    operators.AddRange(ScanAssembly(assembly));
                }
                catch (Exception ex) when (ex is FileLoadException or FileNotFoundException or BadImageFormatException)
                {
                    errors.Add($"{assemblyName}: {ex.Message}");
                }
            }
        }

        operators.AddRange(ScanExtensionsFolder());
        return new Catalogue
        {
            ConfigPath = config.Path,
            ProjectRoot = config.ProjectRoot,
            Framework = framework.Moniker,
            ScanDuration = stopwatch.Elapsed,
            ScannedAssemblies = scanned,
            Errors = errors,
            Operators = operators
                .OrderBy(o => o.Namespace, StringComparer.Ordinal)
                .ThenBy(o => o.Name, StringComparer.Ordinal)
                .ToList(),
        };
    }

    IEnumerable<OperatorInfo> ScanAssembly(Assembly assembly)
    {
        var assemblyName = assembly.GetName().Name ?? "";
        var package = config.GetPackage(assemblyName)?.Id;
        // The single-file analyzer flags every Assembly.Location. This assembly comes from the metadata
        // context, which loads it from a file path, so Location is set even in a single-file app.
#pragma warning disable IL3000
        var docs = XmlDocReader.ForAssembly(assembly.Location);
#pragma warning restore IL3000
        var prefixes = ReadNamespacePrefixes(assembly);
        var result = new List<OperatorInfo>();

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).ToArray()!;
            errors.Add($"{assemblyName}: some types could not be loaded ({ex.LoaderExceptions.Length} errors)");
        }

        foreach (var type in types)
        {
            try
            {
                var info = DescribeType(type, assemblyName, package, docs, prefixes);
                if (info != null)
                {
                    result.Add(info);
                }
            }
            catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                errors.Add($"{type.FullName}: {ex.Message}");
            }
        }

        result.AddRange(ScanEmbeddedWorkflows(assembly, assemblyName, package));
        return result;
    }

    OperatorInfo? DescribeType(Type type, string assemblyName, string? package, XmlDocReader docs, Dictionary<string, string> prefixes)
    {
        if (!type.IsPublic || type.IsValueType || type.ContainsGenericParameters || type.IsAbstract)
        {
            return null;
        }

        var attributes = GetCustomAttributesData(type, inherit: true);
        var isBuilder = IsSubclassOf(type, ExpressionBuilderType);
        var isCombinator = IsDefined(attributes, "Bonsai.CombinatorAttribute");
        var isSource = IsDefined(attributes, "Bonsai.SourceAttribute");
        if (!(isBuilder || isCombinator || isSource)
            || IsDefined(attributes, "System.ObsoleteAttribute")
            || !IsVisible(attributes)
            || type.GetConstructor(Type.EmptyTypes) == null
            || IgnoredTypes.Contains(type.FullName))
        {
            return null;
        }

        var typeName = type.Name;
        var displayName = (string?)FirstArgument(Find(attributes, "System.ComponentModel.DisplayNameAttribute"))
            ?? (isBuilder ? RemoveSuffix(typeName, "Builder") : typeName);
        var xmlType = Find(type.GetCustomAttributesData(), "System.Xml.Serialization.XmlTypeAttribute");
        var xmlName = xmlType != null
            ? (string?)FirstArgument(xmlType) ?? NamedArgument(xmlType, "TypeName") ?? typeName
            : typeName;

        var categories = new List<string>();
        if (IsSubclassOf(type, WorkflowExpressionBuilderType))
        {
            categories.Add("Nested");
        }

        if (IsSubclassOf(type, SubjectExpressionBuilderType) || type.FullName == "Bonsai.Expressions.WorkflowInputBuilder")
        {
            categories.Add("Subject");
        }

        var categoryAttribute = Find(attributes, "Bonsai.WorkflowElementCategoryAttribute");
        var category = FirstArgument(categoryAttribute) is int ordinal && ordinal >= 0 && ordinal < CategoryNames.Length
            ? CategoryNames[ordinal]
            : "Combinator";
        categories.Add(category);

        var clrNamespace = type.Namespace ?? "";
        var summary = docs.TypeSummary(type.FullName ?? typeName);
        if (summary.Length == 0)
        {
            summary = CollapseWhitespace((string?)FirstArgument(Find(attributes, "System.ComponentModel.DescriptionAttribute")) ?? "");
        }

        var (xmlns, prefix) = XmlNamespaceFor(clrNamespace, assemblyName, prefixes);
        return new OperatorInfo
        {
            Name = displayName,
            XmlName = xmlName,
            Namespace = clrNamespace,
            TypeFullName = type.FullName ?? typeName,
            Assembly = assemblyName,
            Package = package,
            Kind = isBuilder ? OperatorKind.Builder : isSource && !isCombinator ? OperatorKind.Source : OperatorKind.Combinator,
            Categories = categories,
            Summary = summary,
            Xmlns = xmlns,
            Prefix = prefix,
            Properties = DescribeProperties(type, docs),
        };
    }

    static (string Xmlns, string Prefix) XmlNamespaceFor(string clrNamespace, string assemblyName, Dictionary<string, string> prefixes)
    {
        if (clrNamespace == DefaultXmlNamespaceClrNamespace && assemblyName == "Bonsai.Core")
        {
            return ("", "");
        }

        var xmlns = $"clr-namespace:{clrNamespace};assembly={assemblyName}";
        prefixes.TryGetValue("clr-namespace:" + clrNamespace, out var prefix);
        return (xmlns, prefix ?? "");
    }

    static Dictionary<string, string> ReadNamespacePrefixes(Assembly assembly)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var attribute in assembly.GetCustomAttributesData())
        {
            if (attribute.Constructor.DeclaringType?.FullName == "Bonsai.XmlNamespacePrefixAttribute"
                && attribute.ConstructorArguments.Count == 2
                && attribute.ConstructorArguments[0].Value is string xmlNamespace
                && attribute.ConstructorArguments[1].Value is string prefix)
            {
                result[xmlNamespace] = prefix;
            }
        }

        return result;
    }

    IReadOnlyList<PropertyInfo> DescribeProperties(Type type, XmlDocReader docs)
    {
        var result = new List<PropertyInfo>();
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            try
            {
                if (property.GetIndexParameters().Length > 0 || property.GetMethod == null || !property.GetMethod.IsPublic)
                {
                    continue;
                }

                var attributes = property.GetCustomAttributesData().ToArray();
                if (IsDefined(attributes, "System.Xml.Serialization.XmlIgnoreAttribute")
                    || IsDefined(attributes, "System.ObsoleteAttribute")
                    || Find(attributes, "System.ComponentModel.BrowsableAttribute") is { } browsable && FirstArgument(browsable) is false)
                {
                    continue;
                }

                var writable = property.SetMethod != null && property.SetMethod.IsPublic;
                var isCollection = !writable && IsCollectionType(property.PropertyType);
                if (!writable && !isCollection)
                {
                    continue;
                }

                var declaring = property.DeclaringType?.FullName ?? type.FullName ?? "";
                var summary = docs.PropertySummary(declaring, property.Name);
                if (summary.Length == 0 && declaring != type.FullName)
                {
                    summary = docs.PropertySummary(type.FullName ?? "", property.Name);
                }

                if (summary.Length == 0)
                {
                    summary = CollapseWhitespace((string?)FirstArgument(Find(attributes, "System.ComponentModel.DescriptionAttribute")) ?? "");
                }

                var propertyType = property.PropertyType;
                var enumType = UnderlyingNullable(propertyType) ?? propertyType;
                result.Add(new PropertyInfo
                {
                    Name = property.Name,
                    Type = FriendlyTypeName(propertyType),
                    EnumValues = enumType.IsEnum ? EnumNames(enumType) : null,
                    DefaultValue = FormatDefault(Find(attributes, "System.ComponentModel.DefaultValueAttribute"), enumType),
                    Summary = summary,
                    Category = (string?)FirstArgument(Find(attributes, "System.ComponentModel.CategoryAttribute")),
                    IsReadOnly = !writable,
                });
            }
            catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException or FileLoadException)
            {
                errors.Add($"{type.FullName}.{property.Name}: {ex.Message}");
            }
        }

        return result;
    }

    static bool IsCollectionType(Type type)
    {
        if (type.IsArray || type == typeof(string))
        {
            return false;
        }

        return type.GetInterfaces().Any(i => i.FullName == "System.Collections.IList" || i.FullName == "System.Collections.ICollection");
    }

    static IReadOnlyList<string> EnumNames(Type enumType)
    {
        return enumType.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => f.Name)
            .ToList();
    }

    static string? FormatDefault(CustomAttributeData? defaultValue, Type enumType)
    {
        if (defaultValue == null || defaultValue.ConstructorArguments.Count == 0)
        {
            return null;
        }

        // [DefaultValue(typeof(T), "text")] carries the text form in the second argument.
        if (defaultValue.ConstructorArguments.Count == 2)
        {
            return defaultValue.ConstructorArguments[1].Value?.ToString();
        }

        var value = defaultValue.ConstructorArguments[0].Value;
        if (value == null)
        {
            return "null";
        }

        if (enumType.IsEnum && value is IConvertible && value is not string)
        {
            var ordinal = Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
            var match = enumType.GetFields(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(f => f.IsLiteral && f.GetRawConstantValue() is { } raw
                    && Convert.ToInt64(raw, System.Globalization.CultureInfo.InvariantCulture) == ordinal);
            if (match != null)
            {
                return match.Name;
            }
        }

        return value is bool b ? (b ? "true" : "false") : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    // Nullable.GetUnderlyingType compares against the runtime's typeof(Nullable<>), which never matches a
    // type from a metadata context, so the check goes by name.
    static Type? UnderlyingNullable(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition().FullName == "System.Nullable`1"
            ? type.GetGenericArguments()[0]
            : null;

    static string FriendlyTypeName(Type type)
    {
        var underlying = UnderlyingNullable(type);
        if (underlying != null)
        {
            return FriendlyTypeName(underlying) + "?";
        }

        if (type.IsArray)
        {
            return FriendlyTypeName(type.GetElementType()!) + "[]";
        }

        if (type.IsGenericType)
        {
            var name = type.Name;
            var tick = name.IndexOf('`');
            if (tick > 0)
            {
                name = name[..tick];
            }

            return name + "<" + string.Join(", ", type.GetGenericArguments().Select(FriendlyTypeName)) + ">";
        }

        return type.FullName switch
        {
            "System.String" => "string",
            "System.Int32" => "int",
            "System.Int64" => "long",
            "System.Int16" => "short",
            "System.Byte" => "byte",
            "System.SByte" => "sbyte",
            "System.UInt32" => "uint",
            "System.UInt64" => "ulong",
            "System.UInt16" => "ushort",
            "System.Double" => "double",
            "System.Single" => "float",
            "System.Decimal" => "decimal",
            "System.Boolean" => "bool",
            "System.Char" => "char",
            "System.Object" => "object",
            "System.TimeSpan" => "TimeSpan",
            "System.DateTime" => "DateTime",
            "System.DateTimeOffset" => "DateTimeOffset",
            _ => type.Name,
        };
    }

    IEnumerable<OperatorInfo> ScanEmbeddedWorkflows(Assembly assembly, string assemblyName, string? package)
    {
        string[] resources;
        try
        {
            resources = assembly.GetManifestResourceNames();
        }
        catch (NotSupportedException)
        {
            yield break;
        }

        foreach (var resource in resources)
        {
            if (!resource.EndsWith(".bonsai", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var description = "";
            try
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream != null)
                {
                    using var reader = XmlReader.Create(stream, new XmlReaderSettings { IgnoreWhitespace = true });
                    reader.ReadStartElement("WorkflowBuilder");
                    if (reader.Name == "Description")
                    {
                        reader.ReadStartElement();
                        description = reader.Value;
                    }
                }
            }
            catch (Exception ex) when (ex is XmlException or IOException or NotSupportedException)
            {
                errors.Add($"{resource}: {ex.Message}");
                continue;
            }

            // Resource names are "<assembly>.<Namespace>.<Name>.bonsai"; the include path drops the assembly prefix.
            var name = Path.GetFileNameWithoutExtension(resource);
            var relative = resource.StartsWith(assemblyName + ".", StringComparison.Ordinal) ? resource[(assemblyName.Length + 1)..] : resource;
            var separator = name.LastIndexOf('.');
            yield return new OperatorInfo
            {
                Name = separator >= 0 ? name[(separator + 1)..] : name,
                XmlName = "IncludeWorkflow",
                Namespace = separator >= 0 ? name[..separator] : name,
                TypeFullName = name,
                Assembly = assemblyName,
                Package = package,
                Kind = OperatorKind.Workflow,
                Categories = ["Workflow"],
                Summary = CollapseWhitespace(description),
                Xmlns = "",
                Prefix = "",
                IncludePath = assemblyName + ":" + relative,
            };
        }
    }

    IEnumerable<OperatorInfo> ScanExtensionsFolder()
    {
        var extensions = Path.Combine(config.ProjectRoot, "Extensions");
        if (!Directory.Exists(extensions))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(extensions, "*.bonsai"))
        {
            var description = "";
            try
            {
                description = Workflow.WorkflowDocument.Load(file).Description ?? "";
            }
            catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException)
            {
                errors.Add($"{file}: {ex.Message}");
            }

            yield return new OperatorInfo
            {
                Name = Path.GetFileNameWithoutExtension(file),
                XmlName = "IncludeWorkflow",
                Namespace = "Extensions",
                TypeFullName = file,
                Assembly = "",
                Kind = OperatorKind.Workflow,
                Categories = ["Workflow"],
                Summary = CollapseWhitespace(description),
                Xmlns = "",
                Prefix = "",
                IncludePath = Path.Combine("Extensions", Path.GetFileName(file)),
            };
        }
    }

    // Name-based reflection helpers, after the editor's ReflectionHelper.

    static CustomAttributeData[] GetCustomAttributesData(Type type, bool inherit)
    {
        var result = new List<CustomAttributeData>();
        var current = type;
        while (current != null)
        {
            result.AddRange(current.GetCustomAttributesData());
            current = inherit ? current.BaseType : null;
        }

        return result.ToArray();
    }

    static CustomAttributeData? Find(IEnumerable<CustomAttributeData> attributes, string attributeTypeFullName) =>
        attributes.FirstOrDefault(a => a.Constructor.DeclaringType?.FullName == attributeTypeFullName);

    static bool IsDefined(IEnumerable<CustomAttributeData> attributes, string attributeTypeFullName) =>
        Find(attributes, attributeTypeFullName) != null;

    static object? FirstArgument(CustomAttributeData? attribute) =>
        attribute != null && attribute.ConstructorArguments.Count > 0 ? attribute.ConstructorArguments[0].Value : null;

    static string? NamedArgument(CustomAttributeData attribute, string name) =>
        attribute.NamedArguments.FirstOrDefault(a => a.MemberName == name).TypedValue.Value as string;

    static bool IsVisible(CustomAttributeData[] attributes)
    {
        var visible = Find(attributes, "System.ComponentModel.DesignTimeVisibleAttribute");
        return visible == null || FirstArgument(visible) is not false;
    }

    static bool IsSubclassOf(Type type, string baseTypeFullName)
    {
        if (type.FullName == baseTypeFullName)
        {
            return false;
        }

        var current = type.BaseType;
        while (current != null)
        {
            if (current.FullName == baseTypeFullName)
            {
                return true;
            }

            current = current.BaseType;
        }

        return false;
    }

    static string CollapseWhitespace(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    static string RemoveSuffix(string source, string suffix)
    {
        var index = source.LastIndexOf(suffix, StringComparison.Ordinal);
        return index >= 0 ? source[..index] : source;
    }
}
