using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace BrowserRouter.Tests;

public class AppRuleEditorTests
{
    private const string Postman = @"C:\Apps\Postman\Postman.exe";

    private static RouteTarget Target(string browser, string? profile = null, bool incognito = false) =>
        new() { Browser = browser, Profile = profile, Incognito = incognito };

    private static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

    [Fact]
    public void Insert_InTemplate_KeepsEveryCommentAndAddsRuleBeforeClosingBracket()
    {
        string template = ConfigLoader.DefaultTemplate(@"C:\Chrome\chrome.exe");

        string result = AppRuleEditor.Apply(template, Postman, Target("edge", "Profile 2"));

        // Toutes les lignes d'origine sont là, dans le même ordre ; une seule ligne ajoutée.
        string[] before = Lines(template);
        string[] after = Lines(result);
        Assert.Equal(before.Length + 1, after.Length);
        int added = Array.FindIndex(after, l => l.Contains("\"Postman.exe\"") && !l.TrimStart().StartsWith("//"));
        Assert.Equal("    { \"process\": \"Postman.exe\", \"browser\": \"edge\", \"profile\": \"Profile 2\" }", after[added]);
        Assert.Equal(before, after.Where((_, i) => i != added));
        Assert.Equal("  ]", after[added + 1]);

        Rule rule = Assert.Single(ConfigLoader.Parse(result).Rules);
        Assert.Equal(("Postman.exe", "edge", "Profile 2", false), (rule.Process, rule.Browser, rule.Profile, rule.Incognito));
    }

    [Fact]
    public void Insert_AfterExistingRules_AddsCommaAndKeepsIndentAndLineEndings()
    {
        string json = "{\r\n  \"rules\": [\r\n    { \"process\": \"Code.exe\", \"profile\": \"Profile 3\" } // éditeur\r\n  ]\r\n}\r\n";

        string result = AppRuleEditor.Apply(json, Postman, Target("chrome", incognito: true));

        Assert.Equal(
            "{\r\n  \"rules\": [\r\n    { \"process\": \"Code.exe\", \"profile\": \"Profile 3\" }, // éditeur\r\n" +
            "    { \"process\": \"Postman.exe\", \"browser\": \"chrome\", \"incognito\": true }\r\n  ]\r\n}\r\n",
            result);
    }

    [Fact]
    public void Insert_ExistingTrailingComma_IsNotDoubled()
    {
        string json = "{\n  \"rules\": [\n    { \"process\": \"Code.exe\" },\n  ]\n}";

        string result = AppRuleEditor.Apply(json, Postman, Target("edge"));

        Assert.Equal("{\n  \"rules\": [\n    { \"process\": \"Code.exe\" },\n    { \"process\": \"Postman.exe\", \"browser\": \"edge\" }\n  ]\n}", result);
    }

    [Theory]
    [InlineData("{ \"rules\": [] }", "{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"edge\" } ] }")]
    [InlineData("{ \"rules\": [ { \"process\": \"a.exe\" } ] }", "{ \"rules\": [ { \"process\": \"a.exe\" }, { \"process\": \"Postman.exe\", \"browser\": \"edge\" } ] }")]
    [InlineData("{}", "{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"edge\" } ] }")]
    public void Insert_CompactJson_StaysOnOneLine(string json, string expected)
    {
        Assert.Equal(expected, AppRuleEditor.Apply(json, Postman, Target("edge")));
    }

    [Fact]
    public void Insert_NoRulesProperty_AddsItAfterLastMember()
    {
        string json = "{\n  // réglages\n  \"default\": { \"browser\": \"chrome\" }\n}\n";

        string result = AppRuleEditor.Apply(json, Postman, Target("edge"));

        Assert.Equal("{\n  // réglages\n  \"default\": { \"browser\": \"chrome\" },\n  \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"edge\" } ]\n}\n", result);
    }

