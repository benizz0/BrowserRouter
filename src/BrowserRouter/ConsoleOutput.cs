using System.Text;
using Microsoft.Win32.SafeHandles;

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
    /// dans l'exe Native AOT.
    /// </summary>
    private static void WriteStandardStream(int descriptor, string text)
    {
        try
        {
            using var stream = new FileStream(new SafeFileHandle(descriptor, ownsHandle: false), FileAccess.Write);
            stream.Write(Encoding.UTF8.GetBytes(text + Environment.NewLine));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Sortie fermée : rien à faire, la commande a déjà son code de retour.
        }
    }
}
