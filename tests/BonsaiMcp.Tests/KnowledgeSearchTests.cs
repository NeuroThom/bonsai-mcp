using BonsaiMcp.Knowledge;

namespace BonsaiMcp.Tests;

/// <summary>
/// Retrieval. The behaviour that matters is that a plausible query reaches the entry a person was
/// thinking of, that a hopeless query still says something useful, and that no call can return the
/// corpus.
/// </summary>
public class KnowledgeSearchTests
{
    static IReadOnlyList<string> Ids(string query, int limit = 5)
    {
        return KnowledgeSearch.Search(query, limit).Select(m => m.Entry.Id).ToList();
    }

    [Theory]
    [InlineData("subjects", "RT1")]
    [InlineData("subject scope", "RT1")]
    [InlineData("includes", "INC1")]
    [InlineData("include path", "INC1")]
    [InlineData("csharp", "EXT1")]
    [InlineData("harp timestamps", "HARP7")]
    [InlineData("layout", "ED6")]
    [InlineData("csvwriter", "RT27")]
    public void ATopicQueryReturnsTheEntriesForThatTopic(string query, string expected)
    {
        Assert.Contains(expected, Ids(query));
    }

    /// <summary>
    /// The package index: an operator the catalogue lacks is looked up by its name, alone or with
    /// the word package, and the answer names the package that provides it.
    /// </summary>
    [Theory]
    [InlineData("AudioPlayback", "PKG20")]
    [InlineData("AudioPlayback package", "PKG20")]
    [InlineData("which package has SendMessage osc", "PKG21")]
    [InlineData("CreateWindow", "PKG22")]
    [InlineData("ShaderResources package", "PKG22")]
    [InlineData("CreateArduino", "PKG23")]
    [InlineData("VideoCaptureDevice", "PKG24")]
    [InlineData("FilterRegister package", "PKG25")]
    [InlineData("SpinnakerCapture", "PKG26")]
    [InlineData("CsvWriter package", "PKG17")]
    [InlineData("CameraCapture package", "PKG19")]
    [InlineData("missing operator install package", "PKG14")]
    public void AnOperatorNameFindsThePackageThatProvidesIt(string query, string expected)
    {
        Assert.Contains(expected, Ids(query));
    }

    /// <summary>
    /// Repeated sections: the advice to save one copy as a workflow and include it in place of the
    /// others is reached by the edit kind and by the way a person describes the situation.
    /// </summary>
    [Theory]
    [InlineData("saveAsWorkflow")]
    [InlineData("repeated sections")]
    [InlineData("reuse a repeated section as an include")]
    public void TheRepeatedSectionAdviceIsFound(string query)
    {
        Assert.Contains("INC8", Ids(query));
    }

    /// <summary>
    /// Gaps a live demonstration exposed: each is reached by the words a model uses when it is
    /// about to make the mistake the entry prevents.
    /// </summary>
    [Theory]
    [InlineData("csvwriter inside an include", "INC9")]
    [InlineData("save data from an include through WorkflowOutput", "INC9")]
    [InlineData("FindContours LargestBinaryRegion", "RT38")]
    [InlineData("No method overload found LargestBinaryRegion", "RT38")]
    [InlineData("track the largest object centroid", "RT38")]
    [InlineData("getOperator before building", "XML20")]
    [InlineData("guess operator properties", "XML20")]
    [InlineData("copy a chain from another workflow", "XML20")]
    [InlineData("script extension template", "EXT15")]
    [InlineData("CSharpTransform Process method", "EXT15")]
    [InlineData("csharp sink template", "EXT16")]
    [InlineData("externalize a property of an include", "INC10")]
    [InlineData("ExternalizedMapping", "INC10")]
    [InlineData("ExternalizedProperties is read only", "INC10")]
    [InlineData("no-boot include path", "INC11")]
    [InlineData("CS1056", "EXT1")]
    [InlineData("error CS1525 Invalid expression term", "EXT1")]
    public void TheDemonstrationGapsAreFound(string query, string expected)
    {
        Assert.Contains(expected, Ids(query));
    }

    [Fact]
    public void AnEntryIdFetchesThatEntryFirst()
    {
        Assert.Equal("RT15", Ids("RT15")[0]);
        Assert.Equal("XML12", Ids("xml12")[0]);
    }

