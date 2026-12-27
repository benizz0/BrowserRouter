namespace BrowserRouter;

/// <summary>Processus vu par le routeur : PID, nom d'image, chemin complet si lisible.</summary>
/// <param name="Command">
/// Linux : nom de la commande (/proc/&lt;pid&gt;/comm, 15 caractères au plus) s'il diffère du nom d'image. Un script
/// lancé par son shebang (xdg-open) a pour image son interpréteur (dash) : ce nom-là sert aussi aux règles.
/// </param>
internal sealed record ProcessInfo(int Pid, string Name, string? Path, string? Command = null)
{
    private const string BundleSuffix = ".app";

    /// <summary>
    /// macOS : bundle .app le plus externe qui contient l'image ("/Applications/Slack.app" pour un processus
    /// auxiliaire de Slack aussi) ; null hors d'un bundle. Lu dans le chemin seul, qui commence par "/".
    /// </summary>
    public string? BundlePath
    {
        get
        {
            int end = Path is ['/', ..] ? Path.IndexOf(BundleSuffix + "/Contents/", StringComparison.OrdinalIgnoreCase) : -1;
            return end < 0 ? null : Path![..(end + BundleSuffix.Length)];
        }
    }

    /// <summary>macOS : nom de l'application, celui de son bundle ("Visual Studio Code") ; null hors d'un bundle.</summary>
    public string? AppName => BundlePath is string bundle ? RuleEngine.ImageName(bundle)[..^BundleSuffix.Length] : null;

    /// <summary>macOS : identifiant du bundle ("com.tinyspeck.slackmacgap"), lu dans son Info.plist à la demande.</summary>
    public string? BundleId =>
        OperatingSystem.IsMacOS() && BundlePath is string bundle ? AppBundle.ReadIdentifier(bundle) : null;

    public override string ToString() => Command is null ? $"{Name}({Pid})" : $"{Name}[{Command}]({Pid})";
}

/// <summary>
/// Chaîne des processus parents. L'accès aux processus est propre à l'OS : ParentProcessResolver.Windows.cs,
/// ParentProcessResolver.Linux.cs, ParentProcessResolver.MacOS.cs. Sur un OS sans implémentation, aucun parent :
/// seules les règles urlContains s'appliquent.
/// </summary>
internal static partial class ParentProcessResolver
{
    public const int DefaultMaxDepth = 4;

    /// <summary>Dernier PID système : System (4) sous Windows ; init ou launchd (1) ailleurs, où 2 à 4 sont de vrais processus.</summary>
    private static int RootPid => OperatingSystem.IsWindows() ? 4 : 1;

    /// <summary>Profondeur de remontée sur cet OS : DefaultMaxDepth, LinuxMaxDepth sous Linux, MacMaxDepth sous macOS.</summary>
    public static int PlatformMaxDepth =>
        OperatingSystem.IsLinux() ? LinuxMaxDepth : OperatingSystem.IsMacOS() ? MacMaxDepth : DefaultMaxDepth;

    /// <summary>Ancêtres de <paramref name="pid"/>, au plus PlatformMaxDepth.</summary>
    public static List<ProcessInfo> GetChain(int pid) => GetChain(pid, PlatformMaxDepth);

    /// <summary>
    /// Ancêtres de <paramref name="pid"/>, du plus proche au plus lointain, au plus <paramref name="maxDepth"/>.
    /// S'arrête sur un parent introuvable / terminé, sur System (Windows, PID 4), sur init ou launchd (PID 1), ou sur un cycle.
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
        if (OperatingSystem.IsMacOS())
            return GetParentMac(pid);
        return null;
    }
}
