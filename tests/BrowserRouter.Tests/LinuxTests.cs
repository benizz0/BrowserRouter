using System.Diagnostics;
using System.Runtime.Versioning;
using LinuxEnvironment = BrowserRouter.PlatformPaths.LinuxEnvironment;

namespace BrowserRouter.Tests;

/// <summary>
/// Étape 6b, Linux : /proc, emplacements des navigateurs et des profils, modèle de config.
/// L'analyse et les chemins sont des fonctions pures, testées sur tout OS ; [LinuxFact] = vrai système.
/// </summary>
public class LinuxTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // --- /proc/<pid>/stat ---

    /// <summary>Ligne de /proc/&lt;pid&gt;/stat : 52 champs, démarrage au 22e.</summary>
    private static string Stat(string comm, int parentPid, ulong startTime) =>
        $"1234 ({comm}) S {parentPid} 1234 1234 0 -1 4194560 100 0 0 0 1 2 0 0 20 0 1 0 {startTime} 1000 100 "
        + string.Join(' ', Enumerable.Repeat("0", 30));

    [Theory]
    [InlineData("bash")]
    [InlineData("Web Content")]
    [InlineData("a) S 99 (b")]
    [InlineData(")")]
    [InlineData("((x))")]
    public void ParseStat_NameWithSpacesAndParentheses(string comm)
    {
        ParentProcessResolver.LinuxStat? stat = ParentProcessResolver.ParseStat(Stat(comm, 42, 98765));

        Assert.Equal(new ParentProcessResolver.LinuxStat(42, 98765), stat);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1234 (bash S 42")]
    [InlineData("1234 (bash) S 42")]
    [InlineData("1234 (bash) S x 1 1 0 -1 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0")]
    public void ParseStat_UnexpectedText_IsNull(string text)
    {
        Assert.Null(ParentProcessResolver.ParseStat(text));
    }

    [Theory]
    [InlineData("/usr/lib/firefox/firefox (deleted)", "/usr/lib/firefox/firefox")]
    [InlineData("/usr/bin/code", "/usr/bin/code")]
    public void TrimDeleted(string link, string expected)
    {
        Assert.Equal(expected, ParentProcessResolver.TrimDeleted(link));
    }

    [Theory]
    [InlineData("dash", "xdg-open", "xdg-open")]
    [InlineData("code", "code", null)]
    [InlineData("gnome-terminal-server", "gnome-terminal-", null)]
    [InlineData("dash", null, null)]
    public void DistinctCommand_OnlyWhenItNamesSomethingElse(string name, string? comm, string? expected)
    {
        Assert.Equal(expected, ParentProcessResolver.DistinctCommand(name, comm));
    }

    [Theory]
    [InlineData("xdg-open", true)]
    [InlineData("XDG-OPEN", true)]
    [InlineData("dash", true)]
    [InlineData("/usr/bin/dash", true)]
    [InlineData("xdg", false)]
    public void MatchesProcess_ScriptByCommandName(string pattern, bool expected)
    {
        Assert.Equal(expected, RuleEngine.MatchesProcess(pattern, new ProcessInfo(1, "dash", "/usr/bin/dash", "xdg-open")));
    }

    [Fact]
    public void MatchesProcess_TruncatedCommand_MatchesFullName()
    {
        var launcher = new ProcessInfo(1, "dash", "/usr/bin/dash", "gio-launch-desk");

        Assert.True(RuleEngine.MatchesProcess("gio-launch-desktop", launcher));
        Assert.False(RuleEngine.MatchesProcess("gio-launch-other", new ProcessInfo(1, "dash", null, "gio-launch")));
        Assert.Equal("dash[gio-launch-desk](1)", launcher.ToString());
    }

    [Fact]
    public void IgnoredParents_XdgOpenAlone_SkipsTheScript()
    {
        var config = new RouterConfig
        {
            IgnoredParents = ["xdg-open"],
            Rules = [new Rule { Process = "code", Profile = "Profile 3" }],
        };
        ProcessInfo[] chain = [new(30, "dash", "/usr/bin/dash", "xdg-open"), new(20, "code", "/usr/share/code/code")];

        RouteDecision decision = RuleEngine.Decide(config, chain, "https://example.com/");

        Assert.Equal(20, decision.Caller?.Pid);
        Assert.Equal("Profile 3", decision.Profile);
    }

    // --- Navigateurs ---

    private static readonly LinuxEnvironment Env = new("/home/u", "/home/u/.config", "/usr/local/bin:/usr/bin::.:bin:/usr/bin");

    [Fact]
    public void BrowserCandidates_Path_ThenLocations_ThenFlatpak()
    {
        Assert.Equal(
        [
            "/usr/local/bin/google-chrome", "/usr/bin/google-chrome",
            "/usr/local/bin/google-chrome-stable", "/usr/bin/google-chrome-stable",
            "/opt/google/chrome/chrome",
            "/var/lib/flatpak/exports/bin/com.google.Chrome",
            "/home/u/.local/share/flatpak/exports/bin/com.google.Chrome",
        ], PlatformPaths.LinuxBrowserCandidates("Chrome", Env));
    }

    [Theory]
    [InlineData("edge", "microsoft-edge", "/opt/microsoft/msedge/msedge", "com.microsoft.Edge")]
    [InlineData("brave", "brave-browser", "/opt/brave.com/brave/brave", "com.brave.Browser")]
    [InlineData("firefox", "firefox", "/usr/bin/firefox", "org.mozilla.firefox")]
    public void BrowserCandidates_PerBrowser(string name, string command, string location, string flatpakId)
    {
        List<string> candidates = PlatformPaths.LinuxBrowserCandidates(name, Env).ToList();
        string[] install = PlatformPaths.LinuxBrowserInstallCandidates(name, Env);

        Assert.Equal("/usr/local/bin/" + command, candidates[0]);
        Assert.Equal(location, install[0]);
        Assert.Equal("/home/u/.local/share/flatpak/exports/bin/" + flatpakId, install[^1]);
        Assert.Equal(install, candidates.Skip(candidates.Count - install.Length));
    }

    [Fact]
    public void BrowserCandidates_RelativeOrEmptyPathEntries_AreIgnored()
    {
        var env = new LinuxEnvironment("/home/u", "/home/u/.config", ":.:bin:./x");

        Assert.All(PlatformPaths.LinuxBrowserCandidates("chrome", env), c => Assert.StartsWith("/", c));
        Assert.Equal(PlatformPaths.LinuxBrowserInstallCandidates("chrome", env), PlatformPaths.LinuxBrowserCandidates("chrome", env));
    }

    [Fact]
    public void BrowserCandidates_UnknownBrowser_IsEmpty()
    {
        Assert.Empty(PlatformPaths.LinuxBrowserCandidates("vivaldi", Env));
        Assert.Empty(PlatformPaths.LinuxBrowserInstallCandidates("vivaldi", Env));
        Assert.Null(PlatformPaths.LinuxChromiumUserDataDirectory("vivaldi", Env, _ => true));
        Assert.Null(PlatformPaths.LinuxChromiumUserDataDirectory("firefox", Env, _ => true));
    }

    /// <summary>Arborescence factice : PATH et dossier personnel sous un dossier temporaire.</summary>
    private LinuxEnvironment FakeTree(params string[] files)
    {
        foreach (string file in files)
        {
            string path = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
        }
        string home = Path.Combine(_root, "home");
        string bin = Path.Combine(_root, "bin");
        // PATH Linux : absolu, "/" en tête. Sous Windows, le dossier temporaire ne l'est pas : arborescence par
        // le dossier personnel seulement.
        return new LinuxEnvironment(home, Path.Combine(home, ".config"), bin.StartsWith('/') ? bin : null);
    }

    [Fact]
    public void FakeTree_FlatpakOnly_IsFound()
    {
        LinuxEnvironment env = FakeTree("home/.local/share/flatpak/exports/bin/com.brave.Browser");

        string found = PlatformPaths.LinuxBrowserCandidates("brave", env).First(File.Exists);

        Assert.EndsWith("/.local/share/flatpak/exports/bin/com.brave.Browser", found);
    }

    [LinuxFact]
    public void FakeTree_PathBeatsFlatpak()
    {
        LinuxEnvironment env = FakeTree("bin/brave", "home/.local/share/flatpak/exports/bin/com.brave.Browser");

        Assert.Equal(Path.Combine(_root, "bin/brave"), PlatformPaths.LinuxBrowserCandidates("brave", env).First(File.Exists));
    }

    [Fact]
    public void ChromiumUserData_NativeFirst_ThenFlatpak()
    {
        Assert.Equal("/home/u/.config/google-chrome",
            PlatformPaths.LinuxChromiumUserDataDirectory("chrome", Env, _ => false));
        Assert.Equal("/home/u/.config/BraveSoftware/Brave-Browser",
            PlatformPaths.LinuxChromiumUserDataDirectory("brave", Env, _ => true));
        Assert.Equal("/home/u/.var/app/com.microsoft.Edge/config/microsoft-edge",
            PlatformPaths.LinuxChromiumUserDataDirectory("edge", Env, d => d.Contains("/.var/app/")));
    }

    [Theory]
    [InlineData(null, "/home/u/.mozilla/firefox")]
    [InlineData("/home/u/.mozilla/firefox", "/home/u/.mozilla/firefox")]
    [InlineData("/home/u/.config/mozilla/firefox", "/home/u/.config/mozilla/firefox")]
    [InlineData("/home/u/snap/firefox/common/.mozilla/firefox", "/home/u/snap/firefox/common/.mozilla/firefox")]
    [InlineData("/home/u/.var/app/org.mozilla.firefox/.mozilla/firefox", "/home/u/.var/app/org.mozilla.firefox/.mozilla/firefox")]
    public void FirefoxDirectory_FirstExisting_ElseNative(string? existing, string expected)
    {
        Assert.Equal(expected, PlatformPaths.LinuxFirefoxDirectory(Env, d => d == existing));
    }

    [Fact]
    public void FakeTree_ChromeAndFirefoxProfiles_FromTestData()
    {
        LinuxEnvironment env = FakeTree();
        string userData = PlatformPaths.LinuxChromiumUserDataDirectory("chrome", env, Directory.Exists)!;
        Directory.CreateDirectory(userData);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "LocalState.sample.json"),
            Path.Combine(userData, ChromeProfiles.LocalStateFileName));
        string firefox = Path.Combine(env.Home, "snap/firefox/common/.mozilla/firefox");
        Directory.CreateDirectory(firefox);
        File.WriteAllText(Path.Combine(firefox, FirefoxProfiles.FileName), "[Profile0]\nName=travail\nPath=abc.travail\nDefault=1\n");

        List<ChromeProfile> chrome = ChromeProfiles.Parse(File.ReadAllText(Path.Combine(userData, ChromeProfiles.LocalStateFileName)));
        string ini = Path.Combine(PlatformPaths.LinuxFirefoxDirectory(env, Directory.Exists), FirefoxProfiles.FileName);

        Assert.NotEmpty(chrome);
        Assert.Equal("Default", chrome[0].Directory);
        Assert.Equal("travail", Assert.Single(FirefoxProfiles.Parse(File.ReadAllText(ini))).Name);
    }

    // --- Règles et modèle ---

    [Theory]
    [InlineData("/usr/share/code/code")]
    [InlineData("/USR/share/code/code")]
    [InlineData("code")]
    public void MatchesProcess_LinuxPathOrName(string pattern)
    {
        Assert.True(RuleEngine.MatchesProcess(pattern, new ProcessInfo(1, "code", "/usr/share/code/code")));
    }

    [Fact]
    public void MatchesProcess_OtherLinuxPath_DoesNotMatch()
    {
        Assert.False(RuleEngine.MatchesProcess("/opt/code/code", new ProcessInfo(1, "code", "/usr/share/code/code")));
    }

    [Theory]
    [InlineData("/opt/Postman/Postman", "Postman")]
    [InlineData(@"C:\Apps\Postman.exe", "Postman.exe")]
    [InlineData("firefox", "firefox")]
    public void ImageName_AnySeparator(string path, string expected)
    {
        Assert.Equal(expected, RuleEngine.ImageName(path));
    }

    [Fact]
    public void AppRuleEditor_LinuxExecutable_RuleByName()
    {
        string result = AppRuleEditor.Apply("{ \"rules\": [] }", "/opt/Postman/Postman", new RouteTarget { Browser = "firefox" });

        Assert.Equal("{ \"rules\": [ { \"process\": \"Postman\", \"browser\": \"firefox\" } ] }", result);
    }

    private static string LinuxTemplate => ConfigLoader.DefaultTemplate("/opt/google/chrome/chrome", ConfigLoader.LinuxTemplateResourceName);

    [Fact]
    public void LinuxTemplate_DefaultsAndIgnoredParents()
    {
        string raw = ConfigLoader.ReadTemplate(ConfigLoader.LinuxTemplateResourceName);
        RouterConfig config = ConfigLoader.Parse(LinuxTemplate);

        Assert.Equal(1, raw.Split(ConfigLoader.ChromePathPlaceholder).Length - 1);
        Assert.Equal("/opt/google/chrome/chrome", config.Browsers["chrome"].Path);
        Assert.Equal(("chrome", "Default"), (config.Default!.Browser, config.Default.Profile));
        Assert.Equal(RouterConfig.LinuxIgnoredParents, config.IgnoredParents);
        Assert.Empty(config.Rules);
        Assert.Contains("Flatpak", raw);
        Assert.DoesNotContain(".exe", raw);
        Assert.DoesNotContain("\\\\", raw);
    }

    [Fact]
    public void LinuxTemplate_AllExamplesUncommented_AreValid()
    {
        RouterConfig config = ConfigLoader.Parse(LinuxTemplate
            .Replace("// { ", "{ ")
            .Replace("// \"firefox\": {", "\"firefox\": {")
            .Replace("// \"vivaldi\": {", "\"vivaldi\": {"));

        Assert.Equal(8, config.Rules.Count);
        Assert.Equal("/opt/MyApp/myapp", config.Rules[3].Process);
        Assert.Equal(3, config.Browsers.Count);
    }

    [Fact]
    public void LinuxTemplate_AnySingleExampleUncommented_IsValid()
    {
        string[] lines = LinuxTemplate.Split('\n');
        int[] examples = lines.Select((l, i) => (l, i)).Where(x => x.l.TrimStart().StartsWith("// { ")).Select(x => x.i).ToArray();
        Assert.Equal(8, examples.Length);
        foreach (int index in examples)
        {
            string[] copy = (string[])lines.Clone();
            copy[index] = copy[index].Replace("// { ", "{ ");
            Assert.Single(ConfigLoader.Parse(string.Join('\n', copy)).Rules);
        }
    }

    [Fact]
    public void PlatformTemplate_IsLinuxOnlyOnLinux()
    {
        Assert.Equal(OperatingSystem.IsLinux() ? ConfigLoader.LinuxTemplateResourceName : ConfigLoader.TemplateResourceName,
            ConfigLoader.PlatformTemplateResourceName);
    }

    // --- Vrai système ---

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void Describe_CurrentProcess_ReadsProcExe()
    {
        ProcessInfo self = ParentProcessResolver.DescribeLinux(Environment.ProcessId);

        Assert.Equal(Environment.ProcessPath, self.Path);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), self.Name);
    }

    [LinuxFact]
    public void GetParent_CurrentProcess_FindsLiveParent()
    {
        ProcessInfo? parent = ParentProcessResolver.GetParent(Environment.ProcessId);

        Assert.NotNull(parent);
        Assert.True(parent.Pid > 0);
        Assert.NotEqual("?", parent.Name);
        using var process = Process.GetProcessById(parent.Pid);
        Assert.False(process.HasExited);
    }

    [LinuxFact]
    public void GetParent_ChildProcess_IsCurrentProcess_AndChainStartsHere()
    {
        using var child = Process.Start(new ProcessStartInfo("sleep", "5") { UseShellExecute = false })!;
        try
        {
            ProcessInfo? parent = ParentProcessResolver.GetParent(child.Id);
            List<ProcessInfo> chain = ParentProcessResolver.GetChain(child.Id, maxDepth: 2);

            Assert.Equal(Environment.ProcessId, parent?.Pid);
            Assert.Equal(Environment.ProcessPath, parent?.Path);
            Assert.Equal(Environment.ProcessId, chain[0].Pid);
            Assert.InRange(chain.Count, 1, 2);
        }
        finally
        {
            child.Kill();
        }
    }

    [LinuxFact]
    public void GetParent_MissingProcess_IsNull()
    {
        Assert.Null(ParentProcessResolver.GetParent(int.MaxValue));
        Assert.Equal(ParentProcessResolver.LinuxMaxDepth, ParentProcessResolver.PlatformMaxDepth);
    }

    [LinuxFact]
    public void PlatformPaths_UseXdgConfigHome()
    {
        string configHome = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

        Assert.Equal(Path.Combine(configHome, "BrowserRouter"), PlatformPaths.ConfigDirectory);
        Assert.StartsWith("/", PlatformPaths.ChromiumUserDataDirectory("chrome"));
        Assert.EndsWith("/firefox/profiles.ini", FirefoxProfiles.DefaultProfilesIniPath);
        Assert.Equal("/opt/google/chrome/chrome", PlatformPaths.BrowserInstallCandidates("chrome")[0]);
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void Describe_ShebangScript_KeepsScriptNameAsCommand()
    {
        Directory.CreateDirectory(_root);
        string script = Path.Combine(_root, "my-opener");
        File.WriteAllText(script, "#!/bin/sh\nsleep 5\ntrue\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var child = Process.Start(new ProcessStartInfo(script) { UseShellExecute = false })!;
        try
        {
            Thread.Sleep(200);
            ProcessInfo info = ParentProcessResolver.DescribeLinux(child.Id);

            Assert.NotEqual("my-opener", info.Name); // image : l'interpréteur (dash, bash…)
            Assert.Equal("my-opener", info.Command);
            Assert.True(RuleEngine.MatchesProcess("my-opener", info));
        }
        finally
        {
            child.Kill();
        }
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void IsLaunchable_Linux_NeedsAnExecutableTarget()
    {
        Directory.CreateDirectory(_root);
        string plain = Path.Combine(_root, "google-chrome");
        string dangling = Path.Combine(_root, "brave");
        File.WriteAllBytes(plain, []);
        File.CreateSymbolicLink(dangling, Path.Combine(_root, "missing"));

        Assert.False(PlatformPaths.IsLaunchable(plain));
        Assert.False(PlatformPaths.IsLaunchable(dangling));
        File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.True(PlatformPaths.IsLaunchable(plain));
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void ResolveLinuxBinary_FollowsLinkToElfOnly()
    {
        Directory.CreateDirectory(_root);
        string script = Path.Combine(_root, "app.sh");
        File.WriteAllText(script, "#!/bin/sh\n");
        string toElf = Path.Combine(_root, "zeditor");
        string toScript = Path.Combine(_root, "app");
        File.CreateSymbolicLink(toElf, Environment.ProcessPath!);
        File.CreateSymbolicLink(toScript, script);

        Assert.Equal(new FileInfo(Environment.ProcessPath!).ResolveLinkTarget(true)?.FullName ?? Environment.ProcessPath,
            Commands.ResolveLinuxBinary(toElf));
        Assert.Equal(toScript, Commands.ResolveLinuxBinary(toScript));
        Assert.Equal(script, Commands.ResolveLinuxBinary(script));
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void SetApp_Linux_NeedsAnExecutable()
    {
        string config = Path.Combine(_root, "config");
        string app = Path.Combine(_root, "postman");
        Directory.CreateDirectory(config);
        File.WriteAllBytes(app, []);

        CommandResult refused = Commands.SetApp(["--set-app", app, "edge"], config);
        File.SetUnixFileMode(app, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        CommandResult accepted = Commands.SetApp(["--set-app", app, "edge"], config);

        Assert.Equal(1, refused.ExitCode);
        Assert.Contains("exécutable", refused.Text);
        Assert.Equal(0, accepted.ExitCode);
        Rule rule = Assert.Single(ConfigLoader.Parse(File.ReadAllText(Path.Combine(config, ConfigLoader.FileName))).Rules);
        Assert.Equal(("postman", "edge"), (rule.Process, rule.Browser));
    }
}
