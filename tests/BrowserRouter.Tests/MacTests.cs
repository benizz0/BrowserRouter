using System.Diagnostics;
using System.Runtime.Versioning;
using System.Xml;
using System.Xml.Linq;

namespace BrowserRouter.Tests;

/// <summary>
/// Étape 7b, macOS : bundles, emplacements, modèle de config, Info.plist. Les chemins et les règles sont des fonctions
/// pures, testées sur tout OS ; [MacFact] = vrai système. L'Apple Event est couvert par simulation/macos/e2e.sh.
/// </summary>
public class MacTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // --- Bundles et règles ---

    private static ProcessInfo Process(string path) => new(1, path[(path.LastIndexOf('/') + 1)..], path);

    private static readonly ProcessInfo Slack = Process("/Applications/Slack.app/Contents/MacOS/Slack");
    private static readonly ProcessInfo Code = Process("/Applications/Visual Studio Code.app/Contents/MacOS/Electron");

    private static readonly ProcessInfo SlackHelper =
        Process("/Applications/Slack.app/Contents/Frameworks/Slack Helper.app/Contents/MacOS/Slack Helper");

    [Theory]
    [InlineData("/Applications/Slack.app/Contents/MacOS/Slack", "/Applications/Slack.app", "Slack")]
    [InlineData("/Applications/Slack.app/Contents/Frameworks/Slack Helper.app/Contents/MacOS/Slack Helper", "/Applications/Slack.app", "Slack")]
    [InlineData("/Applications/Visual Studio Code.app/Contents/MacOS/Electron", "/Applications/Visual Studio Code.app", "Visual Studio Code")]
    [InlineData("/usr/bin/open", null, null)]
    [InlineData("/opt/my.app/tool", null, null)]
    [InlineData(@"C:\Tools\X.app\Contents\x.exe", null, null)]
    [InlineData(null, null, null)]
    public void Bundle_IsReadFromThePath(string? path, string? bundle, string? app)
    {
        var process = new ProcessInfo(1, "x", path);

        Assert.Equal(bundle, process.BundlePath);
        Assert.Equal(app, process.AppName);
    }

    [Theory]
    [InlineData("Slack")]
    [InlineData("slack")]
    [InlineData("Slack.app")]
    [InlineData("/Applications/Slack.app")]
    [InlineData("/applications/slack.app/")]
    [InlineData("/Applications/Slack.app/Contents/MacOS/Slack")]
    public void MatchesProcess_Application(string pattern)
    {
        Assert.True(RuleEngine.MatchesProcess(pattern, Slack));
    }

    [Theory]
    [InlineData("Visual Studio Code", true)]
    [InlineData("Electron", true)]
    [InlineData("Code", false)]
    [InlineData("Visual Studio Code.exe", false)]
    [InlineData("/Applications/Code.app", false)]
    public void MatchesProcess_ExecutableNamedDifferently(string pattern, bool expected)
    {
        Assert.Equal(expected, RuleEngine.MatchesProcess(pattern, Code));
    }

    [Fact]
    public void MatchesProcess_HelperProcess_BelongsToItsApplication()
    {
        Assert.True(RuleEngine.MatchesProcess("Slack", SlackHelper));
        Assert.True(RuleEngine.MatchesProcess("Slack Helper", SlackHelper));
    }

    [Fact]
    public void Decide_OpenFromATerminal_CallerIsTheTerminal()
    {
        var config = new RouterConfig
        {
            IgnoredParents = [.. RouterConfig.MacIgnoredParents],
            Rules = [new Rule { Process = "Terminal", Profile = "Profile 3" }],
        };
        ProcessInfo[] chain =
        [
            Process("/usr/bin/open"), Process("/bin/zsh"), Process("/usr/bin/login"),
            Process("/System/Applications/Utilities/Terminal.app/Contents/MacOS/Terminal"),
        ];

        Assert.Equal("Profile 3", RuleEngine.Decide(config, chain, "https://example.com/").Profile);
    }

    [Fact]
    public void AppRuleEditor_ExistingRuleByApplicationName_IsUpdatedInPlace()
    {
        const string json = """{ "rules": [ { "process": "Visual Studio Code", "browser": "chrome" } ] }""";

        string result = AppRuleEditor.Apply(json, Code.Path!, new RouteTarget { Browser = "edge" });

        Assert.Equal("""{ "rules": [ { "process": "Visual Studio Code", "browser": "edge" } ] }""", result);
    }

    // --- Emplacements ---

    [Theory]
    [InlineData("Chrome", "Google Chrome.app/Contents/MacOS/Google Chrome")]
    [InlineData("edge", "Microsoft Edge.app/Contents/MacOS/Microsoft Edge")]
    [InlineData("brave", "Brave Browser.app/Contents/MacOS/Brave Browser")]
    [InlineData("firefox", "Firefox.app/Contents/MacOS/firefox")]
    public void BrowserInstallCandidates_SystemThenUser(string name, string relative)
    {
        Assert.Equal(["/Applications/" + relative, "/Users/u/Applications/" + relative],
            PlatformPaths.MacBrowserInstallCandidates(name, "/Users/u"));
    }

    [Fact]
    public void BrowserInstallCandidates_SafariAndUnknown_AreEmpty()
    {
        Assert.Empty(PlatformPaths.MacBrowserInstallCandidates("safari", "/Users/u"));
        Assert.Empty(PlatformPaths.MacBrowserInstallCandidates("vivaldi", "/Users/u"));
    }

    [Theory]
    [InlineData("chrome", "/Users/u/Library/Application Support/Google/Chrome")]
    [InlineData("edge", "/Users/u/Library/Application Support/Microsoft Edge")]
    [InlineData("brave", "/Users/u/Library/Application Support/BraveSoftware/Brave-Browser")]
    [InlineData("firefox", null)]
    [InlineData("vivaldi", null)]
    public void ChromiumUserData(string name, string? expected)
    {
        Assert.Equal(expected, PlatformPaths.MacChromiumUserDataDirectory(name, "/Users/u"));
        Assert.Equal("/Users/u/Library/Application Support/Firefox", PlatformPaths.MacFirefoxDirectory("/Users/u"));
    }

    // --- Modèle de config et Info.plist ---

    private const string ChromePath = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";

    private static string Template => ConfigLoader.DefaultTemplate(ChromePath, ConfigLoader.MacTemplateResourceName);

    [Fact]
    public void Template_DefaultsAndIgnoredParents()
    {
        string raw = ConfigLoader.ReadTemplate(ConfigLoader.MacTemplateResourceName);
        RouterConfig config = ConfigLoader.Parse(Template);

        Assert.Equal(1, raw.Split(ConfigLoader.ChromePathPlaceholder).Length - 1);
        Assert.Equal(ChromePath, config.Browsers["chrome"].Path);
        Assert.Equal(("chrome", "Default"), (config.Default!.Browser, config.Default.Profile));
        Assert.Equal(RouterConfig.MacIgnoredParents, config.IgnoredParents);
        Assert.Empty(config.Rules);
        Assert.DoesNotContain(".exe", raw);
    }

    [Fact]
    public void Template_ExamplesUncommented_AreValid()
    {
        string[] lines = Template.Split('\n');
        int[] examples = lines.Select((l, i) => (l, i)).Where(x => x.l.TrimStart().StartsWith("// { ")).Select(x => x.i).ToArray();
        Assert.Equal(8, examples.Length);
        foreach (int index in examples)
        {
            string[] copy = (string[])lines.Clone();
            copy[index] = copy[index].Replace("// { ", "{ ");
            Assert.Single(ConfigLoader.Parse(string.Join('\n', copy)).Rules);
        }

        RouterConfig all = ConfigLoader.Parse(Template.Replace("// { ", "{ ")
            .Replace("// \"firefox\": {", "\"firefox\": {").Replace("// \"vivaldi\": {", "\"vivaldi\": {"));
        Assert.Equal(8, all.Rules.Count);
        Assert.Equal(3, all.Browsers.Count);
    }

    [Fact]
    public void InfoPlist_IdentifierAndUrlSchemesOnly()
    {
        using XmlReader reader = XmlReader.Create(Path.Combine(AppContext.BaseDirectory, "Info.plist"),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        XElement dict = XDocument.Load(reader).Root!.Element("dict")!;
        XElement Value(string key) => dict.Elements("key").Single(k => k.Value == key).ElementsAfterSelf().First();

        Assert.Equal(AppBundleIdentifier, Value("CFBundleIdentifier").Value);
        Assert.Equal("browserrouter", Value("CFBundleExecutable").Value);
        Assert.Equal("true", Value("LSUIElement").Name.LocalName);
        Assert.Equal(["http", "https"], Value("CFBundleURLTypes").Descendants("array").Single().Elements("string").Select(s => s.Value));
        Assert.DoesNotContain(dict.Elements("key"), k => k.Value == "CFBundleDocumentTypes");
    }

#pragma warning disable CA1416 // constante, sans appel système
    private const string AppBundleIdentifier = AppBundle.Identifier;
#pragma warning restore CA1416

    // --- Vrai système ---

    private const string TerminalApp = "/System/Applications/Utilities/Terminal.app";

    [MacFact]
    public void ConfigDirectory_IsApplicationSupport()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Assert.Equal(Path.Combine(home, "Library/Application Support/BrowserRouter"), PlatformPaths.ConfigDirectory);
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void Describe_CurrentProcess()
    {
        ProcessInfo self = ParentProcessResolver.DescribeMac(Environment.ProcessId)!;

        Assert.Equal(Path.GetFileName(Environment.ProcessPath), self.Name);
        Assert.EndsWith(self.Name, self.Path);
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void SenderChain_ChildThenCurrentProcess()
    {
        using var child = System.Diagnostics.Process.Start(new ProcessStartInfo("/bin/sleep", "5") { UseShellExecute = false })!;
        try
        {
            List<ProcessInfo> chain = ParentProcessResolver.GetSenderChain(child.Id);

            Assert.Equal((child.Id, "sleep"), (chain[0].Pid, chain[0].Name));
            Assert.Equal(Environment.ProcessId, chain[1].Pid);
            Assert.InRange(chain.Count, 2, 1 + ParentProcessResolver.MacMaxDepth);
        }
        finally
        {
            child.Kill();
        }
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void SenderChain_UnknownOrFinishedSender_IsEmpty()
    {
        Assert.Empty(ParentProcessResolver.GetSenderChain(0));
        Assert.Empty(ParentProcessResolver.GetSenderChain(int.MaxValue));
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void Bundle_IdentifierAndExecutable()
    {
        Assert.Equal("com.apple.Terminal", AppBundle.ReadIdentifier(TerminalApp));
        Assert.Equal(TerminalApp + "/Contents/MacOS/Terminal", AppBundle.ReadExecutable(TerminalApp));
        Assert.Null(AppBundle.ReadIdentifier("/nope.app"));
        Assert.Null(AppBundle.FindApplication("invalid.browserrouter.missing"));

        ProcessInfo terminal = Process(TerminalApp + "/Contents/MacOS/Terminal");
        Assert.True(RuleEngine.MatchesProcess("COM.apple.terminal", terminal));
        Assert.False(RuleEngine.MatchesProcess("com.apple.mail", terminal));
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void Register_OutsideTheBundle_ExplainsWithoutThrowing()
    {
        CommandResult outside = Commands.Run(Command.Register, ["--register"]);
        CommandResult machine = Commands.Run(Command.Register, ["--register", "--machine"]);

        Assert.Equal((1, 1), (outside.ExitCode, machine.ExitCode));
        Assert.Contains("BrowserRouter.app", outside.Text);
        Assert.Contains("--machine", machine.Text);
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void SetApp_Application_UsesItsExecutable()
    {
        string config = Path.Combine(_root, "config");
        string folder = Path.Combine(_root, "Folder");
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(folder);

        Assert.Equal(0, Commands.SetApp(["--set-app", TerminalApp + "/", "edge", "--profile", "Profile 2"], config).ExitCode);
        Assert.Equal(1, Commands.SetApp(["--set-app", folder, "edge"], config).ExitCode);
        Assert.Contains("introuvable", Commands.SetApp(["--set-app", "/nope.app", "edge"], config).Text);

        Rule rule = Assert.Single(ConfigLoader.Parse(File.ReadAllText(Path.Combine(config, ConfigLoader.FileName))).Rules);
        Assert.Equal(("Terminal", "edge", "Profile 2"), (rule.Process, rule.Browser, rule.Profile));
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void IsLaunchable_NeedsAnExecutableFile()
    {
        Directory.CreateDirectory(_root);
        string plain = Path.Combine(_root, "Google Chrome");
        File.WriteAllBytes(plain, []);

        Assert.False(PlatformPaths.IsLaunchable(plain));
        Assert.False(PlatformPaths.IsLaunchable(TerminalApp));
        File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.True(PlatformPaths.IsLaunchable(plain));
    }
}
