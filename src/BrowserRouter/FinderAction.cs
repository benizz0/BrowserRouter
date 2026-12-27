using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text;

namespace BrowserRouter;

/// <summary>
/// Action rapide « BrowserRouter » du Finder (étape 7c), équivalent macOS de --add-context-menu : un service Automator
/// ~/Library/Services/BrowserRouter.workflow, sur les .app seulement. macOS n'offre pas de sous-menu à un service :
/// une seule entrée, qui affiche la liste des cibles puis lance « browserrouter --set-app &lt;app&gt; … ».
/// La liste est figée à la création, comme les menus Windows et Linux.
/// Contenu, écriture et suppression : testés sur tout OS ; seul <see cref="NotifyServices"/> est réservé à macOS.
/// </summary>
internal static partial class FinderAction
{
    /// <summary>CFBundleIdentifier du modèle (un test le vérifie) : seul un workflow qui le porte est à BrowserRouter.</summary>
    public const string Identifier = "io.github.benizz0.browserrouter.finder-action";

    public const string BundleName = "BrowserRouter.workflow";
    public const string InfoResourceName = "BrowserRouter.FinderAction.Info.plist";
    public const string DocumentResourceName = "BrowserRouter.FinderAction.document.wflow";

    /// <summary>~/Library/Services : services de l'utilisateur, jamais ceux de la machine.</summary>
    public static string UserServicesDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        "Library", "Services");

    /// <summary>
    /// Entrées de la liste, dans l'ordre des menus Linux : « Navigateur : libellé », puis « Aucune règle ». Le script
    /// retrouve la cible par son libellé : le second de deux libellés identiques reçoit « (2) ».
    /// </summary>
    public static List<FileManagerMenuEntry> BuildEntries(IEnumerable<ContextMenuBrowser> browsers)
    {
        var entries = new List<FileManagerMenuEntry>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (FileManagerMenuGroup group in FileManagerMenu.BuildGroups(browsers))
        {
            if (group.Entries.Count == 0)
                Add(group.Label, group.Arguments ?? []);
            foreach (FileManagerMenuEntry entry in group.Entries)
                Add($"{group.Label} : {entry.Label}", entry.Arguments);
        }
        return entries;

        void Add(string label, IReadOnlyList<string> arguments)
        {
            if (arguments.Any(a => a.Any(IsForbiddenInXml)))
                return;
            label = new string(label.Select(c => char.IsControl(c) || IsForbiddenInXml(c) ? ' ' : c).ToArray()).Trim();
            string candidate = label;
            for (int n = 2; !used.Add(candidate); n++)
                candidate = $"{label} ({n})";
            entries.Add(new(candidate, arguments));
        }
    }

    /// <summary>U+FFFE et U+FFFF : interdits en XML, même échappés (les caractères de contrôle sont écartés avant).</summary>
    private static bool IsForbiddenInXml(char c) => c >= '\uFFFE';

    /// <summary>document.wflow : modèle Automator, avec le chemin du routeur et les entrées dans son AppleScript.</summary>
    /// <exception cref="ArgumentException">Chemin relatif, ou caractère de contrôle.</exception>
    public static string Document(string exePath, IReadOnlyList<FileManagerMenuEntry> entries)
    {
        if (!exePath.StartsWith('/') || exePath.Any(char.IsControl))
            throw new ArgumentException($"Chemin absolu attendu, sans caractère de contrôle : {exePath}");
        return ConfigLoader.ReadTemplate(DocumentResourceName)
            .Replace("{{router}}", Xml(AppleScriptString(exePath)), StringComparison.Ordinal)
            .Replace("{{labels}}", ScriptList(entries.Select(e => e.Label)), StringComparison.Ordinal)
            .Replace("{{arguments}}", ScriptList(entries.Select(e => string.Join(' ', e.Arguments.Select(FileManagerMenu.ShellQuote)))),
                StringComparison.Ordinal);
    }

    /// <summary>Littéral AppleScript entre guillemets : \ et " échappés, rien d'autre n'est interprété.</summary>
    public static string AppleScriptString(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string ScriptList(IEnumerable<string> values) =>
        "{" + string.Join(", ", values.Select(v => Xml(AppleScriptString(v)))) + "}";

    /// <summary>Texte XML ; '{' est aussi échappé, pour qu'un nom de profil ne soit jamais pris pour un {{champ}} du modèle.</summary>
    private static string Xml(string value) => SecurityElement.Escape(value).Replace("{", "&#123;");

    /// <summary>
    /// Crée ou remplace le workflow : écrit à côté, puis renommé, pour que macOS n'en lise jamais une moitié.
    /// </summary>
    /// <returns>Chemin écrit ; null si un workflow du même nom n'est pas à BrowserRouter (laissé tel quel).</returns>
    public static string? Install(string servicesDirectory, string exePath, IReadOnlyList<FileManagerMenuEntry> entries)
    {
        string path = Path.Combine(servicesDirectory, BundleName);
        if (Exists(path) && !IsOwn(path))
            return null;

        string document = Document(exePath, entries);
        string temp = Path.Combine(servicesDirectory, $".browserrouter.{Guid.NewGuid():N}.tmp");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            string contents = Path.Combine(temp, "Contents");
            Directory.CreateDirectory(contents);
            File.WriteAllText(Path.Combine(contents, "Info.plist"), ConfigLoader.ReadTemplate(InfoResourceName), utf8);
            File.WriteAllText(Path.Combine(contents, "document.wflow"), document, utf8);
            Remove(servicesDirectory);
            Directory.Move(temp, path);
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, recursive: true);
        }
        return path;
    }

    /// <summary>Supprime le workflow de BrowserRouter, et rien d'autre.</summary>
    /// <returns>false s'il est absent ou n'est pas à BrowserRouter.</returns>
    public static bool Remove(string servicesDirectory)
    {
        string path = Path.Combine(servicesDirectory, BundleName);
        if (!IsOwn(path))
            return false;
        Directory.Delete(path, recursive: true);
        return true;
    }

    public static bool Exists(string path) => Directory.Exists(path) || File.Exists(path);

    /// <summary>Son Info.plist porte <see cref="Identifier"/>.</summary>
    internal static bool IsOwn(string path)
    {
        try
        {
            string info = Path.Combine(path, "Contents", "Info.plist");
            return File.Exists(info) && File.ReadAllText(info).Contains($"<string>{Identifier}</string>", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Fait relire ~/Library/Services par macOS, sans attendre la prochaine ouverture de session.</summary>
    [SupportedOSPlatform("macos")]
    public static void NotifyServices() => NSUpdateDynamicServices();

    [LibraryImport("/System/Library/Frameworks/AppKit.framework/AppKit")]
    [SupportedOSPlatform("macos")]
    private static partial void NSUpdateDynamicServices();
}
