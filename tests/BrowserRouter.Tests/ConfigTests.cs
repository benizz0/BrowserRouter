namespace BrowserRouter.Tests;

public class ConfigTests
{
    [Fact]
    public void Parse_SampleConfig_WithCommentsAndTrailingCommas()
    {
        const string json = """
            {
              // commentaire toléré
              "chromePath": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe",
              "defaultProfile": "Default",
              "ignoredParents": ["cmd.exe"],
              "rules": [
                { "process": "Postman.exe", "profile": "Profile 2" },
                { "Process": "Code.exe", "PROFILE": "Profile 3" },
              ],
            }
            """;

        RouterConfig config = ConfigLoader.Parse(json);

        Assert.Equal(@"C:\Program Files\Google\Chrome\Application\chrome.exe", config.ChromePath);
        Assert.Equal("Default", config.DefaultProfile);
        Assert.Equal(2, config.Rules.Count);
        Assert.Equal("Postman.exe", config.Rules[0].Process);
        Assert.Equal("Profile 3", config.Rules[1].Profile);
    }

    [Fact]
    public void Parse_IgnoredParentsAndUrlContains()
    {
        const string json = """
            {
              "ignoredParents": ["cmd.exe", "", null, "node.exe"],
              "rules": [ { "process": "Code.exe", "urlContains": "github.com", "profile": "Profile 3" } ]
            }
            """;

        RouterConfig config = ConfigLoader.Parse(json);

        Assert.Equal(new[] { "cmd.exe", "node.exe" }, config.IgnoredParents);
        Assert.Equal("github.com", config.Rules[0].UrlContains);
    }

    [Fact]
    public void Parse_MissingIgnoredParents_UsesDefaults()
    {
        Assert.Equal(RouterConfig.DefaultIgnoredParents(), ConfigLoader.Parse("{}").IgnoredParents);
        string[] expected = OperatingSystem.IsLinux() ? RouterConfig.LinuxIgnoredParents
            : OperatingSystem.IsMacOS() ? RouterConfig.MacIgnoredParents
            : RouterConfig.WindowsIgnoredParents;
        Assert.Equal(expected, ConfigLoader.Parse("{}").IgnoredParents);
        Assert.Equal(new[] { "cmd.exe", "rundll32.exe", "explorer.exe" }, RouterConfig.WindowsIgnoredParents);
    }

    [Fact]
    public void Parse_EmptyIgnoredParents_StaysEmpty()
    {
        Assert.Empty(ConfigLoader.Parse("""{ "ignoredParents": [] }""").IgnoredParents);
    }

    [Fact]
    public void Parse_NullRules_BecomesEmptyList()
    {
        Assert.Empty(ConfigLoader.Parse("""{ "rules": null }""").Rules);
    }

    [Fact]
    public void Parse_MissingDefaultProfile_KeepsDefault()
    {
        Assert.Equal("Default", ConfigLoader.Parse("{}").DefaultProfile);
    }

