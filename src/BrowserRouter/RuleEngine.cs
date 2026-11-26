namespace BrowserRouter;

/// <param name="Profile">Dossier de profil Chrome, ou null = Chrome sans --profile-directory.</param>
/// <param name="RuleIndex">Index de la règle appliquée, -1 si aucune.</param>
/// <param name="Reason">Texte court pour le log.</param>
internal sealed record RouteDecision(string? Profile, int RuleIndex, string Reason);

internal static class RuleEngine
{
    /// <summary>MVP : première règle "process" qui correspond au parent direct, sinon profil par défaut.</summary>
    public static RouteDecision Decide(RouterConfig config, ProcessInfo? parent, string? url)
    {
        if (!IsWebUrl(url))
            return new RouteDecision(null, -1, "non-http");

        if (parent is not null)
        {
            for (int i = 0; i < config.Rules.Count; i++)
            {
                Rule rule = config.Rules[i];
                if (string.IsNullOrWhiteSpace(rule.Process))
                    continue;
                if (MatchesProcess(rule.Process, parent))
                    return new RouteDecision(NullIfEmpty(rule.Profile), i, $"rule#{i} process={rule.Process}");
            }
        }

        return new RouteDecision(NullIfEmpty(config.DefaultProfile), -1, "default");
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
