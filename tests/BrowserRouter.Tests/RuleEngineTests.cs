namespace BrowserRouter.Tests;

public class RuleEngineTests
{
    private const string Url = "https://example.com/login";

    private static RouterConfig Config(params (string Process, string Profile)[] rules) => new()
    {
        DefaultProfile = "Default",
        Rules = rules.Select(r => new Rule { Process = r.Process, Profile = r.Profile }).ToList(),
    };

    private static ProcessInfo Proc(string name, string? path = null) =>
        new(1234, name, path ?? $@"C:\Apps\{name}");

    [Fact]
    public void ProcessRule_MatchesDirectParent()
    {
        var decision = RuleEngine.Decide(Config(("Postman.exe", "Profile 2")), Proc("Postman.exe"), Url);

        Assert.Equal("Profile 2", decision.Profile);
        Assert.Equal(0, decision.RuleIndex);
    }

    [Fact]
    public void FirstMatchingRule_Wins_InFileOrder()
    {
        var config = Config(("Other.exe", "Profile 9"), ("Code.exe", "Profile 3"), ("Code.exe", "Profile 4"));

        var decision = RuleEngine.Decide(config, Proc("Code.exe"), Url);

        Assert.Equal("Profile 3", decision.Profile);
        Assert.Equal(1, decision.RuleIndex);
    }

    [Theory]
    [InlineData("postman.EXE")]
    [InlineData("POSTMAN.exe")]
    [InlineData("Postman")]
    [InlineData("  Postman.exe  ")]
    public void ProcessName_IsCaseInsensitive_AndExtensionOptional(string pattern)
    {
        Assert.True(RuleEngine.MatchesProcess(pattern, Proc("Postman.exe")));
    }

    [Theory]
    [InlineData(@"C:\Apps\Postman\Postman.exe")]
    [InlineData(@"c:\apps\postman\POSTMAN.EXE")]
    [InlineData("C:/Apps/Postman/Postman.exe")]
    public void FullPathPattern_MatchesImagePath(string pattern)
    {
        Assert.True(RuleEngine.MatchesProcess(pattern, Proc("Postman.exe", @"C:\Apps\Postman\Postman.exe")));
    }

    [Fact]
    public void FullPathPattern_DoesNotMatchSameNameElsewhere()
    {
        Assert.False(RuleEngine.MatchesProcess(@"C:\Apps\Postman\Postman.exe", Proc("Postman.exe", @"D:\Other\Postman.exe")));
    }

    [Fact]
    public void FullPathPattern_DoesNotMatchWhenPathUnknown()
    {
        Assert.False(RuleEngine.MatchesProcess(@"C:\Apps\Postman.exe", new ProcessInfo(1, "Postman.exe", null)));
    }

    [Theory]
    [InlineData("Postman.ex")]
    [InlineData("Post")]
    [InlineData("Postman.exe.old")]
    public void PartialNames_DoNotMatch(string pattern)
    {
        Assert.False(RuleEngine.MatchesProcess(pattern, Proc("Postman.exe")));
    }

    [Fact]
    public void NoMatchingRule_FallsBackToDefaultProfile()
    {
        var decision = RuleEngine.Decide(Config(("Postman.exe", "Profile 2")), Proc("Unknown.exe"), Url);

        Assert.Equal("Default", decision.Profile);
        Assert.Equal(-1, decision.RuleIndex);
        Assert.Equal("default", decision.Reason);
    }

    [Fact]
    public void UnknownParent_FallsBackToDefaultProfile()
    {
        var decision = RuleEngine.Decide(Config(("Postman.exe", "Profile 2")), parent: null, Url);

        Assert.Equal("Default", decision.Profile);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("file:///C:/temp/a.html")]
    [InlineData("ftp://example.com/")]
    [InlineData("--disable-web-security")]
    [InlineData("example.com")]
    public void NonHttpUrl_LaunchesChromeWithoutProfile(string? url)
    {
        var decision = RuleEngine.Decide(Config(("Postman.exe", "Profile 2")), Proc("Postman.exe"), url);

        Assert.Null(decision.Profile);
        Assert.Equal("non-http", decision.Reason);
    }

    [Theory]
    [InlineData("http://example.com")]
    [InlineData("HTTPS://EXAMPLE.COM/path?x=1")]
    public void HttpAndHttps_AreWebUrls(string url)
    {
        Assert.True(RuleEngine.IsWebUrl(url));
    }

    [Fact]
    public void RuleWithoutProcess_IsSkipped()
    {
        var config = Config(("", "Profile 9"), ("Postman.exe", "Profile 2"));

        var decision = RuleEngine.Decide(config, Proc("Postman.exe"), Url);

        Assert.Equal("Profile 2", decision.Profile);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyDefaultProfile_MeansNoProfile(string? defaultProfile)
    {
        var config = new RouterConfig { DefaultProfile = defaultProfile };

        Assert.Null(RuleEngine.Decide(config, Proc("Unknown.exe"), Url).Profile);
    }
}
