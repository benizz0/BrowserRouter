namespace BrowserRouter.Tests;

public class CommandsTests
{
    private static LaunchPlan ChromePlan(RouteDecision decision, string path) =>
        new(new BrowserTarget("chrome", BrowserType.Chrome, path), decision.Profile, decision.Incognito, null);

    [Theory]
    [InlineData("--register", "Register")]
    [InlineData("--UNREGISTER", "Unregister")]
    [InlineData("--list-profiles", "ListProfiles")]
    [InlineData("--test", "Test")]
    [InlineData("--config", "Config")]
    [InlineData("--add-context-menu", "AddContextMenu")]
    [InlineData("--Remove-Context-Menu", "RemoveContextMenu")]
    [InlineData("--add-modern-context-menu", "AddModernContextMenu")]
    [InlineData("--remove-modern-context-menu", "RemoveModernContextMenu")]
    [InlineData("--help", "Help")]
    [InlineData("-h", "Help")]
    [InlineData("/?", "Help")]
    public void Identify_KnownCommands(string arg, string expected)
    {
        // Command est internal : comparé par nom (une méthode publique ne peut pas l'exposer).
        Assert.Equal(expected, Commands.Identify([arg, "x"])?.ToString());
    }

    [Theory]
    [InlineData("https://example.com/--register")]
    [InlineData("--disable-web-security")]
    [InlineData("--register=1")]
    [InlineData("register")]
    public void Identify_EverythingElse_IsAnUrl(string arg)
    {
        Assert.Null(Commands.Identify([arg]));
    }

    [Theory]
    [InlineData(new[] { "--register" }, false)]
    [InlineData(new[] { "--register", "--machine" }, true)]
    [InlineData(new[] { "--unregister", "--MACHINE" }, true)]
    [InlineData(new[] { "--machine" }, false)]
    [InlineData(new[] { "--register", "machine" }, false)]
    public void IsMachineScope_OnlyExplicitFlagAfterCommand(string[] args, bool expected)
    {
        Assert.Equal(expected, Commands.IsMachineScope(args));
    }

    [Fact]
    public void Identify_NoArgs_IsNotACommand()
    {
        Assert.Null(Commands.Identify([]));
    }

    [Fact]
    public void Run_TestWithoutUrl_IsUsageError()
    {
        CommandResult result = Commands.Run(Command.Test, ["--test"]);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("--list-profiles", result.Text);
    }

