using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace BrowserRouter;

internal enum Command
{
    Help,
    Register,
    Unregister,
    ListProfiles,
    Test,
    Config,
    SetApp,
    AddContextMenu,
    RemoveContextMenu,
    AddModernContextMenu,
    RemoveModernContextMenu,
}

internal sealed record CommandResult(int ExitCode, string Text);

/// <summary>Commandes en ligne (--register, --test…). Le mode normal "browserrouter.exe &lt;url&gt;" est dans Program.</summary>
internal static class Commands
{
    public const string Usage = """
        BrowserRouter : ouvre chaque lien dans le profil Chrome de l'application appelante.

        Usage :
          browserrouter "<url>"                      route l'URL (appelé par le système)
          browserrouter --register [--machine]       enregistre BrowserRouter comme navigateur
                                                  (HKCU ; --machine : HKLM, admin, requis pour
                                                  apparaître dans Paramètres sur Windows 11 24H2+ ;
                                                  Linux : ~/.local/share/applications/browserrouter.desktop,
                                                  --machine : /usr/local/share/applications, root ;
                                                  macOS : BrowserRouter.app, puis demande à macOS de le choisir
                                                  comme navigateur par défaut, sans --machine)
          browserrouter --unregister [--machine]     supprime cet enregistrement
          browserrouter --list-profiles [<navigateur>|<chemin>]
                                                  profils d'un navigateur (chrome, edge, brave, firefox ;
                                                  défaut : celui de "default"), ou d'un dossier "User Data",
                                                  d'un fichier "Local State" ou profiles.ini
          browserrouter --test "<url>"               parents + décision + commande, sans lancer le navigateur
          browserrouter --config                     ouvre config.json avec l'application associée aux .json
          browserrouter --set-app "<exe|lnk>" <navigateur> [--profile <p>] [--incognito]
                                                  crée ou modifie la règle de cette application
                                                  (Linux : exécutable ou lanceur .desktop ; macOS : .app)
          browserrouter --set-app "<exe|lnk>" --none  supprime cette règle
          browserrouter --add-context-menu           crée ou rafraîchit le menu « BrowserRouter » du clic droit
                                                  sur les .exe et .lnk (HKCU ; Linux : Dolphin et Nautilus ;
                                                  macOS : action rapide du Finder sur les .app)
          browserrouter --remove-context-menu        supprime ce menu
          browserrouter --add-modern-context-menu    crée ou rafraîchit la liste du menu moderne de Windows 11
                                                  (HKCU ; package installé par build\install.ps1
                                                  -AllUsers -ModernContextMenu)
          browserrouter --remove-modern-context-menu supprime cette liste
          browserrouter --help

        Depuis PowerShell, "| Out-Host" fait attendre la fin de la commande :
          browserrouter --test "https://example.com" | Out-Host
        """;

    /// <summary>Seuls les noms exacts sont des commandes ; tout le reste est traité comme une URL.</summary>
    public static Command? Identify(string[] args)
    {
        if (args.Length == 0)
            return null;
        return args[0].ToLowerInvariant() switch
        {
            "--help" or "-h" or "/?" => Command.Help,
            "--register" => Command.Register,
            "--unregister" => Command.Unregister,
            "--list-profiles" => Command.ListProfiles,
            "--test" => Command.Test,
            "--config" => Command.Config,
            "--set-app" => Command.SetApp,
            "--add-context-menu" => Command.AddContextMenu,
            "--remove-context-menu" => Command.RemoveContextMenu,
            "--add-modern-context-menu" => Command.AddModernContextMenu,
            "--remove-modern-context-menu" => Command.RemoveModernContextMenu,
            _ => null,
        };
    }

