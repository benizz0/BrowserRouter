using System.Diagnostics;
using Microsoft.Win32;

namespace BrowserRouter;

/// <summary>
/// Enregistrement comme navigateur (HKCU uniquement, pas d'admin).
/// Le choix final du navigateur par défaut reste manuel : UserChoice est protégé par un hash,
/// on ne l'écrit jamais, on se contente de le lire pour informer.
/// </summary>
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

    public static readonly string[] Protocols = ["http", "https"];

    public static string OpenCommand(string exePath) => $"\"{exePath}\" \"%1\"";

    public static string IconReference(string exePath) => $"\"{exePath}\",0";

    /// <param name="root">Registry.CurrentUser en production ; une sous-clé de test dans les tests.</param>
    public static void Register(RegistryKey root, string exePath)
    {
        using (RegistryKey progId = root.CreateSubKey(ProgIdKey))
        {
            progId.SetValue("", "BrowserRouter URL");
            progId.SetValue("FriendlyTypeName", "BrowserRouter URL");
            progId.SetValue("URL Protocol", "");
            SetDefault(progId, "DefaultIcon", IconReference(exePath));
            SetDefault(progId, @"shell\open\command", OpenCommand(exePath));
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

    /// <summary>Supprime uniquement ce que Register a créé.</summary>
    public static void Unregister(RegistryKey root)
    {
        root.DeleteSubKeyTree(ProgIdKey, throwOnMissingSubKey: false);
        root.DeleteSubKeyTree(ClientKey, throwOnMissingSubKey: false);
        using RegistryKey? registered = root.OpenSubKey(RegisteredApplicationsKey, writable: true);
        registered?.DeleteValue(AppName, throwOnMissingValue: false);
    }

    /// <summary>Lecture seule de UserChoice : ProgID choisi par l'utilisateur pour http / https.</summary>
    public static string? CurrentDefaultProgId(RegistryKey root, string protocol)
    {
        using RegistryKey? key = root.OpenSubKey(string.Format(UserChoiceKeyFormat, protocol));
        return key?.GetValue("ProgId") as string;
    }

    public static bool IsDefaultBrowser(RegistryKey root) =>
        Protocols.Any(p => string.Equals(CurrentDefaultProgId(root, p), ProgId, StringComparison.OrdinalIgnoreCase));

    public static void NotifyShell() =>
        NativeMethods.SHChangeNotify(NativeMethods.SHCNE_ASSOCCHANGED, NativeMethods.SHCNF_IDLIST, 0, 0);

    /// <summary>Page "Applications par défaut" de BrowserRouter (Windows 11), sinon la page générale.</summary>
    public static void OpenDefaultAppsSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo($"ms-settings:defaultapps?registeredAppUser={AppName}") { UseShellExecute = true })?.Dispose();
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