    [Fact]
    public void Run_ListProfiles_MissingFile_IsError()
    {
        CommandResult result = Commands.Run(Command.ListProfiles, ["--list-profiles", @"C:\nope\Local State"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("introuvable", result.Text);
    }

    [Fact]
    public void Run_ListProfiles_SampleFile()
    {
        string sample = Path.Combine(AppContext.BaseDirectory, "TestData", "LocalState.sample.json");

        CommandResult result = Commands.Run(Command.ListProfiles, ["--list-profiles", sample]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Travail", result.Text);
    }

    // --config lui-même n'est pas exécuté ici : il ouvrirait l'éditeur du poste.
    [Fact]
    public void EnsureConfigFile_CreatesTemplate_ThenNeverOverwrites()
    {
        string dir = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
        try
        {
            string path = Commands.EnsureConfigFile(dir);
            Assert.True(File.Exists(path));

            File.WriteAllText(path, "{ not json");
            Assert.Equal(path, Commands.EnsureConfigFile(dir));
            Assert.Equal("{ not json", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void DescribeConfigState_ValidAndInvalid()
    {
        string file = Path.Combine(Path.GetTempPath(), $"BrowserRouterTests-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """{ "rules": [ { "process": "a.exe", "profile": "P" } ] }""");
            Assert.Contains("JSON valide, 1 règle(s)", Commands.DescribeConfigState(file));

            File.WriteAllText(file, "{ not json");
            Assert.Contains("config illisible", Commands.DescribeConfigState(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void RenderTest_ShowsChainMarksDecisionAndCommand()
    {
        var config = new RouterConfig
        {
            IgnoredParents = ["cmd.exe"],
            Rules = [new Rule { Process = "Postman.exe", Profile = "Profile 2" }],
        };
        ProcessInfo[] chain =
        [
            new(30, "cmd.exe", @"C:\Windows\System32\cmd.exe"),
            new(20, "Postman.exe", @"C:\Apps\Postman.exe"),
            new(10, "explorer.exe", null),
        ];
        const string url = "https://example.com/cb?code=SECRET";
        RouteDecision decision = RuleEngine.Decide(config, chain, url);

        string text = Commands.RenderTest(@"C:\cfg\config.json", config, chain, url, decision, ChromePlan(decision, @"C:\nope\chrome.exe"));

        Assert.Contains("1. cmd.exe(30)  C:\\Windows\\System32\\cmd.exe  (ignoré)", text);
        Assert.Contains("2. Postman.exe(20)  C:\\Apps\\Postman.exe  <- appelant", text);
        Assert.Contains("3. explorer.exe(10)  (chemin inaccessible)", text);
        Assert.Contains("Profil   : Profile 2", text);
        Assert.Contains("Privée   : non", text);
        Assert.DoesNotContain("Log ", text);
        Assert.Contains(@"Commande : C:\nope\chrome.exe ""--profile-directory=Profile 2"" --single-argument https://example.com/cb?code=SECRET", text);
        Assert.Contains("(chrome.exe introuvable)", text);
    }

    [Fact]
    public void RenderTest_Incognito_ShowsFlagInCommand()
    {
        var config = new RouterConfig { Rules = [new Rule { UrlContains = "banque", Incognito = true }] };
        const string url = "https://banque.example.com/";
        RouteDecision decision = RuleEngine.Decide(config, [], url);

        string text = Commands.RenderTest("c", config, [], url, decision, ChromePlan(decision, @"C:\nope\chrome.exe"));

        Assert.Contains("Privée   : oui (--incognito)", text);
        Assert.Contains("--incognito --single-argument https://banque.example.com/", text);
    }

    [Fact]
    public void RenderTest_Firefox_ShowsBrowserAndPrivateWindow()
    {
        var config = new RouterConfig { Rules = [new Rule { UrlContains = "banque", Browser = "firefox", Incognito = true }] };
        const string url = "https://banque.example.com/";
        RouteDecision decision = RuleEngine.Decide(config, [], url);
        var plan = new LaunchPlan(new BrowserTarget("firefox", BrowserType.Firefox, @"C:\nope\firefox.exe"), null, true, null);

        string text = Commands.RenderTest("c", config, [], url, decision, plan);

        Assert.Contains("Navigateur : firefox (firefox)", text);
        Assert.Contains("Privée   : oui (-private-window)", text);
        Assert.Contains("-private-window https://banque.example.com/", text);
        Assert.Contains("(firefox.exe introuvable)", text);
    }

    [Fact]
    public void RenderTest_MissingBrowser_ShowsTheFallback()
    {
        RouterConfig config = ConfigLoader.Parse("""{ "browsers": { "firefox": { "path": "/x/firefox" } } }""");
        const string url = "https://example.com/";
        RouteDecision decision = RuleEngine.Decide(config, [], url);

        string firefoxOnly = Commands.RenderTest("c", config, [], url, decision, ChromePlan(decision, "/x/chrome"), p => p == "/x/firefox");
        string nothing = Commands.RenderTest("c", config, [], url, decision, ChromePlan(decision, "/x/chrome"), _ => false);
        string found = Commands.RenderTest("c", config, [], url, decision, ChromePlan(decision, "/x/chrome"), _ => true);

        Assert.Contains("Repli    : firefox, sans profil (/x/firefox)", firefoxOnly);
        Assert.Contains("Repli    : aucun.", nothing);
        Assert.DoesNotContain("Repli", found);
    }

    [Fact]
    public void RenderTest_Warning_IsShown()
    {
        var config = new RouterConfig();
        RouteDecision decision = RuleEngine.Decide(config, [], "https://x.test/");
        var plan = ChromePlan(decision, "chrome.exe") with { Warning = "navigateur inconnu « netscape »" };

        Assert.Contains("Attention : navigateur inconnu « netscape »", Commands.RenderTest("c", config, [], "https://x.test/", decision, plan));
    }

    [Fact]
    public void Run_ListProfiles_FirefoxIniPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "profiles.ini"), "[Profile0]\nName=perso\nPath=Profiles/x.perso\nDefault=1\n");

            CommandResult result = Commands.Run(Command.ListProfiles, ["--list-profiles", Path.Combine(dir, "profiles.ini")]);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Profils Firefox", result.Text);
            Assert.Contains("perso", result.Text);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RenderTest_NoChain_NoProfile()
    {
        var config = new RouterConfig();
        RouteDecision decision = RuleEngine.Decide(config, [], "mailto:a@example.com");

        string text = Commands.RenderTest("c", config, [], "mailto:a@example.com", decision, ChromePlan(decision, "chrome.exe"));

        Assert.Contains("(aucun)", text);
        Assert.Contains("Profil   : (aucun)", text);
        Assert.Contains("Règle    : non-http", text);
    }
}
