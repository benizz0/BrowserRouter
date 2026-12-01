namespace BrowserRouter.Tests;

/// <summary>Étape 2 : chaîne des parents, ignoredParents, urlContains.</summary>
public class ChainRuleEngineTests
{
    private const string Url = "https://example.com/login";

    private static ProcessInfo Proc(int pid, string name, string? path = null) =>
        new(pid, name, path ?? $@"C:\Apps\{name}");

    private static RouterConfig Config(params Rule[] rules) => new()
    {
        DefaultProfile = "Default",
        IgnoredParents = ["cmd.exe", "rundll32.exe", "explorer.exe"],
        Rules = [.. rules],
    };

    private static Rule ProcessRule(string process, string profile) => new() { Process = process, Profile = profile };

    private static Rule UrlRule(string urlContains, string profile) => new() { UrlContains = urlContains, Profile = profile };

    [Fact]
    public void IgnoredIntermediate_IsSkipped_ToReachRealCaller()
    {
        ProcessInfo[] chain = [Proc(30, "cmd.exe"), Proc(20, "Postman.exe"), Proc(10, "explorer.exe")];

        var decision = RuleEngine.Decide(Config(ProcessRule("Postman.exe", "Profile 2")), chain, Url);

        Assert.Equal("Profile 2", decision.Profile);
        Assert.Equal(20, decision.Caller?.Pid);
    }

    [Fact]
    public void SeveralIgnoredLevels_AreSkipped()
    {
        ProcessInfo[] chain = [Proc(40, "rundll32.exe"), Proc(30, "CMD.EXE"), Proc(20, "Code.exe")];

        var decision = RuleEngine.Decide(Config(ProcessRule("Code.exe", "Profile 3")), chain, Url);

        Assert.Equal("Profile 3", decision.Profile);
    }

    [Fact]
    public void Caller_IsNearestNonIgnored_NotAnyAncestor()
    {
        // Postman lancé depuis le terminal de VS Code : l'appelant est Postman, même si la règle Code vient avant.
        ProcessInfo[] chain = [Proc(30, "Postman.exe"), Proc(20, "pwsh.exe"), Proc(10, "Code.exe")];
        var config = Config(ProcessRule("Code.exe", "Profile 3"), ProcessRule("Postman.exe", "Profile 2"));

        var decision = RuleEngine.Decide(config, chain, Url);

        Assert.Equal("Profile 2", decision.Profile);
        Assert.Equal("Postman.exe", decision.Caller?.Name);
    }

    [Fact]
    public void NonIgnoredHelper_BecomesCaller()
    {
        ProcessInfo[] chain = [Proc(30, "node.exe"), Proc(20, "Code.exe")];

        var decision = RuleEngine.Decide(Config(ProcessRule("Code.exe", "Profile 3")), chain, Url);

        Assert.Equal("Default", decision.Profile);
        Assert.Equal("node.exe", decision.Caller?.Name);
    }

    [Fact]
    public void HelperAddedToIgnoredParents_IsSkipped()
    {
        ProcessInfo[] chain = [Proc(30, "node.exe"), Proc(20, "Code.exe")];
        var config = Config(ProcessRule("Code.exe", "Profile 3"));
        config.IgnoredParents.Add("node");

        Assert.Equal("Profile 3", RuleEngine.Decide(config, chain, Url).Profile);
    }

    [Fact]
    public void IgnoredParents_AcceptFullPath()
    {
        ProcessInfo[] chain = [Proc(30, "helper.exe", @"C:\Tools\helper.exe"), Proc(20, "Postman.exe")];
        var config = Config(ProcessRule("Postman.exe", "Profile 2"));
        config.IgnoredParents.Add(@"c:\tools\HELPER.exe");

        Assert.Equal("Profile 2", RuleEngine.Decide(config, chain, Url).Profile);
    }