    public static CommandResult Run(Command command, string[] args)
    {
        try
        {
            if (IsWindowsOnly(command))
            {
                if (!OperatingSystem.IsWindows())
                    return NotSupported(args[0]);
                return RunWindowsOnly(command, args);
            }
            return command switch
            {
                Command.Register or Command.Unregister => RunRegistration(command, args),
                Command.AddContextMenu or Command.RemoveContextMenu => RunContextMenu(command, args),
                Command.ListProfiles => ListProfiles(args.Length > 1 ? args[1] : null),
                Command.Test when args.Length == 2 => Test(args[1]),
                Command.Config => OpenConfig(),
                Command.SetApp => SetApp(args, ConfigLoader.DefaultDirectory),
                Command.Help => new CommandResult(0, Usage),
                _ => new CommandResult(2, Usage),
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (OperatingSystem.IsMacOS())
                return new CommandResult(1, $"Accès refusé : {ex.Message}");
            if (!OperatingSystem.IsWindows())
            {
                return new CommandResult(1,
                    $"Accès refusé : {ex.Message}{Environment.NewLine}--machine écrit dans {DesktopEntry.MachineDirectory} " +
                    "(root) : sudo browserrouter --register --machine, ou build/install.sh --all-users.");
            }
            return new CommandResult(1,
                "Droits administrateur requis pour --machine (clés HKLM). Lancer la commande depuis un terminal " +
                "administrateur, ou utiliser build\\install.ps1 -AllUsers qui demande l'élévation.");
        }
        catch (Exception ex)
        {
            return new CommandResult(1, $"Erreur : {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Commandes qui n'existent que sous Windows (menu moderne de l'Explorateur).</summary>
    public static bool IsWindowsOnly(Command command) =>
        command is Command.AddModernContextMenu or Command.RemoveModernContextMenu;

    /// <summary>Réponse d'une commande propre à un OS sur un autre : un message, jamais une exception.</summary>
    public static CommandResult NotSupported(string commandName, string platforms = "Windows") =>
        new(1, $"{commandName} : commande disponible seulement sous {platforms} pour l'instant.");

    /// <summary>--register / --unregister : registre sous Windows, fichier .desktop sous Linux, LaunchServices sous macOS.</summary>
    private static CommandResult RunRegistration(Command command, string[] args)
    {
        bool machine = IsMachineScope(args);
        bool register = command == Command.Register;
        if (OperatingSystem.IsWindows())
            return register ? Register(machine) : Unregister(machine);
        if (OperatingSystem.IsLinux())
            return register ? RegisterLinux(machine) : UnregisterLinux(machine);
        if (OperatingSystem.IsMacOS())
            return RunRegistrationMac(register, machine);
        return NotSupported(args[0], "Windows, Linux et macOS");
    }

    /// <summary>--add-context-menu / --remove-context-menu : registre sous Windows, gestionnaires de fichiers sous Linux.</summary>
    private static CommandResult RunContextMenu(Command command, string[] args)
    {
        bool add = command == Command.AddContextMenu;
        if (OperatingSystem.IsWindows())
            return add ? AddContextMenu() : RemoveContextMenu();
        if (OperatingSystem.IsLinux())
            return add ? AddContextMenuLinux() : RemoveContextMenuLinux();
        if (OperatingSystem.IsMacOS())
            return add ? AddContextMenuMac() : RemoveContextMenuMac();
        return NotSupported(args[0], "Windows, Linux et macOS");
    }

    [SupportedOSPlatform("windows")]
    private static CommandResult RunWindowsOnly(Command command, string[] args) => command switch
    {
        Command.AddModernContextMenu => AddModernContextMenu(),
        Command.RemoveModernContextMenu => RemoveModernContextMenu(),
        _ => new CommandResult(2, Usage),
    };

    /// <summary>--machine après la commande : enregistrement HKLM au lieu de HKCU.</summary>
    public static bool IsMachineScope(string[] args) =>
        args.Skip(1).Any(a => string.Equals(a, "--machine", StringComparison.OrdinalIgnoreCase));

    [SupportedOSPlatform("windows")]
    private static CommandResult Register(bool machine)
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exe introuvable.");
        RegistryKey root = machine ? Registry.LocalMachine : Registry.CurrentUser;
        string hive = machine ? "HKLM" : "HKCU";
        Registration.Register(root, exePath);
        Registration.NotifyShell();

        var text = new StringBuilder()
            .AppendLine($"BrowserRouter enregistré ({hive}).")
            .AppendLine($"  Commande : {Registration.OpenCommand(exePath)}")
            .AppendLine($"  ProgID   : {hive}\\{Registration.ProgIdKey}")
            .AppendLine($"  Client   : {hive}\\{Registration.ClientKey}")
            .AppendLine($"  Navigateur par défaut actuel : {DescribeDefaults()}")
            .AppendLine();
        if (machine && Registration.IsRegistered(Registry.CurrentUser))
        {
            text.AppendLine("Attention : un enregistrement HKCU existe aussi (doublon possible dans Paramètres).")
                .AppendLine("Le retirer : browserrouter --unregister")
                .AppendLine();
        }
        if (!machine)
        {
            text.AppendLine("Windows 11 24H2+ n'affiche dans Paramètres que les navigateurs enregistrés pour la machine :")
                .AppendLine("si BrowserRouter n'y apparaît pas, utiliser --register --machine (admin) ou build\\install.ps1 -AllUsers.")
                .AppendLine();
        }
        if (Registration.IsDefaultBrowser(Registry.CurrentUser))
        {
            text.AppendLine("BrowserRouter est déjà le navigateur par défaut pour http/https : rien d'autre à faire.");
        }
        else
        {
            text.AppendLine("Étape manuelle (Windows protège ce choix) : dans Paramètres > Applications par défaut > BrowserRouter,")
                .AppendLine("choisir BrowserRouter pour HTTP et HTTPS. La page vient d'être ouverte.");
            Registration.OpenDefaultAppsSettings(machine);
        }
        text.Append("Le chemin de l'exe est enregistré tel quel : après un déplacement, relancer --register.");
        return new CommandResult(0, text.ToString());
    }

    [SupportedOSPlatform("windows")]
    private static string DescribeDefaults() => string.Join(", ",
        Registration.Protocols.Select(p => $"{p}={Registration.CurrentDefaultProgId(Registry.CurrentUser, p) ?? "(non défini)"}"));

    [SupportedOSPlatform("windows")]
    private static CommandResult Unregister(bool machine)
    {
        bool hadMenu = ContextMenu.IsInstalled(Registry.CurrentUser) || ModernContextMenu.IsInstalled(Registry.CurrentUser);
        Registration.Unregister(machine ? Registry.LocalMachine : Registry.CurrentUser);
        ContextMenu.Remove(Registry.CurrentUser); // le menu est toujours dans HKCU, même après --register --machine
        ModernContextMenu.Remove(Registry.CurrentUser);
        Registration.NotifyShell();

        var text = new StringBuilder().Append($"Enregistrement BrowserRouter supprimé ({(machine ? "HKLM" : "HKCU")}).");
        if (hadMenu)
            text.Append(" Menu contextuel supprimé.");
        if (Registration.IsDefaultBrowser(Registry.CurrentUser))
        {
            text.AppendLine()
                .AppendLine()
                .AppendLine("BrowserRouter est encore le navigateur par défaut pour http/https :")
                .Append("choisir un autre navigateur dans Paramètres > Applications par défaut (page ouverte).");
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true })?.Dispose();
        }
        return new CommandResult(0, text.ToString());
    }

    /// <summary>
    /// Linux : écrit browserrouter.desktop (utilisateur, ou /usr/local/share/applications avec --machine).
    /// Ne change jamais le navigateur par défaut : indique seulement comment le faire.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static CommandResult RegisterLinux(bool machine)
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exécutable introuvable.");
        var environment = PlatformPaths.LinuxEnvironment.Current;
        string userDirectory = DesktopEntry.UserDirectory(environment);
        string directory = machine ? DesktopEntry.MachineDirectory : userDirectory;
        string path = DesktopEntry.Install(directory, exePath);
        DesktopEntry.UpdateDatabase(directory, environment);

        var text = new StringBuilder()
            .AppendLine($"BrowserRouter enregistré ({(machine ? "machine" : "utilisateur")}).")
            .AppendLine($"  Fichier  : {path}")
            .AppendLine($"  Commande : {DesktopEntry.ExecLine(exePath)}")
            .AppendLine($"  Types    : {string.Join(", ", DesktopEntry.MimeTypes)}")
            .AppendLine();
        if (machine)
        {
            text.AppendLine("Chaque utilisateur choisit ensuite son navigateur par défaut :")
                .AppendLine($"  {DesktopEntry.SetDefaultCommand(DesktopEntry.FileName)}");
            if (File.Exists(Path.Combine(userDirectory, DesktopEntry.FileName)))
            {
                text.AppendLine()
                    .AppendLine($"Attention : {Path.Combine(userDirectory, DesktopEntry.FileName)} existe aussi et masque cette entrée")
                    .AppendLine("pour cet utilisateur. Le retirer : browserrouter --unregister (sans sudo).");
            }
        }
        else if (DesktopEntry.CurrentDefault(environment) is var current && current == DesktopEntry.FileName)
        {
            text.AppendLine("BrowserRouter est déjà le navigateur par défaut pour http/https : rien d'autre à faire.");
        }
        else
        {
            text.AppendLine($"Navigateur par défaut actuel : {current ?? "(inconnu)"}")
                .AppendLine("Pour choisir BrowserRouter (--register ne le fait pas ; build/install.sh le propose) :")
                .AppendLine($"  {DesktopEntry.SetDefaultCommand(DesktopEntry.FileName)}")
                .AppendLine("ou les paramètres du bureau (applications par défaut, navigateur web).");
        }
        if (!Browsers.Installed(TryLoadConfig()).Any())
            text.AppendLine().AppendLine($"Attention : {NoBrowserMessage}").AppendLine();
        text.Append("Le chemin de l'exécutable est écrit tel quel : après un déplacement, relancer --register.");
        return new CommandResult(0, text.ToString());
    }

