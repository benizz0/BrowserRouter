using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrowserRouter;

internal sealed class RouterConfig
{
    public string? ChromePath { get; set; }
    public string? DefaultProfile { get; set; } = "Default";

    /// <summary>
    /// Processus "intermédiaires" sautés en remontant la chaîne des parents.
    /// L'appelant retenu est le premier ancêtre qui n'est pas dans cette liste.
    /// </summary>
    public List<string> IgnoredParents { get; set; } = ["cmd.exe", "rundll32.exe", "explorer.exe"];

    public List<Rule> Rules { get; set; } = [];
}

internal sealed class Rule
{
    /// <summary>Nom d'exe (Postman.exe, Postman) ou chemin complet. Insensible à la casse.</summary>
    public string? Process { get; set; }

    /// <summary>Sous-chaîne de l'URL, insensible à la casse. Combinée à Process : ET logique.</summary>
    public string? UrlContains { get; set; }

    public string? Profile { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true)]
[JsonSerializable(typeof(RouterConfig))]
internal partial class ConfigJsonContext : JsonSerializerContext
{
}

internal static class ConfigLoader
{
    public const string FileName = "config.json";

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BrowserRouter");

    public static RouterConfig Parse(string json)
    {
        var config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.RouterConfig) ?? new RouterConfig();
        config.Rules ??= [];
        config.Rules.RemoveAll(r => r is null);
        config.IgnoredParents ??= [];
        config.IgnoredParents.RemoveAll(string.IsNullOrWhiteSpace);
        return config;
    }

    public static string Serialize(RouterConfig config) =>
        JsonSerializer.Serialize(config, ConfigJsonContext.Default.RouterConfig);

    /// <summary>Charge config.json ; s'il est absent, écrit une config vide servant de modèle.</summary>
    public static RouterConfig LoadOrCreate(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (File.Exists(path))
            return Parse(File.ReadAllText(path));

        var config = new RouterConfig { ChromePath = ChromeLauncher.ResolveChromePath(null) };
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, Serialize(config));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Pas bloquant : on route avec la config par défaut.
        }
        return config;
    }
}
