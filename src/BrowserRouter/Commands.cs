using System.Diagnostics;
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
}

internal sealed record CommandResult(int ExitCode, string Text);

/// <summary>Commandes en ligne (--register, --test…). Le mode normal "browserrouter.exe &lt;url&gt;" est dans Program.</summary>
internal static class Commands
{
    public const string Usage = """
        BrowserRouter : ouvre chaque lien dans le profil Chrome de l'application appelante.

        Usage :
          browserrouter "<url>"                      route l'URL (appelé par Windows)
          browserrouter --register [--machine]       enregistre BrowserRouter comme navigateur
                                                  (HKCU ; --machine : HKLM, admin, requis pour
                                                  apparaître dans Paramètres sur Windows 11 24H2+)
          browserrouter --unregister [--machine]     supprime cet enregistrement
          browserrouter --list-profiles [<chemin>]   profils Chrome : dossier, nom, email
                                                  (<chemin> : dossier "User Data" ou fichier "Local State")
          browserrouter --test "<url>"               chaîne des parents + décision, sans lancer Chrome
          browserrouter --config                     ouvre config.json avec l'application associée aux .json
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
            _ => null,
        };
    }

    public static CommandResult Run(Command command, string[] args)
    {
        try
        {
            return command switch
            {
                Command.Register => Register(IsMachineScope(args)),
                Command.Unregister => Unregister(IsMachineScope(args)),
                Command.ListProfiles => ListProfiles(args.Length > 1 ? args[1] : null),
                Command.Test when args.Length == 2 => Test(args[1]),
                Command.Config => OpenConfig(),
                Command.Help => new CommandResult(0, Usage),
                _ => new CommandResult(2, Usage),
            };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new CommandResult(1,
                "Droits administrateur requis pour --machine (clés HKLM). Lancer la commande depuis un terminal " +
                "administrateur, ou utiliser build\\install.ps1 -AllUsers qui demande l'élévation.");
        }
        catch (Exception ex)
        {
            return new CommandResult(1, $"Erreur : {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>--machine après la commande : enregistrement HKLM au lieu de HKCU.</summary>
    public static bool IsMachineScope(string[] args) =>
        args.Skip(1).Any(a => string.Equals(a, "--machine", StringComparison.OrdinalIgnoreCase));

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

    private static string DescribeDefaults() => string.Join(", ",
        Registration.Protocols.Select(p => $"{p}={Registration.CurrentDefaultProgId(Registry.CurrentUser, p) ?? "(non défini)"}"));

    private static CommandResult Unregister(bool machine)
    {
        Registration.Unregister(machine ? Registry.LocalMachine : Registry.CurrentUser);
        Registration.NotifyShell();

        var text = new StringBuilder().Append($"Enregistrement BrowserRouter supprimé ({(machine ? "HKLM" : "HKCU")}).");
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

    private static CommandResult ListProfiles(string? argument)
    {
        string path = ChromeProfiles.ResolveLocalStatePath(argument);
        if (!File.Exists(path))
            return new CommandResult(1, $"Fichier introuvable : {path}");
        // Chrome garde le fichier ouvert : lecture en partage.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return new CommandResult(0, ChromeProfiles.Render(ChromeProfiles.Parse(reader.ReadToEnd()), path));
    }

    /// <summary>
    /// Ouvre config.json avec l'application que Windows associe aux .json (verbe par défaut).
    /// Sans association : boîte "Ouvrir avec" de Windows. Jamais d'éditeur imposé.
    /// </summary>
    private static CommandResult OpenConfig()
    {
        string path = EnsureConfigFile(ConfigLoader.DefaultDirectory);
        try
        {
            // ErrorDialog = true : pas de SEE_MASK_FLAG_NO_UI, Windows peut proposer "Ouvrir avec".
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, ErrorDialog = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "openas" })?.Dispose();
        }
        return new CommandResult(0, $"Config : {path}{Environment.NewLine}{DescribeConfigState(path)}");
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

    private static CommandResult Test(string url)
    {
        string configPath = Path.Combine(ConfigLoader.DefaultDirectory, ConfigLoader.FileName);
        RouterConfig config = ConfigLoader.LoadOrCreate(ConfigLoader.DefaultDirectory);
        List<ProcessInfo> chain = ParentProcessResolver.GetChain(Environment.ProcessId);
        RouteDecision decision = RuleEngine.Decide(config, chain, url);
        string chromePath = ChromeLauncher.ResolveChromePath(config.ChromePath);
        return new CommandResult(0, RenderTest(configPath, config, chain, url, decision, chromePath));
    }

    public static string RenderTest(string configPath, RouterConfig config, IReadOnlyList<ProcessInfo> chain,
        string url, RouteDecision decision, string chromePath)
    {
        var text = new StringBuilder()
            .AppendLine("BrowserRouter --test (dry-run : Chrome n'est pas lancé)")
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
            text.AppendLine($"  {i + 1}. {process}  {process.Path ?? "(chemin inaccessible)"}{mark}");
        }

        ProcessStartInfo startInfo = ChromeLauncher.BuildStartInfo(chromePath, decision.Profile, url, decision.Incognito);
        text.AppendLine($"Appelant : {decision.Caller?.ToString() ?? "(aucun)"}")
            .AppendLine($"Règle    : {decision.Reason}")
            .AppendLine($"Profil   : {decision.Profile ?? "(aucun)"}")
            .AppendLine($"Privée   : {(decision.Incognito ? "oui (--incognito)" : "non")}")
            .Append($"Commande : {FormatCommandLine(startInfo)}");
        if (!File.Exists(chromePath))
            text.Append("  (chrome.exe introuvable)");
        return text.ToString();
    }

    private static string FormatCommandLine(ProcessStartInfo startInfo)
    {
        static string Quote(string arg) =>
            arg.Length == 0 || arg.Any(c => char.IsWhiteSpace(c) || c == '"') ? $"\"{arg.Replace("\"", "\\\"")}\"" : arg;
        return string.Join(' ', startInfo.ArgumentList.Select(Quote).Prepend(Quote(startInfo.FileName)));
    }
}