    /// <summary>Linux : supprime seulement browserrouter.desktop, dans le même dossier que --register.</summary>
    [SupportedOSPlatform("linux")]
    private static CommandResult UnregisterLinux(bool machine)
    {
        var environment = PlatformPaths.LinuxEnvironment.Current;
        string directory = machine ? DesktopEntry.MachineDirectory : DesktopEntry.UserDirectory(environment);
        string path = Path.Combine(directory, DesktopEntry.FileName);
        bool removed = DesktopEntry.Remove(directory);
        if (removed)
            DesktopEntry.UpdateDatabase(directory, environment);
        int menuFiles = FileManagerMenu.Remove(environment); // menu de l'utilisateur, même avec --machine (comme HKCU)

        var text = new StringBuilder().Append(removed
            ? $"Enregistrement BrowserRouter supprimé ({path})."
            : $"Aucun enregistrement BrowserRouter à supprimer ({path} absent).");
        if (menuFiles > 0)
            text.Append(" Menu contextuel supprimé.");
        if (!machine && DesktopEntry.FileName.Equals(DesktopEntry.CurrentDefault(environment), StringComparison.Ordinal))
        {
            text.AppendLine()
                .AppendLine()
                .AppendLine("BrowserRouter est encore le navigateur par défaut pour http/https : en choisir un autre, par exemple")
                .AppendLine($"  {DesktopEntry.SetDefaultCommand("firefox.desktop")}")
                .Append("ou dans les paramètres du bureau.");
        }
        return new CommandResult(0, text.ToString());
    }

    /// <summary>
    /// macOS : l'enregistrement est celui du bundle qui contient cet exécutable, dans la base LaunchServices de
    /// l'utilisateur (pas d'équivalent de --machine : /Applications suffit à le proposer à tous).
    /// </summary>
    [SupportedOSPlatform("macos")]
    private static CommandResult RunRegistrationMac(bool register, bool machine)
    {
        if (machine)
        {
            return new CommandResult(1,
                "--machine n'existe pas sous macOS : chaque utilisateur choisit son navigateur." + Environment.NewLine +
                "Installer dans /Applications : build/install.sh --all-users, puis browserrouter --register dans chaque compte.");
        }
        if (AppBundle.CurrentPath is not string bundle)
        {
            return new CommandResult(1,
                $"{Environment.ProcessPath} n'est pas dans BrowserRouter.app : macOS n'envoie les liens qu'à une application." +
                $"{Environment.NewLine}Installer d'abord : build/install.sh");
        }
        return register ? RegisterMac(bundle) : UnregisterMac(bundle);
    }

