namespace BrowserRouter;

/// <summary>Processus vu par le routeur : PID, nom d'image, chemin complet si lisible.</summary>
/// <param name="Command">
/// Linux : nom de la commande (/proc/&lt;pid&gt;/comm, 15 caractères au plus) s'il diffère du nom d'image. Un script
/// lancé par son shebang (xdg-open) a pour image son interpréteur (dash) : ce nom-là sert aussi aux règles.
/// </param>
internal sealed record ProcessInfo(int Pid, string Name, string? Path, string? Command = null)
{
    public override string ToString() => Command is null ? $"{Name}({Pid})" : $"{Name}[{Command}]({Pid})";
}

/// <summary>
/// Chaîne des processus parents. L'accès aux processus est propre à l'OS : ParentProcessResolver.Windows.cs,
/// ParentProcessResolver.Linux.cs. Sur un OS sans implémentation (macOS : étape 7a), aucun parent : seules les
/// règles urlContains s'appliquent.
/// </summary>
internal static partial class ParentProcessResolver
{
    public const int DefaultMaxDepth = 4;

    /// <summary>Dernier PID système : System (4) sous Windows, init (1) sous Linux, où 2 à 4 sont de vrais processus.</summary>
    private static int RootPid => OperatingSystem.IsLinux() ? 1 : 4;

    /// <summary>Profondeur de remontée sur cet OS : DefaultMaxDepth, LinuxMaxDepth sous Linux.</summary>
    public static int PlatformMaxDepth => OperatingSystem.IsLinux() ? LinuxMaxDepth : DefaultMaxDepth;

    /// <summary>Ancêtres de <paramref name="pid"/>, au plus PlatformMaxDepth.</summary>
    public static List<ProcessInfo> GetChain(int pid) => GetChain(pid, PlatformMaxDepth);

    /// <summary>
    /// Ancêtres de <paramref name="pid"/>, du plus proche au plus lointain, au plus <paramref name="maxDepth"/>.
    /// S'arrête sur un parent introuvable / terminé, sur System (Windows, PID 4) ou init (Linux, PID 1), ou sur un cycle.
    /// </summary>
    public static List<ProcessInfo> GetChain(int pid, int maxDepth)
    {
        var chain = new List<ProcessInfo>(maxDepth);
        var seen = new HashSet<int> { pid };
        int current = pid;
        while (chain.Count < maxDepth)
        {
            ProcessInfo? parent = GetParent(current);
            if (parent is null || parent.Pid <= RootPid || !seen.Add(parent.Pid))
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
        if (OperatingSystem.IsLinux())
            return GetParentLinux(pid);
        return null;
    }
}
