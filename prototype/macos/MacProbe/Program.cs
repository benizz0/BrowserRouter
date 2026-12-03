using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

[assembly: SupportedOSPlatform("macos")]

namespace MacProbe;

/// <summary>
/// Sonde macOS (étape 7a, prototype, issue #15). Ce n'est pas le routeur : elle ne choisit rien et écrit un journal
/// à chaque lien reçu (~/Library/Logs/BrowserRouterProbe/probe.jsonl), ce que le routeur ne fera jamais.
/// Elle répond aux questions du prototype : l'Apple Event GURL arrive-t-il dans une boucle Cocoa pilotée en C#
/// Native AOT, que donne keySenderPIDAttr, combien de temps entre l'envoi et l'événement, à froid et en résident.
/// Réglages (defaults write local.browserrouter.probe …) :
///   Resident (bool)               : reste lancé après un événement (sinon quitte 0,5 s après le dernier) ;
///   IdleTimeout (int, secondes)   : quitte après ce délai sans événement (15 s, 600 s en résident) ;
///   ForwardExecutable (string)    : binaire de navigateur à lancer avec l'URL (pour garder des clics utilisables) ;
///   ForwardArguments (string[])   : arguments placés avant l'URL (ex. --profile-directory=Default --single-argument).
/// </summary>
internal static unsafe class Program
{
    // FourCharCode des Apple Events (AERegistry.h, AEDataModel.h).
    private const uint kInternetEventClass = 0x4755524C;      // 'GURL'
    private const uint kAEGetURL = 0x4755524C;                // 'GURL'
    private const uint keyDirectObject = 0x2D2D2D2D;          // '----'
    private const uint keySenderPIDAttr = 0x73706964;         // 'spid'
    private const uint keyOriginalAddressAttr = 0x66726F6D;   // 'from'
    private const uint keyAddressAttr = 0x61646472;           // 'addr'
    private const uint typeAEList = 0x6C697374;               // 'list'

    private static readonly object Gate = new();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static string logPath = "";
    private static bool resident;
    private static double idleTimeoutMs;
    private static string? forwardExecutable;
    private static string[] forwardArguments = [];
    private static int eventCount;
    private static int activeHandlers; // événements en cours de traitement : le chien de garde attend
    private static double lastActivityMs;

