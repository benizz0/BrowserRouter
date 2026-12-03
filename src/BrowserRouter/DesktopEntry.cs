using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace BrowserRouter;

/// <summary>
/// Enregistrement Linux (--register / --unregister) : fichier browserrouter.desktop (spécification Desktop Entry)
/// qui déclare x-scheme-handler/http et https, rien d'autre (aucune association de fichiers). Par utilisateur dans
/// $XDG_DATA_HOME/applications (~/.local/share/applications), l'équivalent de HKCU ; avec --machine dans
/// /usr/local/share/applications (root).
/// Le navigateur par défaut n'est jamais changé ici, comme sous Windows : build/install.sh le propose, après
/// confirmation. Pas de DBusActivatable : le routeur doit rester un enfant de l'appelant (chaîne des parents).
/// Le contenu et les chemins sont des fonctions pures, testées sur tout OS ; l'écriture est réservée à Linux.
/// </summary>
internal static class DesktopEntry
{
    public const string FileName = "browserrouter.desktop";
    public const string MachineDirectory = "/usr/local/share/applications";
    public static readonly string[] MimeTypes = ["x-scheme-handler/http", "x-scheme-handler/https"];

    /// <summary>Dossier des .desktop de l'utilisateur : $XDG_DATA_HOME/applications.</summary>
    public static string UserDirectory(PlatformPaths.LinuxEnvironment environment) =>
        environment.DataDirectory.TrimEnd('/') + "/applications";

    /// <summary>Ligne Exec : chemin de l'exécutable puis %u (une URL par lancement).</summary>
    /// <exception cref="ArgumentException">Chemin relatif ou avec un caractère de contrôle.</exception>
    public static string ExecLine(string exePath)
    {
        if (!exePath.StartsWith('/'))
            throw new ArgumentException($"Chemin absolu attendu : {exePath}");
        return QuoteExecArgument(exePath) + " %u";
    }

    public static string Content(string exePath) => new StringBuilder()
        .Append("[Desktop Entry]\n")
        .Append("Type=Application\n")
        .Append("Name=BrowserRouter\n")
        .Append("Exec=").Append(ExecLine(exePath)).Append('\n')
        .Append("MimeType=").AppendJoin("", MimeTypes.Select(m => m + ";")).Append('\n')
        .Append("Categories=Network;WebBrowser;\n")
        .Append("Terminal=false\n")
        .ToString();

    /// <summary>
    /// Argument de la clé Exec. Sans caractère réservé : tel quel. Sinon entre guillemets, avec \ devant " ` $ \.
    /// % devient %% (codes de champ). Puis échappement des chaînes du format : \ devient \\.
    /// </summary>
    /// <exception cref="ArgumentException">Caractère de contrôle (saut de ligne…) : non représentable.</exception>
    public static string QuoteExecArgument(string value)
    {
        if (value.Any(char.IsControl))
            throw new ArgumentException($"Caractère de contrôle dans le chemin : {value}");
        const string reserved = " \t\"'\\><~|&;$*?#()`";
        string argument = value.Replace("%", "%%");
        if (argument.IndexOfAny(reserved.ToCharArray()) >= 0)
        {
            var quoted = new StringBuilder("\"");
            foreach (char c in argument)
            {
                if (c is '"' or '`' or '$' or '\\')
                    quoted.Append('\\');
                quoted.Append(c);
            }
            argument = quoted.Append('"').ToString();
        }
        return argument.Replace("\\", "\\\\");
    }

    /// <summary>
    /// Écrit browserrouter.desktop dans <paramref name="directory"/> (créé si besoin) : fichier temporaire puis
    /// renommage, jamais un fichier à moitié écrit. Droits 0644.
    /// </summary>
    /// <returns>Chemin du fichier.</returns>
    [SupportedOSPlatform("linux")]
    public static string Install(string directory, string exePath)
    {
        string content = Content(exePath);
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, FileName);
        string temp = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return path;
    }

    /// <summary>Supprime seulement browserrouter.desktop de ce dossier.</summary>
    /// <returns>false s'il n'existait pas.</returns>
    public static bool Remove(string directory)
    {
        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
            return false;
        File.Delete(path);
        return true;
    }

    /// <summary>
    /// update-desktop-database &lt;dossier&gt; s'il est installé (cache mimeinfo.cache des gestionnaires) ;
    /// sinon rien : xdg-open et gio lisent aussi les .desktop directement.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static void UpdateDatabase(string directory, PlatformPaths.LinuxEnvironment environment)
    {
        if (PlatformPaths.FindLinuxCommand("update-desktop-database", environment) is string tool)
            RunTool(tool, [directory]);
    }

    /// <summary>
    /// Navigateur par défaut de l'utilisateur (lecture seule) : xdg-settings get default-web-browser.
    /// null si xdg-settings est absent ou ne sait pas répondre.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static string? CurrentDefault(PlatformPaths.LinuxEnvironment environment)
    {
        if (PlatformPaths.FindLinuxCommand("xdg-settings", environment) is not string tool)
            return null;
        string? output = RunTool(tool, ["get", "default-web-browser"]);
        return string.IsNullOrWhiteSpace(output) ? null : output.Trim();
    }

    /// <summary>Commande à proposer pour choisir un navigateur par défaut (http et https seulement).</summary>
    public static string SetDefaultCommand(string desktopFile) =>
        $"xdg-mime default {desktopFile} {string.Join(' ', MimeTypes)}";

    /// <summary>Lance un outil (arguments séparés), attend au plus 10 s ; sa sortie, ou null en cas d'échec.</summary>
    [SupportedOSPlatform("linux")]
    private static string? RunTool(string tool, string[] arguments)
    {
        var startInfo = new ProcessStartInfo(tool)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        try
        {
            using Process? process = Process.Start(startInfo);
            if (process is null)
                return null;
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(10_000))
            {
                process.Kill();
                return null;
            }
            return process.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
