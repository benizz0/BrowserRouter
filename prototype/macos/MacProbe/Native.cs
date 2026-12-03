using System.Runtime.InteropServices;
using System.Text;

namespace MacProbe;

/// <summary>
/// Runtime Objective-C (libobjc) sans NuGet ni réflexion : compatible Native AOT.
/// objc_msgSend doit être appelé avec la signature exacte de la méthode visée (arm64) : une déclaration par forme.
/// </summary>
internal static unsafe partial class ObjC
{
    private const string Lib = "/usr/lib/libobjc.A.dylib";

    /// <summary>Charge AppKit (NSApplication, NSRunningApplication) et Foundation (NSAppleEventManager).</summary>
    public static void LoadAppKit() => NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");

    public static nint Class(string name)
    {
        nint cls = objc_getClass(name);
        return cls != 0 ? cls : throw new InvalidOperationException($"classe Objective-C introuvable : {name}");
    }

    public static nint Sel(string name) => sel_registerName(name);

    public static nint NSString(string value) => SendStr(Class("NSString"), Sel("stringWithUTF8String:"), value);

    public static string? ToManaged(nint nsString) =>
        nsString == 0 ? null : Marshal.PtrToStringUTF8(Send(nsString, Sel("UTF8String")));

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint objc_allocateClassPair(nint superclass, string name, nuint extraBytes);

    [LibraryImport(Lib)]
    public static partial void objc_registerClassPair(nint cls);

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte class_addMethod(nint cls, nint sel, nint imp, string types);

    [LibraryImport(Lib)]
    public static partial nint objc_autoreleasePoolPush();

    // id f(id, SEL)
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint Send(nint self, nint op);

    // id f(id, SEL, id)
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendPtr(nint self, nint op, nint arg);

    // id f(id, SEL, UInt32) : paramDescriptorForKeyword:, attributeDescriptorForKeyword:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendU32(nint self, nint op, uint arg);

    // id f(id, SEL, pid_t) : runningApplicationWithProcessIdentifier:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial nint SendI32(nint self, nint op, int arg);

    // id f(id, SEL, const char*) : stringWithUTF8String:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint SendStr(nint self, nint op, string arg);

    // UInt32 f(id, SEL) : descriptorType
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial uint SendRetU32(nint self, nint op);

    // SInt32 f(id, SEL) : int32Value
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial int SendRetI32(nint self, nint op);

    // BOOL f(id, SEL, id) : boolForKey:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial byte SendRetBool(nint self, nint op, nint arg);

    // void f(id, SEL, id, SEL, AEEventClass, AEEventID) : setEventHandler:andSelector:forEventClass:andEventID:
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")]
    public static partial void SendSetEventHandler(nint self, nint op, nint handler, nint selector, uint eventClass, uint eventId);
}

/// <summary>libproc (dans libSystem) : chemin et informations BSD d'un PID.</summary>
internal static unsafe partial class LibProc
{
    private const string Lib = "/usr/lib/libSystem.B.dylib";
    private const int PROC_PIDTBSDINFO = 3;
    private const int ProcBsdInfoSize = 136; // sizeof(struct proc_bsdinfo)

    [LibraryImport(Lib)]
    private static partial int proc_pidpath(int pid, byte* buffer, uint bufferSize);

    [LibraryImport(Lib)]
    private static partial int proc_pidinfo(int pid, int flavor, ulong arg, void* buffer, int bufferSize);

    public static string? Path(int pid)
    {
        byte* buffer = stackalloc byte[4096]; // PROC_PIDPATHINFO_MAXSIZE
        int length = proc_pidpath(pid, buffer, 4096);
        return length > 0 ? Encoding.UTF8.GetString(buffer, length) : null;
    }

    /// <summary>Parent, nom court et heure de démarrage (struct proc_bsdinfo, sys/proc_info.h).</summary>
    public static bool BsdInfo(int pid, out int parentPid, out string name, out double startUnixMs)
    {
        byte* info = stackalloc byte[ProcBsdInfoSize];
        parentPid = 0;
        name = "";
        startUnixMs = 0;
        if (proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, info, ProcBsdInfoSize) != ProcBsdInfoSize)
            return false;
        parentPid = *(int*)(info + 16);                                  // pbi_ppid
        name = CString(info + 64, 32);                                   // pbi_name
        if (name.Length == 0)
            name = CString(info + 48, 16);                               // pbi_comm
        ulong seconds = *(ulong*)(info + 120), micros = *(ulong*)(info + 128); // pbi_start_tvsec / tvusec
        startUnixMs = seconds * 1000.0 + micros / 1000.0;
        return true;
    }

    private static string CString(byte* start, int max)
    {
        var bytes = new ReadOnlySpan<byte>(start, max);
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }
}
