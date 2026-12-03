namespace BrowserRouter.Tests;

/// <summary>Points d'entrée par plateforme : PlatformPaths, commandes propres à Windows, appelant.</summary>
public class PlatformTests
{
    [Fact]
    public void ConfigDirectory_IsBrowserRouterUnderApplicationData()
    {
        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "BrowserRouter");
        Assert.True(Path.IsPathRooted(PlatformPaths.ConfigDirectory));
        Assert.Equal(expected, PlatformPaths.ConfigDirectory);
        Assert.Equal(expected, ConfigLoader.DefaultDirectory);
    }

    [Fact]
    public void UnknownBrowser_HasNoLocation()
    {
        Assert.Empty(PlatformPaths.BrowserCandidates("vivaldi"));
        Assert.Empty(PlatformPaths.BrowserInstallCandidates("vivaldi"));
        Assert.Null(PlatformPaths.ChromiumUserDataDirectory("vivaldi"));
        Assert.Null(PlatformPaths.ChromiumUserDataDirectory("firefox"));
    }

    [WindowsFact]
    public void Windows_BrowserInstallCandidates_ProgramFilesThenX86ThenLocalAppData()
    {
        const string relative = @"Microsoft\Edge\Application\msedge.exe";
        Assert.Equal(
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), relative),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), relative),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), relative),
        ], PlatformPaths.BrowserInstallCandidates("Edge"));
    }

    [WindowsFact]
    public void Windows_BrowserCandidates_EndWithInstallCandidates()
    {
        string[] install = PlatformPaths.BrowserInstallCandidates("chrome");
        List<string> all = PlatformPaths.BrowserCandidates("chrome").ToList();
        Assert.Equal(install, all.Skip(all.Count - install.Length));
        Assert.True(all.Count - install.Length <= 2); // App Paths HKCU, HKLM
    }

    [WindowsFact]
    public void Windows_ProfileDirectories()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        Assert.Equal(Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), PlatformPaths.ChromiumUserDataDirectory("brave"));
        Assert.Equal(Path.Combine(roaming, @"Mozilla\Firefox"), PlatformPaths.FirefoxDirectory);
        Assert.Equal(Path.Combine(roaming, @"Mozilla\Firefox\profiles.ini"), FirefoxProfiles.DefaultProfilesIniPath);
    }

    [Theory]
    [InlineData("--register", false)]
    [InlineData("--unregister", false)]
    [InlineData("--add-context-menu", true)]
    [InlineData("--remove-context-menu", true)]
    [InlineData("--add-modern-context-menu", true)]
    [InlineData("--remove-modern-context-menu", true)]
    [InlineData("--help", false)]
    [InlineData("--list-profiles", false)]
    [InlineData("--test", false)]
    [InlineData("--config", false)]
    [InlineData("--set-app", false)]
    public void IsWindowsOnly(string name, bool expected)
    {
        Assert.Equal(expected, Commands.IsWindowsOnly(Commands.Identify([name])!.Value));
    }

    [Fact]
    public void NotSupported_IsAClearError()
    {
        CommandResult result = Commands.NotSupported("--add-context-menu");
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--add-context-menu", result.Text);
        Assert.Contains("Windows", result.Text);
    }

    [NonWindowsFact]
    public void NonWindows_WindowsOnlyCommands_AnswerWithoutThrowing()
    {
        foreach (string name in new[] { "--add-context-menu", "--remove-context-menu",
                     "--add-modern-context-menu", "--remove-modern-context-menu" })
        {
            string[] args = [name, "--machine"];
            CommandResult result = Commands.Run(Commands.Identify(args)!.Value, args);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Windows", result.Text);
        }
    }

    [Fact]
    public void NotSupported_NamesThePlatforms()
    {
        Assert.Contains("seulement sous Windows et Linux", Commands.NotSupported("--register", "Windows et Linux").Text);
    }

    [UnsupportedOsFact]
    public void UnsupportedOs_NoCaller_NoBrowserLocation()
    {
        string[] register = ["--register"];
        CommandResult result = Commands.Run(Command.Register, register);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Windows et Linux", result.Text);

        Assert.Null(ParentProcessResolver.GetParent(Environment.ProcessId));
        Assert.Empty(ParentProcessResolver.GetChain(Environment.ProcessId));
        Assert.Empty(PlatformPaths.BrowserCandidates("chrome"));
        Assert.Null(FirefoxProfiles.DefaultProfilesIniPath);
    }
}