    private static int Main(string[] args)
    {
        double mainUnixMs = NowUnixMs();
        if (!OperatingSystem.IsMacOS())
        {
            Console.Error.WriteLine("BrowserRouterProbe : macOS uniquement.");
            return 1;
        }

        // Mode console : décrire un PID et ses parents (vérifications à la main sur un Mac).
        if (args.Length == 2 && args[0] == "--describe" && int.TryParse(args[1], out int describePid))
        {
            // Chain interroge NSRunningApplication (AppKit, chargé dynamiquement).
            ObjC.LoadAppKit();
            ObjC.objc_autoreleasePoolPush();
            Console.WriteLine(Json.Array(Chain(describePid)));
            return 0;
        }

        string home = Environment.GetEnvironmentVariable("HOME") ?? "/tmp";
        logPath = Path.Combine(home, "Library", "Logs", "BrowserRouterProbe", "probe.jsonl");

        try
        {
            ObjC.LoadAppKit();
            ObjC.objc_autoreleasePoolPush();
            ReadDefaults();

            nint app = ObjC.Send(ObjC.Class("NSApplication"), ObjC.Sel("sharedApplication"));

            // Classe Objective-C créée à l'exécution : une seule méthode, pointeur [UnmanagedCallersOnly].
            nint handlerClass = ObjC.objc_allocateClassPair(ObjC.Class("NSObject"), "BRProbeURLHandler", 0);
            nint handlerSelector = ObjC.Sel("handleGetURLEvent:withReplyEvent:");
            delegate* unmanaged<nint, nint, nint, nint, void> imp = &HandleGetUrl;
            if (handlerClass == 0 || ObjC.class_addMethod(handlerClass, handlerSelector, (nint)imp, "v@:@@") == 0)
                throw new InvalidOperationException("création de la classe BRProbeURLHandler impossible");
            ObjC.objc_registerClassPair(handlerClass);
            nint handler = ObjC.Send(ObjC.Send(handlerClass, ObjC.Sel("alloc")), ObjC.Sel("init"));

            // Enregistré avant [NSApp run] : l'événement qui a lancé l'app est distribué par la boucle.
            nint manager = ObjC.Send(ObjC.Class("NSAppleEventManager"), ObjC.Sel("sharedAppleEventManager"));
            ObjC.SendSetEventHandler(manager, ObjC.Sel("setEventHandler:andSelector:forEventClass:andEventID:"),
                handler, handlerSelector, kInternetEventClass, kAEGetURL);

            int pid = Environment.ProcessId;
            LibProc.BsdInfo(pid, out int parentPid, out _, out double execUnixMs);
            Log(new Json()
                .Add("kind", "launch")
                .Add("pid", pid)
                .Add("parentPid", parentPid)
                .Add("parentPath", LibProc.Path(parentPid))
                .Add("resident", resident)
                .Add("idleTimeoutMs", idleTimeoutMs)
                .Add("forwardExecutable", forwardExecutable)
                .Add("execUnixMs", execUnixMs)
                .Add("mainUnixMs", mainUnixMs)
                .Add("readyUnixMs", NowUnixMs()));

            lock (Gate)
                lastActivityMs = Clock.Elapsed.TotalMilliseconds;
            new Thread(Watchdog) { IsBackground = true, Name = "watchdog" }.Start();

            ObjC.Send(app, ObjC.Sel("run"));
            return 0;
        }
        catch (Exception e)
        {
            Log(new Json().Add("kind", "error").Add("where", "main").Add("message", e.ToString()));
            return 1;
        }
    }

    private static void ReadDefaults()
    {
        nint defaults = ObjC.Send(ObjC.Class("NSUserDefaults"), ObjC.Sel("standardUserDefaults"));
        resident = ObjC.SendRetBool(defaults, ObjC.Sel("boolForKey:"), ObjC.NSString("Resident")) != 0;
        long idle = ObjC.SendPtr(defaults, ObjC.Sel("integerForKey:"), ObjC.NSString("IdleTimeout"));
        idleTimeoutMs = (idle > 0 ? idle : resident ? 600 : 15) * 1000.0;
        forwardExecutable = ObjC.ToManaged(ObjC.SendPtr(defaults, ObjC.Sel("stringForKey:"), ObjC.NSString("ForwardExecutable")));
        nint array = ObjC.SendPtr(defaults, ObjC.Sel("stringArrayForKey:"), ObjC.NSString("ForwardArguments"));
        if (array != 0)
        {
            nint count = ObjC.Send(array, ObjC.Sel("count"));
            var list = new List<string>();
            for (nint i = 0; i < count; i++)
                list.Add(ObjC.ToManaged(ObjC.SendPtr(array, ObjC.Sel("objectAtIndex:"), i)) ?? "");
            forwardArguments = [.. list];
        }
    }

