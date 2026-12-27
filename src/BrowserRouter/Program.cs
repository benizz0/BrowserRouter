using System.Runtime.Versioning;

namespace BrowserRouter;

internal static class Program
{
    /// <summary>
    /// browserrouter "&lt;url&gt;" → chaîne des parents → appelant → règle → navigateur.
    /// Rien n'est écrit sur disque à chaque clic (pas de log : URL et applications utilisées sont
    /// des données personnelles). Pour comprendre une décision : browserrouter --test "&lt;url&gt;".
    /// </summary>
    private static int Main(string[] args)
    {
        if (Commands.Identify(args) is Command command)
        {
            CommandResult result = Commands.Run(command, args);
            if (result.Text.Length > 0) // --set-app : rien à afficher en cas de succès
                ConsoleOutput.Show(result.Text, isError: result.ExitCode != 0);
            return result.ExitCode;
        }

        if (args.Length == 0 && OperatingSystem.IsMacOS() && AppBundle.CurrentPath is not null)
            return ReceiveUrls();

        return Route(args.Length > 0 ? args[0] : null, static () => ParentProcessResolver.GetChain(Environment.ProcessId));
    }

    /// <summary>macOS, dans BrowserRouter.app : les liens arrivent par Apple Event, l'appelant est leur expéditeur.</summary>
    [SupportedOSPlatform("macos")]
    private static int ReceiveUrls()
    {
        try
        {
            UrlEventLoop.Run(static (url, senderPid) => Route(url, () => ParentProcessResolver.GetSenderChain(senderPid)));
            return 0;
        }
        catch
        {
            return 1; // boucle Cocoa indisponible : aucune URL n'a été reçue, rien à ouvrir
        }
    }

    /// <param name="getChain">Appelant puis ses parents ; lu en premier, sous la protection du repli.</param>
    private static int Route(string? url, Func<List<ProcessInfo>> getChain)
    {
        var config = new RouterConfig();
        LaunchPlan plan;
        int exitCode = 0;

        // Avant config.json : un intermédiaire (kde-open, cmd /c start) peut se fermer juste après le lancement,
        // et l'appelant est alors perdu.
        List<ProcessInfo> chain;
        try
        {
            chain = getChain();
        }
        catch
        {
            chain = []; // appelant inconnu : les règles urlContains s'appliquent quand même
        }

        try
        {
            config = ConfigLoader.LoadOrCreate(ConfigLoader.DefaultDirectory);
            RouteDecision decision = RuleEngine.Decide(config, chain, url);
            plan = Browsers.Plan(config, decision);
        }
        catch
        {
            // Ne jamais perdre un clic : Chrome sans profil.
            exitCode = 1;
            plan = new LaunchPlan(Browsers.Resolve(config, Browsers.DefaultName)!, null, false, null);
        }

        // Navigateur introuvable ou lancement impossible : navigateur par défaut, Chrome, puis tout navigateur installé, sans profil.
        foreach (LaunchPlan attempt in Browsers.FallbackPlans(config, plan))
        {
            try
            {
                Browsers.Launch(attempt, url);
                return exitCode;
            }
            catch
            {
                exitCode = 1;
            }
        }
        return exitCode;
    }
}
