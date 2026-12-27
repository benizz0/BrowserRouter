using System.Runtime.Versioning;

namespace BrowserRouter;

/// <summary>
/// Appelant sous macOS. Un lien arrive par un Apple Event : le parent du routeur est toujours launchd, l'appelant
/// est l'expéditeur de l'événement (UrlEventLoop). Ses parents servent quand l'expéditeur est un intermédiaire
/// (commande "open" lancée depuis un shell), et pour --test dans un terminal.
/// </summary>
internal static partial class ParentProcessResolver
{
    /// <summary>application → login → shell → sh -c → open : même profondeur que sous Linux.</summary>
    public const int MacMaxDepth = 6;

    /// <summary>Expéditeur d'un Apple Event, puis ses parents ; vide s'il est inconnu ou déjà terminé.</summary>
    [SupportedOSPlatform("macos")]
    public static List<ProcessInfo> GetSenderChain(int senderPid)
    {
        if (senderPid <= RootPid || DescribeMac(senderPid) is not ProcessInfo sender)
            return [];
        return [sender, .. GetChain(senderPid)];
    }

    /// <summary>
    /// Parent de <paramref name="pid"/>. Pas de contrôle de PID recyclé : à la mort d'un parent, le noyau rattache
    /// aussitôt l'enfant à launchd, le PID parent est donc toujours celui d'un processus vivant.
    /// </summary>
    [SupportedOSPlatform("macos")]
    private static ProcessInfo? GetParentMac(int pid) =>
        LibProc.TryGetInfo(pid, out int parentPid, out _) && parentPid > 0 ? DescribeMac(parentPid) : null;

    /// <summary>Nom et chemin d'un processus ; null s'il est terminé.</summary>
    [SupportedOSPlatform("macos")]
    internal static ProcessInfo? DescribeMac(int pid)
    {
        string? path = LibProc.Path(pid);
        if (path is not null)
            return new ProcessInfo(pid, System.IO.Path.GetFileName(path), path);
        return LibProc.TryGetInfo(pid, out _, out string name) ? new ProcessInfo(pid, name.Length > 0 ? name : "?", null) : null;
    }
}
