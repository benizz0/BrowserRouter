using System.Text;

namespace BrowserRouter;

/// <summary>Une ligne par appel dans router.log, rotation simple au-delà de 1 Mo.</summary>
internal static class Logger
{
    public const string FileName = "router.log";
    public const string RotatedFileName = "router.1.log";
    public const long MaxBytes = 1024 * 1024;
    public const int MaxUrlLength = 200;

    /// <summary>
    /// Ne garde que schéma + hôte + chemin : pas de query string, fragment ni user-info
    /// (codes / tokens OAuth). Pour les schémas non web, seul le schéma est loggé.
    /// </summary>
    public static string SanitizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "-";

        string text;
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            text = uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps
                ? $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}"
                : $"{uri.Scheme}:…";
        }
        else
        {
            int cut = url.IndexOfAny(['?', '#']);
            text = cut >= 0 ? url[..cut] : url;
        }

        text = OneLine(text);
        return text.Length > MaxUrlLength ? text[..MaxUrlLength] + "…" : text;
    }

    public static string Format(DateTimeOffset timestamp, IEnumerable<ProcessInfo> chain, string? url,
        RouteDecision decision, long elapsedMs, string? error)
    {
        // Plus proche d'abord : "cmd.exe(12) < Postman.exe(8)" = cmd lancé par Postman.
        string chainText = string.Join(" < ", chain);
        var line = new StringBuilder()
            .Append(timestamp.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"))
            .Append("\tchain=").Append(chainText.Length == 0 ? "-" : OneLine(chainText))
            .Append("\tcaller=").Append(decision.Caller is null ? "-" : OneLine(decision.Caller.ToString()))
            .Append("\turl=").Append(SanitizeUrl(url))
            .Append("\trule=").Append(decision.Reason)
            .Append("\tprofile=").Append(decision.Profile ?? "(none)")
            .Append("\tms=").Append(elapsedMs);
        if (error is not null)
            line.Append("\terror=").Append(OneLine(error));
        return line.ToString();
    }

    /// <summary>Ne lève jamais : le log ne doit pas empêcher l'ouverture du lien.</summary>
    public static void Append(string directory, string line)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            Rotate(path, Path.Combine(directory, RotatedFileName));

            byte[] bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    stream.Write(bytes);
                    return;
                }
                catch (IOException) when (attempt < 5)
                {
                    Thread.Sleep(15); // autre instance en train d'écrire (double clic)
                }
            }
        }
        catch
        {
            // ignoré volontairement
        }
    }

    private static void Rotate(string path, string rotatedPath)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length > MaxBytes)
                File.Move(path, rotatedPath, overwrite: true);
        }
        catch (IOException)
        {
            // une autre instance vient de tourner le fichier
        }
    }

    private static string OneLine(string text) =>
        text.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
}