    /// <summary>- (void)handleGetURLEvent:(NSAppleEventDescriptor*)event withReplyEvent:(NSAppleEventDescriptor*)reply</summary>
    [UnmanagedCallersOnly]
    private static void HandleGetUrl(nint self, nint cmd, nint appleEvent, nint reply)
    {
        double eventUnixMs = NowUnixMs();
        try
        {
            int index;
            lock (Gate)
            {
                index = ++eventCount;
                activeHandlers++;
                lastActivityMs = Clock.Elapsed.TotalMilliseconds;
            }

            List<string> urls = ReadUrls(appleEvent);
            // Relais d'abord (comme le ferait le routeur), journal ensuite.
            string forward = Forward(urls);

            nint senderDescriptor = Attribute(appleEvent, keySenderPIDAttr);
            int senderPid = senderDescriptor != 0 ? ObjC.SendRetI32(senderDescriptor, ObjC.Sel("int32Value")) : 0;
            var json = new Json()
                .Add("kind", "event")
                .Add("pid", Environment.ProcessId)
                .Add("index", index)
                .Add("resident", resident)
                .Add("eventUnixMs", eventUnixMs)
                .AddRaw("urls", Json.Array(urls.Select(Json.Quote)))
                .Add("senderPid", senderPid)
                .AddRaw("senderChain", Json.Array(senderPid > 0 ? Chain(senderPid) : []))
                .AddRaw("from", DescribeDescriptor(Attribute(appleEvent, keyOriginalAddressAttr)))
                .AddRaw("addr", DescribeDescriptor(Attribute(appleEvent, keyAddressAttr)))
                .AddRaw("forward", forward);
            Log(json);
        }
        catch (Exception e)
        {
            Log(new Json().Add("kind", "error").Add("where", "event").Add("message", e.ToString()));
        }
        finally
        {
            // Le délai avant de quitter part de la fin du traitement (relais et journal compris).
            lock (Gate)
            {
                activeHandlers--;
                lastActivityMs = Clock.Elapsed.TotalMilliseconds;
            }
        }
    }

    private static nint Attribute(nint appleEvent, uint keyword) =>
        ObjC.SendU32(appleEvent, ObjC.Sel("attributeDescriptorForKeyword:"), keyword);

    /// <summary>Objet direct : une chaîne, ou une liste de chaînes (plusieurs URL dans un même événement).</summary>
    private static List<string> ReadUrls(nint appleEvent)
    {
        var urls = new List<string>();
        nint direct = ObjC.SendU32(appleEvent, ObjC.Sel("paramDescriptorForKeyword:"), keyDirectObject);
        if (direct == 0)
            return urls;
        if (ObjC.SendRetU32(direct, ObjC.Sel("descriptorType")) == typeAEList)
        {
            nint count = ObjC.Send(direct, ObjC.Sel("numberOfItems"));
            for (nint i = 1; i <= count; i++) // index Apple Event : à partir de 1
                AddString(ObjC.SendPtr(direct, ObjC.Sel("descriptorAtIndex:"), i));
        }
        else
        {
            AddString(direct);
        }
        return urls;

        void AddString(nint descriptor)
        {
            string? value = descriptor != 0 ? ObjC.ToManaged(ObjC.Send(descriptor, ObjC.Sel("stringValue"))) : null;
            if (value is not null)
                urls.Add(value);
        }
    }

    /// <summary>Type (FourCharCode) et valeur entière d'un attribut d'adresse ('kpid' : un PID).</summary>
    private static string DescribeDescriptor(nint descriptor)
    {
        if (descriptor == 0)
            return "null";
        uint type = ObjC.SendRetU32(descriptor, ObjC.Sel("descriptorType"));
        int value = ObjC.SendRetI32(descriptor, ObjC.Sel("int32Value"));
        return new Json().Add("type", FourCc(type)).Add("int32", value).ToString();
    }

    /// <summary>Le PID puis ses parents (5 au plus), avec chemin, nom, bundle id et heure de démarrage.</summary>
    private static List<string> Chain(int pid)
    {
        var chain = new List<string>();
        var seen = new HashSet<int>();
        while (pid > 0 && chain.Count < 6 && seen.Add(pid))
        {
            bool known = LibProc.BsdInfo(pid, out int parentPid, out string name, out double startUnixMs);
            var json = new Json()
                .Add("pid", pid)
                .Add("path", LibProc.Path(pid))
                .Add("name", known ? name : null)
                .Add("startUnixMs", known ? startUnixMs : 0);
            nint running = ObjC.SendI32(ObjC.Class("NSRunningApplication"),
                ObjC.Sel("runningApplicationWithProcessIdentifier:"), pid);
            if (running != 0)
            {
                json.Add("bundleId", ObjC.ToManaged(ObjC.Send(running, ObjC.Sel("bundleIdentifier"))))
                    .Add("appName", ObjC.ToManaged(ObjC.Send(running, ObjC.Sel("localizedName"))));
            }
            chain.Add(json.ToString());
            if (!known || pid == 1)
                break;
            pid = parentPid;
        }
        return chain;
    }

