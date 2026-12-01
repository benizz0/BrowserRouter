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
    public List<string> IgnoredParents { get; set; } = ["cmd.exe", "rundll32.exe", "explorer.exe"];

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
    /// <summary>Nom d'exe (Postman.exe, Postman) ou chemin complet. Insensible à la casse.</summary>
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

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BrowserRouter");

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

        string template = DefaultTemplate(ChromeLauncher.ResolveChromePath(null));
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

    /// <summary>
    /// Modèle écrit au premier lancement : réglages par défaut + exemples en commentaire.
    /// Chaque exemple commenté finit par une virgule et la dernière entrée active n'en a pas
    /// (ou la virgule finale est tolérée) : on peut décommenter n'importe quel sous-ensemble.
    /// </summary>
    public static string DefaultTemplate(string chromePath)
    {
        string chrome = JsonEncodedText.Encode(chromePath, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
        return $$"""
            {
              // Configuration BrowserRouter. Les commentaires // sont autorisés.
              //   Ouvrir ce fichier         : browserrouter --config
              //   Vérifier une décision     : browserrouter --test "https://example.com"
              //
              // "profile" dépend du navigateur :
              //   Chrome, Edge, Brave : NOM DU DOSSIER du profil, pas le nom affiché.
              //     browserrouter --list-profiles chrome   (ou edge, brave) : dossier, nom affiché, email
              //     ou chrome://version (edge://version, brave://version) dans le profil voulu : la valeur est
              //     le dernier dossier de "Chemin d'accès au profil" (ex. ...\User Data\Profile 2 -> "Profile 2").
              //     Premier profil : "Default", puis "Profile 1", "Profile 2"... selon l'ordre de création.
              //   Firefox : NOM du profil (about:profiles, ou browserrouter --list-profiles firefox).

              // Navigateurs utilisables dans "browser". chrome, edge, brave et firefox sont connus d'office,
              // avec un chemin détecté automatiquement : n'en déclarer un ici que pour changer son chemin, ou
              // pour en ajouter un autre ("type" : chrome | edge | firefox ; Vivaldi, Chromium = "chrome").
              "browsers": {
                // "firefox": { "type": "firefox", "path": "D:\\Apps\\Mozilla Firefox\\firefox.exe" },
                // "vivaldi": { "type": "chrome", "path": "C:\\Program Files\\Vivaldi\\Application\\vivaldi.exe" },
                "chrome": { "type": "chrome", "path": "{{chrome}}" }
              },

              // Cible quand aucune règle ne correspond. Chaque champ est facultatif :
              //   "browser"   : navigateur (chrome si absent)
              //   "profile"   : profil (absent = dernier profil utilisé par le navigateur)
              //   "incognito" : true = navigation privée
              "default": { "browser": "chrome", "profile": "Default" },

              // Processus intermédiaires sautés en remontant les parents : l'appelant retenu est le
              // premier qui n'est pas dans cette liste. Ajouter ici les helpers qui ouvrent les liens
              // à la place de l'application (ex. "node.exe", "python.exe").
              "ignoredParents": ["cmd.exe", "rundll32.exe", "explorer.exe"],

              // Règles : la première qui correspond l'emporte, dans l'ordre du fichier.
              //   Conditions (au moins une ; les deux = ET) :
              //     "process"     : nom d'exe (Postman.exe ou Postman) ou chemin complet, insensible à la casse
              //     "urlContains" : morceau de l'URL, insensible à la casse ; s'applique quel que soit l'appelant
              //   Cible (tout est facultatif) :
              //     "browser"   : navigateur (absent = celui de "default")
              //     "profile"   : profil (absent = dernier profil utilisé par ce navigateur)
              //     "incognito" : true = navigation privée (Chrome/Brave --incognito, Edge --inprivate,
              //                   Firefox -private-window)
              "rules": [
                // Exemples : retirer les // devant une ligne pour l'activer.
                // { "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 6" },
                // { "process": "Postman.exe", "profile": "Profile 2" },
                // { "process": "Code.exe", "profile": "Profile 3" },
                // { "process": "C:\\Tools\\MyApp\\MyApp.exe", "profile": "Profile 4" },
                // { "process": "Teams.exe", "browser": "edge", "profile": "Default" },
                // { "urlContains": "intranet.example.com", "browser": "edge" },
                // { "urlContains": "banque.example.com", "browser": "firefox", "incognito": true },
                // { "urlContains": "login.microsoftonline.com", "profile": "Profile 5" }
              ]
            }
            """;
    }
}