    [Fact]
    public void AllIgnored_NoCaller_ProcessRulesCannotMatch()
    {
        ProcessInfo[] chain = [Proc(30, "cmd.exe"), Proc(10, "explorer.exe")];

        var decision = RuleEngine.Decide(Config(ProcessRule("explorer.exe", "Profile 9")), chain, Url);

        Assert.Null(decision.Caller);
        Assert.Equal("Default", decision.Profile);
    }

    [Fact]
    public void EmptyIgnoredParents_NearestParentIsCaller()
    {
        ProcessInfo[] chain = [Proc(30, "cmd.exe"), Proc(20, "Postman.exe")];
        var config = Config(ProcessRule("cmd.exe", "Profile 7"));
        config.IgnoredParents.Clear();

        Assert.Equal("Profile 7", RuleEngine.Decide(config, chain, Url).Profile);
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/common/oauth2/authorize?x=1")]
    [InlineData("https://LOGIN.MicrosoftOnline.com/")]
    public void UrlContains_MatchesWhateverTheCaller_CaseInsensitive(string url)
    {
        ProcessInfo[] chain = [Proc(20, "Unknown.exe")];

        var decision = RuleEngine.Decide(Config(UrlRule("login.microsoftonline.com", "Profile 4")), chain, url);

        Assert.Equal("Profile 4", decision.Profile);
        Assert.Equal("rule#0 urlContains=login.microsoftonline.com", decision.Reason);
    }

    [Fact]
    public void UrlContains_MatchesEvenWithoutCaller()
    {
        var decision = RuleEngine.Decide(Config(UrlRule("example.com", "Profile 4")), [], Url);

        Assert.Equal("Profile 4", decision.Profile);
    }

    [Fact]
    public void UrlContains_NoMatch_FallsThrough()
    {
        var decision = RuleEngine.Decide(Config(UrlRule("github.com", "Profile 4")), [Proc(1, "a.exe")], Url);

        Assert.Equal("Default", decision.Profile);
    }

    [Fact]
    public void ProcessAndUrlContains_BothRequired()
    {
        var rule = new Rule { Process = "Postman.exe", UrlContains = "/admin", Profile = "Profile 5" };
        var config = Config(rule, ProcessRule("Postman.exe", "Profile 2"));
        ProcessInfo[] postman = [Proc(20, "Postman.exe")];
        ProcessInfo[] other = [Proc(21, "Other.exe")];

        Assert.Equal("Profile 5", RuleEngine.Decide(config, postman, "https://example.com/admin/users").Profile);
        Assert.Equal("Profile 2", RuleEngine.Decide(config, postman, "https://example.com/home").Profile);
        Assert.Equal("Default", RuleEngine.Decide(config, other, "https://example.com/admin/users").Profile);
        Assert.Equal("rule#0 process=Postman.exe urlContains=/admin", RuleEngine.Decide(config, postman, "https://example.com/admin").Reason);
    }

    [Fact]
    public void FileOrder_WinsBetweenUrlAndProcessRules()
    {
        ProcessInfo[] chain = [Proc(20, "Postman.exe")];
        const string url = "https://login.microsoftonline.com/";

        var urlFirst = Config(UrlRule("microsoftonline", "Profile 4"), ProcessRule("Postman.exe", "Profile 2"));
        var processFirst = Config(ProcessRule("Postman.exe", "Profile 2"), UrlRule("microsoftonline", "Profile 4"));

        Assert.Equal("Profile 4", RuleEngine.Decide(urlFirst, chain, url).Profile);
        Assert.Equal("Profile 2", RuleEngine.Decide(processFirst, chain, url).Profile);
    }

    [Fact]
    public void RuleWithoutAnyCondition_IsSkipped()
    {
        var config = Config(new Rule { Profile = "Profile 9" }, new Rule { Process = " ", UrlContains = "", Profile = "Profile 8" });

        Assert.Equal("Default", RuleEngine.Decide(config, [Proc(1, "a.exe")], Url).Profile);
    }

    [Fact]
    public void IncognitoRule_WithoutProfile()
    {
        var config = Config(new Rule { UrlContains = "banque", Incognito = true });

        var decision = RuleEngine.Decide(config, [Proc(1, "a.exe")], "https://banque.example.com/");

        Assert.True(decision.Incognito);
        Assert.Null(decision.Profile);
        Assert.Equal("rule#0 urlContains=banque incognito", decision.Reason);
    }

    [Fact]
    public void IncognitoRule_WithProfile_KeepsBoth()
    {
        var config = Config(new Rule { Process = "Code.exe", Profile = "Profile 3", Incognito = true });

        var decision = RuleEngine.Decide(config, [Proc(1, "Code.exe")], Url);

        Assert.True(decision.Incognito);
        Assert.Equal("Profile 3", decision.Profile);
    }

    [Fact]
    public void Default_And_NonHttp_AreNeverIncognito()
    {
        var config = Config(new Rule { UrlContains = "nomatch", Incognito = true });

        Assert.False(RuleEngine.Decide(config, [Proc(1, "a.exe")], Url).Incognito);
        Assert.False(RuleEngine.Decide(config, [Proc(1, "a.exe")], "mailto:nomatch@example.com").Incognito);
    }

    // --- Navigateur et cible par défaut ---

    [Fact]
    public void RuleBrowser_IsUsed_ProfileOptional()
    {
        var config = Config(new Rule { UrlContains = "intranet", Browser = "edge" });

        var decision = RuleEngine.Decide(config, [Proc(1, "a.exe")], "https://intranet.example.com/");

        Assert.Equal("edge", decision.Browser);
        Assert.Null(decision.Profile);
        Assert.False(decision.Incognito);
        Assert.Equal("rule#0 urlContains=intranet browser=edge", decision.Reason);
    }

    [Fact]
    public void RuleWithoutBrowser_UsesDefaultBrowser_ButNotDefaultProfile()
    {
        var config = Config(new Rule { Process = "a.exe" });
        config.Default = new RouteTarget { Browser = "firefox", Profile = "work" };

        var decision = RuleEngine.Decide(config, [Proc(1, "a.exe")], Url);

        Assert.Equal("firefox", decision.Browser);
        Assert.Null(decision.Profile); // les noms de profils diffèrent : pas d'héritage
    }

    [Fact]
    public void DefaultObject_AppliesWhenNoRuleMatches()
    {
        var config = Config(ProcessRule("Other.exe", "Profile 9"));
        config.Default = new RouteTarget { Browser = "edge", Profile = "Work", Incognito = true };

        var decision = RuleEngine.Decide(config, [Proc(1, "a.exe")], Url);

        Assert.Equal("edge", decision.Browser);
        Assert.Equal("Work", decision.Profile);
        Assert.True(decision.Incognito);
        Assert.Equal("default", decision.Reason);
    }

    [Fact]
    public void DefaultObject_OverridesLegacyDefaultProfile()
    {
        var config = Config();
        config.DefaultProfile = "Legacy";
        config.Default = new RouteTarget(); // tout facultatif : aucun profil

        var decision = RuleEngine.Decide(config, [Proc(1, "a.exe")], Url);

        Assert.Null(decision.Profile);
        Assert.Null(decision.Browser);
    }

    [Fact]
    public void NonHttp_UsesDefaultBrowser_WithoutProfileNorIncognito()
    {
        var config = Config();
        config.Default = new RouteTarget { Browser = "edge", Profile = "Work", Incognito = true };

        var decision = RuleEngine.Decide(config, [Proc(1, "a.exe")], "mailto:a@example.com");

        Assert.Equal("edge", decision.Browser);
        Assert.Null(decision.Profile);
        Assert.False(decision.Incognito);
    }

    [Fact]
    public void NonHttp_StillNoProfile_EvenIfUrlRuleWouldMatch()
    {
        var decision = RuleEngine.Decide(Config(UrlRule("mailto", "Profile 4")), [Proc(20, "Postman.exe")], "mailto:a@example.com");

        Assert.Null(decision.Profile);
        Assert.Equal("Postman.exe", decision.Caller?.Name);
    }
}
