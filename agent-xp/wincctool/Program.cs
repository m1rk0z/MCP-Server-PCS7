using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pcs7WinccTool
{
    /// <summary>
    /// WinCC V7 picture tool through Graphics Designer automation (grafexe.Application).
    /// Must run in the interactive session of the user that has the OS project open in WinCC Explorer.
    ///   Pcs7WinccTool status
    ///   Pcs7WinccTool pictures [--all] [--expect-project text]
    ///   Pcs7WinccTool read --picture Name.pdl [--objects a,b] [--all-properties] [--out file]
    ///   Pcs7WinccTool apply --changes file.json [--commit] [--out file]
    /// apply without --commit: every change is executed on the opened picture, then the picture is closed WITHOUT saving.
    /// With --commit the picture is saved only if all its changes succeeded.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            object app = null;
            try
            {
                if (args.Length == 0) throw new ArgumentException("command required: status | pictures | read | apply");
                var opts = Options(args.Skip(1).ToArray());
                string Opt(string k) => opts.TryGetValue(k, out var v) ? v : null;
                app = Com.Create("grafexe.Application");
                var gd = new Graphics(app);
                gd.CheckProject(Opt("expect-project"));
                JToken result;
                int rc = 0;
                switch (args[0].ToLowerInvariant())
                {
                    case "status": result = gd.Status(); break;
                    case "pictures": result = gd.Pictures(opts.ContainsKey("all")); break;
                    case "read":
                        result = gd.Read(Opt("picture") ?? throw new ArgumentException("--picture is required"),
                            Opt("objects")?.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries), opts.ContainsKey("all-properties"));
                        break;
                    case "apply":
                        var doc = JObject.Parse(File.ReadAllText(Opt("changes") ?? throw new ArgumentException("--changes is required"), Encoding.UTF8));
                        var res = gd.Apply((JArray)doc["changes"], opts.ContainsKey("commit"));
                        result = res;
                        rc = (bool)res["ok"] ? 0 : 2;
                        break;
                    default: throw new ArgumentException("unknown command " + args[0]);
                }
                var text = result.ToString(Formatting.Indented);
                var output = Opt("out");
                if (output == null) Console.Out.Write(text);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                    File.WriteAllText(output, text, new UTF8Encoding(false));
                    Console.Out.Write(new JObject { ["out"] = Path.GetFullPath(output) }.ToString(Formatting.None));
                }
                return rc;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("ERROR: " + ex.Message);
                return 1;
            }
            finally { Com.Release(app); }
        }

        private static Dictionary<string, string> Options(string[] args)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--")) throw new ArgumentException("Unexpected argument " + args[i]);
                var key = args[i].Substring(2);
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--")) d[key] = args[++i]; else d[key] = "true";
            }
            return d;
        }
    }
}
