using System.Runtime.Versioning;
using System.Text;

namespace BrowserRouter;

/// <summary>Entrée du menu Linux : libellé et arguments de --set-app après le chemin de l'application.</summary>
internal sealed record FileManagerMenuEntry(string Label, IReadOnlyList<string> Arguments);

/// <summary>Sous-menu d'un navigateur, ou entrée isolée (« Aucune règle ») quand Entries est vide.</summary>
internal sealed record FileManagerMenuGroup(string Label, IReadOnlyList<FileManagerMenuEntry> Entries, IReadOnlyList<string>? Arguments = null);

/// <summary>
/// Menu « BrowserRouter » du clic droit des gestionnaires de fichiers Linux (étape 6d), équivalent de
/// --add-context-menu sous Windows : chaque entrée lance « browserrouter --set-app &lt;fichier&gt; … ».
/// Pas de standard commun, un format par gestionnaire :
/// - Dolphin (KDE) : service menu $XDG_DATA_HOME/kio/servicemenus/browserrouter.desktop (exécutable), un seul
///   sous-menu (X-KDE-Submenu), entrées « Navigateur : profil » séparées par navigateur ;
/// - Nautilus (GNOME) : scripts $XDG_DATA_HOME/nautilus/scripts/BrowserRouter/&lt;Navigateur&gt;/&lt;profil&gt;, un dossier
///   par sous-menu, sous « Scripts » ; ordre alphabétique imposé par Nautilus.
/// Seuls ces fichiers sont écrits, chacun marqué par <see cref="Marker"/> : la suppression ne touche qu'eux.
/// Contenu et chemins : fonctions pures, testées sur tout OS ; écriture et suppression réservées à Linux.
/// </summary>
internal static class FileManagerMenu
{
    /// <summary>Ligne de commentaire de chaque fichier généré : seuls les fichiers qui la portent sont supprimés.</summary>
    public const string Marker = "# browserrouter --add-context-menu : fichier généré, relancer la commande pour le mettre à jour.";

    public const string DolphinFileName = "browserrouter.desktop";
    public const string NautilusFolderName = "BrowserRouter";
    public const string Title = "BrowserRouter";

    /// <summary>
    /// Fichiers proposés par Dolphin : exécutables ELF (PIE : x-pie-executable, ou x-sharedlib selon la version de
    /// shared-mime-info), scripts, et lanceurs .desktop.
    /// </summary>
    public static readonly string[] DolphinMimeTypes =
    [
        "application/x-executable", "application/x-pie-executable", "application/x-sharedlib",
        "application/x-shellscript", "application/x-desktop",
    ];

    public static string DolphinDirectory(PlatformPaths.LinuxEnvironment environment) =>
        environment.DataDirectory.TrimEnd('/') + "/kio/servicemenus";

    public static string NautilusDirectory(PlatformPaths.LinuxEnvironment environment) =>
        environment.DataDirectory.TrimEnd('/') + "/nautilus/scripts/" + NautilusFolderName;

    /// <summary>
    /// Arborescence : un sous-menu par navigateur (dernier profil, navigation privée, profils), puis « Aucune
    /// règle ». Sont écartés : un navigateur vide, qui commence par '-' ou avec un caractère de contrôle, et un
    /// profil avec un caractère de contrôle (comme sous Windows). '%' reste permis : doublé dans Exec, sans effet
    /// dans un script.
    /// </summary>
    public static List<FileManagerMenuGroup> BuildGroups(IEnumerable<ContextMenuBrowser> browsers)
    {
        var groups = new List<FileManagerMenuGroup>();
        foreach (ContextMenuBrowser browser in browsers)
        {
            string name = browser.Browser.Name;
            if (!IsSafeArgument(name) || name.StartsWith('-'))
                continue;
            var entries = new List<FileManagerMenuEntry>
            {
                new(ContextMenu.LastProfileLabel, [name]),
                new(ContextMenu.PrivateLabel(browser.Browser.Type), [name, "--incognito"]),
            };
            foreach (ContextMenuProfile profile in browser.Profiles)
            {
                if (IsSafeArgument(profile.Name))
                    entries.Add(new(profile.Label, [name, "--profile", profile.Name]));
            }
            groups.Add(new FileManagerMenuGroup(ContextMenu.DisplayName(name), entries));
        }
        groups.Add(new FileManagerMenuGroup(ContextMenu.NoRuleLabel, [], ["--none"]));
        return groups;
    }

