using System.Diagnostics;

namespace BrowserRouter;

internal static class Program
{
    /// <summary>MVP : router.exe "&lt;url&gt;" → parent direct → règle process → Chrome → log.</summary>
    private static int Main(string[] args)
    {
        var stopwatch = Stopwatch.StartNew();
        string? url = args.Length > 0 ? args[0] : null;
        string directory = ConfigLoader.DefaultDirectory;

        var config = new RouterConfig();
        ProcessInfo? parent = null;
        RouteDecision decision;
        string? error = null;

        try
        {
            config = ConfigLoader.LoadOrCreate(directory);
            parent = ParentProcessResolver.GetParent(Environment.ProcessId);
            decision = RuleEngine.Decide(config, parent, url);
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
        ProcessInfo[] chain = parent is null ? [] : [parent];
        Logger.Append(directory, Logger.Format(DateTimeOffset.Now, chain, url, decision, stopwatch.ElapsedMilliseconds, error));
        return error is null ? 0 : 1;
    }

    private static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message}";
}
