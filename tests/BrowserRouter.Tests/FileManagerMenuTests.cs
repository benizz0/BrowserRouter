using LinuxEnvironment = BrowserRouter.PlatformPaths.LinuxEnvironment;

namespace BrowserRouter.Tests;

/// <summary>
/// Étape 6d, Linux : menu des gestionnaires de fichiers (Dolphin, Nautilus) et --set-app sur un .desktop.
/// Contenu, chemins et analyse sur tout OS ; écriture réelle dans LinuxTests ([LinuxFact]).
/// </summary>
public class FileManagerMenuTests : IDisposable
{
    private const string Router = "/home/u/.local/bin/browserrouter";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static ContextMenuBrowser Browser(string name, BrowserType type, params ContextMenuProfile[] profiles) =>
        new(new BrowserTarget(name, type, "/usr/bin/" + name), profiles);

    [Fact]
    public void Directories_AreUnderXdgDataHome()
    {
        var environment = new LinuxEnvironment("/home/u", "/home/u/.config", null);
        var custom = environment with { DataHome = "/data/" };

        Assert.Equal("/home/u/.local/share/kio/servicemenus", FileManagerMenu.DolphinDirectory(environment));
        Assert.Equal("/home/u/.local/share/nautilus/scripts/BrowserRouter", FileManagerMenu.NautilusDirectory(environment));
        Assert.Equal("/data/kio/servicemenus", FileManagerMenu.DolphinDirectory(custom));
    }

    [Fact]
    public void BuildGroups_OneGroupPerBrowser_ThenNoRule_UnsafeNamesSkipped()
    {
        List<FileManagerMenuGroup> groups = FileManagerMenu.BuildGroups(
        [
            Browser("chrome", BrowserType.Chrome, new("Default (Perso)", "Default"), new("Bad", "Pro\nfile"), new("100 %", "100 %")),
            Browser("edge", BrowserType.Edge),
            Browser("-evil", BrowserType.Chrome),
            Browser("bad\tname", BrowserType.Chrome),
        ]);

        Assert.Equal(["Chrome", "Edge", ContextMenu.NoRuleLabel], groups.Select(g => g.Label));
        FileManagerMenuGroup chrome = groups[0];
        Assert.Equal([ContextMenu.LastProfileLabel, "Incognito", "Default (Perso)", "100 %"], chrome.Entries.Select(e => e.Label));
        Assert.Equal(["chrome"], chrome.Entries[0].Arguments);
        Assert.Equal(["chrome", "--incognito"], chrome.Entries[1].Arguments);
        Assert.Equal(["chrome", "--profile", "Default"], chrome.Entries[2].Arguments);
        Assert.Equal("InPrivate", groups[1].Entries[1].Label);
        Assert.Empty(groups[2].Entries);
        Assert.Equal(["--none"], groups[2].Arguments);
    }

    [Fact]
    public void DolphinContent_OneSubmenu_NumberedActions_EscapedExec()
    {
        List<FileManagerMenuGroup> groups = FileManagerMenu.BuildGroups(
            [Browser("firefox", BrowserType.Firefox, new("work \"pro\" (par défaut)", "work \"pro\""), new("50%", "50%"))]);

        string content = FileManagerMenu.DolphinContent("/opt/my apps/browserrouter", groups);

        Assert.Equal($$"""
            {{FileManagerMenu.Marker}}
            [Desktop Entry]
            Type=Service
            X-KDE-ServiceTypes=KonqPopupMenu/Plugin
            MimeType=application/x-executable;application/x-pie-executable;application/x-sharedlib;application/x-shellscript;application/x-desktop;
            Actions=a000;a001;a002;a003;_SEPARATOR_;a004;
            X-KDE-Submenu=BrowserRouter
            X-KDE-Priority=TopLevel

            [Desktop Action a000]
            Name=Firefox : Dernier profil utilisé
            Exec="/opt/my apps/browserrouter" --set-app %f firefox

            [Desktop Action a001]
            Name=Firefox : Navigation privée
            Exec="/opt/my apps/browserrouter" --set-app %f firefox --incognito

            [Desktop Action a002]
            Name=Firefox : work "pro" (par défaut)
            Exec="/opt/my apps/browserrouter" --set-app %f firefox --profile "work \\"pro\\""

            [Desktop Action a003]
            Name=Firefox : 50%
            Exec="/opt/my apps/browserrouter" --set-app %f firefox --profile 50%%

            [Desktop Action a004]
            Name=Aucune règle (cible par défaut)
            Exec="/opt/my apps/browserrouter" --set-app %f --none

            """.ReplaceLineEndings("\n"), content);
    }

