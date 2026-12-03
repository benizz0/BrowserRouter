namespace BrowserRouter;

/// <summary>
/// Emplacements propres à l'OS : dossier de config.json, installation des navigateurs, dossiers de profils.
/// Le reste du routeur ne passe que par ces points d'entrée. Implémentations : PlatformPaths.Windows.cs,
/// PlatformPaths.Linux.cs ; ailleurs, aucun emplacement connu pour l'instant (macOS : étape 7b).
/// </summary>
internal static partial class PlatformPaths
{
    /// <summary>
    /// Dossier de config.json. ApplicationData vaut %APPDATA% sous Windows, $XDG_CONFIG_HOME (sinon ~/.config)
    /// sous Linux. DoNotVerify : chemin rendu même si le dossier n'existe pas encore (~/.config sur un compte neuf),
    /// au lieu d'une chaîne vide qui placerait config.json dans le dossier courant.
    /// </summary>
    public static string ConfigDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "BrowserRouter");

    /// <summary>
    /// Chemins possibles de l'exe d'un navigateur intégré (chrome, edge, brave, firefox), dans l'ordre de
    /// préférence : chemins déclarés au système, puis emplacements d'installation usuels. Énumération paresseuse.
    /// </summary>
    public static IEnumerable<string> BrowserCandidates(string builtInName)
    {
        if (OperatingSystem.IsWindows())
            return WindowsBrowserCandidates(builtInName);
        if (OperatingSystem.IsLinux())
            return LinuxBrowserCandidates(builtInName, LinuxEnvironment.Current);
        return [];
    }

    /// <summary>Emplacements d'installation usuels d'un navigateur intégré (le premier sert de chemin par défaut).</summary>
    public static string[] BrowserInstallCandidates(string builtInName)
    {
        if (OperatingSystem.IsWindows())
            return WindowsBrowserInstallCandidates(builtInName);
        if (OperatingSystem.IsLinux())
            return LinuxBrowserInstallCandidates(builtInName, LinuxEnvironment.Current);
        return [];
    }

    /// <summary>
    /// Fichier que l'on peut lancer : il existe ; sous Linux, c'est aussi un fichier exécutable (un lien cassé laissé
    /// par une désinstallation, ou un fichier sans droit x, ne doit pas masquer une autre installation).
    /// </summary>
    public static bool IsLaunchable(string path)
    {
        if (OperatingSystem.IsLinux())
            return IsLinuxExecutable(path);
        return File.Exists(path);
    }

    /// <summary>Dossier "User Data" d'un navigateur Chromium intégré ; null s'il est inconnu (ou sur cet OS).</summary>
    public static string? ChromiumUserDataDirectory(string builtInName)
    {
        if (OperatingSystem.IsWindows())
            return WindowsChromiumUserDataDirectory(builtInName);
        if (OperatingSystem.IsLinux())
            return LinuxChromiumUserDataDirectory(builtInName, LinuxEnvironment.Current, Directory.Exists);
        return null;
    }

    /// <summary>Dossier de Firefox qui contient profiles.ini ; null s'il est inconnu sur cet OS.</summary>
    public static string? FirefoxDirectory
    {
        get
        {
            if (OperatingSystem.IsWindows())
                return WindowsFirefoxDirectory;
            if (OperatingSystem.IsLinux())
                return LinuxFirefoxDirectory(LinuxEnvironment.Current, Directory.Exists);
            return null;
        }
    }
}
