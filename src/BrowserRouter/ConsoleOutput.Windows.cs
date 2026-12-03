using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static BrowserRouter.NativeMethods;

namespace BrowserRouter;

/// <summary>
/// Sortie des commandes sous Windows, pour un exe WinExe, qui n'a pas de console :
/// 1. stdout redirigé (fichier / pipe, ex. "browserrouter --test url | Out-Host") : écrit en UTF-8 ;
/// 2. lancé depuis une console : s'y attache (AttachConsole) et écrit en UTF-16 (WriteConsoleW) ;
/// 3. sinon (double-clic, raccourci) : boîte de dialogue.
/// </summary>
internal static unsafe partial class ConsoleOutput
{
    [SupportedOSPlatform("windows")]
    private static void ShowWindows(string text, bool isError)
    {
        if (TryWriteRedirected(text) || TryWriteParentConsole(text))
            return;
        MessageBox(0, text, "BrowserRouter", isError ? MB_ICONERROR : MB_ICONINFORMATION);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryWriteRedirected(string text)
    {
        nint handle = GetStdHandle(STD_OUTPUT_HANDLE);
        if (handle == 0 || handle == INVALID_HANDLE_VALUE)
            return false;
        uint type = GetFileType(handle);
        if (type != FILE_TYPE_DISK && type != FILE_TYPE_PIPE)
            return false;
        try
        {
            using var stream = new FileStream(new SafeFileHandle(handle, ownsHandle: false), FileAccess.Write);
            stream.Write(Encoding.UTF8.GetBytes(text + Environment.NewLine));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryWriteParentConsole(string text)
    {
        if (!AttachConsole(ATTACH_PARENT_PROCESS) && System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != ERROR_ACCESS_DENIED)
            return false;
        try
        {
            nint console = CreateFile("CONOUT$", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING, 0, 0);
            if (console == INVALID_HANDLE_VALUE)
                return false;
            try
            {
                // Le shell n'attend pas un exe GUI : son prompt est déjà affiché, on repart à la ligne.
                string output = Environment.NewLine + text + Environment.NewLine;
                fixed (char* buffer = output)
                    return WriteConsole(console, buffer, (uint)output.Length, out _, 0);
            }
            finally
            {
                CloseHandle(console);
            }
        }
        finally
        {
            FreeConsole();
        }
    }
}
