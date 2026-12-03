using System.Runtime.Versioning;

namespace BrowserRouter;

/// <summary>
/// Emplacements Linux : PATH, /opt, lanceurs exportés par Flatpak ; profils sous $XDG_CONFIG_HOME, ~/.mozilla,
/// Snap et ~/.var/app (Flatpak). Fonctions de chemins pures, sans appel système propre à Linux : les tests les
/// exercent sur une arborescence factice (LinuxEnvironment), sur tout OS.
/// </summary>
internal static partial class PlatformPaths
{
    /// <param name="Commands">Noms cherchés dans PATH, dans l'ordre.</param>
    /// <param name="Locations">Emplacements d'installation usuels (paquets .deb / .rpm, Snap).</param>
    /// <param name="FlatpakId">Identifiant Flatpak : lanceur exporté et dossier ~/.var/app/&lt;id&gt;.</param>
    /// <param name="ConfigRelativePath">Dossier "User Data" (Chromium) sous $XDG_CONFIG_HOME.</param>
    private sealed record LinuxBrowser(string[] Commands, string[] Locations, string FlatpakId, string? ConfigRelativePath);

    /// <summary>Emplacements d'un navigateur intégré (Browsers.BuiltInNames), insensible à la casse ; null sinon.</summary>
    private static LinuxBrowser? FindLinuxBrowser(string builtInName) => builtInName.ToLowerInvariant() switch
    {
        "chrome" => new(["google-chrome", "google-chrome-stable"], ["/opt/google/chrome/chrome"], "com.google.Chrome", "google-chrome"),
        "edge" => new(["microsoft-edge", "microsoft-edge-stable"], ["/opt/microsoft/msedge/msedge"], "com.microsoft.Edge", "microsoft-edge"),
        "brave" => new(["brave-browser", "brave"], ["/opt/brave.com/brave/brave"], "com.brave.Browser", "BraveSoftware/Brave-Browser"),
        "firefox" => new(["firefox"], ["/usr/bin/firefox", "/snap/bin/firefox"], "org.mozilla.firefox", null),
        _ => null,
    };

    /// <summary>Ce dont dépendent les emplacements Linux : dossier personnel, $XDG_CONFIG_HOME, PATH, $XDG_DATA_HOME.</summary>
    /// <param name="ConfigHome">$XDG_CONFIG_HOME, ou ~/.config s'il est absent.</param>
    /// <param name="SearchPath">Valeur de PATH.</param>
    /// <param name="DataHome">$XDG_DATA_HOME s'il est absolu ; null : ~/.local/share.</param>
    internal sealed record LinuxEnvironment(string Home, string ConfigHome, string? SearchPath, string? DataHome = null)
    {
        /// <summary>
        /// Environnement du processus. ApplicationData vaut $XDG_CONFIG_HOME (s'il est absolu), sinon ~/.config :
        /// le même dossier que ConfigDirectory.
        /// </summary>
        public static LinuxEnvironment Current => new(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetEnvironmentVariable("PATH"),
            AbsoluteOrNull(Environment.GetEnvironmentVariable("XDG_DATA_HOME")));

        /// <summary>Dossier des données de l'utilisateur : $XDG_DATA_HOME, sinon ~/.local/share.</summary>
        public string DataDirectory => DataHome ?? Join(Home, ".local/share");

        /// <summary>Spécification XDG : une valeur relative est invalide et doit être ignorée.</summary>
        internal static string? AbsoluteOrNull(string? path) => path is not null && path.StartsWith('/') ? path : null;
    }

    /// <summary>
    /// Commandes du navigateur dans PATH (chaque commande dans tous les dossiers, puis la suivante),
    /// puis emplacements d'installation usuels et lanceurs Flatpak.
    /// </summary>
    internal static IEnumerable<string> LinuxBrowserCandidates(string builtInName, LinuxEnvironment environment)
    {
        if (FindLinuxBrowser(builtInName) is not LinuxBrowser browser)
            yield break;
        string[] directories = SearchDirectories(environment.SearchPath);
        foreach (string command in browser.Commands)
        {
            foreach (string directory in directories)
                yield return Join(directory, command);
        }
        foreach (string candidate in LinuxBrowserInstallCandidates(builtInName, environment))
            yield return candidate;
    }

