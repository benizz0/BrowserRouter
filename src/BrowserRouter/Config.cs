using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BrowserRouter;

internal sealed class RouterConfig
{
    /// <summary>Ancien format : chemin du navigateur "chrome" (équivaut à browsers.chrome.path).</summary>
    public string? ChromePath { get; set; }

    /// <summary>Ancien format : profil quand aucune règle ne correspond, utilisé seulement si "default" est absent.</summary>
    public string? DefaultProfile { get; set; } = "Default";

    /// <summary>Cible quand aucune règle ne correspond (navigateur, profil, navigation privée : tout facultatif).</summary>
    public RouteTarget? Default { get; set; }

    /// <summary>
    /// Navigateurs déclarés, par nom. chrome, edge, brave et firefox sont connus sans déclaration ;
    /// en déclarer un sert à changer son chemin ou à en ajouter un autre (ex. vivaldi, type chrome).
    /// </summary>
    public Dictionary<string, BrowserConfig> Browsers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Processus "intermédiaires" sautés en remontant la chaîne des parents.
    /// L'appelant retenu est le premier ancêtre qui n'est pas dans cette liste.
    /// </summary>
    public List<string> IgnoredParents { get; set; } = DefaultIgnoredParents();

    /// <summary>Intermédiaires usuels d'un clic sous Windows.</summary>
    public static readonly string[] WindowsIgnoredParents = ["cmd.exe", "rundll32.exe", "explorer.exe"];

    /// <summary>
    /// Intermédiaires usuels d'un clic sous Linux : application → xdg-open (script sh) → gio / kde-open / exo-open
    /// → browserrouter.
    /// </summary>
    public static readonly string[] LinuxIgnoredParents =
        ["xdg-open", "gio", "gio-launch-desktop", "kde-open", "kde-open5", "kioclient5", "exo-open", "sh", "dash", "bash"];

    /// <summary>
    /// Intermédiaires usuels sous macOS : commande "open" lancée par un shell. Une application qui ouvre un lien
    /// elle-même est directement l'expéditeur de l'Apple Event.
    /// </summary>
    public static readonly string[] MacIgnoredParents = ["open", "sh", "bash", "zsh", "login"];

    /// <summary>Valeur quand "ignoredParents" est absent de config.json : la liste de l'OS courant.</summary>
    public static List<string> DefaultIgnoredParents() =>
        [.. OperatingSystem.IsLinux() ? LinuxIgnoredParents : OperatingSystem.IsMacOS() ? MacIgnoredParents : WindowsIgnoredParents];

    public List<Rule> Rules { get; set; } = [];
}

/// <summary>Où ouvrir un lien. Tous les champs sont facultatifs.</summary>
internal class RouteTarget
{
    /// <summary>Nom d'un navigateur (chrome, edge, brave, firefox ou déclaré dans "browsers").</summary>
    public string? Browser { get; set; }

    /// <summary>Profil du navigateur ; absent = le navigateur ouvre son dernier profil utilisé.</summary>
    public string? Profile { get; set; }

    /// <summary>true : navigation privée (Chrome --incognito, Edge --inprivate, Firefox -private-window).</summary>
    public bool Incognito { get; set; }
}

internal sealed class Rule : RouteTarget
{
    /// <summary>
    /// Nom d'exe (Postman.exe, Postman) ou chemin complet ; macOS : aussi nom, identifiant ou chemin du bundle.
    /// Insensible à la casse.
    /// </summary>
    public string? Process { get; set; }

    /// <summary>Sous-chaîne de l'URL, insensible à la casse. Combinée à Process : ET logique.</summary>
    public string? UrlContains { get; set; }
}

internal sealed class BrowserConfig
{
    /// <summary>chrome (aussi Brave, Vivaldi, Chromium), edge ou firefox. Absent = déduit du nom.</summary>
    public string? Type { get; set; }

    /// <summary>Chemin de l'exe ; absent = détection automatique.</summary>
    public string? Path { get; set; }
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

