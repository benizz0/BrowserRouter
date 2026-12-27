using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace BrowserRouter;

/// <summary>
/// Runtime Objective-C, sans NuGet ni réflexion (compatible Native AOT). objc_msgSend doit être appelé avec la
/// signature exacte de la méthode visée (arm64) : une déclaration par forme.
/// </summary>
[SupportedOSPlatform("macos")]
internal static partial class ObjectiveC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    /// <summary>Charge AppKit (et Foundation) : à appeler avant <see cref="Class"/>. Sans effet s'il l'est déjà.</summary>
    public static void LoadAppKit() => NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");

    public static nint Class(string name)
    {
        nint cls = objc_getClass(name);
        return cls != 0 ? cls : throw new InvalidOperationException($"Classe Objective-C introuvable : {name}");
    }

    public static nint Selector(string name) => sel_registerName(name);

    public static nint String(string value) => Send(Class("NSString"), Selector("stringWithUTF8String:"), value);

    public static string? ToManaged(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Selector("UTF8String")));

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint objc_allocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(Lib)]
    public static partial void objc_registerClassPair(nint cls);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte class_addMethod(nint cls, nint selector, nint implementation, string types);

    [LibraryImport(Lib)]
    public static partial nint objc_autoreleasePoolPush();

    [LibraryImport(Lib)]
    public static partial void objc_autoreleasePoolPop(nint pool);

    // id f(id, SEL)
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint self, nint selector);

    // id f(id, SEL, id) ; aussi NSInteger (descriptorAtIndex:)
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint self, nint selector, nint argument);

    // id f(id, SEL, UInt32) : paramDescriptorForKeyword:, attributeDescriptorForKeyword:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint self, nint selector, uint argument);

    // id f(id, SEL, const char*) : stringWithUTF8String:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Send(nint self, nint selector, string argument);

    // UInt32 f(id, SEL) : descriptorType
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial uint SendReturningUInt32(nint self, nint selector);

    // SInt32 f(id, SEL) : int32Value
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial int SendReturningInt32(nint self, nint selector);

    // void f(id, SEL, id, SEL, AEEventClass, AEEventID) : setEventHandler:andSelector:forEventClass:andEventID:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial void SendSetEventHandler(nint self, nint selector, nint handler, nint handlerSelector,
        uint eventClass, uint eventId);

    // void f(id, SEL, SEL, id, NSTimeInterval) : performSelector:withObject:afterDelay:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial void SendPerformAfterDelay(nint self, nint selector, nint performed, nint argument, double delay);
}

/// <summary>libproc (dans libSystem) : chemin et parent d'un processus.</summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class LibProc
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";
    private const int MaxPathSize = 4096; // PROC_PIDPATHINFO_MAXSIZE

    // PROC_PIDT_SHORTBSDINFO, et non PROC_PIDTBSDINFO : lisible aussi pour un processus d'un autre utilisateur
    // (login, entre Terminal et le shell, appartient à root).
    private const int ShortBsdInfo = 13;
    private const int ShortBsdInfoSize = 64; // sizeof(struct proc_bsdshortinfo)

    [LibraryImport(Lib)]
    private static partial int proc_pidpath(int pid, byte* buffer, uint bufferSize);

    [LibraryImport(Lib)]
    private static partial int proc_pidinfo(int pid, int flavor, ulong argument, void* buffer, int bufferSize);

    /// <summary>Chemin de l'exécutable ; null si le processus est terminé ou illisible.</summary>
    public static string? Path(int pid)
    {
        byte* buffer = stackalloc byte[MaxPathSize];
        int length = proc_pidpath(pid, buffer, MaxPathSize);
        return length > 0 ? Encoding.UTF8.GetString(buffer, length) : null;
    }

    /// <summary>PID parent et nom court (16 octets au plus) ; false si le processus est terminé.</summary>
    public static bool TryGetInfo(int pid, out int parentPid, out string name)
    {
        byte* info = stackalloc byte[ShortBsdInfoSize];
        if (proc_pidinfo(pid, ShortBsdInfo, 0, info, ShortBsdInfoSize) != ShortBsdInfoSize)
        {
            parentPid = 0;
            name = "";
            return false;
        }
        parentPid = *(int*)(info + 4);                    // pbsi_ppid
        var comm = new ReadOnlySpan<byte>(info + 16, 16); // pbsi_comm
        int end = comm.IndexOf((byte)0);
        name = Encoding.UTF8.GetString(end < 0 ? comm : comm[..end]);
        return true;
    }
}

/// <summary>LaunchServices : enregistrement du bundle et choix du navigateur par défaut.</summary>
[SupportedOSPlatform("macos")]
internal static partial class LaunchServices
{
    private const string Lib = "/System/Library/Frameworks/CoreServices.framework/CoreServices";

    /// <param name="url">CFURLRef du bundle (NSURL accepté : même type).</param>
    [LibraryImport(Lib)]
    public static partial int LSRegisterURL(nint url, byte update);

    /// <param name="scheme">CFStringRef (NSString accepté : même type).</param>
    [LibraryImport(Lib)]
    public static partial int LSSetDefaultHandlerForURLScheme(nint scheme, nint bundleIdentifier);
}
