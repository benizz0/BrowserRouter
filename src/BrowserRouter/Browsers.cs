using System.Diagnostics;
using Microsoft.Win32;

namespace BrowserRouter;

/// <summary>Famille de navigateur : détermine la ligne de commande.</summary>
internal enum BrowserType
{
    /// <summary>Chrome et dérivés Chromium (Brave, Vivaldi, Chromium) : --profile-directory, --incognito.</summary>
    Chrome,
    /// <summary>Microsoft Edge : comme Chrome, mais --inprivate.</summary>
    Edge,
    /// <summary>Firefox : -P &lt;profil&gt;, -private-window.</summary>
    Firefox,
}

/// <summary>Navigateur résolu : nom tel qu'écrit dans la config, type, chemin de l'exe.</summary>
internal sealed record BrowserTarget(string Name, BrowserType Type, string Path);

/// <summary>Ce qui sera réellement lancé, après repli si le navigateur demandé est inconnu.</summary>
internal sealed record LaunchPlan(BrowserTarget Browser, string? Profile, bool Incognito, string? Warning);

internal static class Browsers
{
    public const string DefaultName = "chrome";

    private sealed record BuiltIn(BrowserType Type, string ExeName, string RelativePath, string? UserDataRelativePath);

    /// <summary>Navigateurs connus sans déclaration dans la config.</summary>
    private static readonly Dictionary<string, BuiltIn> BuiltIns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = new(BrowserType.Chrome, "chrome.exe", @"Google\Chrome\Application\chrome.exe", @"Google\Chrome\User Data"),
        ["edge"] = new(BrowserType.Edge, "msedge.exe", @"Microsoft\Edge\Application\msedge.exe", @"Microsoft\Edge\User Data"),
        ["brave"] = new(BrowserType.Chrome, "brave.exe", @"BraveSoftware\Brave-Browser\Application\brave.exe", @"BraveSoftware\Brave-Browser\User Data"),
        ["firefox"] = new(BrowserType.Firefox, "firefox.exe", @"Mozilla Firefox\firefox.exe", null),
    };

    public static IEnumerable<string> BuiltInNames => BuiltIns.Keys;

    public static bool IsBuiltIn(string name) => BuiltIns.ContainsKey(name);

    /// <summary>"chrome", "chromium", "brave", "vivaldi" → Chrome ; "edge", "msedge" → Edge ; "firefox" → Firefox.</summary>
    public static BrowserType? ParseType(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "chrome" or "chromium" or "brave" or "vivaldi" => BrowserType.Chrome,
        "edge" or "msedge" => BrowserType.Edge,
        "firefox" => BrowserType.Firefox,
        _ => null,
    };

    /// <summary>Navigateur par son nom (insensible à la casse) ; null s'il n'est ni connu ni déclaré.</summary>
    public static BrowserTarget? Resolve(RouterConfig config, string? name, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        name = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();
        config.Browsers.TryGetValue(name, out BrowserConfig? declared);
        BuiltIns.TryGetValue(name, out BuiltIn? builtIn);
        if (declared is null && builtIn is null)
            return null;

        BrowserType type = ParseType(declared?.Type) ?? builtIn?.Type ?? BrowserType.Chrome;
        string? configured = declared?.Path;
        if (string.IsNullOrWhiteSpace(configured) && string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase))
            configured = config.ChromePath; // ancien format
        return new BrowserTarget(name, type, ResolvePath(configured, builtIn, fileExists));
    }

    /// <summary>
    /// Cible à lancer pour une décision. Navigateur inconnu : on se replie sur la cible par défaut
    /// (puis sur Chrome sans profil) plutôt que de perdre le clic.
    /// </summary>
    public static LaunchPlan Plan(RouterConfig config, RouteDecision decision, Func<string, bool>? fileExists = null)
    {
        BrowserTarget? target = Resolve(config, decision.Browser, fileExists);
        if (target is not null)
            return new LaunchPlan(target, decision.Profile, decision.Incognito, null);

        string warning = $"navigateur inconnu « {decision.Browser} » : cible par défaut utilisée";
        RouteTarget fallback = RuleEngine.DefaultTarget(config);
        BrowserTarget? defaultTarget = Resolve(config, fallback.Browser, fileExists);
        if (defaultTarget is not null)
            return new LaunchPlan(defaultTarget, NullIfEmpty(fallback.Profile), fallback.Incognito, warning);
        return new LaunchPlan(Resolve(config, DefaultName, fileExists)!, null, false, warning);
    }

    /// <summary>Lancements de secours, dans l'ordre, si le précédent échoue : jamais de clic perdu.</summary>
    public static IEnumerable<LaunchPlan> FallbackPlans(RouterConfig config, LaunchPlan first)
    {
        yield return first;
        BrowserTarget? defaultBrowser = Resolve(config, RuleEngine.DefaultTarget(config).Browser);
        if (defaultBrowser is not null && !SamePath(defaultBrowser.Path, first.Browser.Path))
            yield return new LaunchPlan(defaultBrowser, null, false, null);
        BrowserTarget chrome = Resolve(config, DefaultName)!;
        if (!SamePath(chrome.Path, first.Browser.Path) && (defaultBrowser is null || !SamePath(chrome.Path, defaultBrowser.Path)))
            yield return new LaunchPlan(chrome, null, false, null);
    }

    public static ProcessStartInfo BuildStartInfo(LaunchPlan plan, string? url) =>
        BuildStartInfo(plan.Browser, plan.Profile, url, plan.Incognito);

    public static ProcessStartInfo BuildStartInfo(BrowserTarget browser, string? profile, string? url, bool incognito) =>
        browser.Type switch
        {
            BrowserType.Edge => ChromeLauncher.BuildStartInfo(browser.Path, profile, url, incognito, "--inprivate"),
            BrowserType.Firefox => BuildFirefoxStartInfo(browser.Path, profile, url, incognito),
            _ => ChromeLauncher.BuildStartInfo(browser.Path, profile, url, incognito),
        };

    /// <summary>
    /// Firefox : -P &lt;profil&gt;, puis -private-window &lt;url&gt; ou -osint -url &lt;url&gt; (comme son propre handler).
    /// Firefox n'a pas d'équivalent de --single-argument : seule une URL http(s) validée est transmise,
    /// elle commence donc par "http" et ne peut pas être prise pour une option.
    /// </summary>
    public static ProcessStartInfo BuildFirefoxStartInfo(string firefoxPath, string? profile, string? url, bool incognito)
    {
        var startInfo = new ProcessStartInfo(firefoxPath)
        {
            UseShellExecute = false,
            WorkingDirectory = System.IO.Path.GetDirectoryName(firefoxPath) ?? "",
        };
        if (!string.IsNullOrEmpty(profile))
        {
            startInfo.ArgumentList.Add("-P");
            startInfo.ArgumentList.Add(profile);
        }
        bool web = RuleEngine.IsWebUrl(url);
        if (incognito)
        {
            startInfo.ArgumentList.Add("-private-window");
            if (web)
                startInfo.ArgumentList.Add(url!.Trim());
        }
        else if (web)
        {
            startInfo.ArgumentList.Add("-osint");
            startInfo.ArgumentList.Add("-url");
            startInfo.ArgumentList.Add(url!.Trim());
        }
        return startInfo;
    }

    /// <remarks>Jamais de ShellExecute sur l'URL : on est le navigateur par défaut, ça bouclerait.</remarks>
    public static void Launch(LaunchPlan plan, string? url)
    {
        using Process? _ = Process.Start(BuildStartInfo(plan, url));
    }

    /// <summary>Dossier "User Data" d'un navigateur Chromium connu (pour --list-profiles), sinon null.</summary>
    public static string? ChromiumUserDataDirectory(string name) =>
        BuiltIns.TryGetValue(name, out BuiltIn? builtIn) && builtIn.UserDataRelativePath is not null
            ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), builtIn.UserDataRelativePath)
            : null;

    /// <summary>Chemin configuré s'il existe, sinon App Paths (registre), sinon emplacements d'installation usuels.</summary>
    private static string ResolvePath(string? configured, BuiltIn? builtIn, Func<string, bool> fileExists)
    {
        if (!string.IsNullOrWhiteSpace(configured) && fileExists(configured))
            return configured;
        if (builtIn is null)
            return string.IsNullOrWhiteSpace(configured) ? "" : configured;

        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            string? appPath = ReadAppPath(hive, builtIn.ExeName);
            if (appPath is not null && fileExists(appPath))
                return appPath;
        }

        string[] candidates =
        [
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), builtIn.RelativePath),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), builtIn.RelativePath),
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), builtIn.RelativePath),
        ];
        foreach (string candidate in candidates)
        {
            if (fileExists(candidate))
                return candidate;
        }
        return string.IsNullOrWhiteSpace(configured) ? candidates[0] : configured;
    }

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

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
