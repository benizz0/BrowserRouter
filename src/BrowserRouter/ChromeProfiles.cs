using System.Text;
using System.Text.Json;

namespace BrowserRouter;

/// <param name="Directory">Valeur à mettre dans "profile" (--profile-directory).</param>
/// <param name="Name">Nom affiché dans Chrome.</param>
/// <param name="Email">Compte Google connecté, si présent.</param>
internal sealed record ChromeProfile(string Directory, string? Name, string? Email);

/// <summary>Lit "User Data\Local State" (clé profile.info_cache) pour --list-profiles.</summary>
internal static class ChromeProfiles
{
    public const string LocalStateFileName = "Local State";

    /// <summary>Dossier "User Data" de Chrome (PlatformPaths) ; null s'il est inconnu sur cet OS.</summary>
    public static string? DefaultUserDataDirectory => PlatformPaths.ChromiumUserDataDirectory(Browsers.DefaultName);

    /// <param name="argument">Rien, un dossier "User Data", ou le fichier "Local State".</param>
    /// <returns>null : aucun argument et dossier de Chrome inconnu sur cet OS.</returns>
    public static string? ResolveLocalStatePath(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
            return DefaultUserDataDirectory is string userData ? Path.Combine(userData, LocalStateFileName) : null;
        return Directory.Exists(argument) ? Path.Combine(argument, LocalStateFileName) : argument;
    }

    public static List<ChromeProfile> Parse(string json)
    {
        var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        using JsonDocument document = JsonDocument.Parse(json, options);

        var profiles = new List<ChromeProfile>();
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("profile", out JsonElement profile)
            || profile.ValueKind != JsonValueKind.Object
            || !profile.TryGetProperty("info_cache", out JsonElement cache)
            || cache.ValueKind != JsonValueKind.Object)
            return profiles;

        foreach (JsonProperty entry in cache.EnumerateObject())
            profiles.Add(new ChromeProfile(entry.Name, GetString(entry.Value, "name"), GetString(entry.Value, "user_name")));

        profiles.Sort(Compare);
        return profiles;
    }

    /// <param name="browserName">Navigateur à citer dans l'exemple de règle (rien pour chrome).</param>
    public static string Render(IReadOnlyList<ChromeProfile> profiles, string localStatePath, string? browserName = null)
    {
        string title = string.IsNullOrEmpty(browserName) ? "Chrome" : char.ToUpperInvariant(browserName[0]) + browserName[1..];
        var text = new StringBuilder().AppendLine($"Profils {title} ({localStatePath})").AppendLine();
        if (profiles.Count == 0)
            return text.AppendLine("Aucun profil trouvé.").ToString().TrimEnd();

        const string dirHeader = "Dossier", nameHeader = "Nom", emailHeader = "Email";
        int dirWidth = Math.Max(dirHeader.Length, profiles.Max(p => p.Directory.Length));
        int nameWidth = Math.Max(nameHeader.Length, profiles.Max(p => (p.Name ?? "-").Length));

        text.Append(dirHeader.PadRight(dirWidth)).Append("  ").Append(nameHeader.PadRight(nameWidth)).Append("  ").AppendLine(emailHeader);
        foreach (ChromeProfile p in profiles)
        {
            text.Append(p.Directory.PadRight(dirWidth)).Append("  ")
                .Append((p.Name ?? "-").PadRight(nameWidth)).Append("  ")
                .AppendLine(p.Email ?? "-");
        }

        ChromeProfile example = profiles.FirstOrDefault(p => p.Directory != "Default") ?? profiles[0];
        text.AppendLine()
            .AppendLine("Règle pour config.json (la valeur de \"profile\" est le dossier) :")
            .Append("  { \"process\": \"Postman.exe\", ")
            .Append(string.IsNullOrEmpty(browserName) || browserName.Equals(Browsers.DefaultName, StringComparison.OrdinalIgnoreCase)
                ? ""
                : $"\"browser\": \"{browserName}\", ")
            .Append("\"profile\": \"").Append(example.Directory).Append("\" }");
        return text.ToString();
    }

    /// <summary>Default, puis Profile 1, 2… 10 (ordre numérique), puis le reste par ordre alphabétique.</summary>
    private static int Compare(ChromeProfile a, ChromeProfile b)
    {
        (int rankA, int numberA) = SortKey(a.Directory);
        (int rankB, int numberB) = SortKey(b.Directory);
        if (rankA != rankB)
            return rankA.CompareTo(rankB);
        if (numberA != numberB)
            return numberA.CompareTo(numberB);
        return string.Compare(a.Directory, b.Directory, StringComparison.OrdinalIgnoreCase);
    }

    private static (int Rank, int Number) SortKey(string directory)
    {
        if (string.Equals(directory, "Default", StringComparison.OrdinalIgnoreCase))
            return (0, 0);
        const string prefix = "Profile ";
        if (directory.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && int.TryParse(directory.AsSpan(prefix.Length), out int number))
            return (1, number);
        return (2, 0);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;
}
