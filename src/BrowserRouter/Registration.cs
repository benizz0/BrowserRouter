using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace BrowserRouter;

/// <summary>
/// Enregistrement comme navigateur pour http / https.
/// Par défaut dans HKCU (sans admin). Avec --machine dans HKLM (admin) : Windows 11 24H2+ n'affiche dans
/// Paramètres > Applications par défaut que les navigateurs enregistrés au niveau machine, même si le shell
/// reconnaît le handler HKCU (SHAssocEnumHandlers le donne "recommandé").
/// Dans les deux cas, le choix du navigateur par défaut reste manuel et par utilisateur : UserChoice est
/// protégé par un hash, on ne l'écrit jamais, on se contente de le lire pour informer.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Registration
{
    public const string AppName = "BrowserRouter";
    public const string ProgId = "BrowserRouterURL";
    public const string Description = "Ouvre chaque lien dans le profil Chrome correspondant à l'application appelante.";

    public const string ProgIdKey = @"Software\Classes\" + ProgId;
    public const string ClientKey = @"Software\Clients\StartMenuInternet\" + AppName;
    public const string CapabilitiesKey = ClientKey + @"\Capabilities";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    private const string UserChoiceKeyFormat = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{0}\UserChoice";
    // Windows 11 récent (constaté en 25H2) écrit le choix ici, et laisse l'ancien UserChoice tel quel.
    private const string UserChoiceLatestKeyFormat = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{0}\UserChoiceLatest\ProgId";

    // Anciennes clés .htm/.html (essai abandonné) : seulement supprimées par Unregister.
    private const string LegacyHtmlProgId = "BrowserRouterHTML";
    private static readonly string[] LegacyHtmlExtensions = [".htm", ".html"];

    public static readonly string[] Protocols = ["http", "https"];

    public static string OpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";

    /// <summary>Format attendu par Windows (doc, Chrome, Firefox) : chemin sans guillemets, virgule, index.</summary>
    public static string IconReference(string exePath) => $"{exePath},0";

    /// <param name="root">Registry.CurrentUser ou Registry.LocalMachine ; une sous-clé de test dans les tests.</param>
    public static void Register(RegistryKey root, string exePath)
    {
        using (RegistryKey progId = root.CreateSubKey(ProgIdKey))
        {
            progId.SetValue("", "BrowserRouter URL");
            progId.SetValue("FriendlyTypeName", "BrowserRouter URL");
            progId.SetValue("URL Protocol", "");
            SetDefault(progId, "DefaultIcon", IconReference(exePath));
            SetDefault(progId, @"shell\open\command", OpenCommand(exePath));
            // Nom et icône affichés par Windows pour ce ProgID (comme ChromeHTML\Application).
            using RegistryKey application = progId.CreateSubKey("Application");
            application.SetValue("ApplicationName", AppName);
            application.SetValue("ApplicationDescription", Description);
            application.SetValue("ApplicationIcon", IconReference(exePath));
            application.SetValue("ApplicationCompany", AppName);
        }

        using (RegistryKey client = root.CreateSubKey(ClientKey))
        {
            client.SetValue("", AppName);
            SetDefault(client, "DefaultIcon", IconReference(exePath));
            SetDefault(client, @"shell\open\command", $"\"{exePath}\"");
        }

        using (RegistryKey capabilities = root.CreateSubKey(CapabilitiesKey))
        {
            capabilities.SetValue("ApplicationName", AppName);
            capabilities.SetValue("ApplicationDescription", Description);
            capabilities.SetValue("ApplicationIcon", IconReference(exePath));
            using (RegistryKey startMenu = capabilities.CreateSubKey("StartMenu"))
                startMenu.SetValue("StartMenuInternet", AppName);
            using RegistryKey urls = capabilities.CreateSubKey("URLAssociations");
            foreach (string protocol in Protocols)
                urls.SetValue(protocol, ProgId);
        }

        using (RegistryKey registered = root.CreateSubKey(RegisteredApplicationsKey))
            registered.SetValue(AppName, CapabilitiesKey);
    }

    /// <summary>Supprime uniquement ce que Register (ou une ancienne version) et --add-context-menu ont créé.</summary>
    public static void Unregister(RegistryKey root)
    {
        ContextMenu.Remove(root);
        root.DeleteSubKeyTree(ProgIdKey, throwOnMissingSubKey: false);
        root.DeleteSubKeyTree(ClientKey, throwOnMissingSubKey: false);
        using (RegistryKey? registered = root.OpenSubKey(RegisteredApplicationsKey, writable: true))
            registered?.DeleteValue(AppName, throwOnMissingValue: false);

        root.DeleteSubKeyTree(@"Software\Classes\" + LegacyHtmlProgId, throwOnMissingSubKey: false);
        foreach (string extension in LegacyHtmlExtensions)
        {
            using RegistryKey? openWith = root.OpenSubKey($@"Software\Classes\{extension}\OpenWithProgids", writable: true);
            openWith?.DeleteValue(LegacyHtmlProgId, throwOnMissingValue: false);
        }
    }

    /// <summary>Vrai si BrowserRouter est enregistré dans cette ruche (HKCU ou HKLM).</summary>
    public static bool IsRegistered(RegistryKey root)
    {
        using RegistryKey? registered = root.OpenSubKey(RegisteredApplicationsKey);
        return registered?.GetValue(AppName) is not null;
    }

    /// <summary>
    /// Lecture seule du ProgID choisi par l'utilisateur pour http / https :
    /// UserChoiceLatest\ProgId (Windows 11 récent) en priorité, sinon UserChoice.
    /// </summary>
    public static string? CurrentDefaultProgId(RegistryKey root, string protocol)
    {
        using (RegistryKey? latest = root.OpenSubKey(string.Format(UserChoiceLatestKeyFormat, protocol)))
        {
            if (latest?.GetValue("ProgId") is string latestProgId && latestProgId.Length > 0)
                return latestProgId;
        }
        using RegistryKey? key = root.OpenSubKey(string.Format(UserChoiceKeyFormat, protocol));
        return key?.GetValue("ProgId") as string;
    }

    public static bool IsDefaultBrowser(RegistryKey root) =>
        Protocols.Any(p => string.Equals(CurrentDefaultProgId(root, p), ProgId, StringComparison.OrdinalIgnoreCase));

    public static void NotifyShell() =>
        NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, 0, 0);

    /// <summary>Lien vers la page "Applications par défaut" de BrowserRouter (Windows 11).</summary>
    public static string DefaultAppsSettingsUri(bool machine) =>
        $"ms-settings:defaultapps?{(machine ? "registeredAppMachine" : "registeredAppUser")}={AppName}";

    /// <summary>Page "Applications par défaut" de BrowserRouter, sinon la page générale.</summary>
    public static void OpenDefaultAppsSettings(bool machine)
    {
        try
        {
            Process.Start(new ProcessStartInfo(DefaultAppsSettingsUri(machine)) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true })?.Dispose();
        }
    }

    private static void SetDefault(RegistryKey parent, string subKey, string value)
    {
        using RegistryKey key = parent.CreateSubKey(subKey);
        key.SetValue("", value);
    }
}
