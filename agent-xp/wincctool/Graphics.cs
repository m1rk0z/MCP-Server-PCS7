using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Pcs7WinccTool
{
    /// <summary>Graphics Designer object model (IHMIApplication / IHMIDocument / IHMIObject / IHMIProperty).</summary>
    internal sealed class Graphics
    {
        private const int OpenInvisible = 2;          // HMIOpenDocumentType
        private const int DynVariableDirect = 0;      // HMIDynamicCreationType
        private static readonly string[] MainProps = { "Left", "Top", "Width", "Height", "Layer", "Visible" };

        private readonly object app;

        public Graphics(object app) { this.app = app; }

        public string ProjectFile => Com.Str(app, "ProjectName");

        public string GraCS
        {
            get
            {
                var mcp = ProjectFile;
                if (string.IsNullOrEmpty(mcp)) throw new InvalidOperationException("Graphics Designer is not connected to a WinCC project: open the OS project in WinCC Explorer first");
                return Path.Combine(Path.GetDirectoryName(mcp), "GraCS");
            }
        }

        public void CheckProject(string expect)
        {
            var connected = Com.Get(app, "IsConnectedToProject");
            if (!(connected is bool b && b)) throw new InvalidOperationException("Graphics Designer is not connected to a WinCC project: open the OS project in WinCC Explorer first");
            if (!string.IsNullOrEmpty(expect) && (ProjectFile ?? "").IndexOf(expect, StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("the WinCC project open is '" + ProjectFile + "', not '" + expect + "'");
        }

        public JObject Status() => new JObject
        {
            ["version"] = Com.Str(app, "Version"),
            ["project"] = ProjectFile,
            ["connected"] = true,
            ["gracs"] = GraCS,
            ["openDocuments"] = Convert.ToInt32(Com.Get(Com.Get(app, "Documents"), "Count")),
        };

        public JObject Pictures(bool all)
        {
            var arr = new JArray();
            foreach (var f in new DirectoryInfo(GraCS).GetFiles("*.pdl").OrderBy(f => f.Name))
            {
                if (!all && f.Name.StartsWith("@")) continue;
                arr.Add(new JObject { ["name"] = f.Name, ["bytes"] = f.Length, ["modified"] = f.LastWriteTime.ToString("s") });
            }
            return new JObject { ["project"] = ProjectFile, ["gracs"] = GraCS, ["count"] = arr.Count, ["pictures"] = arr };
        }

        // ------------------------------------------------------------------ read

        public JObject Read(string picture, string[] objects, bool allProps)
        {
            var doc = Open(picture, out var opened);
            try
            {
                var arr = new JArray();
                var hmiObjects = Com.Get(doc, "HMIObjects");
                int n = Convert.ToInt32(Com.Get(hmiObjects, "Count"));
                for (int i = 1; i <= n; i++)
                {
                    var o = Com.Get(hmiObjects, "Item", i);
                    var name = Com.Str(o, "ObjectName");
                    if (objects != null && !objects.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) continue;
                    arr.Add(Describe(o, allProps));
                }
                return new JObject
                {
                    ["picture"] = PictureName(picture),
                    ["width"] = Com.Str(doc, "Width"), ["height"] = Com.Str(doc, "Height"), ["modified"] = Com.Str(doc, "Modified"),
                    ["objectCount"] = n,
                    ["objects"] = arr,
                };
            }
            finally { if (opened) Close(doc, false); }
        }

        private JObject Describe(object o, bool allProps)
        {
            var j = new JObject { ["name"] = Com.Str(o, "ObjectName"), ["type"] = Com.Str(o, "Type") };
            foreach (var p in MainProps) j[p.ToLowerInvariant()] = PropValue(o, p);
            var props = new JObject();
            var dyn = new JObject();
            var coll = Com.Get(o, "Properties");
            int n = Convert.ToInt32(Com.Get(coll, "Count"));
            for (int i = 1; i <= n; i++)
            {
                object p;
                try { p = Com.Get(coll, "Item", i); } catch { continue; }
                var pname = Com.Str(p, "Name");
                if (pname == null) continue;
                var d = DynamicOf(p);
                if (d != null) dyn[pname] = d;
                if (allProps && !MainProps.Contains(pname)) props[pname] = ToToken(SafeGet(p, "value"));
            }
            if (dyn.Count > 0) j["dynamics"] = dyn;
            if (allProps) j["properties"] = props;
            return j;
        }

        private static JToken DynamicOf(object prop)
        {
            object d;
            try
            {
                var state = Com.Get(prop, "DynamicStateType");
                if (state == null || Convert.ToInt32(state) == 0) return null;
                d = Com.Get(prop, "Dynamic");
            }
            catch { return null; }
            if (d == null) return null;
            var j = new JObject { ["kind"] = Com.Str(d, "Type") };
            var tag = Com.Str(d, "VarName");
            if (tag != null) { j["tag"] = tag; j["cycle"] = Com.Str(d, "CycleType"); }
            var code = Com.Str(d, "SourceCode");
            if (code != null) j["code"] = code.Length > 400 ? code.Substring(0, 400) + "..." : code;
            return j;
        }

        private static JToken PropValue(object o, string name)
        {
            try { return ToToken(Com.Get(Com.Get(Com.Get(o, "Properties"), "Item", name), "value")); } catch { return null; }
        }

        private static object SafeGet(object o, string name) { try { return Com.Get(o, name); } catch { return null; } }

        private static JToken ToToken(object v)
        {
            if (v == null) return JValue.CreateNull();
            switch (v)
            {
                case bool b: return b;
                case int i: return i;
                case short s: return s;
                case long l: return l;
                case float f: return f;
                case double d: return d;
                case string s2: return s2;
                default: return Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }

        // ------------------------------------------------------------------ apply

        /// <summary>Changes grouped by picture; each picture is saved (commit) only if all its changes succeeded.</summary>
        public JObject Apply(JArray changes, bool commit)
        {
            var items = new JArray();
            bool allOk = true;
            // group by picture, keeping the original order and index
            var groups = new List<KeyValuePair<string, List<KeyValuePair<JObject, int>>>>();
            for (int k = 0; k < changes.Count; k++)
            {
                var ch = (JObject)changes[k];
                var pic = PictureName(Req(ch, "picture"));
                var grp = groups.FirstOrDefault(x => string.Equals(x.Key, pic, StringComparison.OrdinalIgnoreCase));
                if (grp.Value == null) { grp = new KeyValuePair<string, List<KeyValuePair<JObject, int>>>(pic, new List<KeyValuePair<JObject, int>>()); groups.Add(grp); }
                grp.Value.Add(new KeyValuePair<JObject, int>(ch, k));
            }
            foreach (var g in groups)
            {
                object doc = null;
                bool opened = false, ok = true;
                try
                {
                    foreach (var pair in g.Value)
                    {
                        var c = pair.Key; var i = pair.Value;
                        var item = new JObject { ["index"] = i, ["picture"] = g.Key, ["op"] = (string)c["op"] };
                        try
                        {
                            if ((string)c["op"] == "createPicture")
                            {
                                if (File.Exists(Path.Combine(GraCS, g.Key))) throw new ArgumentException("picture " + g.Key + " already exists");
                                doc = Com.Call(Com.Get(app, "Documents"), "Add", OpenInvisible);
                                opened = true;
                                if (c["width"] != null) Com.Set(doc, "Width", (int)c["width"]);
                                if (c["height"] != null) Com.Set(doc, "Height", (int)c["height"]);
                                item["detail"] = new JObject { ["created"] = g.Key };
                            }
                            else
                            {
                                if (doc == null) { doc = Open(g.Key, out opened); }
                                item["detail"] = ApplyOne(doc, c);
                            }
                            item["ok"] = true;
                        }
                        catch (Exception ex) { ok = false; item["ok"] = false; item["error"] = ex.Message; }
                        items.Add(item);
                        if (!ok) break;
                    }
                }
                finally
                {
                    if (doc != null && opened)
                    {
                        var save = commit && ok;
                        try
                        {
                            if (save)
                            {
                                var path = Path.Combine(GraCS, g.Key);
                                if (File.Exists(path)) Com.Call(doc, "Save"); else Com.Call(doc, "SaveAs", path);
                            }
                        }
                        catch (Exception ex) { ok = false; items.Add(new JObject { ["picture"] = g.Key, ["op"] = "save", ["ok"] = false, ["error"] = ex.Message }); }
                        Close(doc, false);
                    }
                }
                allOk &= ok;
                if (!ok) break;   // pictures already saved stay saved; later pictures are not touched
            }
            return new JObject
            {
                ["mode"] = commit ? "commit" : "preview",
                ["project"] = ProjectFile,
                ["ok"] = allOk,
                ["saved"] = commit && allOk,
                ["changes"] = items,
            };
        }

        private JToken ApplyOne(object doc, JObject c)
        {
            var op = (string)c["op"];
            var objects = Com.Get(doc, "HMIObjects");
            switch (op)
            {
                case "addObject":
                {
                    var name = Req(c, "name");
                    if (Find(objects, name) != null) throw new ArgumentException("object '" + name + "' already exists");
                    var o = Com.Call(objects, "AddHMIObject", name, Req(c, "type"));
                    Place(o, c);
                    var props = SetProps(o, c["props"] as JObject);
                    var links = SetLinks(o, c["links"] as JObject, c);
                    return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["type"] = Com.Str(o, "Type"), ["props"] = props, ["links"] = links };
                }
                case "setProperty":
                {
                    var o = Obj(objects, Req(c, "object"));
                    var prop = Req(c, "prop");
                    var old = PropValue(o, prop);
                    SetProp(o, prop, c["value"]);
                    return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["prop"] = prop, ["old"] = old, ["new"] = PropValue(o, prop) };
                }
                case "setProperties":
                {
                    var o = Obj(objects, Req(c, "object"));
                    return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["props"] = SetProps(o, c["props"] as JObject) };
                }
                case "setLink":
                {
                    var o = Obj(objects, Req(c, "object"));
                    return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["links"] = SetLinks(o, new JObject { [Req(c, "prop")] = Req(c, "tag") }, c) };
                }
                case "removeLink":
                {
                    var o = Obj(objects, Req(c, "object"));
                    var p = Com.Get(Com.Get(o, "Properties"), "Item", Req(c, "prop"));
                    var old = DynamicOf(p);
                    Com.Call(p, "DeleteDynamic");
                    return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["prop"] = (string)c["prop"], ["old"] = old };
                }
                case "move":
                {
                    var o = Obj(objects, Req(c, "object"));
                    var old = new JObject { ["left"] = PropValue(o, "Left"), ["top"] = PropValue(o, "Top"), ["width"] = PropValue(o, "Width"), ["height"] = PropValue(o, "Height") };
                    Place(o, c);
                    return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["old"] = old, ["new"] = new JObject { ["left"] = PropValue(o, "Left"), ["top"] = PropValue(o, "Top"), ["width"] = PropValue(o, "Width"), ["height"] = PropValue(o, "Height") } };
                }
                case "copyObject":
                    return CopyObject(doc, objects, c);
                default:
                    throw new ArgumentException("unknown op '" + op + "' (createPicture, addObject, setProperty, setProperties, setLink, removeLink, move, copyObject)");
            }
        }

        /// <summary>{op:'copyObject', picture, fromPicture, object, name, left?, top?} - copy through the Graphics Designer clipboard (keeps dynamics).</summary>
        private JToken CopyObject(object doc, object objects, JObject c)
        {
            var name = Req(c, "name");
            if (Find(objects, name) != null) throw new ArgumentException("object '" + name + "' already exists");
            var src = Open(Req(c, "fromPicture"), out var srcOpened);
            try
            {
                var srcObjects = Com.Get(src, "HMIObjects");
                var so = Obj(srcObjects, Req(c, "object"));
                Com.Call(Com.Get(src, "Selection"), "DeselectAll");
                Com.Set(so, "Selected", true);
                Com.Call(src, "CopySelection");
                Com.Call(Com.Get(doc, "Selection"), "DeselectAll");
                Com.Call(doc, "PasteClipboard");
                var sel = Com.Get(doc, "Selection");
                if (Convert.ToInt32(Com.Get(sel, "Count")) != 1) throw new InvalidOperationException("paste did not select exactly one object");
                var o = Com.Get(sel, "Item", 1);
                Com.Set(o, "ObjectName", name);
                Place(o, c);
                Com.Call(sel, "DeselectAll");
                return new JObject { ["object"] = Com.Str(o, "ObjectName"), ["type"] = Com.Str(o, "Type"), ["from"] = PictureName(Req(c, "fromPicture")) + "/" + Req(c, "object") };
            }
            finally { if (srcOpened) Close(src, false); }
        }

        private static void Place(object o, JObject c)
        {
            foreach (var k in new[] { "left", "top", "width", "height" })
                if (c[k] != null) SetProp(o, char.ToUpperInvariant(k[0]) + k.Substring(1), c[k]);
        }

        private static JObject SetProps(object o, JObject props)
        {
            var res = new JObject();
            if (props == null) return res;
            foreach (var kv in props) { SetProp(o, kv.Key, kv.Value); res[kv.Key] = PropValue(o, kv.Key); }
            return res;
        }

        private static void SetProp(object o, string name, JToken value)
        {
            object p;
            try { p = Com.Get(Com.Get(o, "Properties"), "Item", name); }
            catch (Exception ex) { throw new ArgumentException("object '" + Com.Str(o, "ObjectName") + "' has no property '" + name + "': " + ex.Message); }
            Com.Set(p, "value", ToVariant(value));
        }

        /// <summary>links: { "OutputValue": "Tag/Name", ... } -> direct tag connection with the given cycle (default: on change).</summary>
        private static JObject SetLinks(object o, JObject links, JObject c)
        {
            var res = new JObject();
            if (links == null) return res;
            var cycle = c["cycle"] != null ? (int)c["cycle"] : 0;
            foreach (var kv in links)
            {
                var p = Com.Get(Com.Get(o, "Properties"), "Item", kv.Key);
                var d = Com.Call(p, "CreateDynamic", DynVariableDirect, (string)kv.Value);
                try { Com.Set(d, "CycleType", cycle); } catch { }
                res[kv.Key] = DynamicOf(p);
            }
            return res;
        }

        private static object ToVariant(JToken v)
        {
            switch (v?.Type)
            {
                case JTokenType.Integer: { var l = (long)v; return l >= int.MinValue && l <= int.MaxValue ? (object)(int)l : l; }
                case JTokenType.Float: return (double)v;
                case JTokenType.Boolean: return (bool)v;
                case null: case JTokenType.Null: return null;
                default: return (string)v;
            }
        }

        // ------------------------------------------------------------------ documents

        private object Open(string picture, out bool opened)
        {
            var name = PictureName(picture);
            var path = Path.Combine(GraCS, name);
            // already open (e.g. by the user)? refuse: we would modify the user's unsaved state
            var docs = Com.Get(app, "Documents");
            int n = Convert.ToInt32(Com.Get(docs, "Count"));
            for (int i = 1; i <= n; i++)
            {
                var d = Com.Get(docs, "Item", i);
                if (string.Equals(Com.Str(d, "Name"), name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("picture " + name + " is open in Graphics Designer: close it first");
            }
            if (!File.Exists(path)) throw new FileNotFoundException("picture not found: " + path);
            opened = true;
            return Com.Call(docs, "Open", path, OpenInvisible);
        }

        private void Close(object doc, bool save)
        {
            try
            {
                if (!save) { try { Com.Set(doc, "Modified", false); } catch { } }
                Com.Call(doc, "Close");
            }
            catch { }
            Com.Release(doc);
        }

        private static string PictureName(string picture)
        {
            var n = Path.GetFileName(picture.Replace('/', '\\'));
            return n.EndsWith(".pdl", StringComparison.OrdinalIgnoreCase) ? n : n + ".Pdl";
        }

        private static object Find(object objects, string name)
        {
            int n = Convert.ToInt32(Com.Get(objects, "Count"));
            for (int i = 1; i <= n; i++)
            {
                var o = Com.Get(objects, "Item", i);
                if (string.Equals(Com.Str(o, "ObjectName"), name, StringComparison.OrdinalIgnoreCase)) return o;
            }
            return null;
        }

        private static object Obj(object objects, string name) => Find(objects, name) ?? throw new ArgumentException("object '" + name + "' not found");

        private static string Req(JObject c, string key)
        {
            var v = (string)c[key];
            if (string.IsNullOrEmpty(v)) throw new ArgumentException("'" + key + "' is required");
            return v;
        }
    }
}