    /// <summary>%APPDATA%\BrowserRouter sous Windows, $XDG_CONFIG_HOME/BrowserRouter sous Linux… (PlatformPaths.ConfigDirectory).</summary>
    public static string DefaultDirectory => PlatformPaths.ConfigDirectory;

    public static RouterConfig Parse(string json)
    {
        var config = JsonSerializer.Deserialize(json, ConfigJsonContext.Default.RouterConfig) ?? new RouterConfig();
        config.Rules ??= [];
        config.Rules.RemoveAll(r => r is null);
        config.IgnoredParents ??= [];
        config.IgnoredParents.RemoveAll(string.IsNullOrWhiteSpace);
        // Noms de navigateurs insensibles à la casse, entrées vides ignorées.
        var browsers = new Dictionary<string, BrowserConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, browser) in config.Browsers ?? new Dictionary<string, BrowserConfig>())
        {
            if (!string.IsNullOrWhiteSpace(name) && browser is not null)
                browsers[name.Trim()] = browser;
        }
        config.Browsers = browsers;
        return config;
    }

    public static string Serialize(RouterConfig config) =>
        JsonSerializer.Serialize(config, ConfigJsonContext.Default.RouterConfig);

    /// <summary>Charge config.json ; s'il est absent, écrit le modèle commenté (aucune règle active).</summary>
    public static RouterConfig LoadOrCreate(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (File.Exists(path))
            return Parse(File.ReadAllText(path));

        string template = DefaultTemplate(ChromeLauncher.ResolveChromePath(null), PlatformTemplateResourceName);
        RouterConfig config = Parse(template);
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, template);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Pas bloquant : on route avec la config par défaut.
        }
        return config;
    }

    /// <summary>Ressource embarquée du modèle (src/BrowserRouter/config.template.json, voir BrowserRouter.csproj).</summary>
    public const string TemplateResourceName = "BrowserRouter.config.template.json";

    /// <summary>Modèle Linux (config.template.linux.json) : exemples et ignoredParents propres à Linux.</summary>
    public const string LinuxTemplateResourceName = "BrowserRouter.config.template.linux.json";

    /// <summary>Modèle macOS (config.template.macos.json) : exemples et ignoredParents propres à macOS.</summary>
    public const string MacTemplateResourceName = "BrowserRouter.config.template.macos.json";

    /// <summary>Modèle écrit sur cet OS.</summary>
    public static string PlatformTemplateResourceName =>
        OperatingSystem.IsLinux() ? LinuxTemplateResourceName
        : OperatingSystem.IsMacOS() ? MacTemplateResourceName
        : TemplateResourceName;

    /// <summary>Marqueur du modèle remplacé par le chemin de Chrome détecté (déjà échappé pour JSON).</summary>
    public const string ChromePathPlaceholder = "{{chromePath}}";

    /// <summary>
    /// Modèle écrit au premier lancement : réglages par défaut + exemples en commentaire.
    /// Le texte vit dans config.template.json (ressource embarquée) et non dans le code.
    /// Chaque exemple commenté finit par une virgule et la dernière entrée active n'en a pas
    /// (ou la virgule finale est tolérée) : on peut décommenter n'importe quel sous-ensemble.
    /// </summary>
    /// <param name="resourceName">Modèle : Windows (par défaut), LinuxTemplateResourceName ou MacTemplateResourceName.</param>
    public static string DefaultTemplate(string chromePath, string resourceName = TemplateResourceName)
    {
        string chrome = JsonEncodedText.Encode(chromePath, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
        return ReadTemplate(resourceName).Replace(ChromePathPlaceholder, chrome, StringComparison.Ordinal);
    }

    /// <summary>Texte brut du modèle, lu seulement quand config.json manque (pas à chaque clic).</summary>
    internal static string ReadTemplate(string resourceName = TemplateResourceName)
    {
        using Stream stream = typeof(ConfigLoader).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Ressource {resourceName} absente de l'assembly.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
