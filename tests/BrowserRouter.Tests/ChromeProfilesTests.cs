namespace BrowserRouter.Tests;

public class ChromeProfilesTests
{
    private static string SamplePath => Path.Combine(AppContext.BaseDirectory, "TestData", "LocalState.sample.json");

    private static List<ChromeProfile> Sample() => ChromeProfiles.Parse(File.ReadAllText(SamplePath));

    [Fact]
    public void Parse_ReadsDirectoryNameAndEmail()
    {
        ChromeProfile work = Sample().Single(p => p.Directory == "Profile 2");

        Assert.Equal("Travail", work.Name);
        Assert.Equal("alex.martin@corp.example", work.Email);
    }

    [Fact]
    public void Parse_SortsDefaultThenNumericThenOthers()
    {
        Assert.Equal(
            new[] { "Default", "Profile 2", "Profile 3", "Profile 10", "Guest Profile" },
            Sample().Select(p => p.Directory));
    }

    [Fact]
    public void Parse_EmptyOrMissingEmail_IsNull()
    {
        List<ChromeProfile> profiles = Sample();

        Assert.Null(profiles.Single(p => p.Directory == "Profile 10").Email);
        Assert.Null(profiles.Single(p => p.Directory == "Guest Profile").Email);
    }

    [Fact]
    public void Parse_KeepsUnicodeNames()
    {
        Assert.Equal("Clients — Éditions", Sample().Single(p => p.Directory == "Profile 3").Name);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "profile": {} }""")]
    [InlineData("""{ "profile": { "info_cache": [] } }""")]
    [InlineData("[]")]
    public void Parse_NoInfoCache_IsEmpty(string json)
    {
        Assert.Empty(ChromeProfiles.Parse(json));
    }

    [Fact]
    public void Render_ShowsAlignedTableAndRuleExample()
    {
        string text = ChromeProfiles.Render(Sample(), @"C:\x\Local State");

        string[] lines = text.Split(Environment.NewLine);
        string header = lines.Single(l => l.StartsWith("Dossier"));
        string work = lines.Single(l => l.StartsWith("Profile 2 "));
        Assert.Equal(header.IndexOf("Nom"), work.IndexOf("Travail"));
        Assert.Equal(header.IndexOf("Email"), work.IndexOf("alex.martin@corp.example"));
        Assert.Contains("""{ "process": "Postman.exe", "profile": "Profile 2" }""", text);
    }

    [Fact]
    public void Render_OtherBrowser_NamesItInRuleExample()
    {
        string text = ChromeProfiles.Render(Sample(), "x", "edge");

        Assert.StartsWith("Profils Edge (x)", text);
        Assert.Contains("""{ "process": "Postman.exe", "browser": "edge", "profile": "Profile 2" }""", text);
    }

    [Fact]
    public void Render_NoProfiles()
    {
        Assert.Contains("Aucun profil", ChromeProfiles.Render([], "x"));
    }

    [Fact]
    public void ResolveLocalStatePath_AcceptsUserDataDirOrFile()
    {
        string dir = Path.GetDirectoryName(SamplePath)!;

        Assert.Equal(Path.Combine(dir, "Local State"), ChromeProfiles.ResolveLocalStatePath(dir));
        Assert.Equal(SamplePath, ChromeProfiles.ResolveLocalStatePath(SamplePath));
    }

    [WindowsFact]
    public void ResolveLocalStatePath_Default_IsChromeUserDataUnderLocalAppData()
    {
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data\Local State");
        Assert.Equal(expected, ChromeProfiles.ResolveLocalStatePath(null));
    }
}
