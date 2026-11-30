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

/// <summary>Commandes en ligne (--register, --test…). Le mode normal "router.exe &lt;url&gt;" est dans Program.</summary>
internal static class Commands
{
    public const string Usage = """
        BrowserRouter : ouvre chaque lien dans le profil Chrome de l'application appelante.

        Usage :
          router.exe "<url>"                      route l'URL (appelé par Windows)
          router.exe --register                   enregistre BrowserRouter comme navigateur (HKCU)
          router.exe --unregister                 supprime cet enregistrement
          router.exe --list-profiles [<chemin>]   profils Chrome : dossier, nom, email
                                                  (<chemin> : dossier "User Data" ou fichier "Local State")
          router.exe --test "<url>"               chaîne des parents + décision, sans lancer Chrome
          router.exe --config                     ouvre config.json avec l'application associée aux .json
          router.exe --help

        Depuis PowerShell, "| Out-Host" fait attendre la fin de la commande :
          router.exe --test "https://example.com" | Out-Host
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
                Command.Register => Register(),
                Command.Unregister => Unregister(),
                Command.ListProfiles => ListProfiles(args.Length > 1 ? args[1] : null),
                Command.Test when args.Length == 2 => Test(args[1]),
                Command.Config => OpenConfig(),
                Command.Help => new CommandResult(0, Usage),
                _ => new CommandResult(2, Usage),
            };
        }
        catch (Exception ex)
        {
            return new CommandResult(1, $"Erreur : {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static CommandResult Register()
    {
        string exePath = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'exe introuvable.");
        Registration.Register(Registry.CurrentUser, exePath);
        Registration.NotifyShell();

        var text = new StringBuilder()
            .AppendLine("BrowserRouter enregistré (HKCU).")
            .AppendLine($"  Commande : {Registration.OpenCommand(exePath)}")
            .AppendLine($"  ProgID   : HKCU\\{Registration.ProgIdKey}")
            .AppendLine($"  Client   : HKCU\\{Registration.ClientKey}")
            .AppendLine($"  Navigateur par défaut actuel : {DescribeDefaults()}")
            .AppendLine()
            .AppendLine("Étape manuelle (Windows protège ce choix) : dans Paramètres > Applications par défaut > BrowserRouter,")
            .AppendLine("choisir BrowserRouter pour HTTP et HTTPS. La page vient d'être ouverte.")
            .Append("Le chemin de l'exe est enregistré tel quel : après un déplacement, relancer --register.");
        Registration.OpenDefaultAppsSettings();
        return new CommandResult(0, text.ToString());
    }

    private static string DescribeDefaults() => string.Join(", ",
        Registration.Protocols.Select(p => $"{p}={Registration.CurrentDefaultProgId(Registry.CurrentUser, p) ?? "(non défini)"}"));

    private static CommandResult Unregister()
    {
        Registration.Unregister(Registry.CurrentUser);
        Registration.NotifyShell();

        var text = new StringBuilder().Append("Enregistrement BrowserRouter supprimé (HKCU).");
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
            return $"État actuel : JSON valide, {config.Rules.Count} règle(s). Vérifier après modification : router.exe --test \"<url>\"";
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
            .AppendLine($"Log      : {Logger.SanitizeUrl(url)}")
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

        ProcessStartInfo startInfo = ChromeLauncher.BuildStartInfo(chromePath, decision.Profile, url);
        text.AppendLine($"Appelant : {decision.Caller?.ToString() ?? "(aucun)"}")
            .AppendLine($"Règle    : {decision.Reason}")
            .AppendLine($"Profil   : {decision.Profile ?? "(aucun)"}")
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
