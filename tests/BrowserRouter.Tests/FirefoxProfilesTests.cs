namespace BrowserRouter.Tests;

public class FirefoxProfilesTests
{
    private const string Ini = """
        [Install308046B0AF4A39CB]
        Default=Profiles/abcd1234.default-release
        Locked=1

        [Profile1]
        Name=work
        IsRelative=1
        Path=Profiles/wxyz5678.work

        [Profile0]
        Name=default-release
        IsRelative=1
        Path=Profiles/abcd1234.default-release

        [Profile2]
        Name=default
        IsRelative=1
        Path=Profiles/efgh9012.default
        Default=1

        [General]
        StartWithLastProfile=1
        Version=2
        """;

    [Fact]
    public void Parse_ReadsNamesAndPaths_InstallDefaultFirst()
    {
        List<FirefoxProfile> profiles = FirefoxProfiles.Parse(Ini);

        Assert.Equal(new[] { "default-release", "default", "work" }, profiles.Select(p => p.Name));
        Assert.True(profiles[0].IsDefault); // [Install…] Default= l'emporte sur l'ancien Default=1
        Assert.False(profiles.Single(p => p.Name == "default").IsDefault);
        Assert.Equal("Profiles/wxyz5678.work", profiles.Single(p => p.Name == "work").Path);
    }

    [Fact]
    public void Parse_WithoutInstallSection_UsesLegacyDefaultFlag()
    {
        const string ini = "[Profile0]\nName=a\nPath=P/a\n\n[Profile1]\nName=b\nPath=P/b\nDefault=1\n";

        List<FirefoxProfile> profiles = FirefoxProfiles.Parse(ini);

        Assert.Equal("b", profiles[0].Name);
        Assert.True(profiles[0].IsDefault);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[General]\nVersion=2")]
    [InlineData("[Profile0]\nPath=x")]
    public void Parse_NoUsableProfile_IsEmpty(string ini)
    {
        Assert.Empty(FirefoxProfiles.Parse(ini));
    }

    [Fact]
    public void Render_ShowsNameAndRuleExample()
    {
        string text = FirefoxProfiles.Render(FirefoxProfiles.Parse(Ini), "x");

        Assert.Contains("(par défaut)", text);
        Assert.Contains("""{ "urlContains": "example.com", "browser": "firefox", "profile": "default-release" }""", text);
    }
}
