using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BrowserRouter.Tests;

/// <summary>Écrit sous HKCU\Software\BrowserRouterTests\&lt;guid&gt; (jamais dans les vraies clés), nettoyé après chaque test.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistrationTests : IDisposable
{
    private const string Exe = @"C:\Tools\BrowserRouter\browserrouter.exe";
    private readonly string _rootPath = $@"Software\BrowserRouterTests\{Guid.NewGuid():N}";
    private readonly RegistryKey _root;

    public RegistrationTests() => _root = Registry.CurrentUser.CreateSubKey(_rootPath);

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

    [WindowsFact]
    public void Register_WritesProgIdWithQuotedCommandAndIcon()
    {
        Registration.Register(_root, Exe);

        Assert.Equal("\"C:\\Tools\\BrowserRouter\\browserrouter.exe\" \"%1\"", Value(@"Software\Classes\BrowserRouterURL\shell\open\command"));
        Assert.Equal("", Value(@"Software\Classes\BrowserRouterURL", "URL Protocol"));
    }

    [WindowsFact]
    public void Register_IconReferences_AreUnquoted()
    {
        // Comme ChromeHTML / Firefox : "chemin,index" sans guillemets, même avec des espaces.
        const string exe = @"C:\Program Files\Browser Router\browserrouter.exe";
        Registration.Register(_root, exe);

        const string expected = @"C:\Program Files\Browser Router\browserrouter.exe,0";
        Assert.Equal(expected, Value(@"Software\Classes\BrowserRouterURL\DefaultIcon"));
        Assert.Equal(expected, Value(@"Software\Classes\BrowserRouterURL\Application", "ApplicationIcon"));
        Assert.Equal(expected, Value(@"Software\Clients\StartMenuInternet\BrowserRouter\DefaultIcon"));
        Assert.Equal(expected, Value(@"Software\Clients\StartMenuInternet\BrowserRouter\Capabilities", "ApplicationIcon"));
    }

    [WindowsFact]
    public void Register_OnlyHttpAndHttps_NoFileAssociations()
    {
        Registration.Register(_root, Exe);

        Assert.Null(_root.OpenSubKey(@"Software\Clients\StartMenuInternet\BrowserRouter\Capabilities\FileAssociations"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\BrowserRouterHTML"));
        Assert.Null(_root.OpenSubKey(@"Software\Classes\.html"));
    }

    [WindowsFact]
    public void Unregister_CleansLegacyHtmlKeys_KeepsOtherOpenWithEntries()
    {
        // Clés laissées par une version précédente qui déclarait .htm/.html.
        using (RegistryKey legacy = _root.CreateSubKey(@"Software\Classes\BrowserRouterHTML\shell\open\command"))
            legacy.SetValue("", "x");
        using (RegistryKey openWith = _root.CreateSubKey(@"Software\Classes\.htm\OpenWithProgids"))
        {
            openWith.SetValue("FirefoxHTML", "");
            openWith.SetValue("BrowserRouterHTML", "");
        }

        Registration.Unregister(_root);

        Assert.Null(_root.OpenSubKey(@"Software\Classes\BrowserRouterHTML"));
        using RegistryKey remaining = _root.OpenSubKey(@"Software\Classes\.htm\OpenWithProgids")!;
        Assert.DoesNotContain("BrowserRouterHTML", remaining.GetValueNames());
        Assert.Contains("FirefoxHTML", remaining.GetValueNames());
    }

    [WindowsFact]
    public void IsRegistered_ReflectsRegisterAndUnregister()
    {
        Assert.False(Registration.IsRegistered(_root));
        Registration.Register(_root, Exe);
        Assert.True(Registration.IsRegistered(_root));
        Registration.Unregister(_root);
        Assert.False(Registration.IsRegistered(_root));
    }

    [WindowsFact]
    public void CurrentDefaultProgId_PrefersUserChoiceLatest()
    {
        const string baseKey = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https";
        using (RegistryKey old = _root.CreateSubKey(baseKey + @"\UserChoice"))
            old.SetValue("ProgId", "ChromeHTML");
        Assert.Equal("ChromeHTML", Registration.CurrentDefaultProgId(_root, "https"));

        // Windows 11 25H2 : le nouveau choix va dans UserChoiceLatest\ProgId, l'ancien UserChoice reste.
        using (RegistryKey latest = _root.CreateSubKey(baseKey + @"\UserChoiceLatest\ProgId"))
            latest.SetValue("ProgId", "BrowserRouterURL");

        Assert.Equal("BrowserRouterURL", Registration.CurrentDefaultProgId(_root, "https"));
        Assert.True(Registration.IsDefaultBrowser(_root));
    }

    [WindowsTheory]
    [InlineData(false, "ms-settings:defaultapps?registeredAppUser=BrowserRouter")]
    [InlineData(true, "ms-settings:defaultapps?registeredAppMachine=BrowserRouter")]
    public void DefaultAppsSettingsUri_DependsOnScope(bool machine, string expected)
    {
        Assert.Equal(expected, Registration.DefaultAppsSettingsUri(machine));
    }

    [WindowsFact]
    public void Register_WritesProgIdApplicationSubkey()
    {
        Registration.Register(_root, Exe);

        const string app = @"Software\Classes\BrowserRouterURL\Application";
        Assert.Equal("BrowserRouter", Value(app, "ApplicationName"));
        Assert.False(string.IsNullOrEmpty(Value(app, "ApplicationDescription") as string));
        Assert.Equal("BrowserRouter", Value(app, "ApplicationCompany"));
    }

    [WindowsFact]
    public void Register_WritesCapabilitiesAndUrlAssociations()
    {
        Registration.Register(_root, Exe);

        const string caps = @"Software\Clients\StartMenuInternet\BrowserRouter\Capabilities";
        Assert.Equal("BrowserRouter", Value(caps, "ApplicationName"));
        Assert.False(string.IsNullOrEmpty(Value(caps, "ApplicationDescription") as string));
        Assert.Equal("BrowserRouterURL", Value(caps + @"\URLAssociations", "http"));
        Assert.Equal("BrowserRouterURL", Value(caps + @"\URLAssociations", "https"));
        Assert.Equal("BrowserRouter", Value(caps + @"\StartMenu", "StartMenuInternet"));
        Assert.Equal(caps, Value(@"Software\RegisteredApplications", "BrowserRouter"));
    }

    [WindowsFact]
    public void Register_IsIdempotent_AndUpdatesPath()
    {
        Registration.Register(_root, Exe);
        Registration.Register(_root, @"D:\New\browserrouter.exe");

        Assert.Equal("\"D:\\New\\browserrouter.exe\" \"%1\"", Value(@"Software\Classes\BrowserRouterURL\shell\open\command"));
    }

    [WindowsFact]
    public void Unregister_RemovesOnlyOwnKeysAndValues()
    {
        using (RegistryKey other = _root.CreateSubKey(@"Software\RegisteredApplications"))
            other.SetValue("Other Browser", @"Software\Clients\StartMenuInternet\Other\Capabilities");
        using (_root.CreateSubKey(@"Software\Classes\ChromeHTML")) { }

        Registration.Register(_root, Exe);
        Registration.Unregister(_root);

        Assert.Null(_root.OpenSubKey(@"Software\Classes\BrowserRouterURL"));
        Assert.Null(_root.OpenSubKey(@"Software\Clients\StartMenuInternet\BrowserRouter"));
        Assert.Null(Value(@"Software\RegisteredApplications", "BrowserRouter"));
        Assert.NotNull(Value(@"Software\RegisteredApplications", "Other Browser"));
        Assert.NotNull(_root.OpenSubKey(@"Software\Classes\ChromeHTML"));
    }

    [WindowsFact]
    public void Unregister_WhenNothingRegistered_DoesNotThrow()
    {
        Registration.Unregister(_root);
    }

    [WindowsFact]
    public void IsDefaultBrowser_ReadsUserChoice()
    {
        Assert.False(Registration.IsDefaultBrowser(_root));

        using (RegistryKey choice = _root.CreateSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice"))
            choice.SetValue("ProgId", "BrowserRouterURL");

        Assert.True(Registration.IsDefaultBrowser(_root));
        Assert.Equal("BrowserRouterURL", Registration.CurrentDefaultProgId(_root, "https"));
        Assert.Null(Registration.CurrentDefaultProgId(_root, "http"));
    }
}
