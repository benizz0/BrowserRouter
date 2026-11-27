using Microsoft.Win32;

namespace BrowserRouter.Tests;

/// <summary>Écrit sous HKCU\Software\BrowserRouterTests\&lt;guid&gt; (jamais dans les vraies clés), nettoyé après chaque test.</summary>
public sealed class RegistrationTests : IDisposable
{
    private const string Exe = @"C:\Tools\BrowserRouter\router.exe";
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

    [Fact]
    public void Register_WritesProgIdWithQuotedCommandAndIcon()
    {
        Registration.Register(_root, Exe);

        Assert.Equal("\"C:\\Tools\\BrowserRouter\\router.exe\" \"%1\"", Value(@"Software\Classes\BrowserRouterURL\shell\open\command"));
        Assert.Equal("\"C:\\Tools\\BrowserRouter\\router.exe\",0", Value(@"Software\Classes\BrowserRouterURL\DefaultIcon"));
        Assert.Equal("", Value(@"Software\Classes\BrowserRouterURL", "URL Protocol"));
    }

    [Fact]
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

    [Fact]
    public void Register_IsIdempotent_AndUpdatesPath()
    {
        Registration.Register(_root, Exe);
        Registration.Register(_root, @"D:\New\router.exe");

        Assert.Equal("\"D:\\New\\router.exe\" \"%1\"", Value(@"Software\Classes\BrowserRouterURL\shell\open\command"));
    }

    [Fact]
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

    [Fact]
    public void Unregister_WhenNothingRegistered_DoesNotThrow()
    {
        Registration.Unregister(_root);
    }

    [Fact]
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
