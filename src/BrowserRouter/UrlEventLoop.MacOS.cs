using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace BrowserRouter;

/// <summary>
/// Réception des liens sous macOS. LaunchServices ne passe pas l'URL en argument : il lance BrowserRouter.app, puis
/// lui envoie l'Apple Event GURL, qui n'arrive qu'à une boucle NSApplication. La classe Objective-C du gestionnaire
/// est créée à l'exécution (pointeurs [UnmanagedCallersOnly]).
/// Rien ne reste en mémoire : le processus quitte peu après le dernier lien.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe class UrlEventLoop
{
    // FourCharCode (AERegistry.h, AEDataModel.h).
    private const uint GetUrlEvent = 0x4755524C;       // 'GURL', classe et identifiant
    private const uint DirectObject = 0x2D2D2D2D;      // '----'
    private const uint SenderPidAttribute = 0x73706964; // 'spid'
    private const uint ListType = 0x6C697374;          // 'list'

    /// <summary>Attente après un lien : "open -a app url1 url2" envoie deux événements séparés.</summary>
    private const double QuitDelaySeconds = 0.5;

    /// <summary>Application lancée sans lien (double-clic dans le Finder, commande sans argument).</summary>
    private const double IdleDelaySeconds = 10;

    private static Action<string, int> _route = static (_, _) => { };
    private static nint _handler;

    /// <summary>Boucle d'événements ; ne rend la main qu'en cas d'échec de l'initialisation (exception).</summary>
    /// <param name="route">Reçoit chaque URL et le PID de l'expéditeur (0 s'il est inconnu).</param>
    public static void Run(Action<string, int> route)
    {
        _route = route;
        ObjectiveC.LoadAppKit();
        ObjectiveC.objc_autoreleasePoolPush();
        nint application = ObjectiveC.Send(ObjectiveC.Class("NSApplication"), ObjectiveC.Selector("sharedApplication"));

        nint handlerClass = ObjectiveC.objc_allocateClassPair(ObjectiveC.Class("NSObject"), "BrowserRouterURLHandler", 0);
        nint handleSelector = ObjectiveC.Selector("handleGetURLEvent:withReplyEvent:");
        delegate* unmanaged<nint, nint, nint, nint, void> handle = &HandleGetUrl;
        delegate* unmanaged<nint, nint, nint, void> quit = &Quit;
        if (handlerClass == 0
            || ObjectiveC.class_addMethod(handlerClass, handleSelector, (nint)handle, "v@:@@") == 0
            || ObjectiveC.class_addMethod(handlerClass, ObjectiveC.Selector("quit:"), (nint)quit, "v@:@") == 0)
            throw new InvalidOperationException("Création du gestionnaire d'Apple Events impossible.");
        ObjectiveC.objc_registerClassPair(handlerClass);
        _handler = ObjectiveC.Send(ObjectiveC.Send(handlerClass, ObjectiveC.Selector("alloc")), ObjectiveC.Selector("init"));

        // Avant [NSApp run] : l'événement qui a lancé l'application est distribué par la boucle.
        nint manager = ObjectiveC.Send(ObjectiveC.Class("NSAppleEventManager"), ObjectiveC.Selector("sharedAppleEventManager"));
        ObjectiveC.SendSetEventHandler(manager, ObjectiveC.Selector("setEventHandler:andSelector:forEventClass:andEventID:"),
            _handler, handleSelector, GetUrlEvent, GetUrlEvent);

        QuitAfter(IdleDelaySeconds);
        ObjectiveC.Send(application, ObjectiveC.Selector("run"));
    }

    /// <summary>- (void)handleGetURLEvent:(NSAppleEventDescriptor*)event withReplyEvent:(NSAppleEventDescriptor*)reply</summary>
    [UnmanagedCallersOnly]
    private static void HandleGetUrl(nint self, nint selector, nint appleEvent, nint reply)
    {
        // Une exception ne doit pas traverser le code natif : le processus s'arrêterait.
        try
        {
            nint sender = ObjectiveC.Send(appleEvent, ObjectiveC.Selector("attributeDescriptorForKeyword:"), SenderPidAttribute);
            int senderPid = sender != 0 ? ObjectiveC.SendReturningInt32(sender, ObjectiveC.Selector("int32Value")) : 0;
            foreach (string url in ReadUrls(appleEvent))
                RouteSafely(url, senderPid);
        }
        catch
        {
            // Événement illisible : aucune URL à ouvrir.
        }
        finally
        {
            QuitAfter(QuitDelaySeconds);
        }
    }

    /// <summary>Un lien en échec (tous les replis de Program.Route épuisés) n'empêche pas d'ouvrir les suivants.</summary>
    private static void RouteSafely(string url, int senderPid)
    {
        try
        {
            _route(url, senderPid);
        }
        catch
        {
        }
    }

    /// <summary>Objet direct de l'événement : une chaîne, ou une liste de chaînes.</summary>
    private static List<string> ReadUrls(nint appleEvent)
    {
        var urls = new List<string>();
        nint direct = ObjectiveC.Send(appleEvent, ObjectiveC.Selector("paramDescriptorForKeyword:"), DirectObject);
        if (direct == 0)
            return urls;
        if (ObjectiveC.SendReturningUInt32(direct, ObjectiveC.Selector("descriptorType")) != ListType)
        {
            Add(direct);
            return urls;
        }
        nint count = ObjectiveC.Send(direct, ObjectiveC.Selector("numberOfItems"));
        for (nint i = 1; i <= count; i++) // listes d'Apple Events : à partir de 1
            Add(ObjectiveC.Send(direct, ObjectiveC.Selector("descriptorAtIndex:"), i));
        return urls;

        void Add(nint descriptor)
        {
            string? url = descriptor != 0
                ? ObjectiveC.ToManaged(ObjectiveC.Send(descriptor, ObjectiveC.Selector("stringValue")))
                : null;
            if (!string.IsNullOrEmpty(url))
                urls.Add(url);
        }
    }

    /// <summary>
    /// (Re)programme la fin du processus. Minuterie de la boucle principale, pas un autre thread : elle ne peut pas
    /// couper le traitement d'un lien.
    /// </summary>
    private static void QuitAfter(double seconds)
    {
        ObjectiveC.Send(ObjectiveC.Class("NSObject"), ObjectiveC.Selector("cancelPreviousPerformRequestsWithTarget:"), _handler);
        ObjectiveC.SendPerformAfterDelay(_handler, ObjectiveC.Selector("performSelector:withObject:afterDelay:"),
            ObjectiveC.Selector("quit:"), 0, seconds);
    }

    [UnmanagedCallersOnly]
    private static void Quit(nint self, nint selector, nint argument) => Environment.Exit(0);
}
