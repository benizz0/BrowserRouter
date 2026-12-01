namespace BrowserRouter;

internal static class Program
{
    /// <summary>
    /// browserrouter "&lt;url&gt;" → chaîne des parents → appelant → règle → Chrome.
    /// Rien n'est écrit sur disque à chaque clic (pas de log : URL et applications utilisées sont
    /// des données personnelles). Pour comprendre une décision : browserrouter --test "&lt;url&gt;".
    /// </summary>
    private static int Main(string[] args)
    {
        if (Commands.Identify(args) is Command command)
        {
            CommandResult result = Commands.Run(command, args);
            ConsoleOutput.Show(result.Text, isError: result.ExitCode != 0);
            return result.ExitCode;
        }

        string? url = args.Length > 0 ? args[0] : null;
        var config = new RouterConfig();
        string? profile = null;
        bool incognito = false;
        int exitCode = 0;

        try
        {
            config = ConfigLoader.LoadOrCreate(ConfigLoader.DefaultDirectory);
            RouteDecision decision = RuleEngine.Decide(config, ParentProcessResolver.GetChain(Environment.ProcessId), url);
            (profile, incognito) = (decision.Profile, decision.Incognito);
        }
        catch
        {
            // Ne jamais perdre un clic : Chrome sans profil.
            exitCode = 1;
        }

        try
        {
            ChromeLauncher.Launch(ChromeLauncher.ResolveChromePath(config.ChromePath), profile, url, incognito);
        }
        catch
        {
            exitCode = 1;
        }
        return exitCode;
    }
}
