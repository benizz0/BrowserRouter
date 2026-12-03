using System.Runtime.InteropServices;
using System.Text;

namespace BrowserRouter;

/// <summary>
/// Sortie des commandes (--test, --list-profiles…). Windows : ConsoleOutput.Windows.cs (l'exe WinExe n'a pas de
/// console : stdout redirigé, console du parent, sinon boîte de dialogue). Ailleurs : stdout, stderr pour une erreur.
/// </summary>
internal static partial class ConsoleOutput
{
    public static void Show(string text, bool isError)
    {
        if (OperatingSystem.IsWindows())
        {
            ShowWindows(text, isError);
            return;
        }
        WriteStandardStream(isError ? 2 : 1, text);
    }

    /// <summary>
    /// Écrit en UTF-8 sur le descripteur 1 (stdout) ou 2 (stderr), sans System.Console : rien de plus à embarquer
    /// dans l'exe Native AOT. write(2) direct, pas FileStream : sur un fichier, FileStream écrit à sa propre position
    /// (pwrite) sans avancer la position partagée du descripteur, et la sortie suivante du shell
    /// ({ browserrouter --register; echo …; } &gt; log) écraserait celle-ci.
    /// </summary>
    private static void WriteStandardStream(int descriptor, string text)
    {
        const int EINTR = 4; // Linux et macOS
        ReadOnlySpan<byte> bytes = Encoding.UTF8.GetBytes(text + Environment.NewLine);
        while (!bytes.IsEmpty)
        {
            nint written = write(descriptor, bytes, (nuint)bytes.Length);
            if (written > 0)
                bytes = bytes[(int)written..];
            else if (written < 0 && Marshal.GetLastPInvokeError() == EINTR)
                continue;
            else
                return; // sortie fermée (EPIPE…) : rien à faire, la commande a déjà son code de retour
        }
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint write(int descriptor, ReadOnlySpan<byte> buffer, nuint count);
}
