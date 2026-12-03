using System.Runtime.Versioning;

namespace BrowserRouter;

/// <summary>
/// Parent d'un processus sous Linux, par /proc (aucune dépendance) :
/// - PID parent : 4e champ de /proc/&lt;pid&gt;/stat ;
/// - chemin de l'image : lien /proc/&lt;pid&gt;/exe ; nom : base de ce chemin, à défaut /proc/&lt;pid&gt;/comm.
/// Processus terminé ou d'un autre utilisateur (exe illisible) : ignoré ou décrit par son seul nom, sans exception.
/// </summary>
internal static partial class ParentProcessResolver
{
    /// <summary>
    /// Profondeur sous Linux : un clic passe par plus d'intermédiaires que sous Windows
    /// (application → sh -c → xdg-open → gio / kde-open → browserrouter), tous dans ignoredParents.
    /// </summary>
    public const int LinuxMaxDepth = 6;

    /// <summary>Champs utiles de /proc/&lt;pid&gt;/stat.</summary>
    /// <param name="StartTime">Démarrage en tops d'horloge depuis le boot (22e champ).</param>
    internal readonly record struct LinuxStat(int ParentPid, ulong StartTime);

    [SupportedOSPlatform("linux")]
    private static ProcessInfo? GetParentLinux(int pid)
    {
        if (ReadStat(pid) is not LinuxStat child || child.ParentPid <= 0)
            return null;

        // PID recyclé : un vrai parent a forcément démarré avant l'enfant.
        if (ReadStat(child.ParentPid) is not LinuxStat parent || parent.StartTime > child.StartTime)
            return null;

        return DescribeLinux(child.ParentPid);
    }

    [SupportedOSPlatform("linux")]
    internal static ProcessInfo DescribeLinux(int pid)
    {
        string? path = ReadExePath(pid);
        string? comm = ReadComm(pid);
        string? name = path is not null ? System.IO.Path.GetFileName(path) : comm;
        if (string.IsNullOrEmpty(name))
            return new ProcessInfo(pid, "?", path);
        return new ProcessInfo(pid, name, path, DistinctCommand(name, comm));
    }

    /// <summary>
    /// comm s'il apporte un autre nom que l'image : script lancé par son shebang (exe dash, comm xdg-open).
    /// Null s'il est identique ou n'est que le nom d'image tronqué à 15 caractères.
    /// </summary>
    internal static string? DistinctCommand(string name, string? comm)
    {
        if (string.IsNullOrEmpty(comm) || string.Equals(comm, name, StringComparison.Ordinal))
            return null;
        if (comm.Length == CommLength && name.StartsWith(comm, StringComparison.Ordinal))
            return null;
        return comm;
    }

    /// <summary>Longueur maximale de /proc/&lt;pid&gt;/comm (TASK_COMM_LEN - 1).</summary>
    public const int CommLength = 15;

    /// <summary>
    /// Analyse le contenu de /proc/&lt;pid&gt;/stat. Le nom (2e champ, entre parenthèses) peut contenir des espaces
    /// et des ")" : les champs suivants se lisent après la DERNIÈRE ")". Null si le texte est inattendu.
    /// </summary>
    internal static LinuxStat? ParseStat(string stat)
    {
        int close = stat.LastIndexOf(')');
        if (close < 0)
            return null;
        // Après ")" : état (3e champ), PID parent (4e)… démarrage (22e), soit l'index 19.
        string[] fields = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 20
            || !int.TryParse(fields[1], System.Globalization.NumberStyles.None, null, out int parentPid)
            || !ulong.TryParse(fields[19], System.Globalization.NumberStyles.None, null, out ulong startTime))
            return null;
        return new LinuxStat(parentPid, startTime);
    }

    [SupportedOSPlatform("linux")]
    private static LinuxStat? ReadStat(int pid)
    {
        try
        {
            return ParseStat(File.ReadAllText($"/proc/{pid}/stat"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // processus terminé
        }
    }

    /// <summary>Cible du lien /proc/&lt;pid&gt;/exe ; null si illisible (autre utilisateur, processus terminé).</summary>
    [SupportedOSPlatform("linux")]
    private static string? ReadExePath(int pid)
    {
        try
        {
            string? target = new FileInfo($"/proc/{pid}/exe").LinkTarget;
            return string.IsNullOrEmpty(target) ? null : TrimDeleted(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Exe remplacé par une mise à jour pendant que le processus tourne : le noyau ajoute " (deleted)".</summary>
    internal static string TrimDeleted(string path)
    {
        const string deleted = " (deleted)";
        return path.EndsWith(deleted, StringComparison.Ordinal) ? path[..^deleted.Length] : path;
    }

    /// <summary>/proc/&lt;pid&gt;/comm : nom de l'exécutable, tronqué à 15 caractères par le noyau.</summary>
    [SupportedOSPlatform("linux")]
    private static string? ReadComm(int pid)
    {
        try
        {
            return File.ReadAllText($"/proc/{pid}/comm").TrimEnd('\n');
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
