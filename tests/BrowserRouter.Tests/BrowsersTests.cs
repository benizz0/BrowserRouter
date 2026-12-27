namespace BrowserRouter.Tests;

/// <summary>Choix du navigateur, lignes de commande par type, replis.</summary>
public class BrowsersTests
{
    private const string Url = "https://example.com/page?x=1";

    private static RouterConfig Config(string json = "{}") => ConfigLoader.Parse(json);

    // Fichiers "existants" pour la résolution des chemins, sans dépendre de la machine de test.
    private static Func<string, bool> Exists(params string[] paths) =>
        p => paths.Contains(p, StringComparer.OrdinalIgnoreCase);

    [Theory]
    [InlineData("chrome", "Chrome")]
    [InlineData("CHROME", "Chrome")]
    [InlineData("edge", "Edge")]
    [InlineData("brave", "Chrome")]
    [InlineData("firefox", "Firefox")]
    public void BuiltInBrowsers_AreKnownWithoutDeclaration(string name, string type)
    {
        BrowserTarget? target = Browsers.Resolve(Config(), name, _ => false);

        Assert.NotNull(target);
        Assert.Equal(type, target!.Type.ToString());
    }

    [Fact]
    public void UnknownBrowser_IsNull()
    {
        Assert.Null(Browsers.Resolve(Config(), "netscape", _ => false));
    }

    [Fact]
    public void NullName_IsChrome()
    {
        Assert.Equal("chrome", Browsers.Resolve(Config(), null, _ => false)!.Name);
    }

    [Fact]
    public void DeclaredPath_IsUsedWhenItExists()
    {
        var config = Config("""{ "browsers": { "Firefox": { "path": "D:\\Apps\\firefox.exe" } } }""");

        BrowserTarget target = Browsers.Resolve(config, "firefox", Exists(@"D:\Apps\firefox.exe"))!;

        Assert.Equal(@"D:\Apps\firefox.exe", target.Path);
        Assert.Equal(BrowserType.Firefox, target.Type);
    }

    [Fact]
    public void DeclaredCustomBrowser_UsesItsType()
    {
        var config = Config("""{ "browsers": { "vivaldi": { "type": "chrome", "path": "C:\\V\\vivaldi.exe" } } }""");

        BrowserTarget target = Browsers.Resolve(config, "Vivaldi", Exists(@"C:\V\vivaldi.exe"))!;

        Assert.Equal(BrowserType.Chrome, target.Type);
        Assert.Equal(@"C:\V\vivaldi.exe", target.Path);
    }

    [Fact]
    public void LegacyChromePath_IsChromePath()
    {
        var config = Config("""{ "chromePath": "C:\\Old\\chrome.exe" }""");

        Assert.Equal(@"C:\Old\chrome.exe", Browsers.Resolve(config, "chrome", Exists(@"C:\Old\chrome.exe"))!.Path);
    }

    [Theory]
    [InlineData("chromium", "Chrome")]
    [InlineData("Brave", "Chrome")]
    [InlineData("msedge", "Edge")]
    [InlineData("firefox", "Firefox")]
    [InlineData("netscape", null)]
    [InlineData(null, null)]
    public void ParseType(string? text, string? expected)
    {
        // BrowserType est internal : comparé par nom.
        Assert.Equal(expected, Browsers.ParseType(text)?.ToString());
    }

    // --- Lignes de commande ---

    private static string[] Args(BrowserType type, string? profile, string? url, bool incognito) =>
        Browsers.BuildStartInfo(new BrowserTarget("x", type, @"C:\B\b.exe"), profile, url, incognito).ArgumentList.ToArray();

    [Fact]
    public void Chrome_ProfileIncognitoSingleArgument()
    {
        Assert.Equal(new[] { "--profile-directory=Profile 2", "--incognito", "--single-argument", Url },
            Args(BrowserType.Chrome, "Profile 2", Url, incognito: true));
    }

    [Fact]
    public void Edge_UsesInprivate()
    {
        Assert.Equal(new[] { "--profile-directory=Default", "--inprivate", "--single-argument", Url },
            Args(BrowserType.Edge, "Default", Url, incognito: true));
        Assert.Equal(new[] { "--single-argument", Url }, Args(BrowserType.Edge, null, Url, incognito: false));
    }

