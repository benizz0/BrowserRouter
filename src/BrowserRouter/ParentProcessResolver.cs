using static BrowserRouter.NativeMethods;

namespace BrowserRouter;

/// <summary>Processus vu par le routeur : PID, nom d'image, chemin complet si lisible.</summary>
internal sealed record ProcessInfo(int Pid, string Name, string? Path)
{
    public override string ToString() => $"{Name}({Pid})";
}

/// <summary>
/// Trouve le processus parent.
/// 1) NtQueryInformationProcess(ProcessBasicInformation) — rapide, accès limité suffit.
/// 2) Repli : snapshot CreateToolhelp32Snapshot (pas besoin d'ouvrir le processus).
/// </summary>
internal static unsafe class ParentProcessResolver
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

    public static ProcessInfo? GetParent(int pid)
    {
        int parentPid = GetParentPidNt(pid);
        if (parentPid <= 0 && TryToolhelp(pid, out int toolhelpParent, out _))
            parentPid = toolhelpParent;
        if (parentPid <= 0)
            return null;

        // PID recyclé : un vrai parent a forcément démarré avant l'enfant.
        long childStart = GetStartTime(pid);
        long parentStart = GetStartTime(parentPid);
        if (childStart != 0 && parentStart != 0 && parentStart > childStart)
            return null;

        return Describe(parentPid);
    }

    public static ProcessInfo Describe(int pid)
    {
        string? path = GetImagePath(pid);
        string? name = path is not null ? System.IO.Path.GetFileName(path) : null;
        if (name is null && TryToolhelp(pid, out _, out string? exeName))
            name = exeName;
        return new ProcessInfo(pid, name ?? "?", path);
    }

    private static int GetParentPidNt(int pid)
    {
        nint handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == 0)
            return 0;
        try
        {
            PROCESS_BASIC_INFORMATION pbi;
            int returnLength;
            int status = NtQueryInformationProcess(handle, ProcessBasicInformation, &pbi, sizeof(PROCESS_BASIC_INFORMATION), &returnLength);
            return status == 0 ? (int)pbi.InheritedFromUniqueProcessId : 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>QueryFullProcessImageName fonctionne aussi sur les processus élevés (accès limité).</summary>
    private static string? GetImagePath(int pid)
    {
        nint handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == 0)
            return null;
        try
        {
            const int capacity = 1024;
            char* buffer = stackalloc char[capacity];
            uint size = capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static long GetStartTime(int pid)
    {
        nint handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle == 0)
            return 0;
        try
        {
            return GetProcessTimes(handle, out long creation, out _, out _, out _) ? creation : 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static bool TryToolhelp(int pid, out int parentPid, out string? exeName)
    {
        parentPid = 0;
        exeName = null;
        nint snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == INVALID_HANDLE_VALUE)
            return false;
        try
        {
            PROCESSENTRY32W entry = default;
            entry.dwSize = (uint)sizeof(PROCESSENTRY32W);
            for (bool ok = Process32FirstW(snapshot, &entry); ok; ok = Process32NextW(snapshot, &entry))
            {
                if (entry.th32ProcessID != (uint)pid)
                    continue;
                parentPid = (int)entry.th32ParentProcessID;
                exeName = new string(entry.szExeFile);
                return true;
            }
            return false;
        }
        finally
        {
            CloseHandle(snapshot);
        }
    }
}
