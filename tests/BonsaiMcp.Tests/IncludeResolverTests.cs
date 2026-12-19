using BonsaiMcp.Workflow;

namespace BonsaiMcp.Tests;

/// <summary>
/// One test per shape an <c>IncludeWorkflow</c> path can take, each asserting the file Bonsai itself
/// would open or that nothing resolves. Bonsai opens the literal path with <c>File.OpenRead</c>
/// against the working directory, which is the top level workflow's folder, so there is no search
/// path: no Extensions probe and no project root probe.
/// </summary>
public sealed class IncludeResolverTests : IDisposable
{
    readonly string temp = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
    readonly string root;
    readonly string topWorkflow;
    readonly IncludeResolver resolver = new();

    public IncludeResolverTests()
    {
        root = Path.Combine(temp, "root");
        topWorkflow = Path.Combine(root, "Top.bonsai");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        Directory.CreateDirectory(Path.Combine(root, "Extensions"));
        Directory.CreateDirectory(Path.Combine(temp, "sibling"));
        Write(topWorkflow);
        Write(Path.Combine(root, "Plain.bonsai"));
        Write(Path.Combine(root, "Extensionless.bonsai"));
        Write(Path.Combine(root, "sub", "Nested.bonsai"));
        Write(Path.Combine(root, "Extensions", "Ext.bonsai"));
        Write(Path.Combine(temp, "AboveRoot.bonsai"));
        Write(Path.Combine(temp, "sibling", "Sibling.bonsai"));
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

    static void Write(string path)
    {
        File.WriteAllText(path, "<WorkflowBuilder />");
    }

    string? Resolve(string includePath) => resolver.Resolve(includePath, topWorkflow);

    [Fact]
    public void PlainRelativePathResolvesBesideTheTopLevelWorkflow()
    {
        Assert.Equal(Path.Combine(root, "Plain.bonsai"), Resolve("Plain.bonsai"));
    }

    [Fact]
    public void SubfolderPathResolvesFromTheTopLevelWorkflowFolder()
    {
        Assert.Equal(Path.Combine(root, "sub", "Nested.bonsai"), Resolve(@"sub\Nested.bonsai"));
        Assert.Equal(Path.Combine(root, "sub", "Nested.bonsai"), Resolve("sub/Nested.bonsai"));
    }

    [Fact]
    public void PathIntoExtensionsIsJustAnotherRelativePath()
    {
        Assert.Equal(Path.Combine(root, "Extensions", "Ext.bonsai"), Resolve(@"Extensions\Ext.bonsai"));
    }

    /// <summary>
    /// The file exists in the Extensions folder beside the top level workflow, but the include names
    /// it without that folder. Bonsai never probes Extensions, so this does not resolve.
    /// </summary>
    [Fact]
    public void ExtensionsFolderIsNotSearched()
    {
        Assert.True(File.Exists(Path.Combine(root, "Extensions", "Ext.bonsai")));
        Assert.Null(Resolve("Ext.bonsai"));
    }

    /// <summary>
    /// The file sits one folder above the top level workflow, where a project root would be. Bonsai
    /// has no notion of a project root when resolving an include.
    /// </summary>
    [Fact]
    public void ProjectRootIsNotSearched()
    {
        Assert.True(File.Exists(Path.Combine(temp, "AboveRoot.bonsai")));
        Assert.Null(Resolve("AboveRoot.bonsai"));
    }

    [Fact]
    public void PackageQualifiedReferenceIsAnEmbeddedResource()
    {
        Assert.True(IncludeResolver.IsEmbedded("Bonsai.Harp:Device.bonsai"));
        Assert.Null(Resolve("Bonsai.Harp:Device.bonsai"));
    }

    /// <summary>
    /// Bonsai calls any path that holds a colon and is not rooted an embedded resource, folders and
    /// all, so such a path is never looked for on disk.
    /// </summary>
    [Fact]
    public void EmbeddedResourceWithFolderSeparatorsIsStillEmbedded()
    {
        Assert.True(IncludeResolver.IsEmbedded(@"Extensions\Bonsai.Harp:Device.bonsai"));
        Assert.Null(Resolve(@"Extensions\Bonsai.Harp:Device.bonsai"));
    }

    [Fact]
    public void RootedPathWithADriveLetterIsNotEmbedded()
    {
        Assert.False(IncludeResolver.IsEmbedded(@"C:\dev\Foo.bonsai"));
        Assert.False(IncludeResolver.IsEmbedded(@"Extensions\Foo.bonsai"));
    }

    [Fact]
    public void MissingFileDoesNotResolve()
    {
        Assert.Null(Resolve("Missing.bonsai"));
        Assert.Null(Resolve(@"sub\Missing.bonsai"));
    }

    [Fact]
    public void AbsolutePathResolvesToItself()
    {
        var absolute = Path.Combine(temp, "sibling", "Sibling.bonsai");
        Assert.Equal(absolute, Resolve(absolute));
    }

    [Fact]
    public void AbsolutePathToAMissingFileDoesNotResolve()
    {
        Assert.Null(Resolve(Path.Combine(temp, "sibling", "Missing.bonsai")));
    }

    [Fact]
    public void PathEscapingUpwardResolvesFromTheTopLevelWorkflowFolder()
    {
        Assert.Equal(
            Path.Combine(temp, "sibling", "Sibling.bonsai"),
            Resolve(@"..\sibling\Sibling.bonsai"));
        Assert.Null(Resolve(@"..\sibling\Missing.bonsai"));
    }

    [Fact]
    public void ExtensionlessPathGainsTheBonsaiExtension()
    {
        Assert.Equal("Extensionless.bonsai", IncludeResolver.Normalise("Extensionless"));
        Assert.Equal(Path.Combine(root, "Extensionless.bonsai"), Resolve("Extensionless"));
        Assert.Equal(Path.Combine(root, "sub", "Nested.bonsai"), Resolve(@"sub\Nested"));
    }

    [Fact]
    public void PathWithAnExtensionIsLeftAlone()
    {
        Assert.Equal("Plain.bonsai", IncludeResolver.Normalise("Plain.bonsai"));
        Assert.Equal("Plain.xml", IncludeResolver.Normalise("Plain.xml"));
    }

    /// <summary>
    /// The released editor runs on .NET Framework, where the search for an extension stops at a
    /// colon. The period in the assembly name is therefore not an extension, and the path gains one.
    /// An editor built for net8.0-windows differs here: it reads past the colon and leaves the path
    /// unchanged.
    /// </summary>
    [Fact]
    public void EmbeddedPathWithoutAnExtensionGainsOne()
    {
        Assert.Equal("Bonsai.Harp:Device.bonsai", IncludeResolver.Normalise("Bonsai.Harp:Device"));
        Assert.Equal("Bonsai.Harp:Device.bonsai", IncludeResolver.Normalise("Bonsai.Harp:Device.bonsai"));
        Assert.Equal("Bonsai.Harp:Workflows.Device", IncludeResolver.Normalise("Bonsai.Harp:Workflows.Device"));
    }

    [Fact]
    public void TrailingPeriodIsReplacedByTheExtension()
    {
        Assert.Equal("Plain.bonsai", IncludeResolver.Normalise("Plain."));
        Assert.Equal("", IncludeResolver.Normalise(""));
    }

    /// <summary>
    /// With no top level workflow the base is the process working directory, which is what Bonsai
    /// falls back on as well.
    /// </summary>
    [Fact]
    public void WithoutATopLevelWorkflowTheBaseIsTheWorkingDirectory()
    {
        var expected = Path.Combine(Environment.CurrentDirectory, "Plain.bonsai");
        Assert.Equal(File.Exists(expected) ? expected : null, resolver.Resolve("Plain.bonsai", null));
    }

    [Fact]
    public void PathTheOperatingSystemRefusesDoesNotThrow()
    {
        Assert.Null(Resolve("bad\0name.bonsai"));
    }
}
