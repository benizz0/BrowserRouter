using System.Runtime.Versioning;
using LinuxEnvironment = BrowserRouter.PlatformPaths.LinuxEnvironment;

namespace BrowserRouter.Tests;

/// <summary>
/// Étape 6c, Linux : fichier browserrouter.desktop de --register. Contenu et chemins sur tout OS ; écriture et
/// suppression dans un dossier temporaire sous Linux, jamais dans le vrai ~/.local/share/applications.
/// </summary>
public class DesktopEntryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Content_DeclaresOnlyHttpAndHttps()
    {
        string content = DesktopEntry.Content("/home/u/.local/bin/browserrouter");

        Assert.Equal("""
            [Desktop Entry]
            Type=Application
            Name=BrowserRouter
            Exec=/home/u/.local/bin/browserrouter %u
            MimeType=x-scheme-handler/http;x-scheme-handler/https;
            Categories=Network;WebBrowser;
            Terminal=false

            """.ReplaceLineEndings("\n"), content);
        Assert.DoesNotContain("DBusActivatable", content);
        Assert.DoesNotContain("text/html", content);
        Assert.DoesNotContain("\r", content);
    }

    [Theory]
    [InlineData("/usr/local/bin/browserrouter", "/usr/local/bin/browserrouter")]
    [InlineData("/opt/my apps/browserrouter", "\"/opt/my apps/browserrouter\"")]
    [InlineData("/opt/100%/browserrouter", "/opt/100%%/browserrouter")]
    [InlineData("/opt/a$b/browserrouter", "\"/opt/a\\\\$b/browserrouter\"")]
    [InlineData("/opt/a\"b/browserrouter", "\"/opt/a\\\\\"b/browserrouter\"")]
    [InlineData("/opt/a\\b/browserrouter", "\"/opt/a\\\\\\\\b/browserrouter\"")]
    [InlineData("/opt/it's/browserrouter", "\"/opt/it's/browserrouter\"")]
    public void QuoteExecArgument_FollowsTheSpecification(string path, string expected)
    {
        Assert.Equal(expected, DesktopEntry.QuoteExecArgument(path));
    }

    [Theory]
    [InlineData("browserrouter")]
    [InlineData("bin/browserrouter")]
    [InlineData("/opt/a\nb/browserrouter")]
    [InlineData("/opt/a\tb/browserrouter")]
    public void ExecLine_RelativeOrControlCharacters_AreRefused(string path)
    {
        Assert.Throws<ArgumentException>(() => DesktopEntry.ExecLine(path));
    }

    [Fact]
    public void ExecLine_EndsWithUrlFieldCode()
    {
        Assert.Equal("\"/opt/my apps/browserrouter\" %u", DesktopEntry.ExecLine("/opt/my apps/browserrouter"));
    }

    [Theory]
    [InlineData(null, "/home/u/.local/share/applications")]
    [InlineData("/data/u", "/data/u/applications")]
    [InlineData("/data/u/", "/data/u/applications")]
    public void UserDirectory_XdgDataHome_ElseLocalShare(string? dataHome, string expected)
    {
        Assert.Equal(expected, DesktopEntry.UserDirectory(new LinuxEnvironment("/home/u", "/home/u/.config", null, dataHome)));
    }

    [Theory]
    [InlineData("/data/u", "/data/u")]
    [InlineData("data/u", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void XdgDataHome_RelativeIsIgnored(string? value, string? expected)
    {
        Assert.Equal(expected, LinuxEnvironment.AbsoluteOrNull(value));
    }

    [Fact]
    public void SetDefaultCommand_OnlyHttpAndHttps()
    {
        Assert.Equal("xdg-mime default browserrouter.desktop x-scheme-handler/http x-scheme-handler/https",
            DesktopEntry.SetDefaultCommand(DesktopEntry.FileName));
    }

    [Fact]
    public void Remove_MissingFile_IsFalse_AndTouchesNothingElse()
    {
        Directory.CreateDirectory(_root);
        string other = Path.Combine(_root, "firefox.desktop");
        File.WriteAllText(other, "[Desktop Entry]\n");

        Assert.False(DesktopEntry.Remove(_root));
        Assert.True(File.Exists(other));
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void Install_ThenRemove_LeavesOnlyOtherFiles()
    {
        string applications = Path.Combine(_root, "share", "applications");
        Directory.CreateDirectory(applications);
        string other = Path.Combine(applications, "firefox.desktop");
        File.WriteAllText(other, "[Desktop Entry]\n");

        string path = DesktopEntry.Install(applications, "/opt/BrowserRouter/browserrouter");
        string reinstalled = DesktopEntry.Install(applications, "/usr/local/bin/browserrouter");

        Assert.Equal(path, reinstalled);
        Assert.Equal(Path.Combine(applications, DesktopEntry.FileName), path);
        Assert.Equal(DesktopEntry.Content("/usr/local/bin/browserrouter"), File.ReadAllText(path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            File.GetUnixFileMode(path));
        Assert.Equal(2, Directory.GetFiles(applications).Length); // pas de fichier temporaire laissé

        Assert.True(DesktopEntry.Remove(applications));
        Assert.Equal([other], Directory.GetFiles(applications));
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void Install_CreatesTheDirectory()
    {
        string applications = Path.Combine(_root, "new", "applications");

        DesktopEntry.Install(applications, "/usr/local/bin/browserrouter");

        Assert.True(File.Exists(Path.Combine(applications, DesktopEntry.FileName)));
    }

    [LinuxFact]
    [SupportedOSPlatform("linux")]
    public void FindLinuxCommand_OnlyExecutableInAbsolutePath()
    {
        string bin = Path.Combine(_root, "bin");
        Directory.CreateDirectory(bin);
        string tool = Path.Combine(bin, "update-desktop-database");
        File.WriteAllText(tool, "#!/bin/sh\n");
        var env = new LinuxEnvironment("/home/u", "/home/u/.config", $"relative:{bin}");

        Assert.Null(PlatformPaths.FindLinuxCommand("update-desktop-database", env));
        File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.Equal(tool, PlatformPaths.FindLinuxCommand("update-desktop-database", env));
        Assert.Null(PlatformPaths.FindLinuxCommand("missing-tool", env));
    }
}
