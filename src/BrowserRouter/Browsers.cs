using System.Diagnostics;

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

    private sealed record BuiltIn(BrowserType Type);

    /// <summary>
    /// Navigateurs connus sans déclaration dans la config. Leurs emplacements (exe, profils) sont propres à l'OS :
    /// PlatformPaths.
    /// </summary>
    private static readonly Dictionary<string, BuiltIn> BuiltIns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = new(BrowserType.Chrome),
        ["edge"] = new(BrowserType.Edge),
        ["brave"] = new(BrowserType.Chrome),
        ["firefox"] = new(BrowserType.Firefox),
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
        fileExists ??= PlatformPaths.IsLaunchable;
        name = string.IsNullOrWhiteSpace(name) ? DefaultName : name.Trim();
        config.Browsers.TryGetValue(name, out BrowserConfig? declared);
        BuiltIns.TryGetValue(name, out BuiltIn? builtIn);
        if (declared is null && builtIn is null)
            return null;

        BrowserType type = ParseType(declared?.Type) ?? builtIn?.Type ?? BrowserType.Chrome;
        string? configured = declared?.Path;
        if (string.IsNullOrWhiteSpace(configured) && string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase))
            configured = config.ChromePath; // ancien format
        return new BrowserTarget(name, type, ResolvePath(configured, builtIn is null ? null : name, fileExists));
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

    /// <summary>
    /// Lancements de secours, dans l'ordre, si le précédent échoue : navigateur de "default", Chrome, puis tout
    /// navigateur installé (une machine sans Chrome, fréquente sous Linux et macOS, ne doit pas perdre le clic).
    /// Toujours sans profil ni navigation privée. Énumération paresseuse : rien n'est cherché si le premier démarre.
    /// </summary>
    public static IEnumerable<LaunchPlan> FallbackPlans(RouterConfig config, LaunchPlan first, Func<string, bool>? fileExists = null)
    {
        yield return first;
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first.Browser.Path };
        BrowserTarget? defaultBrowser = Resolve(config, RuleEngine.DefaultTarget(config).Browser, fileExists);
        if (defaultBrowser is not null && tried.Add(defaultBrowser.Path))
            yield return new LaunchPlan(defaultBrowser, null, false, null);
        BrowserTarget chrome = Resolve(config, DefaultName, fileExists)!;
        if (tried.Add(chrome.Path))
            yield return new LaunchPlan(chrome, null, false, null);
        foreach (BrowserTarget installed in Installed(config, fileExists))
        {
            if (tried.Add(installed.Path))
                yield return new LaunchPlan(installed, null, false, null);
        }
    }

    /// <summary>Navigateurs que l'on peut lancer sur cette machine : intégrés, puis déclarés dans la config.</summary>
    public static IEnumerable<BrowserTarget> Installed(RouterConfig config, Func<string, bool>? fileExists = null)
    {
        fileExists ??= PlatformPaths.IsLaunchable;
        return BuiltInNames.Concat(config.Browsers.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => Resolve(config, name, fileExists)!)
            .Where(target => fileExists(target.Path));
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
    /// Firefox : [-P &lt;profil&gt;] -private-window &lt;url&gt;, -P &lt;profil&gt; -url &lt;url&gt;, ou sans profil
    /// -osint -url &lt;url&gt; (comme son propre handler).
    /// -osint fait refuser à Firefox toute option ajoutée à la ligne de commande, mais il doit être le premier
    /// argument et exclut donc -P : sinon Firefox démarre puis quitte (code 127, EnsureCommandlineSafe), et le clic est perdu.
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
        bool hasProfile = !string.IsNullOrEmpty(profile);
        if (hasProfile)
        {
            startInfo.ArgumentList.Add("-P");
            startInfo.ArgumentList.Add(profile!);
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
            if (!hasProfile)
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
    public static string? ChromiumUserDataDirectory(string name) => PlatformPaths.ChromiumUserDataDirectory(name);

    /// <summary>
    /// Chemin configuré s'il existe, sinon chemins déclarés au système, sinon emplacements d'installation usuels
    /// (PlatformPaths ; Windows : App Paths, Program Files, %LOCALAPPDATA%).
    /// </summary>
    /// <param name="builtInName">Nom du navigateur intégré ; null pour un navigateur seulement déclaré.</param>
    private static string ResolvePath(string? configured, string? builtInName, Func<string, bool> fileExists)
    {
        if (!string.IsNullOrWhiteSpace(configured) && fileExists(configured))
            return configured;
        if (builtInName is null)
            return string.IsNullOrWhiteSpace(configured) ? "" : configured;

        foreach (string candidate in PlatformPaths.BrowserCandidates(builtInName))
        {
            if (fileExists(candidate))
                return candidate;
        }
        return string.IsNullOrWhiteSpace(configured)
            ? PlatformPaths.BrowserInstallCandidates(builtInName).FirstOrDefault() ?? ""
            : configured;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
