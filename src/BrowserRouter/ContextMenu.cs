using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace BrowserRouter;

/// <summary>Entrée du menu : commande (feuille) ou sous-menu (Children), jamais les deux.</summary>
internal sealed record ContextMenuItem(
    string Label,
    string? Command,
    string? Icon = null,
    bool SeparatorBefore = false,
    IReadOnlyList<ContextMenuItem>? Children = null);

/// <param name="Label">Texte affiché dans le menu.</param>
/// <param name="Name">Valeur passée à --profile (dossier Chrome, nom Firefox).</param>
internal sealed record ContextMenuProfile(string Label, string Name);

internal sealed record ContextMenuBrowser(BrowserTarget Browser, IReadOnlyList<ContextMenuProfile> Profiles);

/// <summary>
/// Menu en cascade statique « BrowserRouter » du menu contextuel classique des .exe et .lnk
/// (« Afficher d'autres options » sur Windows 11). Uniquement des clés de registre HKCU : ni COM, ni package,
/// ni admin. Chaque entrée lance « browserrouter --set-app "%1" … ».
/// Doc : https://learn.microsoft.com/windows/win32/shell/creating-static-cascading-menus
/// Les navigateurs, profils et libellés (DiscoverBrowsers, *Label, DisplayName) servent aussi au menu Linux
/// (FileManagerMenu) : seuls les membres qui touchent au registre sont réservés à Windows.
/// </summary>
internal static class ContextMenu
{
    public const string VerbName = "BrowserRouter";

    /// <summary>Clé propre à BrowserRouter (sous Software\Classes) qui contient les sous-menus.</summary>
    public const string MenuKey = "BrowserRouter.ContextMenu";

    public static readonly string[] FileClasses = ["exefile", "lnkfile"];

    public const string LastProfileLabel = "Dernier profil utilisé";
    public const string NoRuleLabel = "Aucune règle (cible par défaut)";

    /// <summary>ECF_SEPARATORBEFORE (CommandFlags).</summary>
    private const int SeparatorBeforeFlag = 0x20;

    public static string VerbKey(string fileClass) => $@"Software\Classes\{fileClass}\shell\{VerbName}";

