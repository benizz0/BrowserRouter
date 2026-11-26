namespace BrowserRouter.Tests;

public class LoggerTests
{
    [Fact]
    public void SanitizeUrl_DropsQueryStringAndFragment()
    {
        string logged = Logger.SanitizeUrl("https://login.example.com/oauth/callback?code=SECRET123&state=abc#token=XYZ");

        Assert.Equal("https://login.example.com/oauth/callback", logged);
        Assert.DoesNotContain("SECRET123", logged);
        Assert.DoesNotContain("XYZ", logged);
    }

    [Fact]
    public void SanitizeUrl_DropsUserInfo_KeepsPort()
    {
        Assert.Equal("https://example.com:8443/a", Logger.SanitizeUrl("https://user:p4ss@example.com:8443/a"));
    }

    [Fact]
    public void SanitizeUrl_NonWebScheme_LogsOnlyScheme()
    {
        Assert.Equal("mailto:…", Logger.SanitizeUrl("mailto:someone@example.com"));
    }

    [Fact]
    public void SanitizeUrl_Unparseable_StillCutsQuery()
    {
        Assert.Equal("not a url", Logger.SanitizeUrl("not a url?token=abc"));
    }

    [Fact]
    public void SanitizeUrl_TruncatesLongUrls()
    {
        string logged = Logger.SanitizeUrl("https://example.com/" + new string('a', 500));

        Assert.Equal(Logger.MaxUrlLength + 1, logged.Length);
        Assert.EndsWith("…", logged);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void SanitizeUrl_Empty_IsDash(string? url)
    {
        Assert.Equal("-", Logger.SanitizeUrl(url));
    }

    [Fact]
    public void Format_IsSingleLine_WithAllFields()
    {
        var postman = new ProcessInfo(42, "Postman.exe", @"C:\Apps\Postman.exe");
        var chain = new[] { new ProcessInfo(43, "cmd.exe", @"C:\Windows\System32\cmd.exe"), postman };
        var decision = new RouteDecision("Profile 2", 0, "rule#0 process=Postman.exe", postman);

        string line = Logger.Format(DateTimeOffset.Now, chain, "https://x.test/cb?code=1", decision, 7, "Boom:\r\nline2");

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.Contains("chain=cmd.exe(43) < Postman.exe(42)\t", line);
        Assert.Contains("caller=Postman.exe(42)\t", line);
        Assert.Contains("url=https://x.test/cb\t", line);
        Assert.Contains("rule=rule#0 process=Postman.exe", line);
        Assert.Contains("profile=Profile 2", line);
        Assert.Contains("ms=7", line);
        Assert.Contains("error=Boom:", line);
    }

    [Fact]
    public void Format_NoChain_NoProfile()
    {
        string line = Logger.Format(DateTimeOffset.Now, [], null, new RouteDecision(null, -1, "non-http"), 1, null);

        Assert.Contains("chain=-", line);
        Assert.Contains("caller=-", line);
        Assert.Contains("profile=(none)", line);
        Assert.DoesNotContain("error=", line);
    }

    [Fact]
    public void Append_RotatesAboveOneMegabyte()
    {
        string dir = Path.Combine(Path.GetTempPath(), "BrowserRouterTests", Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, Logger.FileName), new byte[Logger.MaxBytes + 1]);

            Logger.Append(dir, "new line");

            Assert.True(File.Exists(Path.Combine(dir, Logger.RotatedFileName)));
            Assert.Equal("new line" + Environment.NewLine, File.ReadAllText(Path.Combine(dir, Logger.FileName)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
