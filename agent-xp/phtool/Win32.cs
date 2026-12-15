using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Pcs7PhTool
{
    /// <summary>
    /// Win32 access to the common controls of another 32-bit process (tree view, list view, header, tab, status bar, menus).
    /// TVM_/LVM_/HDM_/TCM_ messages are not marshalled across processes: their structures live in memory allocated in the
    /// target process (VirtualAllocEx). Both processes are x86, so the structure layouts below are the 32-bit ones.
    /// </summary>
    internal static class Win32
    {
        public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr dlg, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, StringBuilder l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, StringBuilder l, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr GetMenu(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetMenuItemCount(IntPtr m);
        [DllImport("user32.dll")] public static extern uint GetMenuItemID(IntPtr m, int pos);
        [DllImport("user32.dll")] public static extern IntPtr GetSubMenu(IntPtr m, int pos);
        [DllImport("user32.dll")] public static extern uint GetMenuState(IntPtr m, uint id, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetMenuString(IntPtr m, uint id, StringBuilder sb, int max, uint flags);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetFocus();
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll")] public static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] private static extern IntPtr VirtualAllocEx(IntPtr p, IntPtr addr, uint size, uint type, uint protect);
        [DllImport("kernel32.dll")] private static extern bool VirtualFreeEx(IntPtr p, IntPtr addr, uint size, uint type);
        [DllImport("kernel32.dll")] private static extern bool WriteProcessMemory(IntPtr p, IntPtr addr, byte[] buf, uint size, out IntPtr written);
        [DllImport("kernel32.dll")] private static extern bool ReadProcessMemory(IntPtr p, IntPtr addr, byte[] buf, uint size, out IntPtr read);

        public const uint WM_SETTEXT = 0x000C, WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E, WM_CLOSE = 0x0010, WM_NULL = 0;
        public const uint WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_COMMAND = 0x0111, WM_INITMENUPOPUP = 0x0117, WM_INITMENU = 0x0116;
        public const uint WM_MDIACTIVATE = 0x0222, WM_MDIGETACTIVE = 0x0229;
        public const uint BM_CLICK = 0x00F5, BM_GETCHECK = 0x00F0;
        public const uint LB_GETCOUNT = 0x018B, LB_GETTEXT = 0x0189, LB_GETTEXTLEN = 0x018A;
        public const uint CB_GETCOUNT = 0x0146, CB_GETLBTEXT = 0x0148, CB_GETLBTEXTLEN = 0x0149, CB_GETCURSEL = 0x0147;
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public const uint GW_CHILD = 5, GW_HWNDNEXT = 2, GW_OWNER = 4;
        public const uint MF_BYPOSITION = 0x400, MF_GRAYED = 0x1, MF_DISABLED = 0x2, MF_POPUP = 0x10, MF_SEPARATOR = 0x800;
        public const int VK_RETURN = 0x0D, VK_ESCAPE = 0x1B, VK_RIGHT = 0x27, VK_F5 = 0x74;

        // tree view
        public const uint TV_FIRST = 0x1100;
        public const uint TVM_EXPAND = TV_FIRST + 2, TVM_GETNEXTITEM = TV_FIRST + 10, TVM_SELECTITEM = TV_FIRST + 11, TVM_GETITEMW = TV_FIRST + 62,
            TVM_ENSUREVISIBLE = TV_FIRST + 20, TVM_GETCOUNT = TV_FIRST + 5;
        public const int TVGN_ROOT = 0, TVGN_NEXT = 1, TVGN_CHILD = 4, TVGN_CARET = 9;
        public const int TVE_EXPAND = 2;
        public const uint TVIF_TEXT = 0x1, TVIF_STATE = 0x8, TVIF_CHILDREN = 0x40, TVIS_EXPANDED = 0x20;

        // list view / header / tab / status bar
        public const uint LVM_FIRST = 0x1000;
        public const uint LVM_GETITEMCOUNT = LVM_FIRST + 4, LVM_GETHEADER = LVM_FIRST + 31, LVM_SETITEMSTATE = LVM_FIRST + 43,
            LVM_GETITEMTEXTW = LVM_FIRST + 115, LVM_ENSUREVISIBLE = LVM_FIRST + 19, LVM_GETSELECTEDCOUNT = LVM_FIRST + 50,
            LVM_GETNEXTITEM = LVM_FIRST + 12;
        public const uint LVIS_FOCUSED = 1, LVIS_SELECTED = 2, LVNI_SELECTED = 2;
        public const uint HDM_GETITEMCOUNT = 0x1200, HDM_GETITEMW = 0x120B, HDI_TEXT = 0x2;
        public const uint TCM_GETITEMCOUNT = 0x1304, TCM_GETITEMW = 0x133C, TCM_SETCURFOCUS = 0x1330, TCM_GETCURSEL = 0x130B, TCIF_TEXT = 1;
        public const uint SB_GETTEXTW = 0x040D, SB_GETTEXTLENGTHW = 0x040C, SB_GETPARTS = 0x0406;

        public static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }

        /// <summary>WM_GETTEXT with a timeout (marshalled by the system across processes).</summary>
        public static string Text(IntPtr h)
        {
            if (SendMessageTimeout(h, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 3000, out var len) == IntPtr.Zero) return "";
            var sb = new StringBuilder(Math.Max(1, (int)len + 2));
            SendMessageTimeout(h, WM_GETTEXT, (IntPtr)sb.Capacity, sb, SMTO_ABORTIFHUNG, 3000, out _);
            return sb.ToString();
        }

        public static uint ProcessOf(IntPtr h) { GetWindowThreadProcessId(h, out var pid); return pid; }
        public static uint ThreadOf(IntPtr h) => GetWindowThreadProcessId(h, out _);

        public static string ProcessName(uint pid)
        {
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return "?"; }
        }

        public static List<IntPtr> TopWindows(bool visibleOnly = true)
        {
            var list = new List<IntPtr>();
            EnumWindows((h, _) => { if (!visibleOnly || IsWindowVisible(h)) list.Add(h); return true; }, IntPtr.Zero);
            return list;
        }

        public static List<IntPtr> Children(IntPtr parent)
        {
            var list = new List<IntPtr>();
            EnumChildWindows(parent, (h, _) => { list.Add(h); return true; }, IntPtr.Zero);
            return list;
        }

        /// <summary>True if the UI thread of the window answers within the timeout (not hung, not stuck in a long operation).</summary>
        public static bool Responsive(IntPtr h, uint ms = 2000) => SendMessageTimeout(h, WM_NULL, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, ms, out _) != IntPtr.Zero;

        /// <summary>Gives the keyboard focus to a control of another thread (temporarily attaching the input queues).</summary>
        public static bool FocusControl(IntPtr top, IntPtr control)
        {
            if (IsIconic(top)) ShowWindow(top, 9);
            BringToForeground(top);
            var me = GetCurrentThreadId();
            var them = ThreadOf(control);
            bool attached = AttachThreadInput(me, them, true);
            try { SetFocus(control); }
            finally { if (attached) AttachThreadInput(me, them, false); }
            return GetForegroundWindow() == top;
        }

        [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, UIntPtr extra);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>
        /// A real left click in the middle of a control, after bringing its top-level window to the foreground. Used where a
        /// dialog ignores posted messages (the OS compile wizard runs its page logic only on genuine button clicks).
        /// </summary>
        public static bool MouseClick(IntPtr top, IntPtr control)
        {
            BringToForeground(top);
            if (GetForegroundWindow() != top) return false;
            if (!GetWindowRect(control, out var r)) return false;
            SetCursorPos((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
            Sleep(100);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // left down
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // left up
            return true;
        }

        /// <summary>
        /// Makes a window the foreground window from a background process: attach to the current foreground thread and
        /// tap a key (the documented ways around the foreground lock), then SetForegroundWindow.
        /// </summary>
        public static void BringToForeground(IntPtr top)
        {
            if (GetForegroundWindow() == top) return;
            var me = GetCurrentThreadId();
            var fg = GetForegroundWindow();
            var fgThread = fg == IntPtr.Zero ? 0 : ThreadOf(fg);
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try
            {
                // a synthetic key makes this process the source of the last input (lifts the foreground lock);
                // F24 is unused by the applications involved (ALT would open a menu bar)
                keybd_event(0x87, 0, 0, UIntPtr.Zero);
                keybd_event(0x87, 0, 0x0002, UIntPtr.Zero);
                BringWindowToTop(top);
                SetForegroundWindow(top);
            }
            finally { if (attached) AttachThreadInput(me, fgThread, false); }
            Sleep(200);
        }

        public static void PostKey(IntPtr h, int vk)
        {
            PostMessage(h, WM_KEYDOWN, (IntPtr)vk, (IntPtr)1);
            PostMessage(h, WM_KEYUP, (IntPtr)vk, unchecked((IntPtr)(int)0xC0000001));
        }

        public static void Sleep(int ms) => Thread.Sleep(ms);

        public static string ListBoxItem(IntPtr lb, int i)
        {
            var len = (int)SendMessage(lb, LB_GETTEXTLEN, (IntPtr)i, IntPtr.Zero);
            if (len < 0) return "";
            var sb = new StringBuilder(len + 2);
            SendMessage(lb, LB_GETTEXT, (IntPtr)i, sb);
            return sb.ToString();
        }

        public static List<string> ListBoxItems(IntPtr lb)
        {
            var n = (int)SendMessage(lb, LB_GETCOUNT, IntPtr.Zero, IntPtr.Zero);
            var list = new List<string>();
            for (int i = 0; i < n; i++) list.Add(ListBoxItem(lb, i));
            return list;
        }

        public static List<string> ComboItems(IntPtr cb, out int selected)
        {
            var n = (int)SendMessage(cb, CB_GETCOUNT, IntPtr.Zero, IntPtr.Zero);
            selected = (int)SendMessage(cb, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
            var list = new List<string>();
            for (int i = 0; i < n; i++)
            {
                var len = (int)SendMessage(cb, CB_GETLBTEXTLEN, (IntPtr)i, IntPtr.Zero);
                var sb = new StringBuilder(Math.Max(len, 0) + 2);
                SendMessage(cb, CB_GETLBTEXT, (IntPtr)i, sb);
                list.Add(sb.ToString());
            }
            return list;
        }

        public static string NormalizeCaption(string s)
        {
            if (s == null) return "";
            var tab = s.IndexOf('\t');
            if (tab >= 0) s = s.Substring(0, tab);
            s = s.Replace("&", "").Trim();
            if (s.EndsWith("...")) s = s.Substring(0, s.Length - 3).TrimEnd();
            // dynamic menus number their items: "1 Hierarchy Folder"
            int k = 0;
            while (k < s.Length && char.IsDigit(s[k])) k++;
            if (k > 0 && k < s.Length && s[k] == ' ') s = s.Substring(k + 1);
            return s.Trim();
        }

        // ------------------------------------------------------------------ remote memory

        /// <summary>A buffer in the address space of another process.</summary>
        public sealed class Remote : IDisposable
        {
            private const uint Access = 0x0008 | 0x0010 | 0x0020 | 0x0400; // VM_OPERATION | VM_READ | VM_WRITE | QUERY_INFORMATION
            private readonly IntPtr _proc;
            public readonly IntPtr Address;
            public readonly uint Size;

            public Remote(IntPtr window, uint size)
            {
                _proc = OpenProcess(Access, false, ProcessOf(window));
                if (_proc == IntPtr.Zero) throw new InvalidOperationException("OpenProcess failed (error " + Marshal.GetLastWin32Error() + ")");
                Size = size;
                Address = VirtualAllocEx(_proc, IntPtr.Zero, size, 0x1000 | 0x2000, 0x04);
                if (Address == IntPtr.Zero) { CloseHandle(_proc); throw new InvalidOperationException("VirtualAllocEx failed"); }
            }

            public void Write(byte[] data, int offset = 0)
            {
                if (!WriteProcessMemory(_proc, (IntPtr)(Address.ToInt32() + offset), data, (uint)data.Length, out _))
                    throw new InvalidOperationException("WriteProcessMemory failed");
            }

            public byte[] Read(int offset, int count)
            {
                var buf = new byte[count];
                if (!ReadProcessMemory(_proc, (IntPtr)(Address.ToInt32() + offset), buf, (uint)count, out _))
                    throw new InvalidOperationException("ReadProcessMemory failed");
                return buf;
            }

            public string ReadString(int offset, int maxChars)
            {
                var b = Read(offset, maxChars * 2);
                var s = Encoding.Unicode.GetString(b);
                var z = s.IndexOf('\0');
                return z >= 0 ? s.Substring(0, z) : s;
            }

            public void Dispose()
            {
                VirtualFreeEx(_proc, Address, 0, 0x8000);
                CloseHandle(_proc);
            }
        }

        private static byte[] Ints(params int[] values)
        {
            var b = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++) BitConverter.GetBytes(values[i]).CopyTo(b, i * 4);
            return b;
        }

        private const int TextChars = 520;

        // ------------------------------------------------------------------ tree view

        public static IntPtr TreeNext(IntPtr tree, int flag, IntPtr item) => SendMessage(tree, TVM_GETNEXTITEM, (IntPtr)flag, item);

        public static List<IntPtr> TreeChildren(IntPtr tree, IntPtr item)
        {
            var list = new List<IntPtr>();
            var c = item == IntPtr.Zero ? TreeNext(tree, TVGN_ROOT, IntPtr.Zero) : TreeNext(tree, TVGN_CHILD, item);
            while (c != IntPtr.Zero) { list.Add(c); c = TreeNext(tree, TVGN_NEXT, c); }
            return list;
        }

        /// <summary>Text, state and children flag of a tree item. TVITEMW (x86) is 40 bytes.</summary>
        public static string TreeText(IntPtr tree, IntPtr item, out bool expanded, out bool hasChildren)
        {
            using (var r = new Remote(tree, 40 + TextChars * 2))
            {
                r.Write(Ints((int)(TVIF_TEXT | TVIF_STATE | TVIF_CHILDREN), item.ToInt32(), 0, (int)TVIS_EXPANDED, r.Address.ToInt32() + 40, TextChars, 0, 0, 0, 0));
                SendMessage(tree, TVM_GETITEMW, IntPtr.Zero, r.Address);
                var head = r.Read(0, 40);
                expanded = (BitConverter.ToInt32(head, 8) & TVIS_EXPANDED) != 0;
                hasChildren = BitConverter.ToInt32(head, 32) != 0;
                return r.ReadString(40, TextChars);
            }
        }

        public static string TreeText(IntPtr tree, IntPtr item) => TreeText(tree, item, out _, out _);

        public static IntPtr TreeSelected(IntPtr tree) => TreeNext(tree, TVGN_CARET, IntPtr.Zero);

        public static void TreeSelect(IntPtr tree, IntPtr item)
        {
            SendMessage(tree, TVM_SELECTITEM, (IntPtr)TVGN_CARET, item);
            SendMessage(tree, TVM_ENSUREVISIBLE, IntPtr.Zero, item);
        }

        // ------------------------------------------------------------------ list view

        public static int ListCount(IntPtr list) => (int)SendMessage(list, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);

        /// <summary>Column titles from the header control (header item i = list sub-item i).</summary>
        public static List<string> ListColumns(IntPtr list)
        {
            var header = SendMessage(list, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
            var cols = new List<string>();
            if (header == IntPtr.Zero) return cols;
            var n = (int)SendMessage(header, HDM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            using (var r = new Remote(header, 64 + TextChars * 2))
            {
                for (int i = 0; i < n; i++)
                {
                    var hd = new byte[48];
                    Ints((int)HDI_TEXT, 0, r.Address.ToInt32() + 64, 0, TextChars).CopyTo(hd, 0);
                    r.Write(hd);
                    r.Write(new byte[2], 64);
                    SendMessage(header, HDM_GETITEMW, (IntPtr)i, r.Address);
                    cols.Add(r.ReadString(64, TextChars));
                }
            }
            return cols;
        }

        public static string ListText(IntPtr list, int item, int sub)
        {
            using (var r = new Remote(list, 64 + TextChars * 2))
            {
                var lv = new byte[64];
                Ints(0, item, sub, 0, 0, r.Address.ToInt32() + 64, TextChars).CopyTo(lv, 0);
                r.Write(lv);
                r.Write(new byte[2], 64);
                SendMessage(list, LVM_GETITEMTEXTW, (IntPtr)item, r.Address);
                return r.ReadString(64, TextChars);
            }
        }

        /// <summary>All rows as column-title -> text.</summary>
        public static List<Dictionary<string, string>> ListRows(IntPtr list, out List<string> columns)
        {
            columns = ListColumns(list);
            var rows = new List<Dictionary<string, string>>();
            var n = ListCount(list);
            using (var r = new Remote(list, 64 + TextChars * 2))
            {
                for (int i = 0; i < n; i++)
                {
                    var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int c = 0; c < Math.Max(1, columns.Count); c++)
                    {
                        var lv = new byte[64];
                        Ints(0, i, c, 0, 0, r.Address.ToInt32() + 64, TextChars).CopyTo(lv, 0);
                        r.Write(lv);
                        r.Write(new byte[2], 64);
                        SendMessage(list, LVM_GETITEMTEXTW, (IntPtr)i, r.Address);
                        var key = c < columns.Count && columns[c].Length > 0 ? columns[c] : "col" + c;
                        row[key] = r.ReadString(64, TextChars);
                    }
                    rows.Add(row);
                }
            }
            return rows;
        }

        /// <summary>Selects exactly one list item (clears the others) and gives it the focus rectangle.</summary>
        public static void ListSelectOnly(IntPtr list, int index)
        {
            using (var r = new Remote(list, 64))
            {
                var lv = new byte[64];
                Ints(0x8, 0, 0, 0, (int)(LVIS_SELECTED | LVIS_FOCUSED)).CopyTo(lv, 0); // LVIF_STATE, state 0: clear all
                r.Write(lv);
                SendMessage(list, LVM_SETITEMSTATE, (IntPtr)(-1), r.Address);
                Ints(0x8, index, 0, (int)(LVIS_SELECTED | LVIS_FOCUSED), (int)(LVIS_SELECTED | LVIS_FOCUSED)).CopyTo(lv, 0);
                r.Write(lv);
                SendMessage(list, LVM_SETITEMSTATE, (IntPtr)index, r.Address);
            }
            SendMessage(list, LVM_ENSUREVISIBLE, (IntPtr)index, IntPtr.Zero);
        }

        public static List<int> ListSelection(IntPtr list)
        {
            var sel = new List<int>();
            int i = -1;
            while ((i = (int)SendMessage(list, LVM_GETNEXTITEM, (IntPtr)i, (IntPtr)LVNI_SELECTED)) >= 0) sel.Add(i);
            return sel;
        }

        // ------------------------------------------------------------------ tab control, status bar

        public static List<string> TabTitles(IntPtr tab)
        {
            var n = (int)SendMessage(tab, TCM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            var list = new List<string>();
            using (var r = new Remote(tab, 32 + TextChars * 2))
            {
                for (int i = 0; i < n; i++)
                {
                    var tc = new byte[32];
                    Ints((int)TCIF_TEXT, 0, 0, r.Address.ToInt32() + 32, TextChars).CopyTo(tc, 0);
                    r.Write(tc);
                    r.Write(new byte[2], 32);
                    SendMessage(tab, TCM_GETITEMW, (IntPtr)i, r.Address);
                    list.Add(r.ReadString(32, TextChars));
                }
            }
            return list;
        }

        public static string StatusText(IntPtr status, int part = 0)
        {
            using (var r = new Remote(status, (uint)(TextChars * 2)))
            {
                r.Write(new byte[2]);
                SendMessage(status, SB_GETTEXTW, (IntPtr)part, r.Address);
                return r.ReadString(0, TextChars);
            }
        }
    }
}
