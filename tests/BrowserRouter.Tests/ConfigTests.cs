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
        Assert.Equal(new[] { "cmd.exe", "rundll32.exe", "explorer.exe" }, ConfigLoader.Parse("{}").IgnoredParents);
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

    [Fact]
    public void LoadOrCreate_WritesTemplateWhenMissing()
    {
        string dir = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
        try
        {
            RouterConfig config = ConfigLoader.LoadOrCreate(dir);

            Assert.True(File.Exists(Path.Combine(dir, ConfigLoader.FileName)));
            Assert.Empty(config.Rules);
            Assert.False(string.IsNullOrEmpty(config.ChromePath));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
