using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BrowserRouter;

/// <summary>Emplacements Windows : registre App Paths, Program Files, %LOCALAPPDATA%, %APPDATA%.</summary>
internal static partial class PlatformPaths
{
    /// <param name="ExeName">Nom de l'exe, clé de App Paths.</param>
    /// <param name="RelativePath">Chemin de l'exe sous Program Files, Program Files (x86) ou %LOCALAPPDATA%.</param>
    /// <param name="UserDataRelativePath">Dossier "User Data" (Chromium) sous %LOCALAPPDATA%.</param>
    private sealed record WindowsBrowser(string ExeName, string RelativePath, string? UserDataRelativePath);

    /// <summary>Emplacements d'un navigateur intégré (Browsers.BuiltInNames), insensible à la casse ; null sinon.</summary>
    private static WindowsBrowser? FindWindowsBrowser(string builtInName) => builtInName.ToLowerInvariant() switch
    {
        "chrome" => new("chrome.exe", @"Google\Chrome\Application\chrome.exe", @"Google\Chrome\User Data"),
        "edge" => new("msedge.exe", @"Microsoft\Edge\Application\msedge.exe", @"Microsoft\Edge\User Data"),
        "brave" => new("brave.exe", @"BraveSoftware\Brave-Browser\Application\brave.exe", @"BraveSoftware\Brave-Browser\User Data"),
        "firefox" => new("firefox.exe", @"Mozilla Firefox\firefox.exe", null),
        _ => null,
    };

    /// <summary>App Paths (HKCU puis HKLM), puis emplacements d'installation usuels.</summary>
    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> WindowsBrowserCandidates(string builtInName)
    {
        if (FindWindowsBrowser(builtInName) is not WindowsBrowser browser)
            yield break;
        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            string? appPath = ReadAppPath(hive, browser.ExeName);
            if (appPath is not null)
                yield return appPath;
        }
        foreach (string candidate in WindowsBrowserInstallCandidates(builtInName))
            yield return candidate;
    }

    [SupportedOSPlatform("windows")]
    private static string[] WindowsBrowserInstallCandidates(string builtInName)
    {
        if (FindWindowsBrowser(builtInName) is not WindowsBrowser browser)
            return [];
        return
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), browser.RelativePath),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), browser.RelativePath),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), browser.RelativePath),
        ];
    }

    [SupportedOSPlatform("windows")]
    private static string? WindowsChromiumUserDataDirectory(string builtInName) =>
        FindWindowsBrowser(builtInName)?.UserDataRelativePath is string userData
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), userData)
            : null;

    [SupportedOSPlatform("windows")]
    private static string WindowsFirefoxDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Mozilla\Firefox");

    [SupportedOSPlatform("windows")]
    private static string? ReadAppPath(RegistryKey hive, string exeName)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
            return (key?.GetValue("") as string)?.Trim().Trim('"');
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
