using System.Runtime.Versioning;
using System.Xml.Linq;
using Microsoft.Win32;

namespace BrowserRouter.Tests;

/// <summary>
/// Registre : HKCU\Software\BrowserRouterTests\&lt;guid&gt; (jamais les vraies clés). Fichiers : dossier temporaire.
/// Nettoyés après chaque test.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ModernContextMenuTests : IDisposable
{
    private const string Exe = @"C:\Program Files\BrowserRouter\browserrouter.exe";
    private readonly string _rootPath = $@"Software\BrowserRouterTests\{Guid.NewGuid():N}";
    private readonly RegistryKey _root;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"BrowserRouterTests-{Guid.NewGuid():N}");

    public ModernContextMenuTests()
    {
        _root = Registry.CurrentUser.CreateSubKey(_rootPath);
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        _root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_rootPath, throwOnMissingSubKey: false);
        Directory.Delete(_directory, recursive: true);
    }

    private static ContextMenuBrowser Chrome(params ContextMenuProfile[] profiles) =>
        new(new BrowserTarget("chrome", BrowserType.Chrome, @"Z:\absent\chrome.exe"), profiles);

    private static List<ModernMenuEntry> SampleEntries() => ModernContextMenu.BuildEntries(
    [
        Chrome(ContextMenu.ChromeLabel(new ChromeProfile("Default", "Personne 1", null)),
               ContextMenu.ChromeLabel(new ChromeProfile("Profile 2", "Travail", "a@example.com"))),
        new(new BrowserTarget("edge", BrowserType.Edge, @"Z:\absent\msedge.exe"), []),
    ]);

    private static RouterConfig Config(string json) => ConfigLoader.Parse(json);

    [WindowsFact]
    public void BuildEntries_FlatListPerBrowser_SeparatorBetweenBrowsers_NoRuleLast()
    {
        List<ModernMenuEntry> entries = SampleEntries();

        Assert.Equal(
        [
            "Chrome · Dernier profil utilisé", "Chrome · Incognito", "Chrome · Default (Personne 1)", "Chrome · Profile 2 (Travail)",
            "Edge · Dernier profil utilisé", "Edge · InPrivate",
            ContextMenu.NoRuleLabel,
        ], entries.Select(e => e.Label));
        Assert.Equal([false, false, false, false, true, false, true], entries.Select(e => e.SeparatorBefore));
        Assert.Equal(new ModernMenuEntry("Chrome · Profile 2 (Travail)", "chrome", "Profile 2"), entries[3]);
        Assert.Equal(new ModernMenuEntry("Edge · InPrivate", "edge", null, Incognito: true), entries[5]);
        Assert.Null(entries[^1].Browser);
        Assert.All(entries, e => Assert.Null(e.Icon)); // exe absent : pas d'icône
    }

    [WindowsFact]
    public void BuildEntries_NoBrowser_OnlyNoRuleWithoutSeparator()
    {
        ModernMenuEntry entry = Assert.Single(ModernContextMenu.BuildEntries([]));
        Assert.Equal(new ModernMenuEntry(ContextMenu.NoRuleLabel, null), entry);
    }

    [WindowsFact]
    public void BuildEntries_ControlCharactersInLabel_AreReplaced()
    {
        List<ModernMenuEntry> entries = ModernContextMenu.BuildEntries([Chrome(new ContextMenuProfile("A\nB", "Profile 9"))]);
        Assert.Equal("Chrome · A B", entries[2].Label);
        Assert.Equal("Profile 9", entries[2].Profile);
    }

    [WindowsFact]
    public void InstallThenRead_RoundTripsEveryEntry()
    {
        List<ModernMenuEntry> entries = SampleEntries();
        entries[0] = entries[0] with { Icon = @"C:\Chrome\chrome.exe,0" };

        ModernContextMenu.Install(_root, Exe, entries);
        (string? exe, List<ModernMenuEntry> read) = ModernContextMenu.Read(_root);

        Assert.Equal(Exe, exe);
        Assert.Equal(entries, read);
        Assert.True(ModernContextMenu.IsInstalled(_root));
    }

    [WindowsFact]
    public void Install_ReplacesPreviousList()
    {
        ModernContextMenu.Install(_root, Exe, SampleEntries());
        ModernContextMenu.Install(_root, @"D:\Other\browserrouter.exe", ModernContextMenu.BuildEntries([]));

        (string? exe, List<ModernMenuEntry> read) = ModernContextMenu.Read(_root);
        Assert.Equal(@"D:\Other\browserrouter.exe", exe);
        Assert.Single(read);
    }

    [WindowsFact]
    public void Remove_DeletesListAndEmptyParent_KeepsOtherValues()
    {
        ModernContextMenu.Install(_root, Exe, SampleEntries());
        ModernContextMenu.Remove(_root);
        Assert.False(ModernContextMenu.IsInstalled(_root));
        Assert.Null(_root.OpenSubKey(@"Software\BrowserRouter"));
        Assert.Equal((null, 0), (ModernContextMenu.Read(_root).Exe, ModernContextMenu.Read(_root).Entries.Count));

        ModernContextMenu.Install(_root, Exe, SampleEntries());
        using (RegistryKey other = _root.CreateSubKey(@"Software\BrowserRouter"))
            other.SetValue("Autre", "x");
        ModernContextMenu.Remove(_root);
        using RegistryKey? parent = _root.OpenSubKey(@"Software\BrowserRouter");
        Assert.Equal("x", parent?.GetValue("Autre"));
    }

    [WindowsTheory]
    [InlineData(@"C:\Apps\Postman.exe", true)]
    [InlineData(@"C:\Users\Public\Desktop\Postman.LNK", true)]
    [InlineData(@"C:\Apps\notes.txt", false)]
    [InlineData(@"C:\Apps\exe", false)]
    [InlineData(null, false)]
    public void IsApplicationFile_OnlyExeAndLnk(string? path, bool expected) =>
        Assert.Equal(expected, ModernContextMenu.IsApplicationFile(path));

    [WindowsFact]
    public void CurrentTarget_ManagedRule_IgnoresUrlRulesAndUsesDefaultBrowser()
    {
        RouterConfig config = Config("""
            {
              "default": { "browser": "edge" },
              "rules": [
                { "process": "Postman.exe", "urlContains": "/admin", "browser": "firefox" },
                { "urlContains": "example.com", "browser": "brave" },
                { "process": "postman", "profile": "Profile 2" },
                { "process": "Postman.exe", "browser": "chrome" }
              ]
            }
            """);

        RouteTarget? target = ModernContextMenu.CurrentTarget(config, @"C:\Apps\Postman.exe");

        Assert.NotNull(target);
        Assert.Equal(("edge", "Profile 2", false), (target.Browser, target.Profile, target.Incognito));
    }

    [WindowsFact]
    public void CurrentTarget_FullPathRule_AndNoRule()
    {
        RouterConfig config = Config("""{ "rules": [ { "process": "C:\\Apps\\Code.exe", "incognito": true } ] }""");

        RouteTarget? target = ModernContextMenu.CurrentTarget(config, @"c:\apps\code.exe");
        Assert.NotNull(target);
        Assert.Equal(("chrome", null, true), (target.Browser, target.Profile, target.Incognito));

        Assert.Null(ModernContextMenu.CurrentTarget(config, @"D:\Other\Code.exe"));
    }

    [WindowsFact]
    public void CheckedIndex_MatchesBrowserProfileAndPrivateMode()
    {
        List<ModernMenuEntry> entries = SampleEntries();

        Assert.Equal(3, ModernContextMenu.CheckedIndex(entries, new RouteTarget { Browser = "CHROME", Profile = "profile 2" }));
        Assert.Equal(0, ModernContextMenu.CheckedIndex(entries, new RouteTarget { Browser = "chrome" }));
        Assert.Equal(5, ModernContextMenu.CheckedIndex(entries, new RouteTarget { Browser = "edge", Incognito = true }));
        Assert.Equal(entries.Count - 1, ModernContextMenu.CheckedIndex(entries, null));
        // Cible absente du menu (profil inconnu, profil + navigation privée) : rien de coché.
        Assert.Equal(-1, ModernContextMenu.CheckedIndex(entries, new RouteTarget { Browser = "chrome", Profile = "Profile 7" }));
        Assert.Equal(-1, ModernContextMenu.CheckedIndex(entries, new RouteTarget { Browser = "chrome", Profile = "Default", Incognito = true }));
    }

    [WindowsFact]
    public void Load_ReadsConfigForClickedExe()
    {
        string app = Path.Combine(_directory, "Postman.exe");
        File.WriteAllText(app, "");
        File.WriteAllText(Path.Combine(_directory, ConfigLoader.FileName),
            """{ "rules": [ { "process": "Postman.exe", "browser": "edge", "incognito": true } ] } // commentaire""");
        ModernContextMenu.Install(_root, Exe, SampleEntries());

        ModernMenuState? state = ModernContextMenu.Load(_root, _directory, app);

        Assert.NotNull(state);
        Assert.Equal(Exe, state.Exe);
        Assert.Equal("Edge · InPrivate", state.Entries[state.CheckedIndex].Label);
    }

    [WindowsFact]
    public void Load_NoConfig_ChecksNoRule_UnreadableConfig_ChecksNothing()
    {
        string app = Path.Combine(_directory, "Postman.exe");
        File.WriteAllText(app, "");
        ModernContextMenu.Install(_root, Exe, SampleEntries());

        ModernMenuState? state = ModernContextMenu.Load(_root, _directory, app);
        Assert.NotNull(state);
        Assert.Equal(state.Entries.Count - 1, state.CheckedIndex);

        File.WriteAllText(Path.Combine(_directory, ConfigLoader.FileName), "{ pas du json");
        Assert.Equal(-1, ModernContextMenu.Load(_root, _directory, app)?.CheckedIndex);

        // Fichier cliqué disparu : menu affiché, rien de coché.
        Assert.Equal(-1, ModernContextMenu.Load(_root, _directory, Path.Combine(_directory, "Absent.exe"))?.CheckedIndex);
    }

    [WindowsFact]
    public void Load_NotInstalledOrNotAnApplication_ReturnsNull()
    {
        string app = Path.Combine(_directory, "Postman.exe");
        File.WriteAllText(app, "");
        Assert.Null(ModernContextMenu.Load(_root, _directory, app));

        ModernContextMenu.Install(_root, Exe, SampleEntries());
        Assert.Null(ModernContextMenu.Load(_root, _directory, Path.Combine(_directory, "notes.txt")));
        Assert.Null(ModernContextMenu.Load(_root, _directory, null));
    }

    [WindowsFact]
    public void SetAppArguments_ParsedBackBySetApp()
    {
        const string app = @"C:\Apps\My App\Postman.exe";
        foreach (ModernMenuEntry entry in SampleEntries())
        {
            List<string> arguments = ModernContextMenu.SetAppArguments(entry, app);
            Assert.Equal("--set-app", arguments[0]);

            Commands.SetAppRequest? request = Commands.ParseSetApp([.. arguments]);
            Assert.NotNull(request);
            Assert.Equal(app, request.Path);
            Assert.Equal(entry.Browser, request.Target?.Browser);
            Assert.Equal(entry.Profile, request.Target?.Profile);
            Assert.Equal(entry.Incognito, request.Target?.Incognito ?? false);
        }
    }

    [WindowsFact]
    public void AppxManifest_DeclaresClsidAndPackageName()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "AppxManifest.xml");
        XDocument manifest = XDocument.Load(path);
        XNamespace foundation = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
        XNamespace com = "http://schemas.microsoft.com/appx/manifest/com/windows10";
        XNamespace desktop5 = "http://schemas.microsoft.com/appx/manifest/desktop/windows10/5";

        Assert.Equal(ModernContextMenu.PackageName, manifest.Root!.Element(foundation + "Identity")!.Attribute("Name")!.Value);
        XElement @class = manifest.Descendants(com + "Class").Single();
        Assert.Equal(ModernContextMenu.ClassId, @class.Attribute("Id")!.Value, ignoreCase: true);
        Assert.Equal(ModernContextMenu.ShellDllName, @class.Attribute("Path")!.Value);
        Assert.All(manifest.Descendants(desktop5 + "Verb"),
            verb => Assert.Equal(ModernContextMenu.ClassId, verb.Attribute("Clsid")!.Value, ignoreCase: true));
        Assert.Equal([".exe", ".lnk"], manifest.Descendants(desktop5 + "ItemType").Select(t => t.Attribute("Type")!.Value));
    }

    /// <summary>install.ps1 recrée ou retire les menus de l'utilisateur d'après ces clés : mêmes noms que le code.</summary>
    [WindowsFact]
    public void InstallScript_UsesMenuKeysAndPackageName()
    {
        string script = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "install.ps1"));

        Assert.Contains($"$classicMenuKey = 'HKCU:\\{ContextMenu.VerbKey(ContextMenu.FileClasses[0])}'", script);
        Assert.Contains($"$modernMenuKey = 'HKCU:\\{ModernContextMenu.Key}'", script);
        Assert.Contains($"$shellPackage = '{ModernContextMenu.PackageName}'", script);
        Assert.Contains($"'{ModernContextMenu.ShellDllName}'", script);
    }
}
