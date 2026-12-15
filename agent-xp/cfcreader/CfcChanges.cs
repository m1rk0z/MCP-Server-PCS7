using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Pcs7CfcReader
{
    /// <summary>
    /// Applies a list of CFC/SFC changes to one CFC database in a single transaction.
    ///   Pcs7CfcReader apply --project-dir &lt;dir&gt; --changes changes.json [--commit] --out result.json
    /// Without --commit every change is resolved and executed, then the transaction is aborted (preview).
    /// With --commit the transaction is committed only if every change succeeded: all or nothing.
    ///
    /// changes.json: { "changes": [ { "op": "...", ... }, ... ] }   (see CfcWriter for the operations)
    /// Paths: "chart\\block.pin"; a block can also be addressed as { "chart": "...", "block": "...", "pin": "..." }.
    /// </summary>
    internal static class CfcChanges
    {
        public static int Run(Dictionary<string, string> opts, string projectDir, List<string> dbs)
        {
            string Opt(string k) => opts.TryGetValue(k, out var v) ? v : null;
            var changesFile = Opt("changes") ?? throw new ArgumentException("--changes is required");
            var commit = opts.ContainsKey("commit");
            var doc = JObject.Parse(File.ReadAllText(changesFile, Encoding.UTF8));
            var changes = (doc["changes"] as JArray) ?? throw new ArgumentException("'changes' array missing");
            var dbFilter = (string)doc["database"];

            var result = new JObject
            {
                ["projectDir"] = projectDir,
                ["mode"] = commit ? "commit" : "preview",
                ["at"] = DateTime.Now.ToString("s"),
            };
            var items = new JArray();
            result["changes"] = items;

            // A project has one CFC database per chart folder (ES_LOC\<n>): pick the one that contains the charts.
            var dbPath = PickDatabase(dbs, changes, dbFilter);
            result["database"] = dbPath;

            bool allOk = true;
            using (var db = new CfcDb())
            {
                var project = db.ProjectId(dbPath);
                var w = new CfcWriter(db, project);
                for (int i = 0; i < changes.Count; i++)
                {
                    var c = (JObject)changes[i];
                    var item = new JObject { ["index"] = i, ["op"] = (string)c["op"] };
                    try
                    {
                        var detail = w.Apply(c);
                        item["ok"] = true;
                        if (detail != null) item["detail"] = detail;
                    }
                    catch (Exception ex)
                    {
                        allOk = false;
                        item["ok"] = false;
                        item["error"] = ex.Message;
                    }
                    items.Add(item);
                    if (!allOk) break;          // stop at the first failure: nothing will be committed
                }

                if (commit && allOk)
                {
                    db.Commit();
                    result["committed"] = true;
                }
                else
                {
                    result["committed"] = false;   // Dispose aborts the transaction
                    if (commit) result["note"] = "A change failed: the transaction was aborted, nothing was written.";
                }
            }
            result["ok"] = allOk;

            var output = Opt("out");
            var text = result.ToString(Formatting.Indented);
            if (output == null) Console.Out.Write(text);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output, text, new UTF8Encoding(false));
                Console.Out.Write(new JObject { ["out"] = Path.GetFullPath(output), ["ok"] = allOk, ["committed"] = result["committed"] }.ToString(Formatting.None));
            }
            return allOk ? 0 : 2;
        }

        private static string PickDatabase(List<string> dbs, JArray changes, string dbFilter)
        {
            if (!string.IsNullOrEmpty(dbFilter))
            {
                var m = dbs.FirstOrDefault(d => d.EndsWith("\\" + dbFilter, StringComparison.OrdinalIgnoreCase) || string.Equals(d, dbFilter, StringComparison.OrdinalIgnoreCase));
                return m ?? throw new ArgumentException("database " + dbFilter + " not found; available: " + string.Join(", ", dbs.ToArray()));
            }
            if (dbs.Count == 1) return dbs[0];
            // Several chart folders: the database that knows the first referenced chart wins.
            var wanted = changes.OfType<JObject>().Select(FirstChart).FirstOrDefault(n => n != null);
            if (wanted == null) throw new ArgumentException("project has several CFC databases: set \"database\" (e.g. \"1\")");
            using (var db = new CfcDb())
            {
                foreach (var d in dbs)
                {
                    ulong p;
                    try { p = db.ProjectId(d); } catch { continue; }
                    foreach (var cpu in db.Cpus(p))
                        if (db.Charts(cpu.Id).Any(ch => string.Equals(ch.Name, wanted, StringComparison.OrdinalIgnoreCase))) return d;
                }
            }
            throw new ArgumentException("chart '" + wanted + "' not found in any CFC database");
        }

        private static string FirstChart(JObject c)
        {
            var chart = (string)c["chart"];
            if (!string.IsNullOrEmpty(chart)) return chart;
            foreach (var k in new[] { "path", "from", "to" })
            {
                var p = (string)c[k];
                if (string.IsNullOrEmpty(p)) continue;
                var i = p.IndexOf('\\');
                if (i > 0) return p.Substring(0, i);
            }
            return null;
        }
    }
}
