using BonsaiMcp.Workflow;

namespace BonsaiMcp.Tests;

/// <summary>
/// Includes of the <c>Assembly:Resource</c> form, expanded from a real assembly file. The fixture
/// assembly embeds three workflows. <c>Inner</c> holds a timer. <c>Workflows.Outer</c> includes
/// <c>Inner</c> and a file beside the top level workflow. <c>Workflows.Cycle</c> includes itself.
/// Each test builds a Bonsai environment in a temporary folder whose <c>Bonsai.config</c> records
/// where the fixture assembly lives.
/// </summary>
public sealed class EmbeddedIncludeTests : IDisposable
{
    const string FixtureAssembly = "EmbeddedWorkflowFixture";

    readonly string temp = Path.Combine(Path.GetTempPath(), "bonsai-mcp-tests", Path.GetRandomFileName());
    readonly string topWorkflow;

    public EmbeddedIncludeTests()
    {
        topWorkflow = Path.Combine(temp, "Top.bonsai");
        Directory.CreateDirectory(Path.Combine(temp, ".bonsai"));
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

    static string FixtureAssemblyPath => Path.Combine(AppContext.BaseDirectory, FixtureAssembly + ".dll");

    /// <summary>Writes a Bonsai.config that records the fixture assembly at the given location.</summary>
    void WriteConfig(string? location = null)
    {
        File.WriteAllText(Path.Combine(temp, ".bonsai", "Bonsai.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <PackageConfiguration xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <Packages />
              <AssemblyReferences />
              <AssemblyLocations>
                <AssemblyLocation assemblyName="{FixtureAssembly}" processorArchitecture="MSIL" location="{location ?? FixtureAssemblyPath}" />
              </AssemblyLocations>
            </PackageConfiguration>
            """);
    }

    static string TopLevel(params string[] includePaths)
    {
        var nodes = string.Concat(includePaths.Select(p => $"""<Expression xsi:type="IncludeWorkflow" Path="{p}" />"""));
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <WorkflowBuilder Version="2.9.0" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns="https://bonsai-rx.org/2018/workflow">
              <Workflow>
                <Nodes>{nodes}</Nodes>
                <Edges />
              </Workflow>
            </WorkflowBuilder>
            """;
    }

    string Outline(params string[] includePaths)
    {
        return WorkflowOutline.Write(WorkflowDocument.Parse(TopLevel(includePaths), topWorkflow));
    }

    [Fact]
    public void FixtureAssemblyIsBesideTheTests()
    {
        Assert.True(File.Exists(FixtureAssemblyPath), $"missing {FixtureAssemblyPath}");
    }

    /// <summary>
    /// The colon becomes a period in the resource name, and an extensionless path gains
    /// <c>.bonsai</c> first, as it does when Bonsai assigns the path.
    /// </summary>
    [Fact]
    public void ResourceNameJoinsAssemblyAndPathWithAPeriod()
    {
        WriteConfig();
        var embedded = new IncludeResolver().ResolveEmbedded(FixtureAssembly + ":Inner", topWorkflow);
        Assert.Null(embedded.Problem);
        Assert.Equal(FixtureAssembly, embedded.AssemblyName);
        Assert.Equal(FixtureAssembly + ".Inner.bonsai", embedded.ResourceName);
        Assert.Equal(FixtureAssemblyPath, embedded.AssemblyPath);
        Assert.Contains("rx:Timer", embedded.Xml);
    }

    /// <summary>
    /// Bonsai reads everything after the last period of the resource part as an extension, so a
    /// dotted path without <c>.bonsai</c> keeps its name and names no resource.
    /// </summary>
    [Fact]
    public void DottedPathWithoutTheExtensionIsNotGivenOne()
    {
        WriteConfig();
        var embedded = new IncludeResolver().ResolveEmbedded(FixtureAssembly + ":Workflows.Outer", topWorkflow);
        Assert.Equal(FixtureAssembly + ".Workflows.Outer", embedded.ResourceName);
        Assert.Null(embedded.Xml);
    }

    [Fact]
    public void EmbeddedIncludeIsExpandedReadOnly()
    {
        WriteConfig();
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains($"0 IncludeWorkflow {FixtureAssembly}:Inner.bonsai  (embedded in {FixtureAssembly}: {FixtureAssemblyPath})", outline);
        Assert.Contains("(embedded workflow, read only: it lives in a package assembly", outline);
        Assert.Contains("0 rx:Timer {DueTime=PT0S, Period=PT2S}", outline);
    }

    /// <summary>
    /// Outer includes Inner from the same assembly and a file. Bonsai opens the file against the
    /// working directory, the top level workflow's folder, wherever the include sits.
    /// </summary>
    [Fact]
    public void IncludesInsideAnEmbeddedWorkflowAreExpanded()
    {
        WriteConfig();
        File.WriteAllText(Path.Combine(temp, "Local.bonsai"), TopLevel());
        var outline = Outline(FixtureAssembly + ":Workflows.Outer.bonsai");
        Assert.Contains($"1 IncludeWorkflow {FixtureAssembly}:Inner  (embedded in {FixtureAssembly})", outline);
        Assert.Contains("0 rx:Timer {DueTime=PT0S, Period=PT2S}", outline);
        Assert.Contains("2 IncludeWorkflow Local.bonsai  -> Local.bonsai", outline);
    }

    [Fact]
    public void AssemblyPathIsShownOnce()
    {
        WriteConfig();
        var outline = Outline(FixtureAssembly + ":Inner.bonsai", FixtureAssembly + ":Inner.bonsai");
        Assert.Equal(2, outline.Split(FixtureAssemblyPath).Length);
        Assert.Contains($"1 IncludeWorkflow {FixtureAssembly}:Inner.bonsai  (embedded in {FixtureAssembly})", outline);
    }

    [Fact]
    public void EmbeddedCycleIsNotExpandedAgain()
    {
        WriteConfig();
        var outline = Outline(FixtureAssembly + ":Workflows.Cycle.bonsai");
        Assert.Contains("(include cycle, not expanded again)", outline);
        Assert.Equal(2, outline.Split("(embedded workflow, read only").Length);
    }

    [Fact]
    public void UnknownAssemblyIsANote()
    {
        WriteConfig();
        var outline = Outline("Unknown.Package:Thing.bonsai");
        Assert.Contains(
            "0 IncludeWorkflow Unknown.Package:Thing.bonsai  (embedded, not expanded)" + Environment.NewLine
            + "      (assembly Unknown.Package is not in the Bonsai environment)",
            outline);
    }

    [Fact]
    public void UnknownResourceIsANote()
    {
        WriteConfig();
        var outline = Outline(FixtureAssembly + ":Workflows.Missing.bonsai");
        Assert.Contains($"(no resource {FixtureAssembly}.Workflows.Missing.bonsai in {FixtureAssembly}.dll)", outline);
    }

    /// <summary>Resource names match case sensitively, as <c>GetManifestResourceStream</c> does.</summary>
    [Fact]
    public void ResourceNameIsCaseSensitive()
    {
        WriteConfig();
        var outline = Outline(FixtureAssembly + ":inner.bonsai");
        Assert.Contains($"(no resource {FixtureAssembly}.inner.bonsai in", outline);
    }

    [Fact]
    public void RecordedLocationThatIsMissingIsANote()
    {
        WriteConfig(Path.Combine(temp, "Packages", FixtureAssembly + ".dll"));
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains($"(assembly {FixtureAssembly} is not in the Bonsai environment)", outline);
    }

    [Fact]
    public void EmptyAssemblyNameIsANote()
    {
        WriteConfig();
        var outline = Outline(":Inner.bonsai");
        Assert.Contains("(the path names no assembly)", outline);
    }

    [Fact]
    public void NoEnvironmentIsANote()
    {
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains("(no Bonsai environment to find the assembly in)", outline);
    }

    /// <summary>
    /// An assembly in the editor's own folder needs no recorded location: the editor process finds
    /// it in its application base.
    /// </summary>
    [Fact]
    public void AssemblyInTheEditorFolderIsFound()
    {
        File.WriteAllText(Path.Combine(temp, ".bonsai", "Bonsai.config"), """
            <?xml version="1.0" encoding="utf-8"?>
            <PackageConfiguration />
            """);
        var copy = Path.Combine(temp, ".bonsai", FixtureAssembly + ".dll");
        File.Copy(FixtureAssemblyPath, copy);
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains($"(embedded in {FixtureAssembly}: {copy})", outline);
    }

    [Fact]
    public void FileThatIsNotAnAssemblyIsANote()
    {
        var fake = Path.Combine(temp, "Fake.dll");
        File.WriteAllText(fake, "not an assembly");
        WriteConfig(fake);
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains("(Fake.dll could not be read:", outline);
    }

    [Fact]
    public void ResolveIncludesFalseLeavesEmbeddedIncludesAlone()
    {
        WriteConfig();
        var document = WorkflowDocument.Parse(TopLevel(FixtureAssembly + ":Inner.bonsai"), topWorkflow);
        var outline = WorkflowOutline.Write(document, new OutlineOptions { ResolveIncludes = false });
        Assert.Contains("(embedded, not expanded)", outline);
        Assert.DoesNotContain("rx:Timer", outline);
    }

    [Fact]
    public void EmbeddedIncludeStopsAtTheDepthLimit()
    {
        WriteConfig();
        var document = WorkflowDocument.Parse(TopLevel(FixtureAssembly + ":Workflows.Outer.bonsai"), topWorkflow);

        var shallow = WorkflowOutline.Write(document, new OutlineOptions { MaxDepth = 1 });
        Assert.Contains($"0 IncludeWorkflow {FixtureAssembly}:Workflows.Outer.bonsai  (embedded in {FixtureAssembly}: {FixtureAssemblyPath})", shallow);
        Assert.Contains("(included workflow, depth limit reached)", shallow);
        Assert.DoesNotContain("(embedded workflow, read only", shallow);

        var middle = WorkflowOutline.Write(document, new OutlineOptions { MaxDepth = 2 });
        Assert.Contains($"1 IncludeWorkflow {FixtureAssembly}:Inner  (embedded in {FixtureAssembly})", middle);
        Assert.Contains("(included workflow, depth limit reached)", middle);
        Assert.DoesNotContain("rx:Timer", middle);
    }

    /// <summary>
    /// Locations Bonsai could not load from. None of them may throw: each leaves the include
    /// unexpanded with a note.
    /// </summary>
    [Theory]
    [InlineData(@"\\?\")]
    [InlineData("file://bad host/|.dll")]
    [InlineData("file:")]
    [InlineData("|")]
    public void MalformedAssemblyLocationIsANote(string location)
    {
        WriteConfig(System.Security.SecurityElement.Escape(location));
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains(
            $"0 IncludeWorkflow {FixtureAssembly}:Inner.bonsai  (embedded, not expanded)" + Environment.NewLine
            + $"      (assembly {FixtureAssembly}",
            outline);
    }

    /// <summary>
    /// The editor records package assemblies relative to the <c>.bonsai</c> folder, for example
    /// <c>Packages\Id.Version\lib\net472\Id.dll</c>, so a relative location resolves against it.
    /// </summary>
    [Fact]
    public void RelativeAssemblyLocationResolvesAgainstTheConfigFolder()
    {
        var relative = Path.Combine("Packages", "Fixture.1.0.0", "lib", "netstandard2.0", FixtureAssembly + ".dll");
        var copy = Path.Combine(temp, ".bonsai", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
        File.Copy(FixtureAssemblyPath, copy);
        WriteConfig(relative);
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains($"(embedded in {FixtureAssembly}: {copy})", outline);
        Assert.Contains("0 rx:Timer {DueTime=PT0S, Period=PT2S}", outline);
    }

    /// <summary>
    /// The runtime probes the editor's folder before Bonsai's resolve handler reads the recorded
    /// location, so a copy in the editor's folder wins.
    /// </summary>
    [Fact]
    public void EditorFolderIsProbedBeforeTheRecordedLocation()
    {
        WriteConfig();
        var copy = Path.Combine(temp, ".bonsai", FixtureAssembly + ".dll");
        File.Copy(FixtureAssemblyPath, copy);
        var outline = Outline(FixtureAssembly + ":Inner.bonsai");
        Assert.Contains($"(embedded in {FixtureAssembly}: {copy})", outline);
    }
}
