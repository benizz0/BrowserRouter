namespace BrowserRouter;

/// <param name="Profile">Profil du navigateur, ou null = le navigateur ouvre son dernier profil utilisé.</param>
/// <param name="RuleIndex">Index de la règle appliquée, -1 si aucune.</param>
/// <param name="Reason">Texte court affiché par --test.</param>
/// <param name="Caller">Appelant retenu : premier ancêtre non ignoré, null si aucun.</param>
/// <param name="Incognito">Navigation privée, si la règle appliquée (ou "default") le demande.</param>
/// <param name="Browser">Nom du navigateur choisi (null = chrome).</param>
internal sealed record RouteDecision(string? Profile, int RuleIndex, string Reason, ProcessInfo? Caller = null,
    bool Incognito = false, string? Browser = null);

internal static class RuleEngine
{
    /// <summary>Parent direct seul (raccourci pour une chaîne d'un élément).</summary>
    public static RouteDecision Decide(RouterConfig config, ProcessInfo? parent, string? url) =>
        Decide(config, parent is null ? [] : [parent], url);

    /// <summary>
    /// 1. Appelant = premier processus de <paramref name="chain"/> (plus proche d'abord) absent de ignoredParents.
    /// 2. Première règle qui correspond, dans l'ordre du fichier. process et urlContains : ET logique.
    /// 3. Sinon la cible "default". URL non http(s) : navigateur par défaut, sans profil ni navigation privée.
    /// Navigateur d'une règle absent = navigateur de "default". Profil absent = aucun (pas d'héritage :
    /// les noms de profils diffèrent d'un navigateur à l'autre).
    /// </summary>
    public static RouteDecision Decide(RouterConfig config, IReadOnlyList<ProcessInfo> chain, string? url)
    {
        ProcessInfo? caller = FindCaller(chain, config.IgnoredParents);
        RouteTarget fallback = DefaultTarget(config);
        string? defaultBrowser = NullIfEmpty(fallback.Browser);
        if (!IsWebUrl(url))
            return new RouteDecision(null, -1, "non-http", caller, Browser: defaultBrowser);

        for (int i = 0; i < config.Rules.Count; i++)
        {
            Rule rule = config.Rules[i];
            bool hasProcess = !string.IsNullOrWhiteSpace(rule.Process);
            bool hasUrl = !string.IsNullOrWhiteSpace(rule.UrlContains);
            if (!hasProcess && !hasUrl)
                continue; // règle sans condition : ignorée plutôt que d'attraper tout
            if (hasProcess && (caller is null || !MatchesProcess(rule.Process!, caller)))
                continue;
            if (hasUrl && !url!.Contains(rule.UrlContains!.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            return new RouteDecision(NullIfEmpty(rule.Profile), i, DescribeRule(i, rule), caller, rule.Incognito,
                NullIfEmpty(rule.Browser) ?? defaultBrowser);
        }

        return new RouteDecision(NullIfEmpty(fallback.Profile), -1, "default", caller, fallback.Incognito, defaultBrowser);
    }

    /// <summary>Cible "default" ; à défaut, ancien format : defaultProfile dans Chrome.</summary>
    public static RouteTarget DefaultTarget(RouterConfig config) =>
        config.Default ?? new RouteTarget { Profile = config.DefaultProfile };

    public static ProcessInfo? FindCaller(IReadOnlyList<ProcessInfo> chain, IReadOnlyList<string>? ignoredParents)
    {
        foreach (ProcessInfo process in chain)
        {
            if (!IsIgnored(process, ignoredParents))
                return process;
        }
        return null;
    }

    public static bool IsIgnored(ProcessInfo process, IReadOnlyList<string>? ignoredParents)
    {
        if (ignoredParents is null)
            return false;
        foreach (string pattern in ignoredParents)
        {
            if (!string.IsNullOrWhiteSpace(pattern) && MatchesProcess(pattern, process))
                return true;
        }
        return false;
    }

    private static string DescribeRule(int index, Rule rule)
    {
        string text = $"rule#{index}";
        if (!string.IsNullOrWhiteSpace(rule.Process))
            text += $" process={rule.Process}";
        if (!string.IsNullOrWhiteSpace(rule.UrlContains))
            text += $" urlContains={rule.UrlContains}";
        if (!string.IsNullOrWhiteSpace(rule.Browser))
            text += $" browser={rule.Browser}";
        if (rule.Incognito)
            text += " incognito";
        return text;
    }

    public static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// "Postman.exe" / "postman" : comparé au nom d'image.
    /// "C:\...\Postman.exe", "/opt/Postman/Postman" : comparé au chemin complet ("/" et "\" équivalents).
    /// macOS, application dans un bundle : aussi son nom ("Slack", "Slack.app"), son identifiant
    /// ("com.tinyspeck.slackmacgap") et le chemin du bundle ("/Applications/Slack.app").
    /// Toujours insensible à la casse.
    /// </summary>
    public static bool MatchesProcess(string pattern, ProcessInfo process)
    {
        pattern = pattern.Trim();
        if (pattern.Contains('\\') || pattern.Contains('/'))
            return SamePath(pattern, process.Path) || SamePath(pattern.TrimEnd('/'), process.BundlePath);

        if (string.Equals(pattern, process.Name, StringComparison.OrdinalIgnoreCase) || MatchesCommand(pattern, process.Command))
            return true;
        if (process.AppName is string app && MatchesApplication(pattern, app, process))
            return true;

        return !Path.HasExtension(pattern)
            && string.Equals(pattern, Path.GetFileNameWithoutExtension(process.Name), StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePath(string pattern, string? path) =>
        path is not null
        && string.Equals(pattern.Replace('/', '\\'), path.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Info.plist n'est lu que pour un motif qui contient un point et n'est pas le nom de l'application.</summary>
    private static bool MatchesApplication(string pattern, string app, ProcessInfo process) =>
        string.Equals(pattern, app, StringComparison.OrdinalIgnoreCase)
        || string.Equals(pattern, app + ".app", StringComparison.OrdinalIgnoreCase)
        || (pattern.Contains('.') && string.Equals(pattern, process.BundleId, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Nom de commande Linux (comm) : égal au motif, ou début du motif quand le noyau l'a tronqué à 15 caractères
    /// ("gio-launch-desktop" → "gio-launch-desk").
    /// </summary>
    private static bool MatchesCommand(string pattern, string? command) =>
        command is not null
        && (string.Equals(pattern, command, StringComparison.OrdinalIgnoreCase)
            || (command.Length == ParentProcessResolver.CommLength && pattern.StartsWith(command, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Nom d'image d'un chemin d'exe, "/" et "\" étant des séparateurs quel que soit l'OS (comme dans
    /// MatchesProcess) : une même config donne la même règle partout.
    /// </summary>
    public static string ImageName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