    [Theory]
    [InlineData("Postman.exe")]
    [InlineData("postman")]
    [InlineData(@"C:\\Apps\\Postman\\Postman.exe")]
    public void Update_ReplacesManagedRuleInPlace_KeepingItsProcessValue(string process)
    {
        string json = $$"""
            {
              // mes règles
              "rules": [
                { "process": "Code.exe", "profile": "Profile 3" },
                { "process": "{{process}}", "profile": "Profile 1" }, // à changer
                { "urlContains": "intranet", "browser": "edge" }
              ]
            }
            """;

        string result = AppRuleEditor.Apply(json, Postman, Target("firefox", "work", incognito: true));

        string expected = json.Replace(
            $$"""{ "process": "{{process}}", "profile": "Profile 1" }""",
            $$"""{ "process": "{{process}}", "profile": "work", "browser": "firefox", "incognito": true }""");
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Update_MultilineRule_KeepsItsCommentsAndLayout()
    {
        string json = """
            {
              "rules": [
                {
                  "process": "Postman.exe", // appli de test
                  /* profil imposé par l'équipe */
                  "profile": "Profile 1",
                  "incognito": true // à revoir
                }
              ]
            }
            """;

        string result = AppRuleEditor.Apply(json, Postman, Target("edge", "Profile 2"));

        Assert.Equal("""
            {
              "rules": [
                {
                  "process": "Postman.exe", // appli de test
                  /* profil imposé par l'équipe */
                  "profile": "Profile 2",
                  "browser": "edge"
                }
              ]
            }
            """, result);
    }

    [Fact]
    public void Update_RemovesProfileAndIncognitoNotRequested()
    {
        string json = "{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"edge\", \"profile\": \"P\", \"incognito\": true } ] }";

        string result = AppRuleEditor.Apply(json, Postman, Target("chrome"));

        Assert.Equal("{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"chrome\" } ] }", result);
    }

    [Fact]
    public void Update_SameTarget_LeavesTextUnchanged()
    {
        string json = "{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"edge\" } ] }";

        Assert.Same(json, AppRuleEditor.Apply(json, Postman, Target("edge")));
    }

    [Fact]
    public void UrlContainsRules_AreNeverTouched()
    {
        string json = """
            {
              "rules": [
                { "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 6" }
              ]
            }
            """;

        string inserted = AppRuleEditor.Apply(json, Postman, Target("edge"));
        Assert.Contains("""{ "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 6" },""", inserted);
        Assert.Equal(2, ConfigLoader.Parse(inserted).Rules.Count);

        // --none sans règle gérée : rien ne change.
        Assert.Same(json, AppRuleEditor.Apply(json, Postman, null));
        // --none avec règle gérée : seule celle-ci disparaît.
        Assert.Equal(json, AppRuleEditor.Apply(inserted, Postman, null));
    }

    [Fact]
    public void Update_OtherExeWithSameNameByPath_IsNotManaged()
    {
        string json = """{ "rules": [ { "process": "D:\\Other\\Postman.exe", "profile": "P" } ] }""";

        string result = AppRuleEditor.Apply(json, Postman, Target("edge"));

        Assert.Equal(2, ConfigLoader.Parse(result).Rules.Count);
    }

    [Fact]
    public void Remove_MiddleRule_RemovesItsLine()
    {
        string json = "{\n  \"rules\": [\n    { \"process\": \"a.exe\" },\n    { \"process\": \"Postman.exe\", \"browser\": \"edge\" },\n    { \"process\": \"b.exe\" }\n  ]\n}";

        string result = AppRuleEditor.Apply(json, Postman, null);

        Assert.Equal("{\n  \"rules\": [\n    { \"process\": \"a.exe\" },\n    { \"process\": \"b.exe\" }\n  ]\n}", result);
    }

    [Fact]
    public void Remove_LastRule_RemovesPreviousCommaButKeepsComments()
    {
        string json = "{\r\n  \"rules\": [\r\n    { \"process\": \"a.exe\" }, // garder\r\n    { \"process\": \"Postman.exe\", \"browser\": \"edge\" }\r\n    // { \"process\": \"exemple.exe\" }\r\n  ]\r\n}";

        string result = AppRuleEditor.Apply(json, Postman, null);

        Assert.Equal("{\r\n  \"rules\": [\r\n    { \"process\": \"a.exe\" } // garder\r\n    // { \"process\": \"exemple.exe\" }\r\n  ]\r\n}", result);
    }

    [Theory]
    [InlineData("{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"edge\" } ] }", "{ \"rules\": [ ] }")]
    [InlineData("{ \"rules\": [ { \"process\": \"Postman.exe\" }, { \"process\": \"b.exe\" } ] }", "{ \"rules\": [ { \"process\": \"b.exe\" } ] }")]
    [InlineData("{ \"rules\": [ { \"process\": \"a.exe\" }, { \"process\": \"Postman.exe\" } ] }", "{ \"rules\": [ { \"process\": \"a.exe\" } ] }")]
    public void Remove_CompactJson(string json, string expected)
    {
        Assert.Equal(expected, AppRuleEditor.Apply(json, Postman, null));
    }

    [Fact]
    public void Remove_OnlyFirstManagedRule()
    {
        string json = "{ \"rules\": [ { \"process\": \"Postman\" }, { \"process\": \"Postman.exe\", \"profile\": \"x\" } ] }";

        Assert.Equal("{ \"rules\": [ { \"process\": \"Postman.exe\", \"profile\": \"x\" } ] }", AppRuleEditor.Apply(json, Postman, null));
    }

    [Fact]
    public void Insert_EscapesSpecialCharacters()
    {
        string result = AppRuleEditor.Apply("{ \"rules\": [] }", @"C:\Apps\My""App.exe", Target("chrome", @"Pro\file"));

        Rule rule = Assert.Single(ConfigLoader.Parse(result).Rules);
        Assert.Equal(("My\"App.exe", @"Pro\file"), (rule.Process, rule.Profile));
    }

    [Theory]
    [InlineData("{ \"rules\": [ ")]
    [InlineData("not json")]
    public void InvalidJson_Throws(string json)
    {
        Assert.ThrowsAny<JsonException>(() => AppRuleEditor.Apply(json, Postman, Target("edge")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"rules\": {} }")]
    public void UnexpectedStructure_Throws(string json)
    {
        Assert.Throws<InvalidDataException>(() => AppRuleEditor.Apply(json, Postman, Target("edge")));
    }
}

[SupportedOSPlatform("windows")]
public class ShellLinkTests
{
    private static readonly byte[] Clsid = new Guid("00021401-0000-0000-c000-000000000046").ToByteArray();

    private static byte[] Header(uint flags)
    {
        var header = new byte[0x4C];
        BitConverter.GetBytes(0x4Cu).CopyTo(header, 0);
        Clsid.CopyTo(header, 4);
        BitConverter.GetBytes(flags).CopyTo(header, 20);
        return header;
    }

    /// <summary>LinkInfo avec LocalBasePath + CommonPathSuffix, en Unicode (en-tête 0x24) ou ANSI (0x1C).</summary>
    private static byte[] LinkInfo(string basePath, string suffix, bool unicode)
    {
        int headerSize = unicode ? 0x24 : 0x1C;
        byte[] Ansi(string s) => [.. Encoding.ASCII.GetBytes(s), 0];
        byte[] Wide(string s) => [.. Encoding.Unicode.GetBytes(s), 0, 0];
        byte[] volumeId = new byte[0x11];
        BitConverter.GetBytes(0x11u).CopyTo(volumeId, 0);
        byte[] ansiBase = unicode ? Ansi("?") : Ansi(basePath);
        byte[] ansiSuffix = unicode ? Ansi("") : Ansi(suffix);

        var body = new List<byte>();
        int volumeOffset = headerSize;
        body.AddRange(volumeId);
        int baseOffset = headerSize + body.Count;
        body.AddRange(ansiBase);
        int suffixOffset = headerSize + body.Count;
        body.AddRange(ansiSuffix);
        int wideBaseOffset = headerSize + body.Count;
        if (unicode)
            body.AddRange(Wide(basePath));
        int wideSuffixOffset = headerSize + body.Count;
        if (unicode)
            body.AddRange(Wide(suffix));

        var header = new List<byte>();
        foreach (int value in new[] { headerSize + body.Count, headerSize, 1, volumeOffset, baseOffset, 0, suffixOffset })
            header.AddRange(BitConverter.GetBytes(value));
        if (unicode)
        {
            header.AddRange(BitConverter.GetBytes(wideBaseOffset));
            header.AddRange(BitConverter.GetBytes(wideSuffixOffset));
        }
        return [.. header, .. body];
    }

    private static byte[] EnvironmentBlock(string target)
    {
        var block = new byte[0x314];
        BitConverter.GetBytes(0x314u).CopyTo(block, 0);
        BitConverter.GetBytes(0xA0000001u).CopyTo(block, 4);
        Encoding.Unicode.GetBytes(target).CopyTo(block, 8 + 260);
        return block;
    }

    private static readonly byte[] IdList = [6, 0, 4, 0, 1, 2, 0, 0]; // IDListSize = 6 : un item de 4 octets + TerminalID

    [WindowsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkInfo_LocalBasePath(bool unicode)
    {
        // HasLinkTargetIDList | HasLinkInfo | HasArguments | IsUnicode
        byte[] arguments = [2, 0, (byte)'-', 0, (byte)'x', 0];
        byte[] lnk = [.. Header(0x1 | 0x2 | 0x20 | 0x80), .. IdList, .. LinkInfo(@"C:\Apps\Postman\", "Postman.exe", unicode), .. arguments, 0, 0, 0, 0];

        Assert.Equal(@"C:\Apps\Postman\Postman.exe", ShellLink.ReadTarget(lnk));
    }

    [WindowsFact]
    public void EnvironmentBlock_WhenNoLinkInfo()
    {
        byte[] lnk = [.. Header(0x1 | 0x80 | 0x200), .. IdList, .. EnvironmentBlock(@"%SystemRoot%\notepad.exe"), 0, 0, 0, 0];

        Assert.Equal(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\notepad.exe"), ShellLink.ReadTarget(lnk));
    }

    [WindowsFact]
    public void IdListOnly_HasNoTarget()
    {
        byte[] lnk = [.. Header(0x1), .. IdList, 0, 0, 0, 0];

        Assert.Null(ShellLink.ReadTarget(lnk));
    }

    [WindowsTheory]
    [InlineData(new byte[] { 1, 2, 3 })]
    [InlineData(new byte[0])]
    public void NotALink_Throws(byte[] data)
    {
        Assert.Throws<InvalidDataException>(() => ShellLink.ReadTarget(data));
    }

    [WindowsFact]
    public void Truncated_Throws()
    {
        byte[] lnk = [.. Header(0x1 | 0x2), .. IdList, .. LinkInfo(@"C:\A\", "a.exe", true).AsSpan(0, 10)];

        Assert.Throws<InvalidDataException>(() => ShellLink.ReadTarget(lnk));
    }

    /// <summary>Raccourci réel créé par le shell Windows (WScript.Shell), pas seulement un fichier synthétique.</summary>
    [WindowsFact]
    public void RealShortcut_CreatedByWindows()
    {
        string directory = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string exe = Path.Combine(directory, "Fake App.exe");
            File.WriteAllBytes(exe, []);
            string lnk = Path.Combine(directory, "Fake App.lnk");
            TestShortcuts.Create(lnk, exe);

            Assert.Equal(exe, ShellLink.ReadTarget(File.ReadAllBytes(lnk)), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

[SupportedOSPlatform("windows")]
internal static class TestShortcuts
{
    /// <summary>Crée un .lnk avec WScript.Shell (COM, réservé aux tests : le routeur n'utilise pas COM).</summary>
    public static void Create(string lnkPath, string target)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic shortcut = shell.CreateShortcut(lnkPath);
        shortcut.TargetPath = target;
        shortcut.Save();
    }
}

public class SetAppCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
    private readonly string _configDirectory;
    private readonly string _exe;

    public SetAppCommandTests()
    {
        _configDirectory = Path.Combine(_directory, "config");
        Directory.CreateDirectory(_configDirectory);
        _exe = Path.Combine(_directory, "Postman.exe");
        File.WriteAllBytes(_exe, []);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_exe, File.GetUnixFileMode(_exe) | UnixFileMode.UserExecute); // Linux : exécutable requis
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string ConfigPath => Path.Combine(_configDirectory, ConfigLoader.FileName);

    private CommandResult Run(params string[] args) => Commands.SetApp(["--set-app", .. args], _configDirectory);

    [Fact]
    public void Identify_SetApp()
    {
        Assert.Equal("SetApp", Commands.Identify(["--set-app", "x"])?.ToString());
        Assert.Equal("SetApp", Commands.Identify(["--SET-APP"])?.ToString());
    }

    [Theory]
    [InlineData("--set-app")]
    [InlineData("--set-app", "a.exe")]
    [InlineData("--set-app", "a.exe", "--profile", "p")]
    [InlineData("--set-app", "a.exe", "edge", "--profile")]
    [InlineData("--set-app", "a.exe", "edge", "--profile", "a", "--profile", "b")]
    [InlineData("--set-app", "a.exe", "edge", "--incognito", "--incognito")]
    [InlineData("--set-app", "a.exe", "edge", "extra")]
    [InlineData("--set-app", "a.exe", "--none", "edge")]
    public void ParseSetApp_Invalid(params string[] args)
    {
        Assert.Null(Commands.ParseSetApp(args));
    }

    [Fact]
    public void ParseSetApp_Valid()
    {
        Commands.SetAppRequest? request = Commands.ParseSetApp(["--set-app", "a.exe", "edge", "--incognito", "--profile", "Profile 2"]);
        Assert.NotNull(request);
        Assert.NotNull(request.Target);
        Assert.Equal(("a.exe", "edge", "Profile 2", true), (request.Path, request.Target.Browser, request.Target.Profile, request.Target.Incognito));

        Assert.Null(Commands.ParseSetApp(["--set-app", "a.exe", "--NONE"])?.Target);
    }

    [Fact]
    public void SetApp_CreatesTemplate_ThenInsertsUpdatesAndRemoves_LeavingOnlyConfigJson()
    {
        CommandResult created = Run(_exe, "edge", "--profile", "Profile 2");
        Assert.Equal((0, ""), (created.ExitCode, created.Text));
        string afterInsert = File.ReadAllText(ConfigPath);
        Assert.Contains("// Configuration BrowserRouter", afterInsert);
        Rule rule = Assert.Single(ConfigLoader.Parse(afterInsert).Rules);
        Assert.Equal(("Postman.exe", "edge", "Profile 2"), (rule.Process, rule.Browser, rule.Profile));

        Assert.Equal(0, Run(_exe, "firefox", "--incognito").ExitCode);
        rule = Assert.Single(ConfigLoader.Parse(File.ReadAllText(ConfigPath)).Rules);
        Assert.Equal("firefox", rule.Browser);
        Assert.Null(rule.Profile);
        Assert.True(rule.Incognito);

        Assert.Equal(0, Run(_exe, "--none").ExitCode);
        Assert.Empty(ConfigLoader.Parse(File.ReadAllText(ConfigPath)).Rules);

        // Aucun fichier temporaire laissé : seul config.json existe.
        Assert.Equal(new[] { ConfigLoader.FileName }, Directory.GetFiles(_configDirectory).Select(Path.GetFileName));
    }

    [Fact]
    public void SetApp_PreservesBom()
    {
        File.WriteAllText(ConfigPath, "{ \"rules\": [] }", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Assert.Equal(0, Run(_exe, "chrome").ExitCode);

        byte[] raw = File.ReadAllBytes(ConfigPath);
        Assert.True(raw.AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal("{ \"rules\": [ { \"process\": \"Postman.exe\", \"browser\": \"chrome\" } ] }", Encoding.UTF8.GetString(raw, 3, raw.Length - 3));
    }

    [Fact]
    public void SetApp_DeclaredBrowser_IsAccepted_UnknownIsRefused()
    {
        const string json = "{ \"browsers\": { \"vivaldi\": { \"type\": \"chrome\" } }, \"rules\": [] }";
        File.WriteAllText(ConfigPath, json);

        CommandResult unknown = Run(_exe, "opera");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("opera", unknown.Text);
        Assert.Equal(json, File.ReadAllText(ConfigPath));

        Assert.Equal(0, Run(_exe, "Vivaldi").ExitCode);
    }

    [Fact]
    public void SetApp_InvalidConfig_IsLeftUntouched()
    {
        File.WriteAllText(ConfigPath, "{ \"rules\": [ ");

        CommandResult result = Run(_exe, "edge");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("illisible", result.Text);
        Assert.Equal("{ \"rules\": [ ", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void SetApp_MissingFile_IsError()
    {
        CommandResult result = Run(Path.Combine(_directory, "absent.exe"), "edge");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("introuvable", result.Text);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public void SetApp_NotAnExe_IsError()
    {
        string text = Path.Combine(_directory, "notes.txt");
        File.WriteAllText(text, "x");

        Assert.Equal(1, Run(text, "edge").ExitCode);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void SetApp_Shortcut_UsesItsExeTarget()
    {
        string lnk = Path.Combine(_directory, "Postman.lnk");
        TestShortcuts.Create(lnk, _exe);

        Assert.Equal(0, Run(lnk, "edge").ExitCode);

        Rule rule = Assert.Single(ConfigLoader.Parse(File.ReadAllText(ConfigPath)).Rules);
        Assert.Equal("Postman.exe", rule.Process);
    }

    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void SetApp_ShortcutToNonExe_IsRefused()
    {
        string document = Path.Combine(_directory, "notes.txt");
        File.WriteAllText(document, "x");
        string lnk = Path.Combine(_directory, "notes.lnk");
        TestShortcuts.Create(lnk, document);

        CommandResult result = Run(lnk, "edge");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("n'est pas un .exe", result.Text);
        Assert.False(File.Exists(ConfigPath));
    }
}
