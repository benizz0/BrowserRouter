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

        string? url = args.Length > 0 ? args[0] : null;
        var config = new RouterConfig();
        LaunchPlan plan;
        int exitCode = 0;

        try
        {
            config = ConfigLoader.LoadOrCreate(ConfigLoader.DefaultDirectory);
            RouteDecision decision = RuleEngine.Decide(config, ParentProcessResolver.GetChain(Environment.ProcessId), url);
            plan = Browsers.Plan(config, decision);
        }
        catch
        {
            // Ne jamais perdre un clic : Chrome sans profil.
            exitCode = 1;
            plan = new LaunchPlan(Browsers.Resolve(config, Browsers.DefaultName)!, null, false, null);
        }

        // Navigateur introuvable ou lancement impossible : navigateur par défaut, puis Chrome, sans profil.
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
