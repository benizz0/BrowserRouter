using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BrowserRouter.Tests;

/// <summary>Écrit sous HKCU\Software\BrowserRouterTests\&lt;guid&gt; (jamais dans les vraies clés), nettoyé après chaque test.</summary>
[SupportedOSPlatform("windows")]
public sealed class ContextMenuTests : IDisposable
{
    private const string Exe = @"C:\Program Files\BrowserRouter\browserrouter.exe";
    private const string QuotedExe = "\"C:\\Program Files\\BrowserRouter\\browserrouter.exe\"";
    private readonly string _rootPath = $@"Software\BrowserRouterTests\{Guid.NewGuid():N}";
    private readonly RegistryKey _root;

    public ContextMenuTests() => _root = Registry.CurrentUser.CreateSubKey(_rootPath);

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_rootPath, throwOnMissingSubKey: false);
    }

    private object? Value(string key, string name = "")
    {
        using RegistryKey? k = _root.OpenSubKey(key);
        return k?.GetValue(name);
    }

    private static ContextMenuBrowser Chrome(params ContextMenuProfile[] profiles) =>
        new(new BrowserTarget("chrome", BrowserType.Chrome, @"Z:\absent\chrome.exe"), profiles);

    private static ContextMenuBrowser Firefox(params ContextMenuProfile[] profiles) =>
        new(new BrowserTarget("firefox", BrowserType.Firefox, @"Z:\absent\firefox.exe"), profiles);

    [WindowsFact]
    public void BuildItems_OneSubmenuPerBrowser_ThenNoRuleAfterSeparator()
    {
        List<ContextMenuItem> items = ContextMenu.BuildItems(Exe,
        [
            Chrome(ContextMenu.ChromeLabel(new ChromeProfile("Default", "Personne 1", null)),
                   ContextMenu.ChromeLabel(new ChromeProfile("Profile 2", "Travail", "a@example.com"))),
            new(new BrowserTarget("edge", BrowserType.Edge, @"Z:\absent\msedge.exe"), []),
            Firefox(ContextMenu.FirefoxLabel(new FirefoxProfile("perso", "Profiles/x.perso", true))),
        ]);

        Assert.Equal(["Chrome", "Edge", "Firefox", ContextMenu.NoRuleLabel], items.Select(i => i.Label));
        Assert.True(items[^1].SeparatorBefore);
        Assert.Equal($"{QuotedExe} --set-app \"%1\" --none", items[^1].Command);
        Assert.Null(items[0].Icon); // exe absent : pas d'icône

        Assert.Equal([ContextMenu.LastProfileLabel, "Incognito", "Default (Personne 1)", "Profile 2 (Travail)"],
            items[0].Children!.Select(c => c.Label));
        Assert.Equal($"{QuotedExe} --set-app \"%1\" \"chrome\"", items[0].Children![0].Command);
        Assert.Equal($"{QuotedExe} --set-app \"%1\" \"chrome\" --incognito", items[0].Children![1].Command);
        Assert.Equal($"{QuotedExe} --set-app \"%1\" \"chrome\" --profile \"Profile 2\"", items[0].Children![3].Command);

        Assert.Equal("InPrivate", items[1].Children![1].Label);
        Assert.Equal([ContextMenu.LastProfileLabel, "Navigation privée", "perso (par défaut)"], items[2].Children!.Select(c => c.Label));
        Assert.Equal($"{QuotedExe} --set-app \"%1\" \"firefox\" --profile \"perso\"", items[2].Children![2].Command);
    }

    [WindowsFact]
    public void BuildItems_NoBrowser_OnlyNoRuleWithoutSeparator()
    {
        ContextMenuItem item = Assert.Single(ContextMenu.BuildItems(Exe, []));
        Assert.Equal(ContextMenu.NoRuleLabel, item.Label);
        Assert.False(item.SeparatorBefore);
    }

    [WindowsTheory]
    [InlineData("Profile 2")]
    [InlineData("Jean \"JD\" Dupont")]
    [InlineData(@"fin\")]
    [InlineData(@"a\\""b\c")]
    [InlineData("--disable-web-security")]
    [InlineData("perso & pro ; | > < ^ ! $ ' `")]
    [InlineData("Профиль 名前")]
    public void SetAppCommand_ProfileNames_SurviveCommandLineParsing(string profile)
    {
        // Comme le shell : %1 remplacé par le chemin du fichier cliqué, puis découpage par CommandLineToArgvW.
        string command = ContextMenu.SetAppCommand(Exe, "firefox", profile, incognito: true)
            .Replace("%1", @"C:\Apps\Post man\Postman.exe");
        string[] argv = CommandLineToArgs(command);

        Assert.Equal([Exe, "--set-app", @"C:\Apps\Post man\Postman.exe", "firefox", "--profile", profile, "--incognito"], argv);
        Commands.SetAppRequest? request = Commands.ParseSetApp(argv[1..]);
        Assert.NotNull(request);
        Assert.Equal(profile, request.Target!.Profile);
        Assert.True(request.Target.Incognito);
    }

    [WindowsTheory]
    [InlineData("100%")]
    [InlineData("%1")]
    [InlineData("a\nb")]
    [InlineData("tab\there")]
    [InlineData("   ")]
    public void BuildItems_SkipsProfilesThatCannotBeEscaped(string unsafeName)
    {
        List<ContextMenuItem> items = ContextMenu.BuildItems(Exe,
            [Firefox(new ContextMenuProfile(unsafeName, unsafeName), new ContextMenuProfile("ok", "ok"))]);

        Assert.Equal([ContextMenu.LastProfileLabel, "Navigation privée", "ok"], items[0].Children!.Select(c => c.Label));
    }

    [WindowsTheory]
    [InlineData("-evil")]
    [InlineData("my%browser")]
    public void BuildItems_SkipsBrowserNamesThatCannotBeEscaped(string name)
    {
        List<ContextMenuItem> items = ContextMenu.BuildItems(Exe,
            [new(new BrowserTarget(name, BrowserType.Chrome, @"Z:\x.exe"), [])]);

        Assert.Equal([ContextMenu.NoRuleLabel], items.Select(i => i.Label));
    }

    [WindowsTheory]
    [InlineData("Perso & Pro", "Perso && Pro")]
    [InlineData("@shell32.dll,-1", " @shell32.dll,-1")]
    [InlineData("a\r\nb", "a  b")]
    public void MenuLabel_EscapesAmpersandAndResourcePrefix(string label, string expected)
    {
        Assert.Equal(expected, ContextMenu.MenuLabel(label));
    }

    [WindowsFact]
    public void Install_WritesCascadeForExeAndLnk()
    {
        List<ContextMenuItem> items = ContextMenu.BuildItems(Exe,
            [Chrome(new ContextMenuProfile("Profile 2 (Travail)", "Profile 2"))]);

        ContextMenu.Install(_root, Exe, items);

        foreach (string fileClass in new[] { "exefile", "lnkfile" })
        {
            string verb = $@"Software\Classes\{fileClass}\shell\BrowserRouter";
            Assert.Equal("BrowserRouter", Value(verb, "MUIVerb"));
            Assert.Equal(@"C:\Program Files\BrowserRouter\browserrouter.exe,0", Value(verb, "Icon"));
            Assert.Equal("BrowserRouter.ContextMenu", Value(verb, "ExtendedSubCommandsKey"));
        }

        const string menu = @"Software\Classes\BrowserRouter.ContextMenu";
        Assert.Equal("Chrome", Value(menu + @"\shell\000", "MUIVerb"));
        Assert.Equal(@"BrowserRouter.ContextMenu\000", Value(menu + @"\shell\000", "ExtendedSubCommandsKey"));
        Assert.Equal(ContextMenu.LastProfileLabel, Value(menu + @"\000\shell\000", "MUIVerb"));
        Assert.Equal("Profile 2 (Travail)", Value(menu + @"\000\shell\002", "MUIVerb"));
        Assert.Equal($"{QuotedExe} --set-app \"%1\" \"chrome\" --profile \"Profile 2\"", Value(menu + @"\000\shell\002\command"));

        Assert.Equal(ContextMenu.NoRuleLabel, Value(menu + @"\shell\001", "MUIVerb"));
        Assert.Equal(0x20, Value(menu + @"\shell\001", "CommandFlags"));
        Assert.Equal($"{QuotedExe} --set-app \"%1\" --none", Value(menu + @"\shell\001\command"));
        Assert.True(ContextMenu.IsInstalled(_root));
    }

    [WindowsFact]
    public void Install_Again_RemovesStaleEntries()
    {
        ContextMenu.Install(_root, Exe, ContextMenu.BuildItems(Exe,
            [Chrome(new ContextMenuProfile("A", "A"), new ContextMenuProfile("B", "B"))]));
        ContextMenu.Install(_root, @"D:\New\browserrouter.exe", ContextMenu.BuildItems(@"D:\New\browserrouter.exe", []));

        const string menu = @"Software\Classes\BrowserRouter.ContextMenu";
        Assert.Null(_root.OpenSubKey(menu + @"\000"));
        Assert.Null(_root.OpenSubKey(menu + @"\shell\001"));
        Assert.Equal(ContextMenu.NoRuleLabel, Value(menu + @"\shell\000", "MUIVerb"));
        Assert.Equal(@"D:\New\browserrouter.exe,0", Value(@"Software\Classes\exefile\shell\BrowserRouter", "Icon"));
    }

    [WindowsFact]
    public void Remove_DeletesOwnKeys_AndEmptyParentsItCreated()
    {
        ContextMenu.Install(_root, Exe, ContextMenu.BuildItems(Exe, [Chrome()]));

        ContextMenu.Remove(_root);

        Assert.Null(_root.OpenSubKey(@"Software\Classes\BrowserRouter.ContextMenu"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\exefile"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\lnkfile"));
        Assert.False(ContextMenu.IsInstalled(_root));
    }

    [WindowsFact]
    public void Remove_KeepsOtherVerbsAndValues()
    {
        using (RegistryKey other = _root.CreateSubKey(@"Software\Classes\exefile\shell\OtherTool\command"))
            other.SetValue("", "other.exe \"%1\"");
        using (RegistryKey lnk = _root.CreateSubKey(@"Software\Classes\lnkfile"))
            lnk.SetValue("IsShortcut", "");
        ContextMenu.Install(_root, Exe, ContextMenu.BuildItems(Exe, []));

        ContextMenu.Remove(_root);

        Assert.Null(_root.OpenSubKey(@"Software\Classes\exefile\shell\BrowserRouter"));
        Assert.Equal("other.exe \"%1\"", Value(@"Software\Classes\exefile\shell\OtherTool\command"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\lnkfile\shell"));
        Assert.Equal("", Value(@"Software\Classes\lnkfile", "IsShortcut"));
    }

    [WindowsFact]
    public void Remove_WhenNothingInstalled_DoesNotThrow()
    {
        ContextMenu.Remove(_root);
        Assert.False(ContextMenu.IsInstalled(_root));
    }

    [WindowsFact]
    public void Unregister_AlsoRemovesContextMenu()
    {
        Registration.Register(_root, Exe);
        ContextMenu.Install(_root, Exe, ContextMenu.BuildItems(Exe, []));

        Registration.Unregister(_root);

        Assert.False(ContextMenu.IsInstalled(_root));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\BrowserRouter.ContextMenu"));
    }

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static string[] CommandLineToArgs(string commandLine)
    {
        IntPtr argv = CommandLineToArgvW(commandLine, out int count);
        Assert.NotEqual(IntPtr.Zero, argv);
        try
        {
            return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))!).ToArray();
        }
        finally
        {
            LocalFree(argv);
        }
    }
}