    /// <summary>Lance le navigateur configuré : arguments fixes puis l'URL, jamais par le shell (pas de open &lt;url&gt;).</summary>
    private static string Forward(List<string> urls)
    {
        if (string.IsNullOrEmpty(forwardExecutable) || urls.Count == 0)
            return "null";
        var results = new List<string>();
        foreach (string url in urls)
        {
            var json = new Json().Add("executable", forwardExecutable);
            try
            {
                var startInfo = new ProcessStartInfo(forwardExecutable) { UseShellExecute = false };
                foreach (string argument in forwardArguments)
                    startInfo.ArgumentList.Add(argument);
                startInfo.ArgumentList.Add(url);
                using Process? process = Process.Start(startInfo);
                json.Add("pid", process?.Id ?? 0).Add("startedUnixMs", NowUnixMs());
            }
            catch (Exception e)
            {
                json.Add("error", e.Message);
            }
            results.Add(json.ToString());
        }
        return Json.Array(results);
    }

    private static void Watchdog()
    {
        while (true)
        {
            Thread.Sleep(100);
            double idleMs;
            int count;
            lock (Gate)
            {
                if (activeHandlers > 0)
                    continue;
                idleMs = Clock.Elapsed.TotalMilliseconds - lastActivityMs;
                count = eventCount;
            }
            // Une même action peut envoyer plusieurs événements : courte attente avant de quitter.
            if (!resident && count > 0 && idleMs > 500)
                Quit("handled", count);
            if (idleMs > idleTimeoutMs)
                Quit("idle", count);
        }
    }

    private static void Quit(string reason, int count)
    {
        Log(new Json().Add("kind", "exit").Add("pid", Environment.ProcessId).Add("reason", reason)
            .Add("events", count).Add("exitUnixMs", NowUnixMs()));
        Environment.Exit(0);
    }

    private static void Log(Json json)
    {
        string line = json.ToString();
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath, line + "\n");
            }
            catch (IOException)
            {
                // Sonde : rien d'autre à faire si le journal est inaccessible.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static double NowUnixMs() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;

    private static string FourCc(uint code) =>
        new([(char)(code >> 24 & 0xFF), (char)(code >> 16 & 0xFF), (char)(code >> 8 & 0xFF), (char)(code & 0xFF)]);
}

/// <summary>Objet JSON minimal écrit à la main (pas de System.Text.Json : une ligne par événement suffit).</summary>
internal sealed class Json
{
    private readonly StringBuilder builder = new("{");
    private bool first = true;

    public Json Add(string key, string? value)
    {
        Key(key);
        builder.Append(value is null ? "null" : Quote(value));
        return this;
    }

    public Json Add(string key, long value)
    {
        Key(key).Append(value);
        return this;
    }

    public Json Add(string key, double value)
    {
        Key(key).Append(value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        return this;
    }

    public Json Add(string key, bool value)
    {
        Key(key).Append(value ? "true" : "false");
        return this;
    }

    public Json AddRaw(string key, string json)
    {
        Key(key).Append(json);
        return this;
    }

    public override string ToString() => builder + "}";

    public static string Array(IEnumerable<string> items) => "[" + string.Join(",", items) + "]";

    public static string Quote(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else
                        sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    private StringBuilder Key(string key)
    {
        if (!first)
            builder.Append(',');
        first = false;
        return builder.Append(Quote(key)).Append(':');
    }
}
