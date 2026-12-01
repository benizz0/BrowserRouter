using System.Text.Encodings.Web;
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

    /// <summary>true : fenêtre de navigation privée (--incognito), dans Profile s'il est donné.</summary>
    public bool Incognito { get; set; }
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
    /// Modèle écrit au premier lancement : réglages par défaut + exemples de règles en commentaire.
    /// Chaque exemple sauf le dernier finit par une virgule, et la virgule finale est tolérée :
    /// on peut décommenter n'importe quel sous-ensemble sans casser le JSON.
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
              // "profile" attend le NOM DU DOSSIER du profil Chrome, pas le nom affiché.
              //   Tous les profils d'un coup : browserrouter --list-profiles   (dossier, nom affiché, email)
              //   Depuis Chrome              : ouvrir chrome://version dans le profil voulu ; la valeur est le
              //                                dernier dossier de la ligne "Chemin d'accès au profil" / "Profile Path"
              //                                (ex. ...\Google\Chrome\User Data\Profile 2  ->  "Profile 2").
              //   Premier profil : "Default", puis "Profile 1", "Profile 2"... selon l'ordre de création.

              // Chemin de chrome.exe (détecté au premier lancement).
              "chromePath": "{{chrome}}",

              // Profil utilisé quand aucune règle ne correspond. "" = Chrome sans --profile-directory.
              "defaultProfile": "Default",

              // Processus intermédiaires sautés en remontant les parents : l'appelant retenu est le
              // premier qui n'est pas dans cette liste. Ajouter ici les helpers qui ouvrent les liens
              // à la place de l'application (ex. "node.exe", "python.exe").
              "ignoredParents": ["cmd.exe", "rundll32.exe", "explorer.exe"],

              // Règles : la première qui correspond l'emporte, dans l'ordre du fichier.
              //   "process"     : nom d'exe (Postman.exe ou Postman) ou chemin complet, insensible à la casse.
              //   "urlContains" : morceau de l'URL, insensible à la casse ; s'applique quel que soit l'appelant.
              //   "process" + "urlContains" dans une même règle : les deux doivent correspondre.
              //   "incognito": true : navigation privée (dans "profile" s'il est donné, sinon sans profil).
              "rules": [
                // Exemples : retirer les // devant une ligne pour l'activer.
                // { "process": "Postman.exe", "urlContains": "/admin", "profile": "Profile 6" },
                // { "process": "Postman.exe", "profile": "Profile 2" },
                // { "process": "Code.exe", "profile": "Profile 3" },
                // { "process": "C:\\Tools\\MyApp\\MyApp.exe", "profile": "Profile 4" },
                // { "urlContains": "banque.example.com", "incognito": true },
                // { "urlContains": "login.microsoftonline.com", "profile": "Profile 5" }
              ]
            }
            """;
    }
}
