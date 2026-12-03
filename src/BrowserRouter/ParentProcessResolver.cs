namespace BrowserRouter;

/// <summary>Processus vu par le routeur : PID, nom d'image, chemin complet si lisible.</summary>
internal sealed record ProcessInfo(int Pid, string Name, string? Path)
{
    public override string ToString() => $"{Name}({Pid})";
}

/// <summary>
/// Chaîne des processus parents. L'accès aux processus est propre à l'OS : ParentProcessResolver.Windows.cs.
/// Sur un OS sans implémentation (Linux : étape 6b), aucun parent : seules les règles urlContains s'appliquent.
/// </summary>
internal static partial class ParentProcessResolver
{
    public const int DefaultMaxDepth = 4;

    /// <summary>
    /// Ancêtres de <paramref name="pid"/>, du plus proche au plus lointain, au plus <paramref name="maxDepth"/>.
    /// S'arrête sur un parent introuvable / terminé, sur System (PID 4) ou sur un cycle.
    /// </summary>
    public static List<ProcessInfo> GetChain(int pid, int maxDepth = DefaultMaxDepth)
    {
        var chain = new List<ProcessInfo>(maxDepth);
        var seen = new HashSet<int> { pid };
        int current = pid;
        while (chain.Count < maxDepth)
        {
            ProcessInfo? parent = GetParent(current);
            if (parent is null || parent.Pid <= 4 || !seen.Add(parent.Pid))
                break;
            chain.Add(parent);
            current = parent.Pid;
        }
        return chain;
    }

    /// <summary>Parent de <paramref name="pid"/> ; null s'il est introuvable, terminé, ou si l'OS n'est pas pris en charge.</summary>
    public static ProcessInfo? GetParent(int pid)
    {
        if (OperatingSystem.IsWindows())
            return GetParentWindows(pid);
        return null;
    }
}
