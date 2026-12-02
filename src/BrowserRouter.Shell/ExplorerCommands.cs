using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32;

namespace BrowserRouter.Shell;

// Code exécuté dans explorer.exe : chaque méthode est rapide (registre + config.json, pas de réseau),
// n'écrit rien, ne laisse jamais passer d'exception (HRESULT d'erreur à la place) et ne lance un processus
// que dans Invoke, sur un clic de l'utilisateur.

/// <summary>Conversion objet managé → pointeur d'interface COM (vtables générées par [GeneratedComClass]).</summary>
internal static unsafe class Com
{
    public static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IClassFactory = new("00000001-0000-0000-C000-000000000046");
    public static readonly Guid IExplorerCommand = new("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9");
    public static readonly Guid IEnumExplorerCommand = new("a88826f8-186f-4987-aade-ea0cef8fbfe8");

    private static readonly StrategyBasedComWrappers Wrappers = new();

    public static int QueryInterface(object instance, Guid iid, nint* result)
    {
        if (result == null)
            return HResult.E_POINTER;
        *result = 0;
        nint unknown = Wrappers.GetOrCreateComInterfaceForObject(instance, CreateComInterfaceFlags.None);
        try
        {
            int hr = Marshal.QueryInterface(unknown, in iid, out nint pointer);
            *result = pointer;
            return hr;
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }

    public static nint Interface(object instance, Guid iid)
    {
        nint pointer;
        return QueryInterface(instance, iid, &pointer) >= 0 ? pointer : 0;
    }

    /// <summary>Chaîne allouée avec CoTaskMemAlloc : l'appelant (le shell) la libère.</summary>
    public static int String(string value, out nint result)
    {
        result = Marshal.StringToCoTaskMemUni(value);
        return HResult.S_OK;
    }
}

/// <summary>
/// Liste lue dans le registre à l'ouverture du menu (EnumSubCommands), partagée par les sous-commandes.
/// L'entrée cochée est calculée une fois par fichier cliqué.
/// </summary>
internal sealed class MenuSession(string exe, IReadOnlyList<ModernMenuEntry> entries)
{
    private readonly object _lock = new();
    private string? _path;
    private int _checkedIndex = -1;

    public string Exe { get; } = exe;
    public IReadOnlyList<ModernMenuEntry> Entries { get; } = entries;

    public int CheckedIndex(string path)
    {
        lock (_lock)
        {
            if (!string.Equals(path, _path, StringComparison.OrdinalIgnoreCase))
            {
                _checkedIndex = ModernContextMenu.FindCheckedIndex(Entries, ConfigLoader.DefaultDirectory, path);
                _path = path;
            }
            return _checkedIndex;
        }
    }
}

/// <summary>Entrée « BrowserRouter » du menu : visible pour un seul .exe ou .lnk, si la liste existe.</summary>
[GeneratedComClass]
internal sealed partial class RootCommand : IExplorerCommand
{
    public int GetTitle(nint itemArray, out nint name) => Com.String(Registration.AppName, out name);

    public int GetIcon(nint itemArray, out nint icon)
    {
        icon = 0;
        try
        {
            (string? exe, _) = ModernContextMenu.Read(Registry.CurrentUser);
            return exe is null ? HResult.E_NOTIMPL : Com.String(Registration.IconReference(exe), out icon);
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    public int GetToolTip(nint itemArray, out nint infoTip)
    {
        infoTip = 0;
        return HResult.E_NOTIMPL;
    }

    public int GetCanonicalName(out Guid commandName)
    {
        commandName = new Guid(ModernContextMenu.ClassId);
        return HResult.S_OK;
    }

    public int GetState(nint itemArray, int okToBeSlow, out uint commandState)
    {
        commandState = CommandBits.StateHidden;
        try
        {
            if (ModernContextMenu.IsApplicationFile(ShellItems.SinglePath(itemArray))
                && ModernContextMenu.IsInstalled(Registry.CurrentUser))
                commandState = CommandBits.StateEnabled;
            return HResult.S_OK;
        }
        catch
        {
            return HResult.S_OK;
        }
    }

    public int Invoke(nint itemArray, nint bindContext) => HResult.E_NOTIMPL;

    public int GetFlags(out uint flags)
    {
        flags = CommandBits.FlagHasSubCommands;
        return HResult.S_OK;
    }

    public unsafe int EnumSubCommands(out nint enumCommands)
    {
        enumCommands = 0;
        try
        {
            (string? exe, List<ModernMenuEntry> entries) = ModernContextMenu.Read(Registry.CurrentUser);
            var commands = new List<IExplorerCommand>();
            if (exe is not null)
            {
                var session = new MenuSession(exe, entries);
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].SeparatorBefore)
                        commands.Add(new SeparatorCommand());
                    commands.Add(new EntryCommand(session, i));
                }
            }
            enumCommands = Com.Interface(new CommandEnumerator(commands.ToArray(), 0), Com.IEnumExplorerCommand);
            return enumCommands == 0 ? HResult.E_FAIL : HResult.S_OK;
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }
}

/// <summary>Une cible : coche si c'est la cible actuelle de l'application, clic = browserrouter --set-app.</summary>
[GeneratedComClass]
internal sealed partial class EntryCommand(MenuSession session, int index) : IExplorerCommand
{
    private ModernMenuEntry Entry => session.Entries[index];

    public int GetTitle(nint itemArray, out nint name) => Com.String(Entry.Label, out name);

