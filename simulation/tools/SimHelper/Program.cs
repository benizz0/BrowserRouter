// SimHelper — outil de simulation pour BrowserRouter.
//
// Mode "appelant" (exe renommé Postman.exe, code.exe, ...) :
//   SimHelper.exe call --exec  <browserrouter.exe> <url>  lance le routeur en enfant direct (sans association Windows)
//   SimHelper.exe call --cmd   <browserrouter.exe> <url>  passe par cmd.exe /c (parent intermédiaire, étape 2)
//   SimHelper.exe call --shell <url>               ShellExecute(url) -> navigateur par défaut (étape 3, --register)
//   Linux (simulation/linux) :
//   SimHelper call --sh <browserrouter> <url>    passe par /bin/sh -c (parent intermédiaire)
//   SimHelper call --xdg-open <url>              xdg-open <url> -> .desktop par défaut (--register, étape 6c)
//   Le processus reste vivant pendant que le routeur lit son parent.
//
// Mode "faux Chrome" (tout autre appel, exe renommé chrome.exe) :
//   ajoute une ligne JSON { ts, exe, pid, args[] } dans %FAKECHROME_LOG% (défaut : %TEMP%\fakechrome.jsonl).

using System.Diagnostics;
using System.Text;
using System.Text.Json;

if (args.Length >= 2 && args[0] == "call")
    return Call(args[1], args[2..]);
return FakeChrome(args);

static int Call(string mode, string[] rest)
{
    switch (mode)
    {
        case "--exec" when rest.Length == 2:
        {
            var startInfo = new ProcessStartInfo(rest[0]) { UseShellExecute = false };
            startInfo.ArgumentList.Add(rest[1]);
            return WaitFor(Process.Start(startInfo));
        }
        case "--cmd" when rest.Length == 2:
        {
            // /s /c ""router" "url"" : les guillemets protègent les & de l'URL.
            var startInfo = new ProcessStartInfo("cmd.exe", $"/s /c \"\"{rest[0]}\" \"{rest[1]}\"\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            return WaitFor(Process.Start(startInfo));
        }
        case "--sh" when rest.Length == 2:
        {
            // "; exit $?" : sh ne remplace pas son processus par le routeur (exec implicite de la dernière commande).
            var startInfo = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            foreach (string arg in new[] { "-c", "\"$0\" \"$1\"; exit $?", rest[0], rest[1] })
                startInfo.ArgumentList.Add(arg);
            return WaitFor(Process.Start(startInfo));
        }
        case "--xdg-open" when rest.Length == 1:
        {
            var startInfo = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            startInfo.ArgumentList.Add(rest[0]);
            int exitCode = WaitFor(Process.Start(startInfo));
            Thread.Sleep(2000); // gio rend la main avant la fin du routeur : rester vivant pendant la résolution
            return exitCode;
        }
        case "--shell" when rest.Length == 1:
            Process.Start(new ProcessStartInfo(rest[0]) { UseShellExecute = true })?.Dispose();
            Thread.Sleep(5000); // le handler est lancé en asynchrone : rester vivant pendant la résolution
            return 0;
        default:
            return 2;
    }
}

static int WaitFor(Process? process)
{
    if (process is null)
        return 3;
    using (process)
    {
        return process.WaitForExit(15_000) ? process.ExitCode : 4;
    }
}

static int FakeChrome(string[] args)
{
    string logPath = Environment.GetEnvironmentVariable("FAKECHROME_LOG")
        ?? Path.Combine(Path.GetTempPath(), "fakechrome.jsonl");

    using var buffer = new MemoryStream();
    using (var writer = new Utf8JsonWriter(buffer))
    {
        writer.WriteStartObject();
        writer.WriteString("ts", DateTimeOffset.Now);
        writer.WriteString("exe", Environment.ProcessPath);
        writer.WriteNumber("pid", Environment.ProcessId);
        writer.WriteStartArray("args");
        foreach (string arg in args)
            writer.WriteStringValue(arg);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
    buffer.Write(Encoding.UTF8.GetBytes(Environment.NewLine));

    Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
    for (int attempt = 0; ; attempt++)
    {
        try
        {
            using var stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            buffer.WriteTo(stream);
            return 0;
        }
        catch (IOException) when (attempt < 10)
        {
            Thread.Sleep(20);
        }
    }
}
