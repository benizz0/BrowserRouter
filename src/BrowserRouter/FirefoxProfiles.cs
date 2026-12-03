using System.Text;

namespace BrowserRouter;

/// <param name="Name">Nom du profil : valeur à mettre dans "profile" (firefox -P &lt;nom&gt;).</param>
/// <param name="Path">Dossier du profil, tel qu'écrit dans profiles.ini.</param>
/// <param name="IsDefault">Profil par défaut de Firefox.</param>
internal sealed record FirefoxProfile(string Name, string Path, bool IsDefault);

/// <summary>Lit %APPDATA%\Mozilla\Firefox\profiles.ini pour --list-profiles firefox.</summary>
internal static class FirefoxProfiles
{
    public const string FileName = "profiles.ini";

    /// <summary>profiles.ini de Firefox (PlatformPaths) ; null s'il est inconnu sur cet OS.</summary>
    public static string? DefaultProfilesIniPath =>
        PlatformPaths.FirefoxDirectory is string directory ? System.IO.Path.Combine(directory, FileName) : null;

    /// <summary>
    /// Sections [ProfileN] : Name, Path, Default=1. Sections [Install…] : Default=&lt;path&gt;
    /// (profil par défaut de chaque installation, prioritaire depuis Firefox 67).
    /// </summary>
    public static List<FirefoxProfile> Parse(string ini)
    {
        var sections = new List<(string Header, Dictionary<string, string> Values)>();
        Dictionary<string, string>? current = null;
        foreach (string rawLine in ini.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                sections.Add((line[1..^1].Trim(), current));
                continue;
            }
            int equals = line.IndexOf('=');
            if (current is not null && equals > 0)
                current[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }

        var installDefaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (header, values) in sections)
        {
            if (header.StartsWith("Install", StringComparison.OrdinalIgnoreCase) && values.TryGetValue("Default", out string? path))
                installDefaults.Add(path);
        }

        var profiles = new List<FirefoxProfile>();
        foreach (var (header, values) in sections)
        {
            if (!header.StartsWith("Profile", StringComparison.OrdinalIgnoreCase)
                || !values.TryGetValue("Name", out string? name) || string.IsNullOrWhiteSpace(name))
                continue;
            string path = values.TryGetValue("Path", out string? p) ? p : "";
            bool isDefault = installDefaults.Count > 0
                ? installDefaults.Contains(path)
                : values.TryGetValue("Default", out string? d) && d == "1";
            profiles.Add(new FirefoxProfile(name, path, isDefault));
        }
        profiles.Sort((a, b) => a.IsDefault != b.IsDefault ? (a.IsDefault ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return profiles;
    }

    public static string Render(IReadOnlyList<FirefoxProfile> profiles, string iniPath)
    {
        var text = new StringBuilder().AppendLine($"Profils Firefox ({iniPath})").AppendLine();
        if (profiles.Count == 0)
            return text.AppendLine("Aucun profil trouvé.").ToString().TrimEnd();

        const string nameHeader = "Nom", pathHeader = "Dossier";
        int nameWidth = Math.Max(nameHeader.Length, profiles.Max(p => p.Name.Length));
        text.Append(nameHeader.PadRight(nameWidth)).Append("  ").AppendLine(pathHeader);
        foreach (FirefoxProfile p in profiles)
        {
            text.Append(p.Name.PadRight(nameWidth)).Append("  ").Append(p.Path);
            if (p.IsDefault)
                text.Append("  (par défaut)");
            text.AppendLine();
        }

        text.AppendLine()
            .AppendLine("Règle pour config.json (la valeur de \"profile\" est le NOM du profil) :")
            .Append("  { \"urlContains\": \"example.com\", \"browser\": \"firefox\", \"profile\": \"")
            .Append(profiles[0].Name).Append("\" }");
        return text.ToString();
    }
}
