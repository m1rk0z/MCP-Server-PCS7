using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pcs7PhTool
{
    /// <summary>
    /// Plant Hierarchy and OS compile for PCS 7 V8 through SIMATIC Manager's own menu commands (GUI automation).
    /// Must run in the interactive session where SIMATIC Manager has the project open; nobody may use the desktop meanwhile.
    ///   Pcs7PhTool read --project P [--path Area1] [--depth n] [--unassigned]
    ///   Pcs7PhTool apply --project P --changes file.json [--commit]
    ///   Pcs7PhTool blockicons --project P --path Area1\Unit1 [--commit] [--no-log]
    ///   Pcs7PhTool consistency --project P [--path Area1] [--commit]
    ///   Pcs7PhTool compile --project P --os "OS(1)" [--commit]
    ///   Pcs7PhTool dump [--project P] [--menus]
    /// Common: --out file (JSON result), --timeout seconds.
    /// Without --commit nothing is changed: paths are resolved and the planned steps reported.
    /// A dialog the tool does not know is reported (title, texts, buttons) and left open; the exit code is then 2.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            JObject result;
            int rc = 0;
            Dictionary<string, string> opts = null;
            SimaticUi ui = null;
            try
            {
                if (args.Length == 0) throw new ArgumentException("command required: read | apply | blockicons | consistency | compile | dump");
                opts = Options(args, 1);
                string Opt(string k) => opts.TryGetValue(k, out var v) ? v : null;
                bool Flag(string k) => opts.ContainsKey(k);
                var cmd = args[0].ToLowerInvariant();
                var timeout = int.TryParse(Opt("timeout"), out var t) && t > 0 ? t : (cmd == "compile" ? 1500 : 600);
                var deadline = DateTime.Now.AddSeconds(timeout);
                if (cmd == "dump") result = Dump(Opt("project"), Flag("menus"), deadline);
                else
                {
                    ui = SimaticUi.Attach(Opt("project"), deadline);
                    var ops = new PhOps(ui);
                    switch (cmd)
                    {
                        case "read":
                            result = ops.Read(Opt("path"), int.TryParse(Opt("depth"), out var d) ? d : -1, Flag("unassigned"));
                            break;
                        case "apply":
                            var file = Opt("changes") ?? throw new ArgumentException("--changes is required");
                            var doc = JToken.Parse(File.ReadAllText(file, Encoding.UTF8));
                            var changes = doc as JArray ?? (JArray)doc["changes"];
                            result = ops.Apply(changes, Flag("commit"));
                            rc = (bool)result["ok"] ? 0 : 2;
                            break;
                        case "blockicons":
                            result = ops.BlockIcons(Opt("path") ?? throw new ArgumentException("--path is required"), Flag("commit"), !Flag("no-log"));
                            break;
                        case "consistency":
                            result = ops.CheckConsistency(Opt("path"), Flag("commit"));
                            break;
                        case "compile":
                            result = ops.CompileOs(Opt("os") ?? throw new ArgumentException("--os is required"), Flag("commit"));
                            break;
                        default: throw new ArgumentException("unknown command " + args[0]);
                    }
                    result["ok"] = result["ok"] ?? true;
                }
            }
            catch (UnexpectedDialogException ex)
            {
                result = new JObject { ["ok"] = false, ["error"] = ex.Message, ["dialog"] = ex.Dialog.ToJson() };
                rc = 2;
            }
            catch (Exception ex)
            {
                result = new JObject { ["ok"] = false, ["error"] = ex.Message };
                rc = ex is ArgumentException ? 1 : 2;
            }
            if (ui != null && ui.Log.Count > 0) result["uiLog"] = ui.Log;
            var text = result.ToString(Formatting.Indented);
            string output = null;
            if (opts != null) opts.TryGetValue("out", out output);
            if (output == null) Console.Out.Write(text);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output, text, new UTF8Encoding(false));
                Console.Out.Write(new JObject { ["out"] = Path.GetFullPath(output) }.ToString(Formatting.None));
            }
            if (rc == 1) Console.Error.WriteLine("ERROR: " + result["error"]);
            return rc;
        }

        /// <summary>Diagnostics: SIMATIC Manager windows, project windows, open dialogs and (optionally) the menu tree.</summary>
        private static JObject Dump(string project, bool menus, DateTime deadline)
        {
            var o = new JObject();
            var mains = new JArray();
            foreach (var m in SimaticUi.MainWindows())
            {
                var children = new JArray();
                foreach (var c in SimaticUi.MdiChildren(m)) children.Add(Win32.Text(c));
                mains.Add(new JObject { ["title"] = Win32.Text(m), ["enabled"] = Win32.IsWindowEnabled(m), ["projectWindows"] = children });
            }
            o["simaticManager"] = mains;
            var dialogs = new JArray();
            foreach (var h in Win32.TopWindows())
                if (Win32.ClassOf(h) == "#32770") dialogs.Add(DialogInfo.Read(h).ToJson());
            o["dialogs"] = dialogs;
            if (menus && !string.IsNullOrEmpty(project))
            {
                var ui = SimaticUi.Attach(project, deadline);
                o["menu"] = ui.MenuTree();
            }
            return o;
        }

        private static Dictionary<string, string> Options(string[] args, int start)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = start; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) throw new ArgumentException("Unexpected argument " + args[i]);
                var key = args[i].Substring(2);
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) d[key] = args[++i]; else d[key] = "true";
            }
            return d;
        }
    }
}
