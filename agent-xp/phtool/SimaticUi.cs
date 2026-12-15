using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Pcs7PhTool
{
    /// <summary>A modal dialog or other new top-level window, with the texts of its controls.</summary>
    internal sealed class DialogInfo
    {
        public IntPtr Handle;
        public string Title, Class, Process;
        public readonly List<KeyValuePair<string, string>> Controls = new List<KeyValuePair<string, string>>(); // class -> text
        public readonly List<string> Buttons = new List<string>();

        public static DialogInfo Read(IntPtr h)
        {
            var d = new DialogInfo { Handle = h, Title = Win32.Text(h), Class = Win32.ClassOf(h), Process = Win32.ProcessName(Win32.ProcessOf(h)) };
            foreach (var c in Win32.Children(h))
            {
                var cls = Win32.ClassOf(c);
                string text;
                if (cls == "ListBox") text = string.Join(" | ", Win32.ListBoxItems(c).ToArray());
                else if (cls == "SysListView32") text = "(list, " + Win32.ListCount(c) + " rows)";
                else text = Win32.Text(c);
                if (cls == "Button" && Win32.IsWindowVisible(c) && text.Length > 0) d.Buttons.Add(text.Replace("&", ""));
                if (text.Length > 0) d.Controls.Add(new KeyValuePair<string, string>(cls + "#" + Win32.GetDlgCtrlID(c), text));
            }
            return d;
        }

        /// <summary>All static/edit texts joined (the message of a message box).</summary>
        public string Message
        {
            get
            {
                var sb = new StringBuilder();
                foreach (var kv in Controls)
                    if (kv.Key.StartsWith("Static") || kv.Key.StartsWith("Edit") || kv.Key.StartsWith("RichEdit"))
                        sb.Append(sb.Length > 0 ? "\n" : "").Append(kv.Value.Trim());
                return sb.ToString();
            }
        }

        public bool HasButton(string text) => Buttons.Exists(b => string.Equals(b.Trim(), text, StringComparison.OrdinalIgnoreCase));

        public JObject ToJson()
        {
            var controls = new JArray();
            foreach (var kv in Controls) controls.Add(new JObject { ["control"] = kv.Key, ["text"] = kv.Value });
            return new JObject
            {
                ["handle"] = "0x" + Handle.ToInt32().ToString("X"),
                ["title"] = Title,
                ["class"] = Class,
                ["process"] = Process,
                ["message"] = Message,
                ["buttons"] = new JArray(Buttons.ToArray()),
                ["controls"] = controls,
            };
        }
    }

    /// <summary>Raised when a dialog appears that the operation does not know how to answer. The dialog is left open.</summary>
    internal sealed class UnexpectedDialogException : Exception
    {
        public readonly DialogInfo Dialog;
        public UnexpectedDialogException(DialogInfo d, string context)
            : base("Unexpected dialog '" + d.Title + "' during " + context + ": " + d.Message + " (left open on the desktop)") { Dialog = d; }
    }

    /// <summary>
    /// The SIMATIC Manager window of the interactive session, driven through its own menu commands.
    /// Commands are posted (WM_COMMAND), never sent, so a modal dialog opened by a command cannot block this process.
    /// </summary>
    internal sealed class SimaticUi
    {
        public const string PlantView = "Plant View", ComponentView = "Component view";

        public readonly IntPtr Main;
        public readonly IntPtr MdiClient;
        public readonly string Project;
        public readonly DateTime Deadline;
        private readonly HashSet<IntPtr> _baseline = new HashSet<IntPtr>();
        public readonly JArray Log = new JArray();

        private SimaticUi(IntPtr main, string project, DateTime deadline)
        {
            Main = main;
            Project = project;
            Deadline = deadline;
            MdiClient = Win32.FindWindowEx(main, IntPtr.Zero, "MDIClient", null);
            TakeBaseline();
        }

        public void Note(string s) => Log.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + s);

        // ------------------------------------------------------------------ attach

        public static List<IntPtr> MainWindows()
        {
            var list = new List<IntPtr>();
            foreach (var h in Win32.TopWindows())
                if (Win32.ClassOf(h).Equals("s7tgtopx", StringComparison.OrdinalIgnoreCase)) list.Add(h);
            return list;
        }

        public static List<IntPtr> MdiChildren(IntPtr main)
        {
            var list = new List<IntPtr>();
            var mdi = Win32.FindWindowEx(main, IntPtr.Zero, "MDIClient", null);
            if (mdi == IntPtr.Zero) return list;
            for (var c = Win32.GetWindow(mdi, Win32.GW_CHILD); c != IntPtr.Zero; c = Win32.GetWindow(c, Win32.GW_HWNDNEXT)) list.Add(c);
            return list;
        }

        /// <summary>Finds the SIMATIC Manager that has the project open (a project window titled "&lt;project&gt; (… view)").</summary>
        public static SimaticUi Attach(string project, DateTime deadline)
        {
            if (string.IsNullOrEmpty(project)) throw new ArgumentException("--project is required");
            var mains = MainWindows();
            if (mains.Count == 0) throw new InvalidOperationException("SIMATIC Manager is not open in this session.");
            foreach (var m in mains)
                foreach (var c in MdiChildren(m))
                    if (Win32.Text(c).StartsWith(project + " (", StringComparison.OrdinalIgnoreCase))
                    {
                        var ui = new SimaticUi(m, project, deadline);
                        ui.CheckNoModal();
                        return ui;
                    }
            var open = new List<string>();
            foreach (var m in mains) foreach (var c in MdiChildren(m)) open.Add(Win32.Text(c));
            throw new InvalidOperationException("Project '" + project + "' is not open in SIMATIC Manager. Open project windows: " +
                (open.Count == 0 ? "none" : string.Join("; ", open.ToArray())));
        }

        /// <summary>Refuses to work if a modal dialog of SIMATIC Manager is already open (main window disabled).</summary>
        public void CheckNoModal()
        {
            if (Win32.IsWindowEnabled(Main)) return;
            var pid = Win32.ProcessOf(Main);
            foreach (var h in Win32.TopWindows())
                if (h != Main && Win32.ProcessOf(h) == pid && Win32.ClassOf(h) == "#32770")
                    throw new UnexpectedDialogException(DialogInfo.Read(h), "start (SIMATIC Manager already shows a dialog: close it first)");
            throw new InvalidOperationException("SIMATIC Manager is busy or shows a modal window: try again when it is idle.");
        }

        // ------------------------------------------------------------------ dialogs and idle

        private static readonly string[] NoiseClasses = { "tooltips_class32", "#32768", "SysShadow", "Shell_TrayWnd", "Button", "Progman", "WorkerW", "IME", "MSCTFIME UI" };

        public void TakeBaseline()
        {
            _baseline.Clear();
            // hidden windows too: an existing window that becomes visible (e.g. WinCC Explorer restored) is not a new dialog
            foreach (var h in Win32.TopWindows(false)) _baseline.Add(h);
        }

        public List<IntPtr> NewWindows()
        {
            var me = Win32.GetCurrentProcessId();
            var list = new List<IntPtr>();
            foreach (var h in Win32.TopWindows())
            {
                if (_baseline.Contains(h) || h == Main) continue;
                if (Win32.ProcessOf(h) == me) continue;
                if (Array.IndexOf(NoiseClasses, Win32.ClassOf(h)) >= 0) continue;
                list.Add(h);
            }
            return list;
        }

        public void CheckDeadline(string what)
        {
            if (DateTime.Now > Deadline) throw new TimeoutException("Timed out while " + what + ". SIMATIC Manager may still be working or showing a dialog.");
        }

        /// <summary>
        /// Waits until SIMATIC Manager is idle (enabled, answering, no new window for settleMs) or a new window appears.
        /// Windows accepted by 'busy' (progress windows) are waited out. Returns the first other new window, or null when idle.
        /// </summary>
        public DialogInfo WaitIdleOrDialog(string what, int settleMs = 700, Func<DialogInfo, bool> busy = null, int maxMs = -1)
        {
            var until = maxMs > 0 ? DateTime.Now.AddMilliseconds(maxMs) : Deadline;
            if (until > Deadline) until = Deadline;
            Win32.Sleep(250);
            var quietSince = DateTime.Now;
            var lastBusy = "";
            while (true)
            {
                if (DateTime.Now > until) throw new TimeoutException("Timed out while " + what + (lastBusy.Length > 0 ? " (last window: " + lastBusy + ")" : ""));
                bool calm = true;
                foreach (var h in NewWindows())
                {
                    if (!Win32.IsWindowVisible(h)) continue;
                    var d = DialogInfo.Read(h);
                    if (busy != null && busy(d)) { calm = false; lastBusy = d.Title; continue; }
                    return d;
                }
                if (!Win32.IsWindowEnabled(Main) || !Win32.Responsive(Main, 1000)) calm = false;
                if (!calm) quietSince = DateTime.Now;
                else if ((DateTime.Now - quietSince).TotalMilliseconds >= settleMs) return null;
                Win32.Sleep(200);
            }
        }

        /// <summary>Waits for idle; any new dialog is an error (left open).</summary>
        public void WaitIdle(string what, Func<DialogInfo, bool> busy = null)
        {
            var d = WaitIdleOrDialog(what, 700, busy);
            if (d != null) throw new UnexpectedDialogException(d, what);
        }

        public DialogInfo WaitDialog(string titleStart, string what, Func<DialogInfo, bool> busy = null, int maxMs = 60000)
        {
            var until = DateTime.Now.AddMilliseconds(maxMs);
            while (true)
            {
                var d = WaitIdleOrDialog(what, 1500, busy, (int)Math.Max(1000, (until - DateTime.Now).TotalMilliseconds));
                if (d != null && d.Title.StartsWith(titleStart, StringComparison.OrdinalIgnoreCase)) return d;
                if (d != null) throw new UnexpectedDialogException(d, what);
                if (DateTime.Now > until) throw new TimeoutException("The dialog '" + titleStart + "' did not appear while " + what);
            }
        }

        public void ClickButton(IntPtr dlg, int id)
        {
            var b = Win32.GetDlgItem(dlg, id);
            if (b == IntPtr.Zero) throw new InvalidOperationException("Button " + id + " not found in '" + Win32.Text(dlg) + "'");
            Press(b);
        }

        /// <summary>
        /// "Clicks" a button by posting WM_COMMAND(id, BN_CLICKED) to its parent: unlike BM_CLICK this also works when the
        /// dialog is not the active window (BM_CLICK simulates mouse messages and is lost then).
        /// </summary>
        private static void Press(IntPtr button)
        {
            var id = Win32.GetDlgCtrlID(button) & 0xFFFF;
            Win32.PostMessage(Win32.GetParent(button), Win32.WM_COMMAND, (IntPtr)id, button);
        }

        public void ClickButton(IntPtr dlg, string text)
        {
            foreach (var c in Win32.Children(dlg))
                if (Win32.ClassOf(c) == "Button" && Win32.IsWindowVisible(c) &&
                    string.Equals(Win32.Text(c).Replace("&", "").Trim(), text, StringComparison.OrdinalIgnoreCase))
                {
                    Press(c);
                    return;
                }
            throw new InvalidOperationException("Button '" + text + "' not found in '" + Win32.Text(dlg) + "'");
        }

        public void WaitGone(IntPtr h, string what, int maxMs = 30000)
        {
            var until = DateTime.Now.AddMilliseconds(maxMs);
            while (Win32.IsWindow(h) && Win32.IsWindowVisible(h))
            {
                if (DateTime.Now > until) throw new TimeoutException("The window '" + Win32.Text(h) + "' did not close while " + what);
                Win32.Sleep(150);
            }
        }

        public string StatusBar()
        {
            foreach (var c in Win32.Children(Main))
                if (Win32.ClassOf(c) == "msctls_statusbar32") return Win32.StatusText(c);
            return "";
        }

        // ------------------------------------------------------------------ menu commands

        private IntPtr FindItem(IntPtr menu, string caption, out int pos)
        {
            var want = Win32.NormalizeCaption(caption);
            var n = Win32.GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                var sb = new StringBuilder(256);
                Win32.GetMenuString(menu, (uint)i, sb, sb.Capacity, Win32.MF_BYPOSITION);
                if (string.Equals(Win32.NormalizeCaption(sb.ToString()), want, StringComparison.OrdinalIgnoreCase)) { pos = i; return menu; }
            }
            pos = -1;
            return IntPtr.Zero;
        }

        private List<string> Captions(IntPtr menu)
        {
            var list = new List<string>();
            var n = Win32.GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                var sb = new StringBuilder(256);
                Win32.GetMenuString(menu, (uint)i, sb, sb.Capacity, Win32.MF_BYPOSITION);
                var t = Win32.NormalizeCaption(sb.ToString());
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        /// <summary>
        /// Resolves a menu path such as "Edit->Object Properties..." against the current menu bar (captions compared without
        /// '&amp;', accelerators, trailing "..." and "1 " numbering), updates it like a real click (WM_INITMENUPOPUP) and returns
        /// the command id. Throws if the item is missing or disabled for the current selection.
        /// </summary>
        public uint ResolveMenu(string path, out bool enabled)
        {
            var parts = path.Split(new[] { "->" }, StringSplitOptions.None);
            var menu = Win32.GetMenu(Main);
            if (menu == IntPtr.Zero) throw new InvalidOperationException("SIMATIC Manager has no menu bar");
            Win32.SendMessageTimeout(Main, Win32.WM_INITMENU, menu, IntPtr.Zero, Win32.SMTO_ABORTIFHUNG, 5000, out _);
            for (int i = 0; i < parts.Length; i++)
            {
                FindItem(menu, parts[i], out var pos);
                if (pos < 0) throw new InvalidOperationException("Menu item '" + parts[i] + "' not found in '" + path + "'. Items: " + string.Join(", ", Captions(menu).ToArray()));
                if (i == parts.Length - 1)
                {
                    var id = Win32.GetMenuItemID(menu, pos);
                    if (id == 0xFFFFFFFF) throw new InvalidOperationException("'" + path + "' is a submenu, not a command");
                    enabled = (Win32.GetMenuState(menu, (uint)pos, Win32.MF_BYPOSITION) & 0xFF & (Win32.MF_GRAYED | Win32.MF_DISABLED)) == 0;
                    return id;
                }
                var sub = Win32.GetSubMenu(menu, pos);
                if (sub == IntPtr.Zero) throw new InvalidOperationException("'" + parts[i] + "' is not a submenu in '" + path + "'");
                Win32.SendMessageTimeout(Main, Win32.WM_INITMENUPOPUP, sub, (IntPtr)pos, Win32.SMTO_ABORTIFHUNG, 5000, out _);
                menu = sub;
            }
            throw new InvalidOperationException("empty menu path");
        }

        /// <summary>Posts a menu command after checking that it exists and is enabled. Takes a dialog baseline first.</summary>
        public void Command(string path)
        {
            if (path.StartsWith("PLC", StringComparison.OrdinalIgnoreCase) || path.IndexOf("Download", StringComparison.OrdinalIgnoreCase) >= 0)
                throw new InvalidOperationException("Refused: '" + path + "' could load a PLC or an OS; this tool never downloads.");
            var id = ResolveMenu(path, out var enabled);
            if (!enabled) throw new InvalidOperationException("The command '" + path + "' is disabled for the current selection in SIMATIC Manager.");
            TakeBaseline();
            Note("menu " + path);
            Win32.PostMessage(Main, Win32.WM_COMMAND, (IntPtr)(int)id, IntPtr.Zero);
        }

        public JArray MenuTree(IntPtr menu = default, int depth = 0)
        {
            if (menu == IntPtr.Zero) menu = Win32.GetMenu(Main);
            var arr = new JArray();
            var n = Win32.GetMenuItemCount(menu);
            for (int i = 0; i < n; i++)
            {
                var sb = new StringBuilder(256);
                Win32.GetMenuString(menu, (uint)i, sb, sb.Capacity, Win32.MF_BYPOSITION);
                var state = Win32.GetMenuState(menu, (uint)i, Win32.MF_BYPOSITION);
                if ((state & Win32.MF_POPUP) != 0) state &= 0xFF; // high byte of a popup = its item count
                if ((state & Win32.MF_SEPARATOR) != 0 || sb.Length == 0) continue;
                var o = new JObject { ["caption"] = sb.ToString(), ["enabled"] = (state & (Win32.MF_GRAYED | Win32.MF_DISABLED)) == 0 };
                var sub = Win32.GetSubMenu(menu, i);
                if (sub != IntPtr.Zero && depth < 4)
                {
                    Win32.SendMessageTimeout(Main, Win32.WM_INITMENUPOPUP, sub, (IntPtr)i, Win32.SMTO_ABORTIFHUNG, 5000, out _);
                    o["items"] = MenuTree(sub, depth + 1);
                }
                else o["id"] = (long)Win32.GetMenuItemID(menu, i);
                arr.Add(o);
            }
            return arr;
        }

        // ------------------------------------------------------------------ project windows (views)

        /// <summary>Project folder, from the project window title "&lt;project&gt; (… view) -- &lt;folder&gt;".</summary>
        public string ProjectDir()
        {
            foreach (var c in MdiChildren(Main))
            {
                var t = Win32.Text(c);
                if (!t.StartsWith(Project + " (", StringComparison.OrdinalIgnoreCase)) continue;
                var k = t.IndexOf(" -- ", StringComparison.Ordinal);
                if (k > 0) return t.Substring(k + 4).Trim();
            }
            throw new InvalidOperationException("Project folder not found in the window titles");
        }

        public IntPtr FindView(string view)
        {
            foreach (var c in MdiChildren(Main))
                if (Win32.Text(c).StartsWith(Project + " (" + view + ")", StringComparison.OrdinalIgnoreCase)) return c;
            return IntPtr.Zero;
        }

        /// <summary>Activates the project window of the given view (opens the plant view with View->Plant View if needed).</summary>
        public View Activate(string view)
        {
            var child = FindView(view);
            if (child == IntPtr.Zero)
            {
                var other = FindView(view == PlantView ? ComponentView : PlantView);
                if (other == IntPtr.Zero) throw new InvalidOperationException("No window of project " + Project + " is open");
                Win32.SendMessage(MdiClient, Win32.WM_MDIACTIVATE, other, IntPtr.Zero);
                Command("View->" + (view == PlantView ? "Plant View" : "Component View"));
                var until = DateTime.Now.AddSeconds(60);
                while ((child = FindView(view)) == IntPtr.Zero)
                {
                    if (DateTime.Now > until) throw new TimeoutException("The " + view + " of " + Project + " did not open");
                    Win32.Sleep(300);
                }
                WaitIdle("opening the " + view);
            }
            if (Win32.SendMessage(MdiClient, Win32.WM_MDIGETACTIVE, IntPtr.Zero, IntPtr.Zero) != child)
            {
                Win32.SendMessage(MdiClient, Win32.WM_MDIACTIVATE, child, IntPtr.Zero);
                Note("activate " + view);
                Win32.Sleep(300);
            }
            return new View(this, child, view);
        }
    }

    /// <summary>One project window (plant view or component view): its tree (left) and object list (right).</summary>
    internal sealed class View
    {
        private readonly SimaticUi _ui;
        public readonly IntPtr Child, Tree, List;
        public readonly string Name;

        public View(SimaticUi ui, IntPtr child, string name)
        {
            _ui = ui; Child = child; Name = name;
            foreach (var c in Win32.Children(child))
            {
                if (!Win32.IsWindowVisible(c)) continue;
                var cls = Win32.ClassOf(c);
                if (cls == "SysTreeView32" && Tree == IntPtr.Zero) Tree = c;
                else if (cls == "SysListView32" && List == IntPtr.Zero) List = c;
            }
            if (Tree == IntPtr.Zero || List == IntPtr.Zero) throw new InvalidOperationException("Tree or list not found in the " + name);
        }

        public IntPtr Root()
        {
            foreach (var r in Win32.TreeChildren(Tree, IntPtr.Zero))
                if (string.Equals(Win32.TreeText(Tree, r), _ui.Project, StringComparison.OrdinalIgnoreCase)) return r;
            throw new InvalidOperationException("Project root '" + _ui.Project + "' not found in the " + Name + " tree");
        }

        /// <summary>Selects a tree item (this updates the object list) and waits until SIMATIC Manager is idle.</summary>
        public void Select(IntPtr item)
        {
            _ui.TakeBaseline();
            if (Win32.TreeSelected(Tree) != item) Win32.TreeSelect(Tree, item);
            _ui.WaitIdle("selecting '" + Win32.TreeText(Tree, item) + "'");
        }

        /// <summary>Children of a tree item, expanding it like the keyboard does (so lazily filled branches are loaded).</summary>
        public List<KeyValuePair<string, IntPtr>> Children(IntPtr item)
        {
            Win32.TreeText(Tree, item, out var expanded, out var hasChildren);
            if (!expanded && hasChildren)
            {
                Select(item);
                _ui.TakeBaseline();
                Win32.PostKey(Tree, Win32.VK_RIGHT);
                var until = DateTime.Now.AddSeconds(15);
                while (true)
                {
                    Win32.TreeText(Tree, item, out expanded, out _);
                    if (expanded && Win32.TreeNext(Tree, Win32.TVGN_CHILD, item) != IntPtr.Zero) break;
                    if (DateTime.Now > until) break;
                    Win32.Sleep(150);
                }
                _ui.WaitIdle("expanding '" + Win32.TreeText(Tree, item) + "'");
            }
            var list = new List<KeyValuePair<string, IntPtr>>();
            foreach (var c in Win32.TreeChildren(Tree, item)) list.Add(new KeyValuePair<string, IntPtr>(Win32.TreeText(Tree, c), c));
            return list;
        }

        /// <summary>Resolves "A\B\C" below the project root (a leading project name is accepted). Returns Zero if not found.</summary>
        public IntPtr Find(string path)
        {
            var item = Root();
            foreach (var seg in SplitPath(path))
            {
                if (seg.Length == 0) continue;
                IntPtr next = IntPtr.Zero;
                foreach (var kv in Children(item))
                    if (string.Equals(kv.Key, seg, StringComparison.OrdinalIgnoreCase)) { next = kv.Value; break; }
                if (next == IntPtr.Zero) return IntPtr.Zero;
                item = next;
            }
            return item;
        }

        public IntPtr Require(string path)
        {
            var h = Find(path);
            if (h == IntPtr.Zero) throw new ArgumentException("'" + path + "' not found in the " + Name + " of " + _ui.Project);
            return h;
        }

        public List<string> SplitPath(string path)
        {
            var parts = new List<string>((path ?? "").Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries));
            if (parts.Count > 0 && string.Equals(parts[0], _ui.Project, StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(0);
            for (int i = 0; i < parts.Count; i++) parts[i] = parts[i].Trim();
            return parts;
        }

        /// <summary>Object list of the selected tree item, waiting until the row count is stable.</summary>
        public List<Dictionary<string, string>> Rows()
        {
            int last = -1, stable = 0;
            var until = DateTime.Now.AddSeconds(10);
            while (stable < 2 && DateTime.Now < until)
            {
                var n = Win32.ListCount(List);
                if (n == last) stable++; else { stable = 0; last = n; }
                Win32.Sleep(150);
            }
            return Win32.ListRows(List, out _);
        }

        public static string Col(Dictionary<string, string> row, string name) => row.TryGetValue(name, out var v) ? v : null;

        /// <summary>Selects exactly one row of the list by name (and type, if given). Returns false if it is not there.</summary>
        public bool SelectRow(string name, Func<string, bool> typeOk)
        {
            var rows = Rows();
            for (int i = 0; i < rows.Count; i++)
            {
                if (!string.Equals(Col(rows[i], "Object name"), name, StringComparison.OrdinalIgnoreCase)) continue;
                if (typeOk != null && !typeOk(Col(rows[i], "Type") ?? "")) continue;
                Win32.ListSelectOnly(List, i);
                Win32.Sleep(200);
                var sel = Win32.ListSelection(List);
                return sel.Count == 1 && sel[0] == i;
            }
            return false;
        }

        public void FocusTree() => Focus(Tree, "tree");
        public void FocusList() => Focus(List, "list");

        private void Focus(IntPtr ctl, string what)
        {
            if (!Win32.FocusControl(_ui.Main, ctl)) _ui.Note("warning: SIMATIC Manager is not the foreground window (" + what + " focus may be ignored)");
            Win32.Sleep(150);
        }
    }
}
