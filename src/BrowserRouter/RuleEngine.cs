namespace BrowserRouter;

/// <param name="Profile">Dossier de profil Chrome, ou null = Chrome sans --profile-directory.</param>
/// <param name="RuleIndex">Index de la règle appliquée, -1 si aucune.</param>
/// <param name="Reason">Texte court affiché par --test.</param>
/// <param name="Caller">Appelant retenu : premier ancêtre non ignoré, null si aucun.</param>
/// <param name="Incognito">Navigation privée (--incognito), seulement si la règle appliquée le demande.</param>
internal sealed record RouteDecision(string? Profile, int RuleIndex, string Reason, ProcessInfo? Caller = null, bool Incognito = false);

internal static class RuleEngine
{
    /// <summary>Parent direct seul (raccourci pour une chaîne d'un élément).</summary>
    public static RouteDecision Decide(RouterConfig config, ProcessInfo? parent, string? url) =>
        Decide(config, parent is null ? [] : [parent], url);

    /// <summary>
    /// 1. Appelant = premier processus de <paramref name="chain"/> (plus proche d'abord) absent de ignoredParents.
    /// 2. Première règle qui correspond, dans l'ordre du fichier. process et urlContains : ET logique.
    /// 3. Sinon defaultProfile. URL non http(s) : pas de profil.
    /// </summary>
    public static RouteDecision Decide(RouterConfig config, IReadOnlyList<ProcessInfo> chain, string? url)
    {
        ProcessInfo? caller = FindCaller(chain, config.IgnoredParents);
        if (!IsWebUrl(url))
            return new RouteDecision(null, -1, "non-http", caller);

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
            return new RouteDecision(NullIfEmpty(rule.Profile), i, DescribeRule(i, rule), caller, rule.Incognito);
        }

        return new RouteDecision(NullIfEmpty(config.DefaultProfile), -1, "default", caller);
    }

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
        if (rule.Incognito)
            text += " incognito";
        return text;
    }

    public static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>
    /// "Postman.exe" / "postman" : comparé au nom d'image.
    /// "C:\...\Postman.exe" : comparé au chemin complet. Toujours insensible à la casse.
    /// </summary>
    public static bool MatchesProcess(string pattern, ProcessInfo process)
    {
        pattern = pattern.Trim();
        if (pattern.Contains('\\') || pattern.Contains('/'))
            return process.Path is not null
                && string.Equals(pattern.Replace('/', '\\'), process.Path, StringComparison.OrdinalIgnoreCase);

        if (string.Equals(pattern, process.Name, StringComparison.OrdinalIgnoreCase))
            return true;

        return !Path.HasExtension(pattern)
            && string.Equals(pattern, Path.GetFileNameWithoutExtension(process.Name), StringComparison.OrdinalIgnoreCase);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
