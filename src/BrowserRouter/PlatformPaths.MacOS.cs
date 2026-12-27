using System.Runtime.Versioning;

namespace BrowserRouter;

/// <summary>
/// Emplacements macOS : bundles de /Applications et ~/Applications, puis LaunchServices (par identifiant de bundle) ;
/// profils sous ~/Library/Application Support. Chemins en fonctions pures, testées sur tout OS.
/// </summary>
internal static partial class PlatformPaths
{
    /// <param name="Bundle">Nom du bundle dans un dossier Applications.</param>
    /// <param name="Executable">Exécutable, relatif au bundle.</param>
    /// <param name="BundleId">Identifiant connu de LaunchServices.</param>
    /// <param name="UserData">Dossier "User Data" (Chromium) sous ~/Library/Application Support.</param>
    private sealed record MacBrowser(string Bundle, string Executable, string BundleId, string? UserData);

    /// <summary>Emplacements d'un navigateur intégré (Browsers.BuiltInNames), insensible à la casse ; null sinon.</summary>
    private static MacBrowser? FindMacBrowser(string builtInName) => builtInName.ToLowerInvariant() switch
    {
        "chrome" => new("Google Chrome.app", "Contents/MacOS/Google Chrome", "com.google.Chrome", "Google/Chrome"),
        "edge" => new("Microsoft Edge.app", "Contents/MacOS/Microsoft Edge", "com.microsoft.edgemac", "Microsoft Edge"),
        "brave" => new("Brave Browser.app", "Contents/MacOS/Brave Browser", "com.brave.Browser", "BraveSoftware/Brave-Browser"),
        "firefox" => new("Firefox.app", "Contents/MacOS/firefox", "org.mozilla.firefox", null),
        _ => null,
    };

    private static string HomeDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Emplacements usuels, puis LaunchServices, interrogé seulement si aucun d'eux n'a convenu.</summary>
    [SupportedOSPlatform("macos")]
    private static IEnumerable<string> MacBrowserCandidates(string builtInName)
    {
        if (FindMacBrowser(builtInName) is not MacBrowser browser)
            yield break;
        foreach (string candidate in MacBrowserInstallCandidates(builtInName, HomeDirectory))
            yield return candidate;
        if (AppBundle.FindApplication(browser.BundleId) is string bundle)
            yield return Join(bundle, browser.Executable);
    }

    /// <summary>/Applications, puis ~/Applications. Le binaire du bundle, jamais "open", qui peut rester bloqué.</summary>
    internal static string[] MacBrowserInstallCandidates(string builtInName, string home) =>
        FindMacBrowser(builtInName) is not MacBrowser browser
            ? []
            :
            [
                $"/Applications/{browser.Bundle}/{browser.Executable}",
                Join(home, $"Applications/{browser.Bundle}/{browser.Executable}"),
            ];

    /// <summary>Dossier "User Data" d'un navigateur Chromium ; null pour Firefox ou un navigateur inconnu.</summary>
    internal static string? MacChromiumUserDataDirectory(string builtInName, string home) =>
        FindMacBrowser(builtInName)?.UserData is string userData ? Join(home, "Library/Application Support/" + userData) : null;

    /// <summary>Dossier de profiles.ini.</summary>
    internal static string MacFirefoxDirectory(string home) => Join(home, "Library/Application Support/Firefox");

    /// <summary>Fichier existant (lien suivi) avec au moins un droit d'exécution ; false si illisible.</summary>
    [SupportedOSPlatform("macos")]
    internal static bool IsMacExecutable(string path)
    {
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        try
        {
            return File.Exists(path) && (File.GetUnixFileMode(path) & execute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
