using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Pcs7PhTool
{
    /// <summary>Plant Hierarchy and OS operations built from SIMATIC Manager menu commands.</summary>
    internal sealed class PhOps
    {
        private readonly SimaticUi _ui;
        public PhOps(SimaticUi ui) { _ui = ui; }

        private const string FolderType = "Hierarchy Folder";

        public static bool IsPicture(string type) => string.Equals(type, "Picture", StringComparison.OrdinalIgnoreCase);
        public static bool IsChart(string type) =>
            !string.IsNullOrEmpty(type) && !IsPicture(type) && !string.Equals(type, FolderType, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(type, "Report", StringComparison.OrdinalIgnoreCase) && !string.Equals(type, "Additional Document", StringComparison.OrdinalIgnoreCase);

        private static JObject Row(Dictionary<string, string> r)
        {
            var o = new JObject();
            foreach (var kv in r) if (!string.IsNullOrEmpty(kv.Value) && kv.Value != "---") o[kv.Key] = kv.Value;
            return o;
        }

        // ------------------------------------------------------------------ read

        /// <summary>The PH tree below 'path' (default: whole project): folders and the objects of each folder.</summary>
        public JObject Read(string path, int maxDepth, bool unassigned)
        {
            var v = _ui.Activate(SimaticUi.PlantView);
            var start = string.IsNullOrEmpty(path) ? v.Root() : v.Require(path);
            var folders = new JArray();
            Walk(v, start, string.IsNullOrEmpty(path) ? "" : string.Join("\\", v.SplitPath(path).ToArray()), 0, maxDepth, folders);
            var result = new JObject { ["project"] = _ui.Project, ["view"] = "plant", ["folders"] = folders };
            if (unassigned)
            {
                var un = new JArray();
                foreach (var c in ComponentObjects(true)) foreach (var o in c.Rows)
                        if (string.IsNullOrEmpty(View.Col(o, "PH Assignment")))
                            un.Add(new JObject { ["name"] = View.Col(o, "Object name"), ["type"] = View.Col(o, "Type"), ["container"] = c.Path });
                result["notInPlantHierarchy"] = un;
            }
            return result;
        }

        private void Walk(View v, IntPtr item, string path, int depth, int maxDepth, JArray outFolders)
        {
            v.Select(item);
            var rows = v.Rows();
            var objects = new JArray();
            var sub = new List<string>();
            foreach (var r in rows)
            {
                var type = View.Col(r, "Type") ?? "";
                var name = View.Col(r, "Object name");
                if (string.Equals(type, FolderType, StringComparison.OrdinalIgnoreCase)) { sub.Add(name); continue; }
                if (path.Length == 0) continue; // project level: shared declarations, labeling field...
                var o = Row(r);
                o.Remove("Object name");
                o.Remove("Type");
                var e = new JObject { ["name"] = name, ["type"] = type };
                foreach (var p in o.Properties()) e[p.Name] = p.Value;
                objects.Add(e);
            }
            if (path.Length > 0)
                outFolders.Add(new JObject { ["path"] = path, ["subfolders"] = new JArray(sub.ToArray()), ["objects"] = objects });
            if (maxDepth >= 0 && depth >= maxDepth) return;
            foreach (var kv in v.Children(item))
            {
                if (path.Length == 0 && !sub.Exists(s => string.Equals(s, kv.Key, StringComparison.OrdinalIgnoreCase))) continue;
                Walk(v, kv.Value, path.Length == 0 ? kv.Key : path + "\\" + kv.Key, depth + 1, maxDepth, outFolders);
            }
        }

        /// <summary>Folder attributes (AS/OS assignment, picture name) as shown in the parent's object list.</summary>
        private JObject FolderRow(View v, string path)
        {
            var parts = v.SplitPath(path);
            if (parts.Count == 0) return null;
            var parent = v.Require(string.Join("\\", parts.GetRange(0, parts.Count - 1).ToArray()));
            v.Select(parent);
            foreach (var r in v.Rows())
                if (string.Equals(View.Col(r, "Object name"), parts[parts.Count - 1], StringComparison.OrdinalIgnoreCase)) return Row(r);
            return null;
        }

        // ------------------------------------------------------------------ component view lookups

        internal sealed class Container
        {
            public string Path;
            public bool Pictures;
            public List<Dictionary<string, string>> Rows;
        }

        private List<Container> _components;

        /// <summary>
        /// Chart folders ("Charts") and OS objects (children of "WinCC Appl.") of the component view with their object lists,
        /// which show the "PH Assignment" of every chart and picture.
        /// </summary>
        public List<Container> ComponentObjects(bool refresh)
        {
            if (_components != null && !refresh) return _components;
            var v = _ui.Activate(SimaticUi.ComponentView);
            var list = new List<Container>();
            Scan(v, v.Root(), "", "", 0, list);
            _components = list;
            return list;
        }

        private static readonly string[] SkipNodes = { "Blocks", "Sources", "Symbols", "Shared Declarations", "Hardware", "Connections" };

        private void Scan(View v, IntPtr item, string path, string parentName, int depth, List<Container> list)
        {
            var name = depth == 0 ? "" : Win32.TreeText(v.Tree, item);
            if (depth > 0 && Array.IndexOf(SkipNodes, name) >= 0) return;
            bool charts = string.Equals(name, "Charts", StringComparison.OrdinalIgnoreCase);
            bool os = parentName.StartsWith("WinCC Appl", StringComparison.OrdinalIgnoreCase);
            if (charts || os)
            {
                v.Select(item);
                list.Add(new Container { Path = path, Pictures = os, Rows = v.Rows() });
                if (charts) return;
            }
            if (depth >= 4) return;
            foreach (var kv in v.Children(item))
                Scan(v, kv.Value, path.Length == 0 ? kv.Key : path + "\\" + kv.Key, name, depth + 1, list);
        }

        /// <summary>Where a chart or picture is: its component container and its current PH folder ("" = not in the PH).</summary>
        private void Locate(string name, bool picture, string source, out Container container, out string phFolder)
        {
            var hits = new List<KeyValuePair<Container, Dictionary<string, string>>>();
            foreach (var c in ComponentObjects(false))
            {
                if (c.Pictures != picture) continue;
                if (!string.IsNullOrEmpty(source) && !string.Equals(c.Path, source.Trim('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var r in c.Rows)
                    if (string.Equals(View.Col(r, "Object name"), name, StringComparison.OrdinalIgnoreCase) &&
                        (picture ? IsPicture(View.Col(r, "Type")) : IsChart(View.Col(r, "Type"))))
                        hits.Add(new KeyValuePair<Container, Dictionary<string, string>>(c, r));
            }
            if (hits.Count == 0)
                throw new ArgumentException((picture ? "Picture '" : "Chart '") + name + "' not found in the component view" +
                    (picture ? " (a picture made in Graphics Designer must first be imported: OS object, Options->OS->Import WinCC objects)" : ""));
            if (hits.Count > 1)
            {
                var where = new List<string>();
                foreach (var h in hits) where.Add(h.Key.Path);
                throw new ArgumentException("'" + name + "' exists in several places: " + string.Join("; ", where.ToArray()) + ". Give 'source' with one of them.");
            }
            container = hits[0].Key;
            phFolder = View.Col(hits[0].Value, "PH Assignment") ?? "";
        }

        // ------------------------------------------------------------------ apply

        /// <summary>
        /// Executes the changes in order. Without commit nothing is changed: paths, names and sources are resolved and
        /// the planned steps are reported. With commit each change is executed through the menus and verified; the first
        /// failure stops the run (the GUI has no rollback: the changes already done stay done).
        /// </summary>
        public JObject Apply(JArray changes, bool commit)
        {
            if (changes == null || changes.Count == 0) throw new ArgumentException("no changes");
            var results = new JArray();
            var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool ok = true;
            for (int i = 0; i < changes.Count; i++)
            {
                var ch = (JObject)changes[i];
                var op = (string)ch["op"] ?? "";
                var res = new JObject { ["index"] = i, ["op"] = op };
                results.Add(res);
                try
                {
                    switch (op)
                    {
                        case "createFolder": CreateFolder(Req(ch, "parent"), Req(ch, "name"), commit, res, created, removed); break;
                        case "renameFolder": RenameFolder(Req(ch, "path"), Req(ch, "name"), commit, res, created, removed); break;
                        case "moveChart": Move(Req(ch, "chart"), false, Req(ch, "to"), (string)ch["source"], commit, res, created, removed); break;
                        case "movePicture": Move(Req(ch, "picture"), true, Req(ch, "to"), (string)ch["source"], commit, res, created, removed); break;
                        default: throw new ArgumentException("unknown op '" + op + "' (createFolder, renameFolder, moveChart, movePicture)");
                    }
                    res["status"] = commit ? "done" : "planned";
                }
                catch (UnexpectedDialogException ex)
                {
                    ok = false;
                    res["status"] = "failed";
                    res["error"] = ex.Message;
                    res["dialog"] = ex.Dialog.ToJson();
                    break;
                }
                catch (Exception ex)
                {
                    ok = false;
                    res["status"] = "failed";
                    res["error"] = ex.Message;
                    if (commit) break;
                }
            }
            if (commit && !ok)
                for (int i = results.Count; i < changes.Count; i++)
                    results.Add(new JObject { ["index"] = i, ["op"] = (string)changes[i]["op"], ["status"] = "not executed" });
            return new JObject
            {
                ["ok"] = ok,
                ["committed"] = commit,
                ["project"] = _ui.Project,
                ["results"] = results,
                ["note"] = commit ? "Executed through SIMATIC Manager menus; there is no rollback." : "Preview: nothing was changed in the project.",
            };
        }

        private static string Req(JObject o, string key)
        {
            var s = (string)o[key];
            if (string.IsNullOrEmpty(s)) throw new ArgumentException("'" + key + "' is required");
            return s;
        }

        private string Norm(View v, string path) => string.Join("\\", v.SplitPath(path).ToArray());

        private bool Exists(View v, string path, HashSet<string> created, HashSet<string> removed)
        {
            var p = Norm(v, path);
            if (removed.Contains(p)) return false;
            return created.Contains(p) || v.Find(p) != IntPtr.Zero;
        }

        private static readonly char[] BadChars = { '\\', '/', '"', '*', '?', '<', '>', '|', ':' };

        private static void CheckName(string name)
        {
            if (name.Trim().Length == 0 || name.IndexOfAny(BadChars) >= 0) throw new ArgumentException("Invalid folder name '" + name + "'");
            if (name.Length > 24) throw new ArgumentException("Folder name '" + name + "' is longer than 24 characters");
        }

        private void CreateFolder(string parent, string name, bool commit, JObject res, HashSet<string> created, HashSet<string> removed)
        {
            CheckName(name);
            var v = _ui.Activate(SimaticUi.PlantView);
            var parentPath = Norm(v, parent);
            var newPath = parentPath + "\\" + name;
            res["path"] = newPath;
            if (!Exists(v, parentPath, created, removed)) throw new ArgumentException("Parent folder '" + parentPath + "' not found");
            if (Exists(v, newPath, created, removed)) throw new ArgumentException("'" + newPath + "' already exists");
            res["steps"] = "select '" + parentPath + "' in the plant view; Insert->Technological Objects->Hierarchy Folder; rename the new folder with Edit->Object Properties";
            if (!commit) { created.Add(newPath); removed.Remove(newPath); return; }

            var p = v.Require(parentPath);
            var before = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in v.Children(p)) before.Add(kv.Key);
            v.Select(p);
            v.FocusTree();
            _ui.Command("Insert->Technological Objects->Hierarchy Folder");
            _ui.WaitIdle("inserting a hierarchy folder");
            CancelLabelEdit(v);
            string fresh = null;
            var until = DateTime.Now.AddSeconds(20);
            while (fresh == null)
            {
                p = v.Require(parentPath);
                foreach (var kv in v.Children(p)) if (!before.Contains(kv.Key)) { fresh = kv.Key; break; }
                if (fresh != null) break;
                if (DateTime.Now > until) throw new InvalidOperationException("No new folder appeared under '" + parentPath + "'");
                Win32.Sleep(500);
            }
            res["defaultName"] = fresh;
            _ui.Note("new folder " + parentPath + "\\" + fresh);
            Rename(v, parentPath + "\\" + fresh, name);
            if (v.Find(newPath) == IntPtr.Zero) throw new InvalidOperationException("Folder created as '" + fresh + "' but the rename to '" + name + "' is not visible");
            res["folder"] = FolderRow(v, newPath);
        }

        /// <summary>If an in-place label edit was started by the insert, cancel it (the rename goes through the properties dialog).</summary>
        private void CancelLabelEdit(View v)
        {
            foreach (var ctl in new[] { v.Tree, v.List })
            {
                var edit = Win32.SendMessage(ctl, ctl == v.Tree ? 0x110Fu : 0x1018u, IntPtr.Zero, IntPtr.Zero); // TVM_/LVM_GETEDITCONTROL
                if (edit != IntPtr.Zero) { Win32.PostKey(edit, Win32.VK_ESCAPE); Win32.Sleep(300); }
            }
        }

        private void RenameFolder(string path, string name, bool commit, JObject res, HashSet<string> created, HashSet<string> removed)
        {
            CheckName(name);
            var v = _ui.Activate(SimaticUi.PlantView);
            var from = Norm(v, path);
            var parts = v.SplitPath(from);
            if (parts.Count < 1) throw new ArgumentException("path is required");
            parts[parts.Count - 1] = name;
            var to = string.Join("\\", parts.ToArray());
            res["from"] = from;
            res["to"] = to;
            if (!Exists(v, from, created, removed)) throw new ArgumentException("Folder '" + from + "' not found");
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && Exists(v, to, created, removed)) throw new ArgumentException("'" + to + "' already exists");
            res["steps"] = "select '" + from + "' in the plant view; Edit->Object Properties; Name := '" + name + "'; OK";
            if (!commit) { removed.Add(from); created.Add(to); removed.Remove(to); return; }
            Rename(v, from, name);
            if (v.Find(to) == IntPtr.Zero) throw new InvalidOperationException("Rename done but '" + to + "' is not visible in the tree");
            res["folder"] = FolderRow(v, to);
        }

        /// <summary>Renames a PH folder through its properties dialog ("Properties - Hierarchy Folder -- &lt;path&gt;", Name = edit 1012).</summary>
        private void Rename(View v, string path, string name)
        {
            var item = v.Require(path);
            v.Select(item);
            v.FocusTree();
            _ui.Command("Edit->Object Properties...");
            var dlg = _ui.WaitDialog("Properties - Hierarchy Folder", "opening the properties of '" + path + "'");
            var expected = "-- " + Norm(v, path);
            if (!dlg.Title.EndsWith(expected, StringComparison.OrdinalIgnoreCase))
            {
                _ui.ClickButton(dlg.Handle, 2);
                throw new InvalidOperationException("The properties dialog shows '" + dlg.Title + "', not '" + path + "': cancelled");
            }
            // the Name field (Edit 1012) sits on the "General" property page, a child dialog of the sheet
            var edit = IntPtr.Zero;
            foreach (var c in Win32.Children(dlg.Handle))
                if (Win32.GetDlgCtrlID(c) == 1012 && Win32.ClassOf(c) == "Edit" && Win32.IsWindowVisible(c)) { edit = c; break; }
            if (edit == IntPtr.Zero) { _ui.ClickButton(dlg.Handle, 2); throw new InvalidOperationException("Name field not found in the properties dialog: cancelled"); }
            Win32.SendMessage(edit, Win32.WM_SETTEXT, IntPtr.Zero, name);
            _ui.Note("properties of " + path + ": Name=" + name);
            _ui.ClickButton(dlg.Handle, 1);
            AwaitClose(dlg.Handle, "renaming '" + path + "'");
        }

        /// <summary>Waits until a dialog closes; another dialog appearing meanwhile (an error) is reported and left open.</summary>
        private void AwaitClose(IntPtr dlg, string what)
        {
            var until = DateTime.Now.AddSeconds(60);
            while (Win32.IsWindow(dlg) && Win32.IsWindowVisible(dlg))
            {
                foreach (var h in _ui.NewWindows())
                    if (h != dlg && Win32.IsWindowVisible(h)) throw new UnexpectedDialogException(DialogInfo.Read(h), what);
                if (DateTime.Now > until) throw new TimeoutException("The dialog did not close while " + what);
                Win32.Sleep(200);
            }
            _ui.WaitIdle(what);
        }

        private void Move(string name, bool picture, string to, string source, bool commit, JObject res, HashSet<string> created, HashSet<string> removed)
        {
            var pv = _ui.Activate(SimaticUi.PlantView);
            var target = Norm(pv, to);
            res["name"] = name;
            res["to"] = target;
            if (!Exists(pv, target, created, removed)) throw new ArgumentException("Target folder '" + target + "' not found");
            Locate(name, picture, source, out var container, out var phFolder);
            res["container"] = container.Path;
            res["from"] = phFolder.Length > 0 ? phFolder : null;
            if (string.Equals(phFolder, target, StringComparison.OrdinalIgnoreCase)) { res["skipped"] = "already in the target folder"; return; }
            res["steps"] = (phFolder.Length > 0
                ? "plant view: select folder '" + phFolder + "', select '" + name + "'"
                : "component view: select '" + container.Path + "', select '" + name + "' (not in the plant hierarchy yet)") +
                "; Edit->Cut; plant view: select '" + target + "'; Edit->Paste";
            if (!commit) return;

            Func<string, bool> typeOk = picture ? (Func<string, bool>)IsPicture : IsChart;
            View src;
            if (phFolder.Length > 0)
            {
                src = _ui.Activate(SimaticUi.PlantView);
                src.Select(src.Require(phFolder));
            }
            else
            {
                src = _ui.Activate(SimaticUi.ComponentView);
                src.Select(src.Require(container.Path));
            }
            if (!src.SelectRow(name, typeOk)) throw new InvalidOperationException("'" + name + "' not found in the list of '" + (phFolder.Length > 0 ? phFolder : container.Path) + "'");
            src.FocusList();
            _ui.Command("Edit->Cut");
            _ui.WaitIdle("cutting '" + name + "'");

            var dst = _ui.Activate(SimaticUi.PlantView);
            dst.Select(dst.Require(target));
            dst.FocusTree();
            _ui.Command("Edit->Paste");
            _ui.WaitIdle("pasting '" + name + "' into '" + target + "'");
            res["statusBar"] = _ui.StatusBar();
            _components = null;

            dst.Select(dst.Require(target));
            bool found = false;
            foreach (var r in dst.Rows())
                if (string.Equals(View.Col(r, "Object name"), name, StringComparison.OrdinalIgnoreCase) && typeOk(View.Col(r, "Type") ?? "")) { found = true; res["object"] = Row(r); }
            if (!found) throw new InvalidOperationException("After Paste '" + name + "' is not listed in '" + target + "'. Status bar: " + res["statusBar"]);
        }

        // ------------------------------------------------------------------ block icons

        private static bool Progress(DialogInfo d)
        {
            foreach (var b in d.Buttons)
            {
                var t = b.Trim();
                if (!t.Equals("Cancel", StringComparison.OrdinalIgnoreCase) && !t.Equals("Abort", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Stop", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true; // no buttons, or only Cancel/Abort/Stop: a progress window
        }

        private static bool InfoBox(DialogInfo d) => d.Buttons.Count == 1 && d.HasButton("OK");

        /// <summary>Plant Hierarchy > Create/Update Block Icons on a PH folder. Without commit the dialog is opened, read and cancelled.</summary>
        public JObject BlockIcons(string path, bool commit, bool readLog)
        {
            var v = _ui.Activate(SimaticUi.PlantView);
            var item = v.Require(path);
            v.Select(item);
            v.FocusTree();
            _ui.Command("Options->Plant Hierarchy->Create/Update Block Icons...");
            var dlg = _ui.WaitDialog("Create/Update Block Icons", "opening Create/Update Block Icons", Progress);
            var result = new JObject { ["project"] = _ui.Project, ["path"] = Norm(v, path), ["committed"] = commit };
            var lb = Win32.GetDlgItem(dlg.Handle, 1114);
            result["pictures"] = new JArray(lb == IntPtr.Zero ? new object[0] : Win32.ListBoxItems(lb).ToArray());
            var tag = Win32.GetDlgItem(dlg.Handle, 1025);
            if (tag != IntPtr.Zero) result["tagNameFrom"] = Win32.Text(tag);
            var lv = Win32.GetDlgItem(dlg.Handle, 1026);
            if (lv != IntPtr.Zero) result["lowerLevelsIncluded"] = Win32.Text(lv);
            if (!commit)
            {
                _ui.ClickButton(dlg.Handle, 2);
                _ui.WaitGone(dlg.Handle, "cancelling Create/Update Block Icons");
                result["note"] = "Preview: the dialog was opened, read and cancelled. Nothing was changed.";
                return result;
            }
            _ui.Note("block icons: OK");
            _ui.ClickButton(dlg.Handle, 1);
            // final question (3283:5053): "...compile the associated operator stations... Do you want to view the function log now?"
            // Only "Yes" writes the log file (<project>\AMOBJS\THPOFile.log) and opens it in WordPad: the file is read and
            // the WordPad window closed again.
            var since = DateTime.Now.AddSeconds(-2);
            result["messages"] = FinishLongCommand(dlg.Handle, "creating block icons",
                d => d.Message.IndexOf("view the function log", StringComparison.OrdinalIgnoreCase) >= 0 ? (readLog ? "Yes" : "No") : null,
                d => d.Title.IndexOf("THPOFile", StringComparison.OrdinalIgnoreCase) >= 0 ? CloseViewer(d) : false);
            result["statusBar"] = _ui.StatusBar();
            if (readLog)
            {
                // WordPad starts a few seconds after the answer: wait for it and close it
                var until = DateTime.Now.AddSeconds(30);
                bool closed = false;
                while (!closed && DateTime.Now < until)
                {
                    foreach (var h in Win32.TopWindows())
                        if (Win32.Text(h).IndexOf("THPOFile.log", StringComparison.OrdinalIgnoreCase) >= 0) { CloseViewer(DialogInfo.Read(h)); closed = true; break; }
                    if (!closed) Win32.Sleep(500);
                }
                var log = ReadProjectLog("THPOFile.log", true);
                if (log["modified"] != null && DateTime.Parse((string)log["modified"]) < since) log["warning"] = "the log file was not rewritten by this run";
                result["log"] = log;
            }
            return result;
        }

        /// <summary>
        /// Waits for the end of a long command: progress windows are waited out, information boxes with a single OK button are
        /// read and confirmed, anything else stops with an error (left open).
        /// </summary>
        private JArray FinishLongCommand(IntPtr startDialog, string what, Func<DialogInfo, string> answer = null, Func<DialogInfo, bool> viewer = null)
        {
            var messages = new JArray();
            while (true)
            {
                var d = _ui.WaitIdleOrDialog(what, 2000, x => Progress(x) || x.Handle == startDialog);
                if (d == null) return messages;
                if (viewer != null && viewer(d)) { _ui.TakeBaseline(); continue; }
                var button = answer?.Invoke(d) ?? (InfoBox(d) ? "OK" : null);
                if (button != null)
                {
                    messages.Add(new JObject { ["title"] = d.Title, ["message"] = d.Message, ["answer"] = button });
                    _ui.Note("dialog '" + d.Title + "': " + button);
                    _ui.ClickButton(d.Handle, button);
                    _ui.WaitGone(d.Handle, what);
                    _ui.TakeBaseline();
                    continue;
                }
                throw new UnexpectedDialogException(d, what);
            }
        }

        /// <summary>
        /// Reads a log file that SIMATIC Manager writes in the project folder (AMOBJS\*.log). With lastRun only the text of the
        /// last run (from the last "********** Start" line) is returned.
        /// </summary>
        private JObject ReadProjectLog(string file, bool lastRun)
        {
            try
            {
                var path = System.IO.Path.Combine(System.IO.Path.Combine(_ui.ProjectDir(), "AMOBJS"), file);
                if (!System.IO.File.Exists(path)) return new JObject { ["file"] = file, ["note"] = "log file not found" };
                var text = System.IO.File.ReadAllText(path, System.Text.Encoding.Default);
                if (lastRun)
                {
                    var k = text.LastIndexOf("********** Start", StringComparison.Ordinal);
                    if (k > 0) text = text.Substring(k);
                }
                return new JObject { ["file"] = file, ["modified"] = System.IO.File.GetLastWriteTime(path).ToString("s"), ["text"] = text };
            }
            catch (Exception ex) { return new JObject { ["file"] = file, ["error"] = ex.Message }; }
        }

        /// <summary>Closes a log viewer (WordPad) opened by SIMATIC Manager; the file was not modified, so no save prompt.</summary>
        private bool CloseViewer(DialogInfo d)
        {
            _ui.Note("close log viewer '" + d.Title + "'");
            Win32.PostMessage(d.Handle, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            _ui.WaitGone(d.Handle, "closing '" + d.Title + "'", 15000);
            return true;
        }

        private JObject ReadWindow(DialogInfo d)
        {
            var o = d.ToJson();
            var lists = new JArray();
            foreach (var c in Win32.Children(d.Handle))
            {
                if (Win32.ClassOf(c) != "SysListView32" || !Win32.IsWindowVisible(c)) continue;
                var rows = new JArray();
                foreach (var r in Win32.ListRows(c, out _)) rows.Add(Row(r));
                lists.Add(rows);
            }
            if (lists.Count > 0) o["lists"] = lists;
            return o;
        }

        private void CloseWindow(DialogInfo d)
        {
            foreach (var t in new[] { "Close", "OK", "Cancel" })
                if (d.HasButton(t)) { _ui.ClickButton(d.Handle, t); _ui.WaitGone(d.Handle, "closing '" + d.Title + "'"); return; }
            Win32.PostMessage(d.Handle, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            _ui.WaitGone(d.Handle, "closing '" + d.Title + "'");
        }

        // ------------------------------------------------------------------ consistency

        /// <summary>Plant Hierarchy > Check Consistency on a folder or the whole project; returns the log (one list per tab).</summary>
        public JObject CheckConsistency(string path, bool commit)
        {
            var v = _ui.Activate(SimaticUi.PlantView);
            var item = string.IsNullOrEmpty(path) ? v.Root() : v.Require(path);
            var result = new JObject { ["project"] = _ui.Project, ["path"] = string.IsNullOrEmpty(path) ? "" : Norm(v, path) };
            if (!commit)
            {
                result["note"] = "Preview: the folder was found; the check was not run. It writes only its log, not the project.";
                return result;
            }
            v.Select(item);
            v.FocusTree();
            _ui.Command("Options->Plant Hierarchy->Check Consistency");
            var messages = new JArray();
            DialogInfo log;
            while (true)
            {
                var d = _ui.WaitIdleOrDialog("checking the plant hierarchy", 2000, Progress);
                if (d == null) { log = null; break; }
                if (d.Title.StartsWith("Check Consistency - Log", StringComparison.OrdinalIgnoreCase)) { log = d; break; }
                if (InfoBox(d))
                {
                    messages.Add(new JObject { ["title"] = d.Title, ["message"] = d.Message });
                    _ui.ClickButton(d.Handle, "OK");
                    _ui.WaitGone(d.Handle, "consistency check");
                    _ui.TakeBaseline();
                    continue;
                }
                throw new UnexpectedDialogException(d, "checking the plant hierarchy");
            }
            result["messages"] = messages;
            if (log == null) { result["log"] = null; result["statusBar"] = _ui.StatusBar(); return result; }
            var tabs = new JObject();
            IntPtr tabCtl = IntPtr.Zero;
            foreach (var c in Win32.Children(log.Handle)) if (Win32.ClassOf(c) == "SysTabControl32") { tabCtl = c; break; }
            var titles = tabCtl == IntPtr.Zero ? new List<string> { "Log" } : Win32.TabTitles(tabCtl);
            int total = 0;
            for (int i = 0; i < titles.Count; i++)
            {
                if (tabCtl != IntPtr.Zero) { Win32.SendMessage(tabCtl, Win32.TCM_SETCURFOCUS, (IntPtr)i, IntPtr.Zero); Win32.Sleep(500); }
                var rows = new JArray();
                foreach (var c in Win32.Children(log.Handle))
                    if (Win32.ClassOf(c) == "SysListView32" && Win32.IsWindowVisible(c))
                        foreach (var r in Win32.ListRows(c, out _))
                        {
                            var o = Row(r);
                            o.Remove("Project / library"); // contains the computer and share name
                            rows.Add(o);
                        }
                total += rows.Count;
                tabs[titles[i]] = rows;
            }
            result["log"] = tabs;
            result["entries"] = total;
            CloseWindow(log);
            return result;
        }

        // ------------------------------------------------------------------ OS compile

        /// <summary>Finds an OS object (child of a "WinCC Appl." node) in the component view.</summary>
        private string FindOs(View v, string os)
        {
            foreach (var c in ComponentObjects(false))
                if (c.Pictures && (string.Equals(c.Path, os, StringComparison.OrdinalIgnoreCase) || c.Path.EndsWith("\\" + os, StringComparison.OrdinalIgnoreCase)))
                    return c.Path;
            var all = new List<string>();
            foreach (var c in ComponentObjects(false)) if (c.Pictures) all.Add(c.Path);
            if (all.Count > 0)
                throw new ArgumentException("OS '" + os + "' not found. OS objects: " + string.Join("; ", all.ToArray()));
            throw new ArgumentException("OS '" + os + "' not found: no OS object is shown under any 'WinCC Appl.' node. If the project has an OS, "
                + "SIMATIC Manager did not load it (this happens when it was opened before the WinCC services and SQL instance WINCC were ready): "
                + "close SIMATIC Manager, check that the WinCC services are running, open the project again and retry. "
                + "The WinCC project folder is <S7 project>\\wincproj\\<OS name>.");
        }

        /// <summary>
        /// Folder of the S7 project that holds the OS (TRANSFER.LOG is written there). In a multiproject the window title gives the
        /// multiproject folder, so the project folder is read from the "Path on 'Computer'" column of the multiproject object list.
        /// </summary>
        private string OsProjectDir(View v, string osPath)
        {
            var dir = _ui.ProjectDir();
            var parts = v.SplitPath(osPath);
            if (parts.Count < 4) return dir; // <station>\WinCC Appl.\<OS>: a single project
            try
            {
                v.Select(v.Root());
                foreach (var r in v.Rows())
                {
                    if (!string.Equals(View.Col(r, "Object name"), parts[0], StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var kv in r)
                    {
                        if (!kv.Key.StartsWith("Path on", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(kv.Value)) continue;
                        var p = kv.Value.Trim();
                        if (p.EndsWith(".s7p", StringComparison.OrdinalIgnoreCase)) p = System.IO.Path.GetDirectoryName(p);
                        if (System.IO.Directory.Exists(p)) return p;
                    }
                }
            }
            catch (Exception) { }
            return dir;
        }

        private static IntPtr FindChild(IntPtr parent, string cls, int id)
        {
            foreach (var c in Win32.Children(parent))
                if (Win32.GetDlgCtrlID(c) == id && Win32.ClassOf(c) == cls) return c;
            return IntPtr.Zero;
        }

        /// <summary>Waits until the wizard shows a page whose header differs from the previous one; returns the header text.</summary>
        private string WaitWizardPage(IntPtr wizard, string previous)
        {
            var until = DateTime.Now.AddSeconds(60);
            while (true)
            {
                if (!Win32.IsWindow(wizard)) throw new InvalidOperationException("The compile wizard closed unexpectedly");
                string header = null;
                foreach (var c in Win32.Children(wizard))
                {
                    if (Win32.ClassOf(c) != "Static" || !Win32.IsWindowVisible(c)) continue;
                    var id = Win32.GetDlgCtrlID(c);
                    if (id == 1027 || id == 1035 || id == 1000 || id == 1001) { var t = Win32.Text(c).Trim(); if (t.Length > 0) { header = t; break; } }
                }
                if (header == null)
                    foreach (var c in Win32.Children(wizard))
                        if (Win32.ClassOf(c) == "Static" && Win32.IsWindowVisible(c) && Win32.Text(c).Trim().Length > 0) { header = Win32.Text(c).Trim(); break; }
                header = header ?? "";
                if (header != previous && Win32.IsWindowEnabled(wizard)) { Win32.Sleep(500); return header; }
                if (DateTime.Now > until) throw new TimeoutException("The compile wizard did not move past '" + previous + "'");
                Win32.Sleep(300);
            }
        }

        /// <summary>
        /// The compile log (&lt;project&gt;\TRANSFER.LOG, rewritten by every OS compile): header with the options, the lines that
        /// mention errors or warnings, and the end of the file (summary and duration).
        /// </summary>
        private JObject TransferLog(DateTime notBefore, string projectDir)
        {
            try
            {
                var path = System.IO.Path.Combine(projectDir, "TRANSFER.LOG");
                if (!System.IO.File.Exists(path)) return new JObject { ["note"] = "TRANSFER.LOG not found in " + projectDir };
                var modified = System.IO.File.GetLastWriteTime(path);
                var lines = System.IO.File.ReadAllLines(path, System.Text.Encoding.Default);
                var head = new List<string>();
                foreach (var l in lines) { head.Add(l); if (l.StartsWith("WinCC project paths") || head.Count >= 40) break; }
                var problems = new JArray();
                var rx = new System.Text.RegularExpressions.Regex(@"\b(error|errors|warning|warnings|failed|not possible)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                foreach (var l in lines) if (rx.IsMatch(l) && problems.Count < 100) problems.Add(l.TrimEnd());
                var tail = new List<string>();
                for (int i = Math.Max(0, lines.Length - 15); i < lines.Length; i++) tail.Add(lines[i]);
                var o = new JObject
                {
                    ["file"] = "TRANSFER.LOG",
                    ["modified"] = modified.ToString("s"),
                    ["lines"] = lines.Length,
                    ["header"] = string.Join("\r\n", head.ToArray()),
                    ["problems"] = problems,
                    ["end"] = string.Join("\r\n", tail.ToArray()),
                };
                if (modified < notBefore) o["warning"] = "the log was not rewritten by this compile";
                return o;
            }
            catch (Exception ex) { return new JObject { ["error"] = ex.Message }; }
        }

        public JObject CompileOs(string os, bool commit)
        {
            var v = _ui.Activate(SimaticUi.ComponentView);
            var path = FindOs(v, os);
            var projectDir = OsProjectDir(v, path);
            var result = new JObject { ["project"] = _ui.Project, ["os"] = path, ["projectFolder"] = projectDir, ["committed"] = commit };
            if (!commit)
            {
                result["note"] = "Preview: the OS was found; nothing was compiled. The compile uses the settings of the OS compile dialog as they are (no download).";
                return result;
            }
            v = _ui.Activate(SimaticUi.ComponentView);
            v.Select(v.Require(path));
            v.FocusTree();
            if (System.Diagnostics.Process.GetProcessesByName("s7uvmapx").Length > 0)
                throw new InvalidOperationException("An OS compile wizard (s7uvmapx) is already running on this station: finish or cancel it first.");
            _ui.Command("Edit->Compile");
            var pages = new JArray();
            var messages = new JArray();

            // 1. The "Wizard: Compile OS" is a property sheet of a separate process (s7uvmapx.exe) that starts a few seconds later;
            //    SIMATIC Manager stays enabled meanwhile. A refusal comes as an "s7omwinx" message box instead.
            IntPtr wizard = IntPtr.Zero;
            var until = DateTime.Now.AddSeconds(90);
            while (wizard == IntPtr.Zero)
            {
                _ui.CheckDeadline("waiting for the compile wizard");
                foreach (var h in _ui.NewWindows())
                {
                    if (!Win32.IsWindowVisible(h)) continue;
                    var d = DialogInfo.Read(h);
                    if (d.Title.StartsWith("Wizard: Compile OS", StringComparison.OrdinalIgnoreCase)) { wizard = h; break; }
                    if (d.Message.IndexOf("is open on computer", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _ui.ClickButton(d.Handle, "OK");
                        throw new InvalidOperationException("SIMATIC Manager refuses to compile: " + d.Message.Replace("\n", " ") +
                            " (the WinCC project is registered as open elsewhere, or another compile of this OS is starting).");
                    }
                    if (Progress(d)) continue;
                    throw new UnexpectedDialogException(d, "starting the OS compile");
                }
                if (wizard != IntPtr.Zero) break;
                if (DateTime.Now > until) throw new TimeoutException("The OS compile wizard did not appear");
                Win32.Sleep(500);
            }

            // 2. Walk the wizard with its own settings: Next until the summary page, then Compile (PSM_PRESSBUTTON).
            string lastHeader = null;
            for (int page = 0; page < 10; page++)
            {
                var header = WaitWizardPage(wizard, lastHeader);
                var info = DialogInfo.Read(wizard);
                var pg = new JObject { ["page"] = header };
                var summary = FindChild(wizard, "Edit", 1024);
                if (summary != IntPtr.Zero) pg["summary"] = Win32.Text(summary);
                foreach (var c in Win32.Children(wizard))
                    if (Win32.ClassOf(c) == "Button" && Win32.IsWindowVisible(c) && ((long)Win32.GetWindowLong(c, -16) & 0xF) is 2 or 3 or 5 or 6 or 9)
                        pg[Win32.Text(c).Replace("&", "")] = Win32.SendMessage(c, Win32.BM_GETCHECK, IntPtr.Zero, IntPtr.Zero).ToInt32() == 1;
                pages.Add(pg);
                // property sheet buttons: 12324 Next, 12325 Finish (captioned "Compile" on the summary page).
                // The wizard ignores PSM_PRESSBUTTON (it greys Next and stalls): use real clicks on enabled buttons.
                var compile = FindChild(wizard, "Button", 12325);
                bool last = compile != IntPtr.Zero && Win32.IsWindowVisible(compile) && Win32.Text(compile).Replace("&", "").Trim() == "Compile";
                var button = last ? compile : FindChild(wizard, "Button", 12324);
                if (button == IntPtr.Zero) throw new InvalidOperationException("Neither Next nor Compile found in the compile wizard");
                var ready = DateTime.Now.AddSeconds(120);
                while (!Win32.IsWindowEnabled(button))
                {
                    if (DateTime.Now > ready) throw new TimeoutException("The '" + Win32.Text(button) + "' button of the compile wizard stays disabled");
                    Win32.Sleep(300);
                }
                Win32.Sleep(500);
                _ui.Note("compile wizard '" + header + "': " + (last ? "Compile" : "Next"));
                if (last) _ui.TakeBaseline();
                if (!Win32.MouseClick(wizard, button)) throw new InvalidOperationException("Cannot bring the compile wizard to the foreground to press its buttons");
                if (last) break;
                lastHeader = header;
                if (page == 9) throw new InvalidOperationException("The compile wizard did not reach its summary page");
            }

            // 3. Compile: wait until s7uvmapx has ended and SIMATIC Manager is idle; answer information boxes.
            var start = DateTime.Now;
            while (true)
            {
                _ui.CheckDeadline("compiling the OS");
                var d = _ui.WaitIdleOrDialog("compiling the OS", 3000, x => Progress(x) || x.Handle == wizard);
                if (d != null)
                {
                    // "...Do you want to display the log?" style questions: No, the log file is read below
                    if (d.HasButton("Yes") && d.HasButton("No") && d.Message.IndexOf("log", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        messages.Add(new JObject { ["title"] = d.Title, ["message"] = d.Message, ["answer"] = "No" });
                        _ui.Note("dialog '" + d.Title + "': No");
                        _ui.ClickButton(d.Handle, "No");
                        _ui.WaitGone(d.Handle, "OS compile");
                        _ui.TakeBaseline();
                        continue;
                    }
                    if (InfoBox(d))
                    {
                        messages.Add(new JObject { ["title"] = d.Title, ["message"] = d.Message });
                        _ui.Note("dialog '" + d.Title + "': OK");
                        _ui.ClickButton(d.Handle, "OK");
                        _ui.WaitGone(d.Handle, "OS compile");
                        _ui.TakeBaseline();
                        continue;
                    }
                    throw new UnexpectedDialogException(d, "compiling the OS");
                }
                if (System.Diagnostics.Process.GetProcessesByName("s7uvmapx").Length == 0) break;
                Win32.Sleep(1000);
            }
            result["durationSeconds"] = (int)(DateTime.Now - start).TotalSeconds;
            result["log"] = TransferLog(start.AddSeconds(-30), projectDir);
            result["wizardPages"] = pages;
            result["messages"] = messages;
            result["statusBar"] = _ui.StatusBar();
            return result;
        }
    }
}