    [SupportedOSPlatform("macos")]
    private static CommandResult RegisterMac(string bundle)
    {
        int status = AppBundle.Register(bundle);
        if (status != 0)
            return new CommandResult(1, $"LaunchServices refuse {bundle} (code {status}).");

        var text = new StringBuilder()
            .AppendLine("BrowserRouter enregistré (utilisateur).")
            .AppendLine($"  Application : {bundle}")
            .AppendLine($"  Identifiant : {AppBundle.Identifier}")
            .AppendLine();
        if (AppBundle.IsDefaultBrowser())
            return new CommandResult(0, text.Append("BrowserRouter est déjà le navigateur par défaut : rien d'autre à faire.").ToString());

        text.AppendLine($"Navigateur par défaut actuel : {AppBundle.DefaultBrowserPath() ?? "(inconnu)"}");
        // Mac avec Safari seul : une fois choisi, BrowserRouter ne pourrait ouvrir aucun lien.
        if (!Browsers.Installed(TryLoadConfig()).Any())
            return new CommandResult(1, text.Append($"Changement non demandé à macOS. {NoBrowserMessage}").ToString());
        status = AppBundle.RequestDefaultBrowser();
        if (status != 0)
        {
            return new CommandResult(1, text
                .Append($"macOS refuse la demande de changement (code {status}). Réessayer : browserrouter --register").ToString());
        }
        return new CommandResult(0, text
            .AppendLine("macOS affiche sa confirmation : choisir BrowserRouter pour lui confier les liens http et https.")
            .Append("Après un déplacement de l'application, relancer --register.").ToString());
    }

    [SupportedOSPlatform("macos")]
    private static CommandResult UnregisterMac(string bundle)
    {
        bool wasDefault = AppBundle.IsDefaultBrowser();
        bool hadMenu = RemoveFinderAction();
        string menu = hadMenu ? " Menu contextuel supprimé." : "";
        if (!AppBundle.Unregister(bundle))
            return new CommandResult(1, $"LaunchServices n'a pas retiré {bundle}.{menu}");

        var text = new StringBuilder().Append($"Enregistrement BrowserRouter supprimé ({bundle}).{menu}");
        if (wasDefault)
        {
            text.AppendLine()
                .AppendLine()
                .AppendLine("BrowserRouter était le navigateur par défaut : en choisir un autre dans")
                .Append("Réglages Système > Bureau et Dock > Navigateur web par défaut (page ouverte).");
            RunOpen("x-apple.systempreferences:com.apple.Desktop-Settings.extension");
        }
        return new CommandResult(0, text.ToString());
    }

    /// <summary>
    /// Commande "open" de macOS, pour config.json ou une page des Réglages seulement : jamais une URL http(s), qui
    /// reviendrait au routeur. Lancée sans attendre sa fin.
    /// </summary>
    [SupportedOSPlatform("macos")]
    private static void RunOpen(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        Process.Start(startInfo)?.Dispose();
    }

    /// <param name="argument">
    /// Rien (navigateur par défaut), un nom de navigateur (chrome, edge, brave, firefox ou déclaré),
    /// un dossier "User Data", un fichier "Local State" ou un fichier profiles.ini (Firefox).
    /// </param>
    private static CommandResult ListProfiles(string? argument)
    {
        RouterConfig config = TryLoadConfig();
        string browserName = string.IsNullOrWhiteSpace(argument)
            ? RuleEngine.DefaultTarget(config).Browser ?? Browsers.DefaultName
            : argument.Trim();
        BrowserTarget? browser = Browsers.Resolve(config, browserName);

        string path;
        if (browser is null)
        {
            path = argument!; // un chemin
            browserName = Path.GetFileName(path).Equals(FirefoxProfiles.FileName, StringComparison.OrdinalIgnoreCase) ? "firefox" : Browsers.DefaultName;
            if (Directory.Exists(path))
                path = Path.Combine(path, browserName == "firefox" ? FirefoxProfiles.FileName : ChromeProfiles.LocalStateFileName);
        }
        else if (browser.Type == BrowserType.Firefox)
        {
            string? ini = FirefoxProfiles.DefaultProfilesIniPath;
            if (ini is null)
                return new CommandResult(1, "Dossier des profils de Firefox inconnu sur cet OS : browserrouter --list-profiles \"<profiles.ini>\"");
            path = ini;
        }
        else
        {
            string? userData = Browsers.ChromiumUserDataDirectory(browser.Name);
            if (userData is null)
                return new CommandResult(1, $"Dossier des profils de « {browser.Name} » inconnu : browserrouter --list-profiles \"<dossier User Data>\"");
            path = Path.Combine(userData, ChromeProfiles.LocalStateFileName);
        }

        if (!File.Exists(path))
            return new CommandResult(1, $"Fichier introuvable : {path}");
        string content = ReadShared(path);
        bool firefox = browser?.Type == BrowserType.Firefox || browserName == "firefox";
        return new CommandResult(0, firefox
            ? FirefoxProfiles.Render(FirefoxProfiles.Parse(content), path)
            : ChromeProfiles.Render(ChromeProfiles.Parse(content), path, browser?.Name));
    }

    /// <summary>Le navigateur garde ses fichiers ouverts : lecture en partage.</summary>
    internal static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Config existante si lisible, sinon valeurs par défaut (sans créer de fichier).</summary>
    private static RouterConfig TryLoadConfig()
    {
        try
        {
            string path = Path.Combine(ConfigLoader.DefaultDirectory, ConfigLoader.FileName);
            return File.Exists(path) ? ConfigLoader.Parse(File.ReadAllText(path)) : new RouterConfig();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return new RouterConfig();
        }
    }

    /// <summary>
    /// Ouvre config.json avec l'application associée aux .json (Windows : shell ; Linux : xdg-open ;
    /// macOS : éditeur de texte par défaut ; ailleurs, seul le chemin est affiché).
    /// </summary>
    private static CommandResult OpenConfig()
    {
        string path = EnsureConfigFile(ConfigLoader.DefaultDirectory);
        string state = DescribeConfigState(path);
        if (OperatingSystem.IsWindows())
            OpenWithShell(path);
        else if (OperatingSystem.IsLinux() && !OpenWithXdgOpen(path))
            state += $"{Environment.NewLine}xdg-open introuvable : ouvrir ce fichier avec un éditeur de texte.";
        else if (OperatingSystem.IsMacOS())
            RunOpen("-t", Path.GetFullPath(path));
        return new CommandResult(0, $"Config : {path}{Environment.NewLine}{state}");
    }