    [Theory]
    [InlineData("50%")]
    [InlineData("work \"pro\"")]
    [InlineData("a\\b $HOME `x` 'y'")]
    [InlineData("Profile 1")]
    public void DolphinExec_RoundTripsThroughTheExecParser(string profile)
    {
        string exec = FileManagerMenu.DolphinExec("/opt/my apps/browserrouter", ["chrome", "--profile", profile]);

        // Le fichier est lu comme une valeur "string" (\\ → \), puis découpé selon les règles de Exec.
        List<string> words = DesktopEntry.SplitExec(DesktopEntry.UnescapeString(exec));

        Assert.Equal(["/opt/my apps/browserrouter", "--set-app", "%f", "chrome", "--profile", profile], words);
    }

    [Fact]
    public void DolphinExec_RelativeRouterPath_Throws()
    {
        Assert.Throws<ArgumentException>(() => FileManagerMenu.DolphinExec("browserrouter", []));
    }

    [Fact]
    public void DesktopString_EscapesBackslashAndControlCharacters()
    {
        Assert.Equal("a\\\\b c", FileManagerMenu.DesktopString("a\\b\nc"));
    }

    [Fact]
    public void NautilusScripts_FolderPerBrowser_SanitizedUniqueNames()
    {
        List<FileManagerMenuGroup> groups = FileManagerMenu.BuildGroups(
        [
            Browser("chrome", BrowserType.Chrome, new("a/b", "P1"), new("a-b", "P2"), new(".hidden", "P3")),
        ]);

        List<KeyValuePair<string, string>> scripts = FileManagerMenu.NautilusScripts(Router, groups);

        Assert.Equal(
        [
            "Chrome/Dernier profil utilisé", "Chrome/Incognito", "Chrome/a-b", "Chrome/a-b (2)", "Chrome/hidden",
            "Aucune règle (cible par défaut)",
        ], scripts.Select(s => s.Key));
        Assert.Equal($"#!/bin/sh\n{FileManagerMenu.Marker}\n[ \"$#\" -ge 1 ] || exit 0\nexec '{Router}' --set-app \"$1\" 'chrome' '--profile' 'P2'\n",
            scripts[3].Value);
        Assert.EndsWith(" --set-app \"$1\" '--none'\n", scripts[^1].Value);
    }

    [Theory]
    [InlineData("simple", "'simple'")]
    [InlineData("it's", "'it'\\''s'")]
    [InlineData("$HOME `x` \"y\" 100%", "'$HOME `x` \"y\" 100%'")]
    public void ShellQuote_SingleQuotes(string value, string expected)
    {
        Assert.Equal(expected, FileManagerMenu.ShellQuote(value));
    }

    [Fact]
    public void ShellQuote_ControlCharacter_Throws()
    {
        Assert.Throws<ArgumentException>(() => FileManagerMenu.ShellQuote("a\nb"));
    }

    [Fact]
    public void Remove_DeletesOnlyMarkedFiles_AnyOs()
    {
        var environment = new LinuxEnvironment(_root, _root, null, _root);
        string dolphin = Path.Combine(FileManagerMenu.DolphinDirectory(environment), FileManagerMenu.DolphinFileName);
        string ours = Path.Combine(FileManagerMenu.NautilusDirectory(environment), "Chrome", "Incognito");
        string foreign = Path.Combine(FileManagerMenu.NautilusDirectory(environment), "Chrome", "Notes");
        Directory.CreateDirectory(Path.GetDirectoryName(dolphin)!);
        Directory.CreateDirectory(Path.GetDirectoryName(ours)!);
        File.WriteAllText(dolphin, "[Desktop Entry]\nType=Service\n"); // même nom, pas à BrowserRouter
        File.WriteAllText(ours, FileManagerMenu.NautilusScript(Router, ["chrome", "--incognito"]));
        File.WriteAllText(foreign, "#!/bin/sh\necho mine\n");

        Assert.Equal(1, FileManagerMenu.Remove(environment));
        Assert.True(File.Exists(dolphin));
        Assert.False(File.Exists(ours));
        Assert.True(File.Exists(foreign));

        File.Delete(foreign);
        Assert.Equal(0, FileManagerMenu.Remove(environment));
        Assert.False(Directory.Exists(FileManagerMenu.NautilusDirectory(environment))); // dossiers vides supprimés
    }

