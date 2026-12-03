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
    /// Programme qu'un lanceur .desktop d'application démarre (--set-app sur un .desktop) : premier mot de la clé
    /// Exec du groupe [Desktop Entry], après un éventuel « env VAR=valeur… ». Chemin ou nom tel qu'écrit.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// Pas de clé Exec ; application Flatpak ou Snap (ses liens passent par xdg-desktop-portal ou snapd : l'appelant
    /// est perdu, une règle "process" ne correspondrait jamais) ; lanceur intermédiaire (sh -c…, ignoré dans la
    /// chaîne des parents).
    /// </exception>
    public static string ExecProgram(string content)
    {
        Dictionary<string, string> entry = ReadGroup(content, "Desktop Entry");
        if (!entry.TryGetValue("Exec", out string? exec) || SplitExec(UnescapeString(exec)) is not { Count: > 0 } words)
            throw new InvalidDataException("Ce fichier .desktop n'a pas de clé Exec (pas un lanceur d'application).");

        int i = RuleEngine.ImageName(words[0]) == "env" ? SkipEnvPrefix(words, exec) : 0;
        if (i >= words.Count)
            throw new InvalidDataException($"Programme introuvable dans « Exec={exec} ».");

        string program = words[i];
        string name = RuleEngine.ImageName(program);
        if (entry.ContainsKey("X-Flatpak") || name == "flatpak")
            throw new InvalidDataException(SandboxedMessage("Flatpak", "xdg-desktop-portal"));
        if (entry.ContainsKey("X-SnapInstanceName") || name == "snap" || program.StartsWith("/snap/", StringComparison.Ordinal))
            throw new InvalidDataException(SandboxedMessage("Snap", "snapd"));
        if (RouterConfig.LinuxIgnoredParents.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Ce lanceur passe par « {name} », ignoré dans la chaîne des parents : une règle ne correspondrait jamais. " +
                "Choisir l'exécutable de l'application.");
        }
        return program;
    }

    /// <summary>
    /// Index du programme après « env [options] [VAR=valeur…] ». Les options qui prennent un opérande séparé
    /// (-u NOM, -C DOSSIER, --unset NOM, --chdir DOSSIER, y compris en grappe : -iu NOM) le consomment ;
    /// la forme collée (-uNOM, --unset=NOM) non. « -- » ou une affectation VAR=valeur termine les options.
    /// </summary>
    /// <exception cref="InvalidDataException">-S / --split-string : la commande est dans une chaîne à redécouper.</exception>
    private static int SkipEnvPrefix(List<string> words, string exec)
    {
        int i = 1;
        bool options = true;
        for (; i < words.Count; i++)
        {
            string word = words[i];
            if (options && word is "--" or "-")
            {
                options = word == "-"; // « - » (= -i) est une option ; « -- » termine les options
            }
            else if (options && word.StartsWith("--", StringComparison.Ordinal))
            {
                if (word.StartsWith("--split-string", StringComparison.Ordinal))
                    throw new InvalidDataException($"« env --split-string » non pris en charge : choisir l'exécutable de l'application (Exec={exec}).");
                if (word is "--unset" or "--chdir")
                    i++; // opérande séparé
            }
            else if (options && word.Length > 1 && word[0] == '-')
            {
                for (int k = 1; k < word.Length; k++)
                {
                    if (word[k] == 'S')
                        throw new InvalidDataException($"« env -S » non pris en charge : choisir l'exécutable de l'application (Exec={exec}).");
                    if (word[k] is 'u' or 'C')
                    {
                        if (k == word.Length - 1)
                            i++; // -u NOM : le nom est le mot suivant ; -uNOM : collé, rien à sauter
                        break;
                    }
                }
            }
            else if (word.Contains('='))
            {
                options = false; // env s'arrête aux options au premier mot qui n'en est pas une
            }
            else
            {
                break;
            }
        }
        return i;
    }

    private static string SandboxedMessage(string kind, string relay) =>
        $"Application {kind} : ses liens passent par {relay}, l'appelant est perdu et une règle \"process\" ne " +
        "s'appliquerait jamais. Aucune règle écrite ; utiliser une règle \"urlContains\" (browserrouter --config).";

    /// <summary>Clés d'un groupe (« [Desktop Entry] »), sans les clés localisées (Name[fr]…) ; la première l'emporte.</summary>
    internal static Dictionary<string, string> ReadGroup(string content, string group)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        bool inGroup = false;
        foreach (string raw in content.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inGroup = line[1..^1] == group;
                continue;
            }
            int equals = line.IndexOf('=');
            if (!inGroup || equals <= 0)
                continue;
            string key = line[..equals].Trim();
            if (!key.Contains('['))
                keys.TryAdd(key, line[(equals + 1)..].Trim());
        }
        return keys;
    }

    /// <summary>Échappements des valeurs de type string : \s \n \t \r \\.</summary>
    internal static string UnescapeString(string value)
    {
        var text = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 == value.Length)
            {
                text.Append(value[i]);
                continue;
            }
            text.Append(value[++i] switch { 's' => ' ', 'n' => '\n', 't' => '\t', 'r' => '\r', char other => other });
        }
        return text.ToString();
    }

    /// <summary>
    /// Mots de la clé Exec (déjà déséchappée) : séparés par des espaces ; entre guillemets, \ échappe " ` $ \.
    /// L'inverse de <see cref="QuoteExecArgument"/>. Les codes de champ (%f, %u…) restent des mots.
    /// </summary>
    internal static List<string> SplitExec(string exec)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool inWord = false, quoted = false;
        for (int i = 0; i < exec.Length; i++)
        {
            char c = exec[i];
            if (quoted)
            {
                if (c == '"')
                    quoted = false;
                else if (c == '\\' && i + 1 < exec.Length && exec[i + 1] is '"' or '`' or '$' or '\\')
                    word.Append(exec[++i]);
                else
                    word.Append(c);
            }
            else if (c is ' ' or '\t')
            {
                if (inWord)
                    words.Add(word.ToString());
                word.Clear();
                inWord = false;
            }
            else
            {
                inWord = true;
                if (c == '"')
                    quoted = true;
                else
                    word.Append(c);
            }
        }
        if (inWord)
            words.Add(word.ToString());
        return words.Select(w => w.Replace("%%", "%")).ToList();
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