    /// <summary>Non vide, sans caractère de contrôle (saut de ligne : impossible dans Exec ou un nom de fichier).</summary>
    public static bool IsSafeArgument(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    // ---- Dolphin ----

    /// <summary>
    /// Service menu Dolphin : un seul sous-menu « BrowserRouter » au premier niveau (X-KDE-Priority=TopLevel),
    /// entrées « Navigateur : libellé », séparateur entre navigateurs. Identifiants d'action numérotés (a000…) :
    /// un nom de profil n'en devient jamais un.
    /// </summary>
    public static string DolphinContent(string exePath, IReadOnlyList<FileManagerMenuGroup> groups)
    {
        var actions = new StringBuilder();
        var ids = new List<string>();
        int index = 0;
        foreach (FileManagerMenuGroup group in groups)
        {
            if (ids.Count > 0)
                ids.Add("_SEPARATOR_");
            IEnumerable<(string Label, IReadOnlyList<string> Arguments)> items = group.Entries.Count == 0
                ? [(group.Label, group.Arguments ?? [])]
                : group.Entries.Select(e => ($"{group.Label} : {e.Label}", e.Arguments));
            foreach ((string label, IReadOnlyList<string> arguments) in items)
            {
                string id = "a" + index++.ToString("D3", System.Globalization.CultureInfo.InvariantCulture);
                ids.Add(id);
                actions.Append('\n')
                    .Append("[Desktop Action ").Append(id).Append("]\n")
                    .Append("Name=").Append(DesktopString(label)).Append('\n')
                    .Append("Exec=").Append(DolphinExec(exePath, arguments)).Append('\n');
            }
        }

        return new StringBuilder()
            .Append(Marker).Append('\n')
            .Append("[Desktop Entry]\n")
            .Append("Type=Service\n")
            .Append("X-KDE-ServiceTypes=KonqPopupMenu/Plugin\n")
            .Append("MimeType=").AppendJoin("", DolphinMimeTypes.Select(m => m + ";")).Append('\n')
            .Append("Actions=").AppendJoin("", ids.Select(id => id + ";")).Append('\n')
            .Append("X-KDE-Submenu=").Append(Title).Append('\n')
            .Append("X-KDE-Priority=TopLevel\n")
            .Append(actions)
            .ToString();
    }

    /// <summary>"&lt;exe&gt;" --set-app %f &lt;arguments&gt; : chaque argument échappé selon la clé Exec.</summary>
    /// <exception cref="ArgumentException">Chemin relatif, ou caractère de contrôle.</exception>
    public static string DolphinExec(string exePath, IReadOnlyList<string> arguments)
    {
        if (!exePath.StartsWith('/'))
            throw new ArgumentException($"Chemin absolu attendu : {exePath}");
        var exec = new StringBuilder(DesktopEntry.QuoteExecArgument(exePath)).Append(" --set-app %f");
        foreach (string argument in arguments)
            exec.Append(' ').Append(DesktopEntry.QuoteExecArgument(argument));
        return exec.ToString();
    }

    /// <summary>Valeur de type string / localestring : \ devient \\, un caractère de contrôle une espace.</summary>
    public static string DesktopString(string value) =>
        new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Replace("\\", "\\\\").Trim();

    // ---- Nautilus ----

    /// <summary>
    /// Scripts Nautilus : chemin relatif (sous BrowserRouter/) → contenu. Navigateur = dossier (sous-menu),
    /// entrée = script exécutable. Deux libellés identiques après nettoyage : le second reçoit « (2) ».
    /// </summary>
    public static List<KeyValuePair<string, string>> NautilusScripts(string exePath, IReadOnlyList<FileManagerMenuGroup> groups)
    {
        var scripts = new List<KeyValuePair<string, string>>();
        var topNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (FileManagerMenuGroup group in groups)
        {
            string top = Unique(FileNameFor(group.Label), topNames);
            if (group.Entries.Count == 0)
            {
                scripts.Add(new(top, NautilusScript(exePath, group.Arguments ?? [])));
                continue;
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (FileManagerMenuEntry entry in group.Entries)
                scripts.Add(new($"{top}/{Unique(FileNameFor(entry.Label), names)}", NautilusScript(exePath, entry.Arguments)));
        }
        return scripts;
    }

    /// <summary>
    /// Script sh : ne fait rien sans fichier sélectionné, sinon exec du routeur avec le premier (Nautilus le passe
    /// en argument, relatif au dossier courant ou absolu). Chaque argument entre apostrophes.
    /// </summary>
    public static string NautilusScript(string exePath, IReadOnlyList<string> arguments)
    {
        if (!exePath.StartsWith('/'))
            throw new ArgumentException($"Chemin absolu attendu : {exePath}");
        var script = new StringBuilder()
            .Append("#!/bin/sh\n")
            .Append(Marker).Append('\n')
            .Append("[ \"$#\" -ge 1 ] || exit 0\n")
            .Append("exec ").Append(ShellQuote(exePath)).Append(" --set-app \"$1\"");
        foreach (string argument in arguments)
            script.Append(' ').Append(ShellQuote(argument));
        return script.Append('\n').ToString();
    }

    /// <summary>Argument sh entre apostrophes : ' devient '\'' ; rien d'autre n'est interprété.</summary>
    /// <exception cref="ArgumentException">Caractère de contrôle.</exception>
    public static string ShellQuote(string value)
    {
        if (value.Any(char.IsControl))
            throw new ArgumentException($"Caractère de contrôle dans l'argument : {value}");
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    /// <summary>Nom de fichier affiché par Nautilus : '/' et caractères de contrôle remplacés, pas de '.' initial (caché).</summary>
    public static string FileNameFor(string label)
    {
        string name = new string(label.Select(c => c == '/' || char.IsControl(c) ? '-' : c).ToArray()).Trim();
        name = name.TrimStart('.');
        if (name.Length == 0)
            name = "-";
        while (Encoding.UTF8.GetByteCount(name) > 200) // NAME_MAX = 255 octets ; marge pour « (n) »
            name = name[..^1];
        return name;
    }

    private static string Unique(string name, HashSet<string> used)
    {
        string candidate = name;
        for (int n = 2; !used.Add(candidate); n++)
            candidate = $"{name} ({n})";
        return candidate;
    }

    // ---- Écriture (Linux) ----

    /// <summary>Gestionnaires de fichiers pris en charge.</summary>
    internal enum FileManager { Dolphin, Nautilus }

    /// <summary>Gestionnaires installés : commande dolphin / nautilus dans PATH.</summary>
    [SupportedOSPlatform("linux")]
    public static List<FileManager> Detect(PlatformPaths.LinuxEnvironment environment)
    {
        var found = new List<FileManager>();
        if (PlatformPaths.FindLinuxCommand("dolphin", environment) is not null)
            found.Add(FileManager.Dolphin);
        if (PlatformPaths.FindLinuxCommand("nautilus", environment) is not null)
            found.Add(FileManager.Nautilus);
        return found;
    }

    /// <summary>
    /// Crée ou rafraîchit le menu des gestionnaires donnés : l'ancien (des deux gestionnaires) est supprimé
    /// d'abord. Un fichier de même nom qui n'est pas à BrowserRouter n'est jamais remplacé : l'entrée est sautée.
    /// </summary>
    /// <returns>Chemins écrits.</returns>
    [SupportedOSPlatform("linux")]
    public static List<string> Install(PlatformPaths.LinuxEnvironment environment, string exePath,
        IReadOnlyList<FileManagerMenuGroup> groups, IReadOnlyCollection<FileManager> managers)
    {
        Remove(environment);
        var written = new List<string>();
        if (managers.Contains(FileManager.Dolphin))
        {
            string path = DolphinDirectory(environment) + "/" + DolphinFileName;
            if (WriteExecutable(path, DolphinContent(exePath, groups)))
                written.Add(path);
        }
        if (managers.Contains(FileManager.Nautilus))
        {
            string root = NautilusDirectory(environment);
            foreach ((string relative, string content) in NautilusScripts(exePath, groups))
            {
                string path = root + "/" + relative;
                if (WriteExecutable(path, content))
                    written.Add(path);
            }
        }
        return written;
    }

    /// <summary>
    /// Supprime seulement les fichiers marqués par <see cref="Marker"/> : le service menu Dolphin et les scripts
    /// sous nautilus/scripts/BrowserRouter, puis les dossiers de ce menu restés vides.
    /// </summary>
    /// <returns>Nombre de fichiers supprimés.</returns>
    public static int Remove(PlatformPaths.LinuxEnvironment environment)
    {
        int removed = 0;
        string dolphin = DolphinDirectory(environment) + "/" + DolphinFileName;
        if (IsOwnFile(dolphin))
        {
            File.Delete(dolphin);
            removed++;
        }

        string root = NautilusDirectory(environment);
        if (!Directory.Exists(root))
            return removed;
        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
        {
            if (IsOwnFile(file))
            {
                File.Delete(file);
                removed++;
            }
        }
        foreach (string directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length).Append(root))
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }
        return removed;
    }


    /// <summary>Fichier généré par BrowserRouter : le marqueur est sur l'une des deux premières lignes.</summary>
    internal static bool IsOwnFile(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            using var reader = new StreamReader(path);
            for (int i = 0; i < 2; i++)
            {
                if (reader.ReadLine() is not string line)
                    return false;
                if (line == Marker)
                    return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Fichier temporaire puis renommage, droits 0755 (Dolphin et Nautilus exigent le bit x).</summary>
    /// <returns>false si un fichier qui n'est pas à BrowserRouter occupe déjà ce chemin.</returns>
    [SupportedOSPlatform("linux")]
    private static bool WriteExecutable(string path, string content)
    {
        if (File.Exists(path) || Directory.Exists(path))
            return false;
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, $".browserrouter.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.Move(temp, path, overwrite: false);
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
        return true;
    }
}
