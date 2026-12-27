using System.Diagnostics;
using System.Runtime.Versioning;
using System.Xml;
using System.Xml.Linq;

namespace BrowserRouter.Tests;

/// <summary>
/// Étape 7c, macOS : action rapide du Finder (workflow Automator). Contenu, écriture et suppression sur tout OS, dans
/// un dossier de test ; [MacFact] = le script est compilé par osacompile. Le service lui-même (enregistrement, liste,
/// règle écrite) est couvert par simulation/macos/e2e.sh.
/// </summary>
public class FinderActionTests : IDisposable
{
    private const string Router = "/Users/u/Applications/BrowserRouter.app/Contents/MacOS/browserrouter";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));

    private string Workflow => Path.Combine(_root, FinderAction.BundleName);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static ContextMenuBrowser Browser(string name, BrowserType type, params ContextMenuProfile[] profiles) =>
        new(new BrowserTarget(name, type, "/Applications/" + name), profiles);

    /// <summary>Noms choisis pour casser l'échappement : sh, AppleScript, XML et champs du modèle.</summary>
    private static List<FileManagerMenuEntry> TrickyEntries() => FinderAction.BuildEntries(
    [
        Browser("firefox", BrowserType.Firefox,
            new("L'été \"pro\" \\ <a> & {{arguments}}", "L'été \"pro\" \\ <a> & {{arguments}}"),
            new("$(touch /tmp/x) `id`", "$(touch /tmp/x) `id`")),
    ]);

    private static XElement Dict(string xml)
    {
        using XmlReader reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        return XDocument.Load(reader).Root!.Element("dict")!;
    }

    private static XElement Value(XElement dict, string key) =>
        dict.Descendants("key").Single(k => k.Value == key).ElementsAfterSelf().First();

    private static string Script(string document) => Value(Value(Dict(document), "ActionParameters"), "source").Value;

    [Fact]
    public void BuildEntries_BrowserAndLabel_ThenNoRule()
    {
        List<FileManagerMenuEntry> entries = FinderAction.BuildEntries(
        [
            Browser("chrome", BrowserType.Chrome, new("Profile 2 (Travail)", "Profile 2"), new("Bad", "Pro\nfile")),
            Browser("edge", BrowserType.Edge),
        ]);

        Assert.Equal(
        [
            "Chrome : Dernier profil utilisé", "Chrome : Incognito", "Chrome : Profile 2 (Travail)",
            "Edge : Dernier profil utilisé", "Edge : InPrivate", ContextMenu.NoRuleLabel,
        ], entries.Select(e => e.Label));
        Assert.Equal(["chrome", "--profile", "Profile 2"], entries[2].Arguments);
        Assert.Equal(["--none"], entries[^1].Arguments);
    }

    [Fact]
    public void BuildEntries_NoBrowser_OnlyNoRule()
    {
        Assert.Equal(ContextMenu.NoRuleLabel, Assert.Single(FinderAction.BuildEntries([])).Label);
    }

    [Fact]
    public void BuildEntries_SameLabels_AreNumbered_ForbiddenCharactersDropped()
    {
        List<FileManagerMenuEntry> entries = FinderAction.BuildEntries(
        [
            Browser("firefox", BrowserType.Firefox, new("Work", "Work"), new("work", "work"),
                new("Same", "1"), new("Same", "2"), new("a\nb", "ab"), new("x", "\uFFFF")),
        ]);

        Assert.Equal(["Firefox : Work", "Firefox : work", "Firefox : Same", "Firefox : Same (2)", "Firefox : a b"],
            entries.Skip(2).SkipLast(1).Select(e => e.Label));
    }

    [Fact]
    public void Document_Script_HasTheRouterAndEveryEntry()
    {
        string script = Script(FinderAction.Document(Router, FinderAction.BuildEntries([Browser("edge", BrowserType.Edge, new ContextMenuProfile("Pro", "Profile 1"))])));

        Assert.Contains($"set routerPath to \"{Router}\"", script);
        Assert.Contains("""set menuLabels to {"Edge : Dernier profil utilisé", "Edge : InPrivate", "Edge : Pro", "Aucune règle (cible par défaut)"}""", script);
        Assert.Contains("""set menuArguments to {"'edge'", "'edge' '--incognito'", "'edge' '--profile' 'Profile 1'", "'--none'"}""", script);
        Assert.DoesNotContain("{{", script);
    }

    [Fact]
    public void Document_TrickyNames_AreQuotedForShellAppleScriptAndXml()
    {
        string script = Script(FinderAction.Document(Router, TrickyEntries()));

        Assert.Contains("""
            "'firefox' '--profile' 'L'\\''été \"pro\" \\ <a> & {{arguments}}'"
            """.Trim(), script);
        Assert.Contains("\"'firefox' '--profile' '$(touch /tmp/x) `id`'\"", script);
        Assert.Contains("""
            "Firefox : L'été \"pro\" \\ <a> & {{arguments}}"
            """.Trim(), script);
    }

    [Theory]
    [InlineData("browserrouter")]
    [InlineData("/a\nb")]
    public void Document_InvalidRouterPath_IsRejected(string path)
    {
        Assert.Throws<ArgumentException>(() => FinderAction.Document(path, []));
    }

    [Fact]
    public void InfoPlist_ApplicationsInTheFinderOnly()
    {
        XElement dict = Dict(ConfigLoader.ReadTemplate(FinderAction.InfoResourceName));

        Assert.Equal(FinderAction.Identifier, Value(dict, "CFBundleIdentifier").Value);
        Assert.Equal("BrowserRouter", Value(dict, "default").Value);
        Assert.Equal("com.apple.finder", Value(dict, "NSApplicationIdentifier").Value);
        Assert.Equal(["com.apple.application-bundle"], Value(dict, "NSSendFileTypes").Elements("string").Select(s => s.Value));
    }

    [Fact]
    public void Install_ThenReinstall_ThenRemove_LeavesOnlyOtherServices()
    {
        string other = Path.Combine(_root, "Other.workflow");
        Directory.CreateDirectory(other);

        Assert.Equal(Workflow, FinderAction.Install(_root, Router, FinderAction.BuildEntries([])));
        File.WriteAllText(Path.Combine(Workflow, "stale"), "");
        Assert.Equal(Workflow, FinderAction.Install(_root, "/Applications/BrowserRouter.app/x", FinderAction.BuildEntries([])));

        Assert.False(File.Exists(Path.Combine(Workflow, "stale")));
        Assert.Contains("\"/Applications/BrowserRouter.app/x\"", Script(File.ReadAllText(Path.Combine(Workflow, "Contents", "document.wflow"))));
        Assert.Equal(2, Directory.EnumerateFileSystemEntries(_root).Count()); // aucun dossier temporaire

        Assert.True(FinderAction.Remove(_root));
        Assert.False(FinderAction.Remove(_root));
        Assert.Equal([other], Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public void Install_CreatesTheServicesFolder()
    {
        Assert.NotNull(FinderAction.Install(Path.Combine(_root, "Services"), Router, []));
    }

    [Fact]
    public void ForeignWorkflow_IsNeitherReplacedNorRemoved()
    {
        string info = Path.Combine(Workflow, "Contents", "Info.plist");
        Directory.CreateDirectory(Path.GetDirectoryName(info)!);
        File.WriteAllText(info, "<plist/>");

        Assert.Null(FinderAction.Install(_root, Router, []));
        Assert.False(FinderAction.Remove(_root));
        Assert.Equal("<plist/>", File.ReadAllText(info));
        Assert.Single(Directory.EnumerateFileSystemEntries(_root));
    }

    [MacFact]
    [SupportedOSPlatform("macos")]
    public void Script_CompilesAndPlistsAreValid()
    {
        Assert.NotNull(FinderAction.Install(_root, Router, TrickyEntries()));
        string contents = Path.Combine(Workflow, "Contents");
        string source = Path.Combine(_root, "script.applescript");
        File.WriteAllText(source, Script(File.ReadAllText(Path.Combine(contents, "document.wflow"))));

        Run("/usr/bin/plutil", "-lint", Path.Combine(contents, "Info.plist"), Path.Combine(contents, "document.wflow"));
        Run("/usr/bin/osacompile", "-o", Path.Combine(_root, "script.scpt"), source);
    }

    private static void Run(string command, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(command) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using Process process = Process.Start(startInfo)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{command} : {output}");
    }
}