    /// <summary>Emplacements usuels, puis lanceurs exportés par Flatpak (installation système, puis utilisateur).</summary>
    internal static string[] LinuxBrowserInstallCandidates(string builtInName, LinuxEnvironment environment)
    {
        if (FindLinuxBrowser(builtInName) is not LinuxBrowser browser)
            return [];
        return
        [
            .. browser.Locations,
            "/var/lib/flatpak/exports/bin/" + browser.FlatpakId,
            Join(environment.Home, ".local/share/flatpak/exports/bin/" + browser.FlatpakId),
        ];
    }

    /// <summary>
    /// $XDG_CONFIG_HOME/&lt;navigateur&gt; ; s'il n'existe pas mais que celui de la version Flatpak existe :
    /// ~/.var/app/&lt;id&gt;/config/&lt;navigateur&gt;.
    /// </summary>
    internal static string? LinuxChromiumUserDataDirectory(string builtInName, LinuxEnvironment environment,
        Func<string, bool> directoryExists)
    {
        if (FindLinuxBrowser(builtInName) is not { ConfigRelativePath: string relative } browser)
            return null;
        string native = Join(environment.ConfigHome, relative);
        string flatpak = Join(environment.Home, $".var/app/{browser.FlatpakId}/config/{relative}");
        return !directoryExists(native) && directoryExists(flatpak) ? flatpak : native;
    }

    /// <summary>
    /// Dossier de profiles.ini : ~/.mozilla/firefox, sinon le premier qui existe parmi $XDG_CONFIG_HOME/mozilla/firefox
    /// (versions récentes), Snap et Flatpak ; aucun : ~/.mozilla/firefox.
    /// </summary>
    internal static string LinuxFirefoxDirectory(LinuxEnvironment environment, Func<string, bool> directoryExists)
    {
        string native = Join(environment.Home, ".mozilla/firefox");
        if (directoryExists(native))
            return native;
        string[] others =
        [
            Join(environment.ConfigHome, "mozilla/firefox"),
            Join(environment.Home, "snap/firefox/common/.mozilla/firefox"),
            Join(environment.Home, ".var/app/org.mozilla.firefox/.mozilla/firefox"),
        ];
        return others.FirstOrDefault(directoryExists) ?? native;
    }

    /// <summary>
    /// Dossiers absolus de PATH, sans doublon. Une entrée vide ou relative désignerait le dossier courant :
    /// ignorée, pour ne jamais lancer un "google-chrome" du dossier où l'on se trouve.
    /// </summary>
    private static string[] SearchDirectories(string? searchPath) =>
        (searchPath ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Where(directory => directory.StartsWith('/'))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>Première commande exécutable de ce nom dans PATH (dossiers absolus seulement) ; null si absente.</summary>
    [SupportedOSPlatform("linux")]
    internal static string? FindLinuxCommand(string command, LinuxEnvironment environment) =>
        SearchDirectories(environment.SearchPath).Select(directory => Join(directory, command)).FirstOrDefault(IsLinuxExecutable);

    /// <summary>Fichier existant (lien suivi) avec au moins un droit d'exécution ; false si illisible.</summary>
    [SupportedOSPlatform("linux")]
    internal static bool IsLinuxExecutable(string path)
    {
        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        try
        {
            return File.Exists(path) && (File.GetUnixFileMode(path) & execute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // lien cassé, dossier interdit
        }
    }

    /// <summary>Chemin Linux : séparateur "/" quel que soit l'OS qui exécute (tests).</summary>
    private static string Join(string directory, string relative) => directory.TrimEnd('/') + "/" + relative;
}
