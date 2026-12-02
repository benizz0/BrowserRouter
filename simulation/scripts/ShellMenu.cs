// Classic context menu of a file, as Explorer builds it ("Show more options" on Windows 11).
// Loaded by run-scenarios.ps1 with Add-Type (Windows PowerShell 5.1, .NET Framework, STA thread).
// ASCII only.
//   ShellMenu.Dump(path)           -> one line per item, submenus indented by two spaces
//   ShellMenu.Has(path, labels)    -> true if the item at this label path exists
//   ShellMenu.Count(path, label)   -> number of top-level items with this label
//   ShellMenu.Invoke(path, labels) -> runs the item at this label path, e.g. BrowserRouter > Chrome > Default
//   ShellMenu.IsChecked(path, labels) -> true if the item at this label path has a check mark
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class ShellMenu
{
    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr eaten, out IntPtr pidl, IntPtr attributes);
        [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwnd, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref uint attributes);
        [PreserveSig] int GetUIObjectOf(IntPtr hwnd, uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref Guid riid, IntPtr reserved, out IntPtr ppv);
        [PreserveSig] int GetDisplayNameOf(IntPtr pidl, uint flags, IntPtr name);
        [PreserveSig] int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IntPtr pidlOut);
    }

    // IContextMenu2 = IContextMenu + HandleMenuMsg (needed to fill submenus built on WM_INITMENUPOPUP).
    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint flags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint type, IntPtr reserved, IntPtr name, uint cch);
        [PreserveSig] int HandleMenuMsg(uint msg, IntPtr wParam, IntPtr lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize;
        public int fMask;
        public IntPtr hwnd;
        public IntPtr lpVerb;
        public IntPtr lpParameters;
        public IntPtr lpDirectory;
        public int nShow;
        public int dwHotKey;
        public IntPtr hIcon;
        public IntPtr lpTitle;
        public IntPtr lpVerbW;
        public IntPtr lpParametersW;
        public IntPtr lpDirectoryW;
        public IntPtr lpTitleW;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MENUITEMINFO
    {
        public int cbSize;
        public uint fMask;
        public uint fType;
        public uint fState;
        public uint wID;
        public IntPtr hSubMenu;
        public IntPtr hbmpChecked;
        public IntPtr hbmpUnchecked;
        public IntPtr dwItemData;
        public IntPtr dwTypeData;
        public uint cch;
        public IntPtr hbmpItem;
    }

    private const uint IdFirst = 1, IdLast = 0x7FFF;
    private const uint CMF_NORMAL = 0x0;
    private const uint MIIM_STATE = 0x1, MFS_CHECKED = 0x8;
    private const uint MIIM_ID = 0x2, MIIM_SUBMENU = 0x4, MIIM_STRING = 0x40, MIIM_FTYPE = 0x100;
    private const uint MFT_SEPARATOR = 0x800;
    private const uint WM_INITMENUPOPUP = 0x117;
    private const int CMIC_MASK_FLAG_NO_UI = 0x400, CMIC_MASK_UNICODE = 0x4000, CMIC_MASK_NOASYNC = 0x100;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr pidlLast);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr menu);

    [DllImport("user32.dll")]
    private static extern int GetMenuItemCount(IntPtr menu);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMenuItemInfoW(IntPtr menu, uint item, bool byPosition, ref MENUITEMINFO info);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr ptr);

    private sealed class Item
    {
        public string Label;
        public uint Id;
        public bool Separator;
        public bool Checked;
        public List<Item> Children;
    }

    public static string Dump(string path)
    {
        var text = new StringBuilder();
        WithMenu(path, delegate (IContextMenu2 menu, List<Item> items) { Write(text, items, ""); });
        return text.ToString();
    }

    /// <summary>True if the item at this label path exists (labels compared without the '&amp;' accelerators).</summary>
    public static bool Has(string path, string[] labels)
    {
        bool found = false;
        WithMenu(path, delegate (IContextMenu2 menu, List<Item> items) { found = Find(items, labels, labels.Length) != null; });
        return found;
    }

    /// <summary>True if the item at this label path exists and has a check mark (MFS_CHECKED).</summary>
    public static bool IsChecked(string path, string[] labels)
    {
        bool isChecked = false;
        WithMenu(path, delegate (IContextMenu2 menu, List<Item> items)
        {
            Item found = Find(items, labels, labels.Length);
            isChecked = found != null && found.Checked;
        });
        return isChecked;
    }

    /// <summary>Number of top-level items with this label (a verb listed twice shows up twice).</summary>
    public static int Count(string path, string label)
    {
        int count = 0;
        WithMenu(path, delegate (IContextMenu2 menu, List<Item> items)
        {
            foreach (Item item in items)
            {
                if (!item.Separator && item.Label == label) count++;
            }
        });
        return count;
    }

    /// <summary>Runs the item at this label path, as a click would.</summary>
    public static void Invoke(string path, string[] labels)
    {
        WithMenu(path, delegate (IContextMenu2 menu, List<Item> items)
        {
            Item found = null;
            for (int depth = 1; depth <= labels.Length; depth++)
            {
                found = Find(items, labels, depth);
                if (found == null)
                    throw new InvalidOperationException("Menu item not found: " + string.Join(" > ", labels, 0, depth));
            }
            if (found.Children != null)
                throw new InvalidOperationException("Menu item is a submenu: " + string.Join(" > ", labels));

            var info = new CMINVOKECOMMANDINFOEX();
            info.cbSize = Marshal.SizeOf(typeof(CMINVOKECOMMANDINFOEX));
            info.fMask = CMIC_MASK_UNICODE | CMIC_MASK_FLAG_NO_UI | CMIC_MASK_NOASYNC;
            info.lpVerb = new IntPtr(found.Id - IdFirst);
            info.lpVerbW = new IntPtr(found.Id - IdFirst);
            info.nShow = 1;
            int hr = menu.InvokeCommand(ref info);
            if (hr != 0)
                throw new COMException("InvokeCommand failed", hr);
        });
    }

    /// <summary>Item at labels[0..depth-1], or null.</summary>
    private static Item Find(List<Item> items, string[] labels, int depth)
    {
        Item found = null;
        List<Item> level = items;
        for (int i = 0; i < depth; i++)
        {
            found = null;
            if (level != null)
            {
                foreach (Item item in level)
                {
                    if (!item.Separator && item.Label == labels[i]) { found = item; break; }
                }
            }
            if (found == null)
                return null;
            level = found.Children;
        }
        return found;
    }

    private static void WithMenu(string path, Action<IContextMenu2, List<Item>> action)
    {
        IntPtr pidl, folderPtr = IntPtr.Zero, menuPtr = IntPtr.Zero, hmenu = IntPtr.Zero;
        uint attributes;
        Check(SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out attributes), "SHParseDisplayName");
        try
        {
            Guid folderId = typeof(IShellFolder).GUID;
            IntPtr child;
            Check(SHBindToParent(pidl, ref folderId, out folderPtr, out child), "SHBindToParent");
            var folder = (IShellFolder)Marshal.GetObjectForIUnknown(folderPtr);
            Guid menuId = new Guid("000214E4-0000-0000-C000-000000000046"); // IContextMenu
            Check(folder.GetUIObjectOf(IntPtr.Zero, 1, new[] { child }, ref menuId, IntPtr.Zero, out menuPtr), "GetUIObjectOf");
            var menu = (IContextMenu2)Marshal.GetObjectForIUnknown(menuPtr);

            hmenu = CreatePopupMenu();
            int hr = menu.QueryContextMenu(hmenu, 0, IdFirst, IdLast, CMF_NORMAL);
            if (hr < 0)
                throw new COMException("QueryContextMenu failed", hr);
            action(menu, Read(menu, hmenu));
        }
        finally
        {
            if (hmenu != IntPtr.Zero) DestroyMenu(hmenu);
            if (menuPtr != IntPtr.Zero) Marshal.Release(menuPtr);
            if (folderPtr != IntPtr.Zero) Marshal.Release(folderPtr);
            CoTaskMemFree(pidl);
        }
    }

    private static List<Item> Read(IContextMenu2 menu, IntPtr hmenu)
    {
        var items = new List<Item>();
        int count = GetMenuItemCount(hmenu);
        for (int i = 0; i < count; i++)
        {
            var info = new MENUITEMINFO();
            info.cbSize = Marshal.SizeOf(typeof(MENUITEMINFO));
            info.fMask = MIIM_FTYPE | MIIM_ID | MIIM_SUBMENU | MIIM_STRING | MIIM_STATE;
            if (!GetMenuItemInfoW(hmenu, (uint)i, true, ref info))
                continue;
            IntPtr subMenu = info.hSubMenu; // the second call (string only) does not keep it
            var item = new Item { Id = info.wID, Separator = (info.fType & MFT_SEPARATOR) != 0, Checked = (info.fState & MFS_CHECKED) != 0, Label = "" };
            if (!item.Separator && info.cch > 0)
            {
                IntPtr buffer = Marshal.AllocHGlobal((int)(info.cch + 1) * 2);
                try
                {
                    info.cch++;
                    info.dwTypeData = buffer;
                    info.fMask = MIIM_STRING;
                    if (GetMenuItemInfoW(hmenu, (uint)i, true, ref info))
                        item.Label = StripAccelerators(Marshal.PtrToStringUni(buffer));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            if (subMenu != IntPtr.Zero)
            {
                // Submenus of registry verbs can be filled only when they are about to open.
                menu.HandleMenuMsg(WM_INITMENUPOPUP, subMenu, new IntPtr(i));
                item.Children = Read(menu, subMenu);
            }
            items.Add(item);
        }
        return items;
    }

    private static string StripAccelerators(string label)
    {
        return label.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");
    }

    private static void Write(StringBuilder text, List<Item> items, string indent)
    {
        foreach (Item item in items)
        {
            text.Append(indent).AppendLine(item.Separator ? "----" : item.Checked ? item.Label + "  [x]" : item.Label);
            if (item.Children != null)
                Write(text, item.Children, indent + "  ");
        }
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new COMException(what + " failed", hr);
    }
}