    /// <summary>
    /// xdg-open sur le FICHIER config.json, jamais sur une URL (le routeur est le navigateur par défaut : une URL
    /// reviendrait ici). Application associée aux .json, jamais d'éditeur imposé. Lancé sans attendre sa fin.
    /// </summary>
    /// <returns>false si xdg-open est introuvable.</returns>
    [SupportedOSPlatform("linux")]
    private static bool OpenWithXdgOpen(string path)
    {
        var startInfo = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
        startInfo.ArgumentList.Add(Path.GetFullPath(path)); // absolu : commence par "/", jamais pris pour une option
        try
        {
            Process.Start(startInfo)?.Dispose();
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Verbe par défaut de Windows pour les .json. Sans association : boîte "Ouvrir avec" de Windows.
    /// Jamais d'éditeur imposé.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void OpenWithShell(string path)
    {
        try
        {
            // ErrorDialog = true : pas de SEE_MASK_FLAG_NO_UI, Windows peut proposer "Ouvrir avec".
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, ErrorDialog = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "openas" })?.Dispose();
        }
    }

    /// <summary>Chemin de config.json ; crée le modèle s'il manque, sans jamais réécrire un fichier existant.</summary>
    public static string EnsureConfigFile(string directory)
    {
        string path = Path.Combine(directory, ConfigLoader.FileName);
        if (!File.Exists(path))
            ConfigLoader.LoadOrCreate(directory);
        return path;
    }

    /// <summary>État du fichier au moment de l'ouverture (l'éditeur, lui, s'ouvre en parallèle).</summary>
    public static string DescribeConfigState(string path)
    {
        try
        {
            RouterConfig config = ConfigLoader.Parse(File.ReadAllText(path));
            return $"État actuel : JSON valide, {config.Rules.Count} règle(s). Vérifier après modification : browserrouter --test \"<url>\"";
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        {
            return $"État actuel : config illisible ({ex.Message}). Tant qu'elle l'est, les liens s'ouvrent dans Chrome sans profil.";
        }
    }

    /// <summary>--add-context-menu : menu « BrowserRouter » du clic droit sur les .exe et .lnk (HKCU).</summary>
    [SupportedOSPlatform("windows")]
    private static CommandResult AddContextMenu()
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exe introuvable.");
        List<ContextMenuBrowser> browsers = ContextMenu.DiscoverBrowsers(TryLoadConfig());
        ContextMenu.Install(Registry.CurrentUser, exePath, ContextMenu.BuildItems(exePath, browsers));
        Registration.NotifyShell();

        var text = new StringBuilder()
            .AppendLine("Menu contextuel BrowserRouter ajouté (HKCU).")
            .AppendLine("Clic droit sur un .exe ou un raccourci .lnk (Windows 11 : « Afficher d'autres options »), puis BrowserRouter.")
            .AppendLine();
        if (browsers.Count == 0)
            text.AppendLine("Aucun navigateur trouvé : seule l'entrée « Aucune règle » est proposée.");
        foreach (ContextMenuBrowser browser in browsers)
            text.AppendLine($"  {ContextMenu.DisplayName(browser.Browser.Name)} : {browser.Profiles.Count} profil(s)");
        return new CommandResult(0, text.AppendLine()
            .Append("Après l'ajout d'un profil ou d'un navigateur, ou un déplacement de l'exe, relancer --add-context-menu.")
            .ToString());
    }

    [SupportedOSPlatform("windows")]
    private static CommandResult RemoveContextMenu()
    {
        ContextMenu.Remove(Registry.CurrentUser);
        Registration.NotifyShell();
        return new CommandResult(0, "Menu contextuel BrowserRouter supprimé (HKCU).");
    }

    /// <summary>
    /// Linux : menu « BrowserRouter » de Dolphin (service menu) et de Nautilus (scripts), pour les gestionnaires
    /// installés. Seuls des fichiers de BrowserRouter, sous $XDG_DATA_HOME.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static CommandResult AddContextMenuLinux()
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exécutable introuvable.");
        var environment = PlatformPaths.LinuxEnvironment.Current;
        List<FileManagerMenu.FileManager> managers = FileManagerMenu.Detect(environment);
        if (managers.Count == 0)
        {
            return new CommandResult(1,
                "Aucun gestionnaire de fichiers pris en charge (Dolphin, Nautilus) trouvé dans PATH : aucun menu écrit." +
                Environment.NewLine + "--set-app reste utilisable en ligne de commande.");
        }
        List<ContextMenuBrowser> browsers = ContextMenu.DiscoverBrowsers(TryLoadConfig());
        List<string> written = FileManagerMenu.Install(environment, exePath, FileManagerMenu.BuildGroups(browsers), managers);

