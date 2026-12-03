using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BrowserRouter;

/// <summary>Entrée du menu moderne : une cible de --set-app.</summary>
/// <param name="Browser">Navigateur ; null pour l'entrée « Aucune règle » (--set-app --none).</param>
/// <param name="Profile">Profil ; null = dernier profil utilisé.</param>
/// <param name="Icon">Icône du navigateur ("chemin,0"), null si l'exe est introuvable.</param>
internal sealed record ModernMenuEntry(
    string Label,
    string? Browser,
    string? Profile = null,
    bool Incognito = false,
    string? Icon = null,
    bool SeparatorBefore = false);

/// <summary>État du menu pour un fichier cliqué : exe de BrowserRouter, entrées, entrée cochée (-1 : aucune).</summary>
internal sealed record ModernMenuState(string Exe, IReadOnlyList<ModernMenuEntry> Entries, int CheckedIndex);

/// <summary>
/// Menu contextuel moderne de Windows 11 (premier niveau, sans « Afficher d'autres options ») : la DLL COM
/// BrowserRouter.Shell, déclarée par un package d'identité (sparse package), l'affiche sur les .exe et .lnk.
/// --add-modern-context-menu écrit ici la liste des entrées dans le registre (HKCU, jamais dans un fichier :
/// seul config.json est permis dans %APPDATA%\BrowserRouter). À l'ouverture du menu, la DLL relit cette liste
/// et config.json pour cocher la cible actuelle de l'application, puis lance « browserrouter --set-app ».
/// Un seul niveau de sous-menu est possible (IExplorerCommand::EnumSubCommands) : liste à plat
/// « Navigateur · profil », séparateur entre navigateurs.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ModernContextMenu
{
    public const string Key = @"Software\BrowserRouter\ContextMenu";
    private const string ParentKey = @"Software\BrowserRouter";
    private const string ExeValue = "Exe";

    /// <summary>CLSID de la commande racine (AppxManifest.xml de BrowserRouter.Shell).</summary>
    public const string ClassId = "23972ce8-0328-4db9-a8c0-0388b7961a95";

    /// <summary>Nom du package d'identité (Identity/@Name dans AppxManifest.xml).</summary>
    public const string PackageName = "BrowserRouter.ContextMenu";

    /// <summary>DLL COM installée à côté de browserrouter.exe (dossier externe du package).</summary>
    public const string ShellDllName = "BrowserRouter.Shell.dll";

    public const string LabelSeparator = " · ";

    /// <summary>
    /// Par navigateur : dernier profil utilisé, navigation privée, puis chaque profil, avec un séparateur avant
    /// chaque navigateur ; enfin « Aucune règle ».
    /// </summary>
    public static List<ModernMenuEntry> BuildEntries(IEnumerable<ContextMenuBrowser> browsers)
    {
        var entries = new List<ModernMenuEntry>();
        foreach (ContextMenuBrowser browser in browsers)
        {
            string name = browser.Browser.Name;
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-'))
                continue;
            string prefix = ContextMenu.DisplayName(name) + LabelSeparator;
            string? icon = File.Exists(browser.Browser.Path) ? Registration.IconReference(browser.Browser.Path) : null;
            bool separator = entries.Count > 0;

            entries.Add(new(Clean(prefix + ContextMenu.LastProfileLabel), name, null, false, icon, separator));
            entries.Add(new(Clean(prefix + ContextMenu.PrivateLabel(browser.Browser.Type)), name, null, true, icon));
            foreach (ContextMenuProfile profile in browser.Profiles)
            {
                if (!string.IsNullOrWhiteSpace(profile.Name))
                    entries.Add(new(Clean(prefix + profile.Label), name, profile.Name, false, icon));
            }
        }
        entries.Add(new(ContextMenu.NoRuleLabel, null, SeparatorBefore: entries.Count > 0));
        return entries;
    }

    /// <summary>Texte affiché : caractères de contrôle remplacés par des espaces.</summary>
    private static string Clean(string label) => new(label.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    /// <summary>Crée ou remplace la liste. Sous-clés numérotées (000, 001…) dans l'ordre du menu.</summary>
    /// <param name="root">Registry.CurrentUser ; une sous-clé de test dans les tests.</param>
    public static void Install(RegistryKey root, string exePath, IReadOnlyList<ModernMenuEntry> entries)
    {
        Remove(root);
        using RegistryKey key = root.CreateSubKey(Key);
        key.SetValue(ExeValue, exePath);
        for (int i = 0; i < entries.Count; i++)
        {
            ModernMenuEntry entry = entries[i];
            using RegistryKey item = key.CreateSubKey(i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture));
            item.SetValue("Label", entry.Label);
            if (entry.Browser is not null)
                item.SetValue("Browser", entry.Browser);
            if (entry.Profile is not null)
                item.SetValue("Profile", entry.Profile);
            if (entry.Incognito)
                item.SetValue("Incognito", 1, RegistryValueKind.DWord);
            if (entry.Icon is not null)
                item.SetValue("Icon", entry.Icon);
            if (entry.SeparatorBefore)
                item.SetValue("SeparatorBefore", 1, RegistryValueKind.DWord);
        }
    }

    /// <returns>Exe de BrowserRouter et entrées ; (null, []) si le menu n'a pas été installé.</returns>
    public static (string? Exe, List<ModernMenuEntry> Entries) Read(RegistryKey root)
    {
        using RegistryKey? key = root.OpenSubKey(Key);
        if (key?.GetValue(ExeValue) is not string exe || string.IsNullOrWhiteSpace(exe))
            return (null, []);

        var entries = new List<ModernMenuEntry>();
        foreach (string name in key.GetSubKeyNames().Order(StringComparer.Ordinal))
        {
            using RegistryKey? item = key.OpenSubKey(name);
            if (item?.GetValue("Label") is not string label || string.IsNullOrWhiteSpace(label))
                continue;
            entries.Add(new(label,
                NullIfEmpty(item.GetValue("Browser") as string),
                NullIfEmpty(item.GetValue("Profile") as string),
                item.GetValue("Incognito") is int incognito && incognito != 0,
                NullIfEmpty(item.GetValue("Icon") as string),
                item.GetValue("SeparatorBefore") is int separator && separator != 0));
        }
        return (exe, entries);
    }

    /// <summary>Supprime la liste, et Software\BrowserRouter s'il est resté vide.</summary>
    public static void Remove(RegistryKey root)
    {
        root.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);
        bool empty;
        using (RegistryKey? parent = root.OpenSubKey(ParentKey))
            empty = parent is not null && parent.SubKeyCount == 0 && parent.ValueCount == 0;
        if (empty)
            root.DeleteSubKey(ParentKey, throwOnMissingSubKey: false);
    }

    public static bool IsInstalled(RegistryKey root)
    {
        using RegistryKey? key = root.OpenSubKey(Key);
        return key is not null;
    }

    /// <summary>Le menu ne s'affiche que pour un .exe ou un raccourci .lnk.</summary>
    public static bool IsApplicationFile(string? path) =>
        !string.IsNullOrWhiteSpace(path)
        && (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Cible actuelle de l'application : celle de la règle que --set-app modifie (première règle dont "process"
    /// correspond à l'exe, sans "urlContains"). Navigateur absent = celui de "default". null : aucune règle.
    /// </summary>
    public static RouteTarget? CurrentTarget(RouterConfig config, string exePath)
    {
        var app = new ProcessInfo(0, RuleEngine.ImageName(exePath), exePath);
        foreach (Rule rule in config.Rules)
        {
            if (string.IsNullOrWhiteSpace(rule.Process) || !string.IsNullOrWhiteSpace(rule.UrlContains)
                || !RuleEngine.MatchesProcess(rule.Process, app))
                continue;
            return new RouteTarget
            {
                Browser = NullIfEmpty(rule.Browser?.Trim()) ?? NullIfEmpty(RuleEngine.DefaultTarget(config).Browser?.Trim()) ?? Browsers.DefaultName,
                Profile = NullIfEmpty(rule.Profile),
                Incognito = rule.Incognito,
            };
        }
        return null;
    }

    /// <summary>Index de l'entrée qui correspond à la cible (null : « Aucune règle »), -1 si aucune.</summary>
    public static int CheckedIndex(IReadOnlyList<ModernMenuEntry> entries, RouteTarget? current)
    {
        for (int i = 0; i < entries.Count; i++)
        {
            ModernMenuEntry entry = entries[i];
            bool match = current is null
                ? entry.Browser is null
                : entry.Browser is not null
                  && string.Equals(entry.Browser, current.Browser, StringComparison.OrdinalIgnoreCase)
                  && string.Equals(entry.Profile, current.Profile, StringComparison.OrdinalIgnoreCase)
                  && entry.Incognito == current.Incognito;
            if (match)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// État du menu à l'ouverture, pour le fichier cliqué. null : menu non installé ou fichier qui n'est pas un
    /// .exe / .lnk. Config illisible ou raccourci sans exe : menu affiché, rien de coché.
    /// </summary>
    public static ModernMenuState? Load(RegistryKey root, string configDirectory, string? itemPath)
    {
        if (!IsApplicationFile(itemPath))
            return null;
        (string? exe, List<ModernMenuEntry> entries) = Read(root);
        if (exe is null || entries.Count == 0)
            return null;

        return new ModernMenuState(exe, entries, FindCheckedIndex(entries, configDirectory, itemPath!));
    }

    /// <summary>Entrée à cocher pour ce fichier d'après config.json ; -1 si la config ou le raccourci est illisible.</summary>
    public static int FindCheckedIndex(IReadOnlyList<ModernMenuEntry> entries, string configDirectory, string itemPath)
    {
        try
        {
            string configPath = Path.Combine(configDirectory, ConfigLoader.FileName);
            RouterConfig config = File.Exists(configPath) ? ConfigLoader.Parse(Commands.ReadShared(configPath)) : new RouterConfig();
            return CheckedIndex(entries, CurrentTarget(config, Commands.ResolveApplication(itemPath)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or ArgumentException or NotSupportedException or System.Text.Json.JsonException)
        {
            return -1;
        }
    }

    /// <summary>Arguments de browserrouter pour une entrée (ProcessStartInfo.ArgumentList, sans concaténation).</summary>
    public static List<string> SetAppArguments(ModernMenuEntry entry, string itemPath)
    {
        var arguments = new List<string> { "--set-app", itemPath };
        if (entry.Browser is null)
        {
            arguments.Add("--none");
            return arguments;
        }
        arguments.Add(entry.Browser);
        if (entry.Profile is not null)
        {
            arguments.Add("--profile");
            arguments.Add(entry.Profile);
        }
        if (entry.Incognito)
            arguments.Add("--incognito");
        return arguments;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