    // ---- --set-app sur un .desktop ----

    [Theory]
    [InlineData("Exec=/usr/bin/code --unity-launch %F", "/usr/bin/code")]
    [InlineData("Exec=postman %U", "postman")]
    [InlineData("Exec = \"/opt/My App/app\" --x", "/opt/My App/app")]
    [InlineData("Exec=env GDK_BACKEND=x11 BAMF=1 /opt/zoom/ZoomLauncher %U", "/opt/zoom/ZoomLauncher")]
    [InlineData("Exec=/opt/app\\sdir/run", "/opt/app")] // \s devient une espace avant le découpage (spécification)
    [InlineData("Exec=\"/opt/a\\\\\\\\b/run\"", "/opt/a\\b/run")]
    [InlineData("Exec=/opt/100%%/run", "/opt/100%/run")]
    [InlineData("Exec=env -u WAYLAND_DISPLAY /usr/bin/code %U", "/usr/bin/code")]
    [InlineData("Exec=env -iu WAYLAND_DISPLAY -C /tmp FOO=1 /usr/bin/code %U", "/usr/bin/code")]
    [InlineData("Exec=env --unset WAYLAND_DISPLAY --chdir=/tmp /usr/bin/code", "/usr/bin/code")]
    [InlineData("Exec=env -uWAYLAND_DISPLAY --unset=X - /usr/bin/code", "/usr/bin/code")]
    [InlineData("Exec=env -- FOO=1 /usr/bin/code", "/usr/bin/code")]
    public void ExecProgram_FirstWordOfExec(string execLine, string expected)
    {
        string content = $"# lanceur\n[Desktop Entry]\nName=App\n{execLine}\nExec[fr]=ignored\n\n[Desktop Action new]\nExec=other\n";

        Assert.Equal(expected, DesktopEntry.ExecProgram(content));
    }

    [Fact]
    public void ExecProgram_KeyInAnotherGroupOnly_Throws()
    {
        var ex = Assert.Throws<InvalidDataException>(() =>
            DesktopEntry.ExecProgram("[Desktop Entry]\nName=App\n[Desktop Action new]\nExec=/usr/bin/app\n"));
        Assert.Contains("Exec", ex.Message);
    }

    [Theory]
    [InlineData("Exec=/usr/bin/flatpak run --branch=stable --arch=x86_64 com.slack.Slack @@u %U @@", "Flatpak")]
    [InlineData("Exec=slack %U\nX-Flatpak=com.slack.Slack", "Flatpak")]
    [InlineData("Exec=/snap/bin/spotify %U", "Snap")]
    [InlineData("Exec=env BAMF_DESKTOP_FILE_HINT=/var/lib/snapd/desktop/applications/x.desktop /snap/bin/x %U", "Snap")]
    [InlineData("Exec=sh -c \"cd ~/app && ./run\"", "sh")]
    [InlineData("Exec=env", "Programme introuvable")]
    [InlineData("Exec=env -u WAYLAND_DISPLAY", "Programme introuvable")]
    [InlineData("Exec=env -S \"code --new-window\" %U", "-S")]
    [InlineData("Exec=env --split-string=\"code\" %U", "--split-string")]
    public void ExecProgram_UnusableLauncher_ThrowsWithReason(string execLine, string reason)
    {
        var ex = Assert.Throws<InvalidDataException>(() => DesktopEntry.ExecProgram($"[Desktop Entry]\n{execLine}\n"));
        Assert.Contains(reason, ex.Message);
    }

    [Fact]
    public void SplitExec_QuotedAndPlainWords()
    {
        Assert.Equal(["/a b/c", "--x", "it's", "%u"], DesktopEntry.SplitExec("\"/a b/c\"  --x it's %u"));
        Assert.Equal(["a\"b", "$", "`", "\\"], DesktopEntry.SplitExec("\"a\\\"b\" \"\\$\" \"\\`\" \"\\\\\""));
    }
}