    /// <summary>
    /// Free text, the way a model actually asks. Each of these is a question someone has while
    /// editing, and the named entry is the one that answers it.
    /// </summary>
    [Theory]
    [InlineData("why does my csvwriter say a valid file path must be specified", "RT15")]
    [InlineData("variable with the specified name already exists", "RT1")]
    [InlineData("string interpolation fails in my extension", "EXT1")]
    [InlineData("the specified workflow could not be found", "INC1")]
    [InlineData("node shows as a placeholder after I edited the xml", "XML7")]
    public void FreeTextRanksTheRightEntryIntoTheTopFew(string query, string expected)
    {
        Assert.Contains(expected, Ids(query));
    }

    /// <summary>
    /// Coverage beats a single strong hit: an entry answering both words outranks one answering a
    /// word each, which is what makes two word queries worth typing.
    /// </summary>
    [Fact]
    public void AnEntryMatchingMoreOfTheQueryRanksHigher()
    {
        var matches = KnowledgeSearch.Search("include subjects scope", 5);
        Assert.Equal("INC4", matches[0].Entry.Id);
        Assert.True(matches[0].Score > matches[1].Score);
    }

    [Fact]
    public void PluralsAndAliasesReachTheSameEntries()
    {
        Assert.Equal(Ids("subject"), Ids("subjects"));
        Assert.Equal(Ids("csharp"), Ids("c#"));
        Assert.Equal(Ids("mapping"), Ids("map"));
        Assert.Contains("PKG9", Ids("nuget"));
    }

    /// <summary>
    /// An alias must not swallow the word that was typed. CsvWriter means the sinks topic and also
    /// means the entries that name CsvWriter, and those are what the question was about.
    /// </summary>
    [Fact]
    public void AnAliasedWordStillRanksTheEntriesThatNameIt()
    {
        Assert.Equal("RT15", Ids("csvwriter file path")[0]);
        Assert.Contains("RT28", Ids("csvwriter"));
    }

    [Fact]
    public void AnUnknownQueryReturnsNoEntriesRatherThanNoise()
    {
        Assert.Empty(Ids("quantum entanglement of badgers"));
        Assert.Empty(Ids(""));
        Assert.Empty(Ids("   "));
    }

    /// <summary>
    /// The whole corpus is never an answer. A query that touches almost everything still comes back
    /// at the cap, and the cap holds whatever limit was asked for.
    /// </summary>
    [Fact]
    public void NoCallCanReturnTheWholeCorpus()
    {
        Assert.True(KnowledgeBase.Entries.Count > KnowledgeSearch.MaxResults * 2);
        foreach (var limit in new[] { 5, 25, 1000, int.MaxValue })
        {
            var matches = KnowledgeSearch.Search("xml subjects mapping packages harp editor", limit);
            Assert.True(matches.Count <= KnowledgeSearch.MaxResults);
        }

        Assert.Single(KnowledgeSearch.Search("subjects", 1));
        Assert.Single(KnowledgeSearch.Search("subjects", 0));
        Assert.Single(KnowledgeSearch.Search("subjects", -3));
    }

    [Fact]
    public void CountMatchesSeesPastTheResultLimit()
    {
        var total = KnowledgeSearch.CountMatches("subjects");
        Assert.True(total > KnowledgeSearch.Search("subjects", 3).Count);
    }

    [Fact]
    public void TokeniserDropsFillerAndFoldsPlurals()
    {
        Assert.Equal(new[] { "sinks", "sink", "csharp" }, KnowledgeSearch.Tokenise("what is the sink and C#"));
        Assert.Equal(new[] { "includes", "include" }, KnowledgeSearch.Tokenise("include INCLUDE includes"));
        Assert.Empty(KnowledgeSearch.Tokenise("the a of with"));
    }

    [Fact]
    public void NearbyTopicsSuggestsSomethingForANearMiss()
    {
        Assert.Contains("mapping", KnowledgeSearch.NearbyTopics("mappings", 4));
        Assert.Contains("harp", KnowledgeSearch.NearbyTopics("harpsichord", 4));
    }
}