    [Fact]
    public void Parse_InvalidJson_Throws()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ConfigLoader.Parse("{ not json"));
    }

    [Fact]
    public void Serialize_RoundTrips_InCamelCase()
    {
        var config = new RouterConfig
        {
            ChromePath = @"C:\chrome.exe",
            Rules = [new Rule { Process = "Postman.exe", Profile = "Profile 2" }],
        };

        string json = ConfigLoader.Serialize(config);
        RouterConfig back = ConfigLoader.Parse(json);

        Assert.Contains("\"chromePath\"", json);
        Assert.Contains("\"rules\"", json);
        Assert.Equal("Profile 2", back.Rules.Single().Profile);
    }

    private const string ChromeWithAccents = @"C:\Program Files\Google\Chrome Éd\Application\chrome.exe";

    [Fact]
    public void TemplateResource_IsEmbedded_WithSingleChromePathPlaceholder()
    {
        string raw = ConfigLoader.ReadTemplate();

        Assert.StartsWith("{", raw);
        Assert.Equal(1, raw.Split(ConfigLoader.ChromePathPlaceholder).Length - 1);
        // Le modèle brut reste un JSON valide (le marqueur est une simple chaîne).
        Assert.Equal(ConfigLoader.ChromePathPlaceholder, ConfigLoader.Parse(raw).Browsers["chrome"].Path);
    }

    [Fact]
    public void DefaultTemplate_ReplacesPlaceholder_AndEscapesPath()
    {
        string template = ConfigLoader.DefaultTemplate(@"C:\A ""quoted"" dir\chrome.exe");

        Assert.DoesNotContain(ConfigLoader.ChromePathPlaceholder, template);
        Assert.Equal(@"C:\A ""quoted"" dir\chrome.exe", ConfigLoader.Parse(template).Browsers["chrome"].Path);
    }

    [Fact]
    public void DefaultTemplate_ParsesToDefaults_WithNoActiveRule()
    {
        RouterConfig config = ConfigLoader.Parse(ConfigLoader.DefaultTemplate(ChromeWithAccents));

        Assert.Equal(ChromeWithAccents, config.Browsers["chrome"].Path);
        Assert.Equal("Default", RuleEngine.DefaultTarget(config).Profile);
        Assert.Equal(new[] { "cmd.exe", "rundll32.exe", "explorer.exe" }, config.IgnoredParents);
        Assert.Empty(config.Rules);
    }

    [Fact]
    public void DefaultTemplate_ContainsCommentedExamples_AndHelp()
    {
        string template = ConfigLoader.DefaultTemplate(ChromeWithAccents);

        Assert.Contains("""// { "process": "Postman.exe", "profile": "Profile 2" },""", template);
        Assert.Contains("""// { "urlContains": "login.microsoftonline.com", "profile": "Profile 5" }""", template);
        Assert.Contains("browserrouter --list-profiles", template);
        Assert.Contains("chrome://version", template);
        Assert.Contains("browserrouter --test", template);
    }

    [Fact]
    public void DefaultTemplate_AllExamplesUncommented_IsValid()
    {
        string template = ConfigLoader.DefaultTemplate(ChromeWithAccents).Replace("// { ", "{ ");

        RouterConfig config = ConfigLoader.Parse(template);

        Assert.Equal(8, config.Rules.Count);
        Assert.Equal("/admin", config.Rules[0].UrlContains);
        Assert.Equal(@"C:\Tools\MyApp\MyApp.exe", config.Rules[3].Process);
        Assert.Equal("edge", config.Rules[4].Browser);
        Assert.Equal("edge", config.Rules[5].Browser);
        Assert.Null(config.Rules[5].Profile);
        Assert.Equal("firefox", config.Rules[6].Browser);
        Assert.True(config.Rules[6].Incognito);
        Assert.Null(config.Rules[6].Profile);
        Assert.Null(config.Rules[7].Process);
        Assert.Null(config.Rules[7].Browser);
    }

    [Fact]
    public void DefaultTemplate_DefaultTargetAndBrowsers()
    {
        RouterConfig config = ConfigLoader.Parse(ConfigLoader.DefaultTemplate(ChromeWithAccents));

        Assert.NotNull(config.Default);
        Assert.Equal("chrome", config.Default!.Browser);
        Assert.Equal("Default", config.Default.Profile);
        Assert.False(config.Default.Incognito);
        Assert.Equal(ChromeWithAccents, config.Browsers["CHROME"].Path);
        Assert.Single(config.Browsers);
    }

    [Fact]
    public void DefaultTemplate_CommentedBrowsersUncommented_IsValid()
    {
        string template = ConfigLoader.DefaultTemplate(ChromeWithAccents)
            .Replace("// \"firefox\": {", "\"firefox\": {")
            .Replace("// \"vivaldi\": {", "\"vivaldi\": {");

        RouterConfig config = ConfigLoader.Parse(template);

        Assert.Equal(3, config.Browsers.Count);
        Assert.Equal("firefox", config.Browsers["firefox"].Type);
        Assert.Equal("chrome", config.Browsers["vivaldi"].Type);
    }

    [Fact]
    public void Parse_LegacyConfig_StillWorks()
    {
        RouterConfig config = ConfigLoader.Parse("""
            { "chromePath": "C:\\c\\chrome.exe", "defaultProfile": "Profile 9", "rules": [ { "process": "a.exe", "profile": "P" } ] }
            """);

        Assert.Null(config.Default);
        Assert.Empty(config.Browsers);
        Assert.Equal("Profile 9", RuleEngine.DefaultTarget(config).Profile);
        Assert.Null(RuleEngine.DefaultTarget(config).Browser);
    }

    [Fact]
    public void Parse_DefaultObject_AllFieldsOptional()
    {
        RouterConfig config = ConfigLoader.Parse("""{ "default": {} }""");

        Assert.NotNull(config.Default);
        Assert.Null(config.Default!.Browser);
        Assert.Null(config.Default.Profile);
        Assert.False(config.Default.Incognito);
    }

    [Fact]
    public void Parse_Incognito_DefaultsToFalse()
    {
        RouterConfig config = ConfigLoader.Parse("""
            { "rules": [ { "urlContains": "a", "incognito": true }, { "urlContains": "b", "profile": "P" } ] }
            """);

        Assert.True(config.Rules[0].Incognito);
        Assert.False(config.Rules[1].Incognito);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(7)]
    public void DefaultTemplate_AnySingleExampleUncommented_IsValid(int index)
    {
        string[] lines = ConfigLoader.DefaultTemplate(ChromeWithAccents).Split('\n');
        int[] exampleLines = lines.Select((l, i) => (l, i)).Where(x => x.l.TrimStart().StartsWith("// { ")).Select(x => x.i).ToArray();
        int target = exampleLines[index];
        lines[target] = lines[target].Replace("// { ", "{ ");

        RouterConfig config = ConfigLoader.Parse(string.Join('\n', lines));

        Assert.Single(config.Rules);
    }

    [Fact]
    public void LoadOrCreate_WritesTemplateWhenMissing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
        try
        {
            RouterConfig config = ConfigLoader.LoadOrCreate(dir);

            string written = File.ReadAllText(Path.Combine(dir, ConfigLoader.FileName));
            Assert.Contains("// { \"process\": \"", written); // modèle de l'OS courant (Postman.exe, postman)
            Assert.Equal(ConfigLoader.DefaultTemplate(config.Browsers["chrome"].Path!, ConfigLoader.PlatformTemplateResourceName), written);
            Assert.Empty(config.Rules);
            Assert.False(string.IsNullOrEmpty(config.Browsers["chrome"].Path));
            Assert.Equal(config.Browsers["chrome"].Path, ConfigLoader.LoadOrCreate(dir).Browsers["chrome"].Path);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