    public int GetIcon(nint itemArray, out nint icon)
    {
        icon = 0;
        return Entry.Icon is null ? HResult.E_NOTIMPL : Com.String(Entry.Icon, out icon);
    }

    public int GetToolTip(nint itemArray, out nint infoTip)
    {
        infoTip = 0;
        return HResult.E_NOTIMPL;
    }

    public int GetCanonicalName(out Guid commandName)
    {
        commandName = Guid.Empty;
        return HResult.S_OK;
    }

    public int GetState(nint itemArray, int okToBeSlow, out uint commandState)
    {
        commandState = CommandBits.StateEnabled;
        try
        {
            string? path = ShellItems.SinglePath(itemArray);
            if (path is not null && session.CheckedIndex(path) == index)
                commandState = CommandBits.StateCheckBox | CommandBits.StateChecked;
            return HResult.S_OK;
        }
        catch
        {
            return HResult.S_OK;
        }
    }

    public int Invoke(nint itemArray, nint bindContext)
    {
        try
        {
            string? path = ShellItems.SinglePath(itemArray);
            if (path is null)
                return HResult.E_FAIL;
            var startInfo = new ProcessStartInfo(session.Exe) { UseShellExecute = false };
            foreach (string argument in ModernContextMenu.SetAppArguments(Entry, path))
                startInfo.ArgumentList.Add(argument);
            Process.Start(startInfo)?.Dispose();
            return HResult.S_OK;
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    public int GetFlags(out uint flags)
    {
        flags = CommandBits.FlagDefault;
        return HResult.S_OK;
    }

    public int EnumSubCommands(out nint enumCommands)
    {
        enumCommands = 0;
        return HResult.E_NOTIMPL;
    }
}

[GeneratedComClass]
internal sealed partial class SeparatorCommand : IExplorerCommand
{
    public int GetTitle(nint itemArray, out nint name) => Com.String("", out name);

    public int GetIcon(nint itemArray, out nint icon)
    {
        icon = 0;
        return HResult.E_NOTIMPL;
    }

    public int GetToolTip(nint itemArray, out nint infoTip)
    {
        infoTip = 0;
        return HResult.E_NOTIMPL;
    }

    public int GetCanonicalName(out Guid commandName)
    {
        commandName = Guid.Empty;
        return HResult.S_OK;
    }

    public int GetState(nint itemArray, int okToBeSlow, out uint commandState)
    {
        commandState = CommandBits.StateEnabled;
        return HResult.S_OK;
    }

    public int Invoke(nint itemArray, nint bindContext) => HResult.E_NOTIMPL;

    public int GetFlags(out uint flags)
    {
        flags = CommandBits.FlagIsSeparator;
        return HResult.S_OK;
    }

    public int EnumSubCommands(out nint enumCommands)
    {
        enumCommands = 0;
        return HResult.E_NOTIMPL;
    }
}

[GeneratedComClass]
internal sealed unsafe partial class CommandEnumerator(IExplorerCommand[] commands, int position) : IEnumExplorerCommand
{
    private int _position = position;

    public int Next(uint count, nint* result, uint* fetched)
    {
        if (result == null)
            return HResult.E_POINTER;
        try
        {
            uint n = 0;
            while (n < count && _position < commands.Length)
            {
                nint pointer = Com.Interface(commands[_position], Com.IExplorerCommand);
                if (pointer == 0)
                    break;
                result[n++] = pointer;
                _position++;
            }
            if (fetched != null)
                *fetched = n;
            return n == count ? HResult.S_OK : HResult.S_FALSE;
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    public int Skip(uint count)
    {
        _position = (int)Math.Min((long)commands.Length, _position + (long)count);
        return _position < commands.Length ? HResult.S_OK : HResult.S_FALSE;
    }

    public int Reset()
    {
        _position = 0;
        return HResult.S_OK;
    }

    public int Clone(out nint enumCommands)
    {
        enumCommands = Com.Interface(new CommandEnumerator(commands, _position), Com.IEnumExplorerCommand);
        return enumCommands == 0 ? HResult.E_FAIL : HResult.S_OK;
    }
}

[GeneratedComClass]
internal sealed unsafe partial class ClassFactory : IClassFactory
{
    public int CreateInstance(nint outer, Guid* iid, nint* instance)
    {
        if (instance == null || iid == null)
            return HResult.E_POINTER;
        *instance = 0;
        if (outer != 0)
            return HResult.CLASS_E_NOAGGREGATION;
        try
        {
            return Com.QueryInterface(new RootCommand(), *iid, instance);
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    public int LockServer(int fLock) => HResult.S_OK;
}

/// <summary>Points d'entrée de la DLL COM (exportés par Native AOT).</summary>
internal static unsafe class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "DllGetClassObject")]
    public static int DllGetClassObject(Guid* classId, Guid* iid, nint* result)
    {
        if (result == null || classId == null || iid == null)
            return HResult.E_POINTER;
        *result = 0;
        try
        {
            return *classId == new Guid(ModernContextMenu.ClassId)
                ? Com.QueryInterface(new ClassFactory(), *iid, result)
                : HResult.CLASS_E_CLASSNOTAVAILABLE;
        }
        catch
        {
            return HResult.E_FAIL;
        }
    }

    /// <summary>Une DLL Native AOT ne peut pas être déchargée : toujours S_FALSE.</summary>
    [UnmanagedCallersOnly(EntryPoint = "DllCanUnloadNow")]
    public static int DllCanUnloadNow() => HResult.S_FALSE;
}
