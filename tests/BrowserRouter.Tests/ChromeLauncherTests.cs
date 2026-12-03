namespace BrowserRouter.Tests;

public class ChromeLauncherTests
{
    private const string Chrome = @"C:\Chrome\chrome.exe";

    [Fact]
    public void WithProfile_PassesProfileThenSingleArgumentUrl()
    {
        var startInfo = ChromeLauncher.BuildStartInfo(Chrome, "Profile 2", "https://example.com/?a=1&b=2");

        Assert.Equal(new[] { "--profile-directory=Profile 2", "--single-argument", "https://example.com/?a=1&b=2" }, startInfo.ArgumentList);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(Path.GetDirectoryName(Chrome), startInfo.WorkingDirectory); // C:\Chrome sous Windows
    }

    [Fact]
    public void WithoutProfile_OnlyUrl()
    {
        var startInfo = ChromeLauncher.BuildStartInfo(Chrome, null, "mailto:x@example.com");

        Assert.Equal(new[] { "--single-argument", "mailto:x@example.com" }, startInfo.ArgumentList);
    }

    [Fact]
    public void FlagLikeUrl_StaysBehindSingleArgument()
    {
        var startInfo = ChromeLauncher.BuildStartInfo(Chrome, null, "--disable-web-security");

        Assert.Equal("--single-argument", startInfo.ArgumentList[0]);
        Assert.Equal("--disable-web-security", startInfo.ArgumentList[1]);
    }

    [Fact]
    public void Incognito_WithoutProfile_FlagBeforeUrl()
    {
        var startInfo = ChromeLauncher.BuildStartInfo(Chrome, null, "https://example.com/", incognito: true);

        Assert.Equal(new[] { "--incognito", "--single-argument", "https://example.com/" }, startInfo.ArgumentList);
    }

    [Fact]
    public void Incognito_WithProfile_ProfileThenIncognitoThenUrl()
    {
        var startInfo = ChromeLauncher.BuildStartInfo(Chrome, "Profile 3", "https://example.com/", incognito: true);

        Assert.Equal(new[] { "--profile-directory=Profile 3", "--incognito", "--single-argument", "https://example.com/" }, startInfo.ArgumentList);
    }

    [Fact]
    public void NoUrl_NoArguments()
    {
        Assert.Empty(ChromeLauncher.BuildStartInfo(Chrome, null, null).ArgumentList);
    }

    [Fact]
    public void ResolveChromePath_KeepsExistingConfiguredPath()
    {
        string existing = Environment.ProcessPath!;

        Assert.Equal(existing, ChromeLauncher.ResolveChromePath(existing));
    }
}
