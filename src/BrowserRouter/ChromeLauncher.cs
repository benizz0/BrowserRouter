using System.Diagnostics;

namespace BrowserRouter;

internal static class ChromeLauncher
{
    private const string ChromeRelativePath = @"Google\Chrome\Application\chrome.exe";

    public static string ResolveChromePath(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ChromeRelativePath),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), ChromeRelativePath),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ChromeRelativePath),
        ];
        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return string.IsNullOrWhiteSpace(configured) ? candidates[0] : configured;
    }

    /// <summary>
    /// --single-argument (comme le handler officiel de Chrome) : tout ce qui suit est UNE URL,
    /// jamais un flag. Empêche une "URL" du type --foo=bar d'injecter des options Chrome.
    /// </summary>
    /// <param name="incognito">Fenêtre de navigation privée (du profil donné, sinon du dernier utilisé).</param>
    /// <param name="incognitoFlag">--incognito (Chrome, Brave…) ou --inprivate (Edge).</param>
    public static ProcessStartInfo BuildStartInfo(string chromePath, string? profile, string? url, bool incognito = false,
        string incognitoFlag = "--incognito")
    {
        var startInfo = new ProcessStartInfo(chromePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(chromePath) ?? "",
        };
        if (!string.IsNullOrEmpty(profile))
            startInfo.ArgumentList.Add("--profile-directory=" + profile);
        if (incognito)
            startInfo.ArgumentList.Add(incognitoFlag);
        if (!string.IsNullOrEmpty(url))
        {
            startInfo.ArgumentList.Add("--single-argument");
            startInfo.ArgumentList.Add(url);
        }
        return startInfo;
    }

    /// <remarks>Jamais de ShellExecute sur l'URL : on est le navigateur par défaut, ça bouclerait.</remarks>
    public static void Launch(string chromePath, string? profile, string? url, bool incognito = false)
    {
        using Process? _ = Process.Start(BuildStartInfo(chromePath, profile, url, incognito));
    }
}
