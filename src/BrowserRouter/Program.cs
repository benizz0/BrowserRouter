using System.Diagnostics;

namespace BrowserRouter;

internal static class Program
{
    /// <summary>router.exe "&lt;url&gt;" → chaîne des parents → appelant → règle → Chrome → log.</summary>
    private static int Main(string[] args)
    {
        if (Commands.Identify(args) is Command command)
        {
            CommandResult result = Commands.Run(command, args);
            ConsoleOutput.Show(result.Text, isError: result.ExitCode != 0);
            return result.ExitCode;
        }

        var stopwatch = Stopwatch.StartNew();
        string? url = args.Length > 0 ? args[0] : null;
        string directory = ConfigLoader.DefaultDirectory;

        var config = new RouterConfig();
        IReadOnlyList<ProcessInfo> chain = [];
        RouteDecision decision;
        string? error = null;

        try
        {
            config = ConfigLoader.LoadOrCreate(directory);
            chain = ParentProcessResolver.GetChain(Environment.ProcessId);
            decision = RuleEngine.Decide(config, chain, url);
        }
        catch (Exception ex)
        {
            // Ne jamais perdre un clic : Chrome sans profil.
            error = Describe(ex);
            decision = new RouteDecision(null, -1, "error");
        }

        string chromePath = ChromeLauncher.ResolveChromePath(config.ChromePath);
        try
        {
            ChromeLauncher.Launch(chromePath, decision.Profile, url);
        }
        catch (Exception ex)
        {
            error = error is null ? Describe(ex) : $"{error} | {Describe(ex)}";
        }

        stopwatch.Stop();
        Logger.Append(directory, Logger.Format(DateTimeOffset.Now, chain, url, decision, stopwatch.ElapsedMilliseconds, error));
        return error is null ? 0 : 1;
    }

    private static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message}";
}