    [Fact]
    public void Firefox_Profile_NeverUsesOsint()
    {
        // Firefox quitte (code 127) si -osint n'est pas le premier argument : clic perdu, sans repli possible.
        Assert.Equal(new[] { "-P", "work", "-url", Url }, Args(BrowserType.Firefox, "work", Url, incognito: false));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Firefox_NoProfile_UsesOsintFirst(string? profile)
    {
        Assert.Equal(new[] { "-osint", "-url", Url }, Args(BrowserType.Firefox, profile, Url, incognito: false));
    }

    [Fact]
    public void Firefox_Private_UsesPrivateWindow()
    {
        Assert.Equal(new[] { "-P", "work", "-private-window", Url }, Args(BrowserType.Firefox, "work", Url, incognito: true));
    }

    [Theory]
    [InlineData("--headless")]
    [InlineData("-profile C:\\evil")]
    [InlineData("mailto:a@example.com")]
    [InlineData("file:///C:/x.html")]
    public void Firefox_NonWebUrl_IsNeverPassed(string url)
    {
        // Pas de --single-argument chez Firefox : seule une URL http(s) validée est transmise.
        Assert.Empty(Args(BrowserType.Firefox, null, url, incognito: false));
        Assert.Equal(new[] { "-P", "work" }, Args(BrowserType.Firefox, "work", url, incognito: false));
        Assert.Equal(new[] { "-private-window" }, Args(BrowserType.Firefox, null, url, incognito: true));
    }

    // --- Plan et replis ---

    [Fact]
    public void Plan_KnownBrowser_KeepsDecision()
    {
        var decision = new RouteDecision("Profile 1", 0, "r", null, Incognito: true, Browser: "edge");

        LaunchPlan plan = Browsers.Plan(Config(), decision, _ => false);

        Assert.Equal("edge", plan.Browser.Name);
        Assert.Equal("Profile 1", plan.Profile);
        Assert.True(plan.Incognito);
        Assert.Null(plan.Warning);
    }

    [Fact]
    public void Plan_UnknownBrowser_FallsBackToDefaultTarget()
    {
        var config = Config("""{ "default": { "browser": "edge", "profile": "Work", "incognito": true } }""");
        var decision = new RouteDecision("Profile 1", 0, "r", null, Incognito: false, Browser: "netscape");

        LaunchPlan plan = Browsers.Plan(config, decision, _ => false);

        Assert.Equal("edge", plan.Browser.Name);
        Assert.Equal("Work", plan.Profile);
        Assert.True(plan.Incognito);
        Assert.Contains("netscape", plan.Warning);
    }

    [Fact]
    public void Plan_UnknownBrowserAndUnknownDefault_FallsBackToChromeWithoutProfile()
    {
        var config = Config("""{ "default": { "browser": "nope", "profile": "Work" } }""");
        var decision = new RouteDecision(null, 0, "r", null, Browser: "netscape");

        LaunchPlan plan = Browsers.Plan(config, decision, _ => false);

        Assert.Equal("chrome", plan.Browser.Name);
        Assert.Null(plan.Profile);
    }

    [Fact]
    public void FallbackPlans_EndWithChrome_WithoutDuplicates()
    {
        var config = Config("""
            { "browsers": { "edge": { "path": "C:\\E\\msedge.exe" }, "chrome": { "path": "C:\\C\\chrome.exe" } },
              "default": { "browser": "edge" } }
            """);
        var first = new LaunchPlan(new BrowserTarget("firefox", BrowserType.Firefox, @"C:\F\firefox.exe"), "p", true, null);

        List<LaunchPlan> plans = Browsers.FallbackPlans(config, first, _ => false).ToList();

        Assert.Equal(new[] { "firefox", "edge", "chrome" }, plans.Select(p => p.Browser.Name));
        Assert.All(plans.Skip(1), p => { Assert.Null(p.Profile); Assert.False(p.Incognito); });
    }

    /// <summary>Machine sans Chrome (Ubuntu : Firefox seul) avec la config du modèle : le clic doit s'ouvrir.</summary>
    [Fact]
    public void FallbackPlans_WithoutChrome_ReachAnyInstalledBrowser()
    {
        var config = Config("""
            { "browsers": { "firefox": { "path": "/x/firefox" }, "vivaldi": { "path": "/x/vivaldi" }, "gone": { "path": "/x/gone" } },
              "default": { "browser": "chrome", "profile": "Default" } }
            """);
        Func<string, bool> exists = Exists("/x/firefox", "/x/vivaldi");
        LaunchPlan first = Browsers.Plan(config, RuleEngine.Decide(config, [], Url), exists);

        List<LaunchPlan> plans = Browsers.FallbackPlans(config, first, exists).ToList();

        Assert.Equal(new[] { "chrome", "firefox", "vivaldi" }, plans.Select(p => p.Browser.Name));
        Assert.All(plans.Skip(1), p => { Assert.Null(p.Profile); Assert.False(p.Incognito); });
        Assert.Equal(new[] { "firefox", "vivaldi" }, Browsers.Installed(config, exists).Select(b => b.Name));
        Assert.Empty(Browsers.Installed(config, _ => false));
    }
}