        var text = new StringBuilder().AppendLine("Menu contextuel BrowserRouter ajouté :");
        if (managers.Contains(FileManagerMenu.FileManager.Dolphin))
        {
            text.AppendLine($"  Dolphin  : {FileManagerMenu.DolphinDirectory(environment)}/{FileManagerMenu.DolphinFileName}")
                .AppendLine("             clic droit sur un exécutable ou un lanceur .desktop, puis BrowserRouter");
        }
        if (managers.Contains(FileManagerMenu.FileManager.Nautilus))
        {
            text.AppendLine($"  Nautilus : {FileManagerMenu.NautilusDirectory(environment)}/")
                .AppendLine("             clic droit sur un fichier, puis Scripts > BrowserRouter");
        }
        text.AppendLine($"  {written.Count} fichier(s) écrit(s).").AppendLine();
        if (browsers.Count == 0)
            text.AppendLine("Aucun navigateur trouvé : seule l'entrée « Aucune règle » est proposée.");
        foreach (ContextMenuBrowser browser in browsers)
            text.AppendLine($"  {ContextMenu.DisplayName(browser.Browser.Name)} : {browser.Profiles.Count} profil(s)");
        return new CommandResult(0, text.AppendLine()
            .Append("Après l'ajout d'un profil ou d'un navigateur, ou un déplacement de l'exécutable, relancer --add-context-menu.")
            .ToString());
    }

    [SupportedOSPlatform("linux")]
    private static CommandResult RemoveContextMenuLinux()
    {
        int removed = FileManagerMenu.Remove(PlatformPaths.LinuxEnvironment.Current);
        return new CommandResult(0, removed > 0
            ? $"Menu contextuel BrowserRouter supprimé ({removed} fichier(s), Dolphin et Nautilus)."
            : "Aucun menu contextuel BrowserRouter à supprimer.");
    }

    /// <summary>macOS : action rapide « BrowserRouter » du Finder sur les .app (service Automator de l'utilisateur).</summary>
    [SupportedOSPlatform("macos")]
    private static CommandResult AddContextMenuMac()
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exécutable introuvable.");
        string directory = FinderAction.UserServicesDirectory;
        List<ContextMenuBrowser> browsers = ContextMenu.DiscoverBrowsers(TryLoadConfig());
        if (FinderAction.Install(directory, exePath, FinderAction.BuildEntries(browsers)) is not string path)
        {
            return new CommandResult(1,
                $"{directory}/{FinderAction.BundleName} n'a pas été créé par BrowserRouter : laissé tel quel, aucun menu écrit.");
        }
        FinderAction.NotifyServices();

        var text = new StringBuilder()
            .AppendLine("Action rapide BrowserRouter ajoutée au Finder :")
            .AppendLine($"  {path}")
            .AppendLine("Sélectionner une application, puis clic droit > Actions rapides, ou menu Finder > Services : BrowserRouter.")
            .AppendLine("Si elle n'apparaît pas : menu Finder > Services > Réglages Services, et la cocher.")
            .AppendLine();
        if (browsers.Count == 0)
            text.AppendLine("Aucun navigateur trouvé : seule l'entrée « Aucune règle » est proposée.");
        foreach (ContextMenuBrowser browser in browsers)
            text.AppendLine($"  {ContextMenu.DisplayName(browser.Browser.Name)} : {browser.Profiles.Count} profil(s)");
        return new CommandResult(0, text.AppendLine()
            .Append("Après l'ajout d'un profil ou d'un navigateur, ou un déplacement de l'application, relancer --add-context-menu.")
            .ToString());
    }

    [SupportedOSPlatform("macos")]
    private static CommandResult RemoveContextMenuMac() => new(0, RemoveFinderAction()
        ? "Action rapide BrowserRouter supprimée du Finder."
        : "Aucune action rapide BrowserRouter à supprimer.");

    [SupportedOSPlatform("macos")]
    private static bool RemoveFinderAction()
    {
        bool removed = FinderAction.Remove(FinderAction.UserServicesDirectory);
        if (removed)
            FinderAction.NotifyServices();
        return removed;
    }

    /// <summary>
    /// --add-modern-context-menu : liste du menu moderne de Windows 11 dans HKCU, lue par BrowserRouter.Shell.dll
    /// à chaque ouverture du menu. Le package d'identité qui déclare la DLL est installé par build\install.ps1.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static CommandResult AddModernContextMenu()
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exe introuvable.");
        List<ContextMenuBrowser> browsers = ContextMenu.DiscoverBrowsers(TryLoadConfig());
        List<ModernMenuEntry> entries = ModernContextMenu.BuildEntries(browsers);
        ModernContextMenu.Install(Registry.CurrentUser, exePath, entries);

        var text = new StringBuilder()
            .AppendLine($"Menu contextuel moderne BrowserRouter : {entries.Count} entrée(s) (HKCU\\{ModernContextMenu.Key}).")
            .AppendLine("Clic droit sur un .exe ou un raccourci .lnk, puis BrowserRouter : la cible actuelle est cochée.")
            .AppendLine();
        foreach (ContextMenuBrowser browser in browsers)
            text.AppendLine($"  {ContextMenu.DisplayName(browser.Browser.Name)} : {browser.Profiles.Count} profil(s)");
        string dll = Path.Combine(Path.GetDirectoryName(exePath)!, ModernContextMenu.ShellDllName);
        if (!File.Exists(dll))
        {
            text.AppendLine()
                .AppendLine($"Attention : {ModernContextMenu.ShellDllName} absent à côté de l'exe. Le menu n'apparaît qu'après")
                .AppendLine("build\\install.ps1 -AllUsers -ModernContextMenu (DLL + package d'identité, une invite UAC).");
        }
        return new CommandResult(0, text.AppendLine()
            .Append("Après l'ajout d'un profil ou d'un navigateur, relancer --add-modern-context-menu.")
            .ToString());
    }

    [SupportedOSPlatform("windows")]
    private static CommandResult RemoveModernContextMenu()
    {
        ModernContextMenu.Remove(Registry.CurrentUser);
        return new CommandResult(0,
            "Liste du menu contextuel moderne supprimée (HKCU) : le menu n'apparaît plus." + Environment.NewLine +
            "Le package d'identité reste installé : build\\install.ps1 -AllUsers -Uninstall le retire.");
    }

    /// <summary>Arguments de --set-app : chemin, puis navigateur [--profile p] [--incognito], ou --none.</summary>
    internal sealed record SetAppRequest(string Path, RouteTarget? Target);

    /// <returns>null si les arguments sont invalides (afficher l'usage).</returns>
    public static SetAppRequest? ParseSetApp(string[] args)
    {
        if (args.Length < 3 || string.IsNullOrWhiteSpace(args[1]))
            return null;
        if (args.Length == 3 && string.Equals(args[2], "--none", StringComparison.OrdinalIgnoreCase))
            return new SetAppRequest(args[1], null);
        if (string.IsNullOrWhiteSpace(args[2]) || args[2].StartsWith('-'))
            return null;

        var target = new RouteTarget { Browser = args[2].Trim() };
        bool hasProfile = false;
        for (int i = 3; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--profile", StringComparison.OrdinalIgnoreCase) && !hasProfile && i + 1 < args.Length)
            {
                hasProfile = true;
                target.Profile = string.IsNullOrWhiteSpace(args[++i]) ? null : args[i];
            }
            else if (string.Equals(args[i], "--incognito", StringComparison.OrdinalIgnoreCase) && !target.Incognito)
            {
                target.Incognito = true;
            }
            else
            {
                return null;
            }
        }
        return new SetAppRequest(args[1], target);
    }

    /// <summary>
    /// --set-app : crée, modifie ou supprime la règle "process" de l'application dans config.json, sans
    /// toucher aux commentaires ni aux autres règles. Rien n'est affiché en cas de succès (lancé depuis un menu).
    /// </summary>
    public static CommandResult SetApp(string[] args, string configDirectory)
    {
        SetAppRequest? request = ParseSetApp(args);
        if (request is null)
            return new CommandResult(2, Usage);

        string exePath;
        try
        {
            exePath = ResolveApplication(request.Path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return new CommandResult(1, ex.Message);
        }

        string configPath = EnsureConfigFile(configDirectory);
        byte[] raw = File.ReadAllBytes(configPath);
        bool bom = raw.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string json = Encoding.UTF8.GetString(raw.AsSpan(bom ? 3 : 0));

        string updated;
        try
        {
            RouterConfig config = ConfigLoader.Parse(json);
            string? browser = request.Target?.Browser;
            if (browser is not null && !Browsers.IsBuiltIn(browser) && !config.Browsers.ContainsKey(browser))
            {
                return new CommandResult(1,
                    $"Navigateur inconnu « {browser} » : {string.Join(", ", Browsers.BuiltInNames)} ou un navigateur déclaré dans « browsers ».");
            }
            updated = AppRuleEditor.Apply(json, exePath, request.Target);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        {
            return new CommandResult(1,
                $"config.json illisible, rien n'a été modifié : {ex.Message}{Environment.NewLine}Corriger : browserrouter --config");
        }

        if (updated != json)
            WriteAtomically(configPath, updated, new UTF8Encoding(bom));
        return new CommandResult(0, "");
    }

    /// <summary>
    /// Chemin complet de l'exe : le fichier lui-même, ou la cible d'un raccourci .lnk.
    /// Linux : un fichier exécutable, quel que soit son nom, ou un lanceur .desktop (programme de sa clé Exec).
    /// macOS : une application .app (son exécutable, lu dans Info.plist), ou un fichier exécutable.
    /// </summary>
    /// <exception cref="IOException">Fichier absent, raccourci illisible ou cible qui n'est pas un .exe.</exception>
    public static string ResolveApplication(string path)
    {
        path = Path.GetFullPath(path.Trim().Trim('"'));
        if (OperatingSystem.IsMacOS())
            return ResolveMacApplication(path);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Fichier introuvable : {path}");
        if (OperatingSystem.IsLinux())
        {
            if (Path.GetExtension(path).Equals(".desktop", StringComparison.OrdinalIgnoreCase))
                return ResolveLinuxDesktopEntry(path);
            if (!PlatformPaths.IsLinuxExecutable(path))
                throw new IOException($"Attendu : un fichier exécutable ({path}).");
            return ResolveLinuxBinary(path);
        }

        string extension = Path.GetExtension(path);
        if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return path;
        if (!extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Attendu : un fichier .exe ou un raccourci .lnk vers un .exe ({path}).");
        if (!OperatingSystem.IsWindows())
            throw new IOException($"Raccourcis .lnk : Windows seulement pour l'instant ({path}).");

        string? target = ShellLink.ReadTarget(File.ReadAllBytes(path));
        if (string.IsNullOrWhiteSpace(target))
            throw new IOException($"Ce raccourci ne pointe pas vers un fichier (application du Store, URL…) : {path}");
        if (!Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException($"La cible de ce raccourci n'est pas un .exe : {target}");
        return target;
    }

    [SupportedOSPlatform("macos")]
    private static string ResolveMacApplication(string path)
    {
        if (Directory.Exists(path))
        {
            string bundle = Path.TrimEndingDirectorySeparator(path);
            if (!Path.GetExtension(bundle).Equals(".app", StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Attendu : une application .app ou un fichier exécutable ({path}).");
            return AppBundle.ReadExecutable(bundle)
                ?? throw new IOException($"Exécutable de l'application introuvable dans son Info.plist : {bundle}");
        }
        if (!File.Exists(path))
            throw new FileNotFoundException($"Fichier introuvable : {path}");
        if (!PlatformPaths.IsMacExecutable(path))
            throw new IOException($"Attendu : une application .app ou un fichier exécutable ({path}).");
        return path;
    }

    /// <summary>
    /// Lanceur .desktop : premier mot de Exec. Un nom seul est cherché dans PATH (introuvable : gardé tel quel, la
    /// règle ne retient que le nom) ; un exécutable trouvé passe par <see cref="ResolveLinuxBinary"/>, comme un clic
    /// sur l'exécutable lui-même.
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal static string ResolveLinuxDesktopEntry(string path)
    {
        string program = DesktopEntry.ExecProgram(File.ReadAllText(path));
        string? found = program.Contains('/')
            ? Path.GetFullPath(program)
            : PlatformPaths.FindLinuxCommand(program, PlatformPaths.LinuxEnvironment.Current);
        return found is not null && PlatformPaths.IsLinuxExecutable(found) ? ResolveLinuxBinary(found) : program;
    }

    /// <summary>
    /// Lien symbolique vers un binaire ELF (/usr/bin/zeditor → /usr/lib/zed/zed) : la cible, dont le nom est celui
    /// que montre /proc/&lt;pid&gt;/exe. Vers un script (/usr/bin/firefox → firefox.sh), le lien est gardé : le
    /// script lance un binaire qui porte en général le nom du lien.
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal static string ResolveLinuxBinary(string path)
    {
        try
        {
            if (File.ResolveLinkTarget(path, returnFinalTarget: true) is not FileSystemInfo target)
                return path;
            Span<byte> magic = stackalloc byte[4];
            using (FileStream stream = File.OpenRead(target.FullName))
            {
                if (stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) < 4)
                    return path;
            }
            return magic[0] == 0x7F && magic[1..].SequenceEqual("ELF"u8) ? target.FullName : path; // en-tête ELF
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    /// <summary>
    /// Écrit dans un fichier temporaire du même dossier puis remplace la cible (File.Replace) :
    /// config.json n'est jamais à moitié écrit, et le temporaire ne reste pas sur le disque.
    /// </summary>
    public static void WriteAtomically(string path, string text, Encoding encoding)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, text, encoding);
            File.Replace(temp, path, destinationBackupFileName: null);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static CommandResult Test(string url)
    {
        string configPath = Path.Combine(ConfigLoader.DefaultDirectory, ConfigLoader.FileName);
        RouterConfig config = ConfigLoader.LoadOrCreate(ConfigLoader.DefaultDirectory);
        List<ProcessInfo> chain = ParentProcessResolver.GetChain(Environment.ProcessId);
        RouteDecision decision = RuleEngine.Decide(config, chain, url);
        return new CommandResult(0, RenderTest(configPath, config, chain, url, decision, Browsers.Plan(config, decision)));
    }

    /// <param name="fileExists">Navigateur lançable (par défaut PlatformPaths.IsLaunchable ; remplacé par les tests).</param>
    public static string RenderTest(string configPath, RouterConfig config, IReadOnlyList<ProcessInfo> chain,
        string url, RouteDecision decision, LaunchPlan plan, Func<string, bool>? fileExists = null)
    {
        fileExists ??= PlatformPaths.IsLaunchable;
        var text = new StringBuilder()
            .AppendLine("BrowserRouter --test (dry-run : le navigateur n'est pas lancé)")
            .AppendLine($"Config   : {configPath}")
            .AppendLine($"URL      : {url}")
            .AppendLine("Parents (du plus proche au plus lointain) :");

        if (chain.Count == 0)
            text.AppendLine("  (aucun)");
        for (int i = 0; i < chain.Count; i++)
        {
            ProcessInfo process = chain[i];
            string mark = decision.Caller?.Pid == process.Pid ? "  <- appelant"
                : RuleEngine.IsIgnored(process, config.IgnoredParents) ? "  (ignoré)"
                : "";
            string bundleId = process.BundleId is string id ? $"  [{id}]" : "";
            text.AppendLine($"  {i + 1}. {process}  {process.Path ?? "(chemin inaccessible)"}{bundleId}{mark}");
        }

        ProcessStartInfo startInfo = Browsers.BuildStartInfo(plan, url);
        string privateFlag = plan.Browser.Type switch
        {
            BrowserType.Edge => "--inprivate",
            BrowserType.Firefox => "-private-window",
            _ => "--incognito",
        };
        text.AppendLine($"Appelant : {decision.Caller?.ToString() ?? "(aucun)"}")
            .AppendLine($"Règle    : {decision.Reason}");
        if (plan.Warning is not null)
            text.AppendLine($"Attention : {plan.Warning}");
        text.AppendLine($"Navigateur : {plan.Browser.Name} ({plan.Browser.Type.ToString().ToLowerInvariant()})")
            .AppendLine($"Profil   : {plan.Profile ?? "(aucun)"}")
            .AppendLine($"Privée   : {(plan.Incognito ? $"oui ({privateFlag})" : "non")}")
            .Append($"Commande : {FormatCommandLine(startInfo)}");
        if (!fileExists(plan.Browser.Path))
        {
            LaunchPlan? fallback = Browsers.FallbackPlans(config, plan, fileExists).Skip(1).FirstOrDefault(p => fileExists(p.Browser.Path));
            text.AppendLine($"  ({RuleEngine.ImageName(plan.Browser.Path)} introuvable)")
                .Append(fallback is null
                    ? $"Repli    : aucun. {NoBrowserMessage}"
                    : $"Repli    : {fallback.Browser.Name}, sans profil ({fallback.Browser.Path})");
        }
        return text.ToString();
    }

    /// <summary>Aucun navigateur lançable : BrowserRouter, choisi par défaut, n'ouvrirait aucun lien.</summary>
    internal static string NoBrowserMessage =>
        $"Aucun navigateur pris en charge trouvé ({string.Join(", ", Browsers.BuiltInNames)}) : les liens ne s'ouvriraient pas. " +
        "En installer un, ou déclarer son chemin dans « browsers » (browserrouter --config).";

    private static string FormatCommandLine(ProcessStartInfo startInfo)
    {
        static string Quote(string arg) =>
            arg.Length == 0 || arg.Any(c => char.IsWhiteSpace(c) || c == '"') ? $"\"{arg.Replace("\"", "\\\"")}\"" : arg;
        return string.Join(' ', startInfo.ArgumentList.Select(Quote).Prepend(Quote(startInfo.FileName)));
    }
}