    /// <summary>Navigateurs du menu : intégrés trouvés sur la machine, puis ceux déclarés dans la config.</summary>
    public static List<ContextMenuBrowser> DiscoverBrowsers(RouterConfig config)
    {
        var browsers = new List<ContextMenuBrowser>();
        foreach (string name in Browsers.BuiltInNames.Concat(config.Browsers.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            BrowserTarget? target = Browsers.Resolve(config, name);
            if (target is null || (!config.Browsers.ContainsKey(name) && !File.Exists(target.Path)))
                continue;
            browsers.Add(new ContextMenuBrowser(target, ReadProfiles(target)));
        }
        return browsers;
    }

    /// <summary>Profils lus comme --list-profiles ; liste vide si le fichier manque ou est illisible.</summary>
    private static List<ContextMenuProfile> ReadProfiles(BrowserTarget browser)
    {
        try
        {
            if (browser.Type == BrowserType.Firefox)
            {
                string? ini = FirefoxProfiles.DefaultProfilesIniPath;
                return ini is not null && File.Exists(ini)
                    ? FirefoxProfiles.Parse(Commands.ReadShared(ini)).Select(FirefoxLabel).ToList()
                    : [];
            }
            string? userData = Browsers.ChromiumUserDataDirectory(browser.Name);
            string? localState = userData is null ? null : Path.Combine(userData, ChromeProfiles.LocalStateFileName);
            return localState is not null && File.Exists(localState)
                ? ChromeProfiles.Parse(Commands.ReadShared(localState)).Select(ChromeLabel).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    public static ContextMenuProfile ChromeLabel(ChromeProfile p) =>
        new(p.Name is null ? p.Directory : $"{p.Directory} ({p.Name})", p.Directory);

    public static ContextMenuProfile FirefoxLabel(FirefoxProfile p) =>
        new(p.IsDefault ? $"{p.Name} (par défaut)" : p.Name, p.Name);

    /// <summary>
    /// Arborescence du menu : un sous-menu par navigateur (dernier profil, navigation privée, profils),
    /// puis « Aucune règle ». Les noms impossibles à passer sans risque dans la ligne de commande sont écartés.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static List<ContextMenuItem> BuildItems(string exePath, IEnumerable<ContextMenuBrowser> browsers)
    {
        var items = new List<ContextMenuItem>();
        foreach (ContextMenuBrowser browser in browsers)
        {
            string name = browser.Browser.Name;
            if (!IsSafeArgument(name) || name.StartsWith('-'))
                continue;

            var children = new List<ContextMenuItem>
            {
                new(LastProfileLabel, SetAppCommand(exePath, name, null, incognito: false)),
                new(PrivateLabel(browser.Browser.Type), SetAppCommand(exePath, name, null, incognito: true)),
            };
            foreach (ContextMenuProfile profile in browser.Profiles)
            {
                if (IsSafeArgument(profile.Name))
                    children.Add(new(profile.Label, SetAppCommand(exePath, name, profile.Name, incognito: false)));
            }

            string? icon = File.Exists(browser.Browser.Path) ? Registration.IconReference(browser.Browser.Path) : null;
            items.Add(new ContextMenuItem(DisplayName(name), null, icon, Children: children));
        }
        items.Add(new ContextMenuItem(NoRuleLabel, $"{QuoteArgument(exePath)} --set-app \"%1\" --none", SeparatorBefore: items.Count > 0));
        return items;
    }

    public static string PrivateLabel(BrowserType type) => type switch
    {
        BrowserType.Edge => "InPrivate",
        BrowserType.Firefox => "Navigation privée",
        _ => "Incognito",
    };

    /// <summary>"chrome" → "Chrome", "edge" → "Edge" ; un navigateur déclaré garde son nom, première lettre en majuscule.</summary>
    public static string DisplayName(string name) => char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>"&lt;exe&gt;" --set-app "%1" &lt;navigateur&gt; [--profile "&lt;p&gt;"] [--incognito], chaque argument échappé.</summary>
    public static string SetAppCommand(string exePath, string browser, string? profile, bool incognito)
    {
        var command = new StringBuilder()
            .Append(QuoteArgument(exePath)).Append(" --set-app \"%1\" ").Append(QuoteArgument(browser));
        if (profile is not null)
            command.Append(" --profile ").Append(QuoteArgument(profile));
        if (incognito)
            command.Append(" --incognito");
        return command.ToString();
    }

    /// <summary>
    /// Accepté dans une commande du registre : non vide, sans '%' (le shell remplace %1, %L, %*… et ne connaît
    /// pas d'échappement) ni caractère de contrôle. Les guillemets et barres obliques inverses sont échappés.
    /// </summary>
    public static bool IsSafeArgument(string? value) =>
        !string.IsNullOrWhiteSpace(value) && !value.Any(c => c == '%' || char.IsControl(c));

    /// <summary>
    /// Argument entre guillemets selon les règles de CommandLineToArgvW / du CRT : " devient \", et les \
    /// qui précèdent un " ou le guillemet final sont doublés. L'argument relu est identique à l'original.
    /// </summary>
    public static string QuoteArgument(string value)
    {
        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
                quoted.Append('\\', backslashes * 2 + 1);
            else
                quoted.Append('\\', backslashes);
            quoted.Append(c);
            backslashes = 0;
        }
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    /// <summary>MUIVerb : '&amp;' marquerait un raccourci clavier, un '@' initial une ressource à charger.</summary>
    public static string MenuLabel(string label)
    {
        string text = new string(label.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Replace("&", "&&");
        return text.StartsWith('@') ? " " + text : text;
    }

    /// <summary>Crée ou rafraîchit le menu : l'ancien est supprimé d'abord (profils disparus, exe déplacé).</summary>
    /// <param name="root">Registry.CurrentUser ; une sous-clé de test dans les tests.</param>
    [SupportedOSPlatform("windows")]
    public static void Install(RegistryKey root, string exePath, IReadOnlyList<ContextMenuItem> items)
    {
        Remove(root);
        foreach (string fileClass in FileClasses)
        {
            using RegistryKey verb = root.CreateSubKey(VerbKey(fileClass));
            verb.SetValue("MUIVerb", VerbName);
            verb.SetValue("Icon", Registration.IconReference(exePath));
            verb.SetValue("ExtendedSubCommandsKey", MenuKey);
        }
        WriteItems(root, MenuKey, items);
    }

    /// <summary>
    /// Écrit les entrées sous Software\Classes\&lt;container&gt;\shell. Clés numérotées (000, 001…) : le shell
    /// les affiche dans l'ordre alphabétique, et un nom de profil ne devient jamais un nom de clé.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void WriteItems(RegistryKey root, string container, IReadOnlyList<ContextMenuItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            ContextMenuItem item = items[i];
            string id = i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
            using RegistryKey key = root.CreateSubKey($@"Software\Classes\{container}\shell\{id}");
            key.SetValue("MUIVerb", MenuLabel(item.Label));
            if (item.Icon is not null)
                key.SetValue("Icon", item.Icon);
            if (item.SeparatorBefore)
                key.SetValue("CommandFlags", SeparatorBeforeFlag, RegistryValueKind.DWord);

            if (item.Children is not null)
            {
                string subContainer = $@"{container}\{id}";
                key.SetValue("ExtendedSubCommandsKey", subContainer);
                WriteItems(root, subContainer, item.Children);
            }
            else if (item.Command is not null)
            {
                using RegistryKey command = key.CreateSubKey("command");
                command.SetValue("", item.Command);
            }
        }
    }

    /// <summary>
    /// Supprime seulement ce que Install a créé : le verbe BrowserRouter des .exe / .lnk, la clé du menu,
    /// et les clés exefile\shell, exefile (idem lnkfile) de HKCU si elles sont restées vides.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void Remove(RegistryKey root)
    {
        foreach (string fileClass in FileClasses)
        {
            root.DeleteSubKeyTree(VerbKey(fileClass), throwOnMissingSubKey: false);
            DeleteIfEmpty(root, $@"Software\Classes\{fileClass}\shell");
            DeleteIfEmpty(root, $@"Software\Classes\{fileClass}");
        }
        root.DeleteSubKeyTree($@"Software\Classes\{MenuKey}", throwOnMissingSubKey: false);
    }

    [SupportedOSPlatform("windows")]
    public static bool IsInstalled(RegistryKey root)
    {
        using RegistryKey? verb = root.OpenSubKey(VerbKey(FileClasses[0]));
        return verb is not null;
    }

    [SupportedOSPlatform("windows")]
    private static void DeleteIfEmpty(RegistryKey root, string path)
    {
        bool empty;
        using (RegistryKey? key = root.OpenSubKey(path))
            empty = key is not null && key.SubKeyCount == 0 && key.ValueCount == 0;
        if (empty)
            root.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}
