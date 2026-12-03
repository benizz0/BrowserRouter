using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace BrowserRouter.Shell;

// Interfaces COM du shell, source-generated ([GeneratedComInterface], compatible Native AOT). Toutes en
// [PreserveSig] : chaque méthode renvoie elle-même son HRESULT et n'a jamais d'exception à traduire.
// Les IShellItemArray reçus restent des pointeurs bruts (ShellItems) : pas de RCW dans explorer.exe.

/// <summary>https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-iexplorercommand</summary>
[GeneratedComInterface]
[Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9")]
internal partial interface IExplorerCommand
{
    [PreserveSig] int GetTitle(nint itemArray, out nint name);
    [PreserveSig] int GetIcon(nint itemArray, out nint icon);
    [PreserveSig] int GetToolTip(nint itemArray, out nint infoTip);
    [PreserveSig] int GetCanonicalName(out Guid commandName);
    [PreserveSig] int GetState(nint itemArray, int okToBeSlow, out uint commandState);
    [PreserveSig] int Invoke(nint itemArray, nint bindContext);
    [PreserveSig] int GetFlags(out uint flags);
    [PreserveSig] int EnumSubCommands(out nint enumCommands);
}

/// <summary>https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ienumexplorercommand</summary>
[GeneratedComInterface]
[Guid("a88826f8-186f-4987-aade-ea0cef8fbfe8")]
internal unsafe partial interface IEnumExplorerCommand
{
    [PreserveSig] int Next(uint count, nint* commands, uint* fetched);
    [PreserveSig] int Skip(uint count);
    [PreserveSig] int Reset();
    [PreserveSig] int Clone(out nint enumCommands);
}

[GeneratedComInterface]
[Guid("00000001-0000-0000-C000-000000000046")]
internal unsafe partial interface IClassFactory
{
    [PreserveSig] int CreateInstance(nint outer, Guid* iid, nint* instance);
    [PreserveSig] int LockServer(int fLock);
}

internal static class HResult
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_POINTER = unchecked((int)0x80004003);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);
    public const int CLASS_E_CLASSNOTAVAILABLE = unchecked((int)0x80040111);
}

/// <summary>EXPCMDSTATE et EXPCMDFLAGS (shobjidl_core.h).</summary>
internal static class CommandBits
{
    public const uint StateEnabled = 0x0;
    public const uint StateHidden = 0x2;
    public const uint StateCheckBox = 0x4;
    public const uint StateChecked = 0x8;

    public const uint FlagDefault = 0x0;
    public const uint FlagHasSubCommands = 0x1;
    public const uint FlagSeparatorBefore = 0x20;
}

/// <summary>Lecture des éléments sélectionnés (IShellItemArray / IShellItem) par leur vtable.</summary>
internal static unsafe class ShellItems
{
    // Index dans la vtable (IUnknown occupe 0 à 2).
    private const int ArrayGetCount = 7;
    private const int ArrayGetItemAt = 8;
    private const int ItemGetDisplayName = 5;
    private const int SIGDN_FILESYSPATH = unchecked((int)0x80058000);

    /// <summary>Chemin du fichier si la sélection en contient exactement un, sinon null.</summary>
    public static string? SinglePath(nint itemArray)
    {
        if (itemArray == 0)
            return null;
        void** vtable = *(void***)itemArray;
        uint count;
        if (((delegate* unmanaged[Stdcall]<nint, uint*, int>)vtable[ArrayGetCount])(itemArray, &count) < 0 || count != 1)
            return null;

        nint item;
        if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)vtable[ArrayGetItemAt])(itemArray, 0, &item) < 0 || item == 0)
            return null;
        try
        {
            void** itemVtable = *(void***)item;
            char* name;
            if (((delegate* unmanaged[Stdcall]<nint, int, char**, int>)itemVtable[ItemGetDisplayName])(item, SIGDN_FILESYSPATH, &name) < 0
                || name == null)
                return null;
            try
            {
                return new string(name);
            }
            finally
            {
                Marshal.FreeCoTaskMem((nint)name);
            }
        }
        finally
        {
            Marshal.Release(item);
        }
    }
}
