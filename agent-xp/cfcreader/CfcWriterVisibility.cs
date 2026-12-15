using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using static Pcs7CfcReader.CfcDbWrite;

namespace Pcs7CfcReader
{
    /// <summary>
    /// Pin visibility (S7_visible) through cfc_ParaAttrSet selector 2. cfc_BlockCreate does not apply the block type's
    /// default visibility (the editor does it after insert): new blocks are made visible here.
    /// </summary>
    internal sealed unsafe partial class CfcWriter
    {
        /// <summary>{op:'setVisible', chart, block, pins:['In1','Out']|'all'|'connected', visible:true}</summary>
        private JToken SetVisible(JObject c)
        {
            var chart = Req(c, "chart");
            var block = Req(c, "block");
            var visible = (bool?)c["visible"] ?? true;
            var b = Block(chart, block);
            var pins = SelectPins(chart, block, c["pins"]);
            var map = new Dictionary<ulong, bool>(); foreach (var p in pins) map[p.Id] = visible;
            var changed = ApplyVisibility(b.Id, map);
            var res = new JObject { ["block"] = chart + "\\" + b.Name, ["visible"] = visible, ["pins"] = new JArray(pins.Select(p => p.Name).ToArray()), ["changed"] = changed };
            // more visible rows make the block taller: it may now touch a neighbour or the sheet border
            var me = BoxOf(b.Id, b.Name);
            if (me != null)
            {
                var problem = CfcLayout.Problem(me.Value, Boxes(chart, b.Id));
                if (problem != null) res["warning"] = "position conflict (" + problem + "): the editor draws the block without I/Os; run checkLayout with fix:true or setPosition";
            }
            return res;
        }

        /// <summary>
        /// After createBlock: 'default' copies the visibility of an existing instance of the same block type in the project
        /// (falls back to all I/Os); 'all', 'none', or an array of pin names.
        /// </summary>
        private JToken DefaultVisibility(string chart, string blockName, string type, JToken mode)
        {
            ForgetBlocks(chart);
            var b = Block(chart, blockName);
            var pins = db.Parameters(b.Id, false).Where(p => !p.IsMember || p.IsStructure).ToList();
            var m = mode == null ? "default" : mode.Type == JTokenType.Array ? "list" : ((string)mode ?? "default").ToLowerInvariant();
            var wanted = new Dictionary<ulong, bool>();
            string source = m;
            if (m == "none") return new JObject { ["mode"] = "none" };
            if (m == "list")
            {
                var names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); foreach (var x in (JArray)mode) names[(string)x] = true;
                foreach (var p in pins) if (names.ContainsKey(p.Name)) wanted[p.Id] = true;
            }
            else
            {
                Dictionary<string, bool> pattern = null;
                if (m == "default") pattern = PatternFromExistingInstance(type, b.Id, out source);
                foreach (var p in pins)
                    wanted[p.Id] = pattern == null ? true : (pattern.TryGetValue(p.Name, out var v) && v);
                if (pattern == null) source = "all (no other instance of " + type + " found)";
            }
            var changed = ApplyVisibility(b.Id, wanted);
            ForgetPins(b.Id);
            return new JObject { ["mode"] = m, ["source"] = source, ["visiblePins"] = wanted.Values.Where(x => x).Count(), ["changed"] = changed };
        }

        /// <summary>Visibility of the instance of the same type with the most visible pins (instances with everything hidden are skipped).</summary>
        private Dictionary<string, bool> PatternFromExistingInstance(string type, ulong exclude, out string source)
        {
            source = null;
            Dictionary<string, bool> best = null;
            int bestCount = 0;
            LoadCharts();
            foreach (var kv in charts)
            {
                List<CfcObject> objs;
                try { objs = db.Objects(kv.Value); } catch { continue; }
                foreach (var inst in objs)
                {
                    if (inst.Id == exclude || !string.Equals(inst.Type, type, StringComparison.OrdinalIgnoreCase)) continue;
                    var d = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    int n = 0;
                    foreach (var p in db.Parameters(inst.Id, false)) { d[p.Name] = p.Visible; if (p.Visible) n++; }
                    if (n > bestCount) { bestCount = n; best = d; source = "like " + kv.Key + "\\" + inst.Name + " (" + n + " visible)"; }
                }
                if (bestCount >= 4 && best != null) break;   // good enough, avoid scanning the whole project
            }
            return best;
        }

        private List<CfcParameter> SelectPins(string chart, string block, JToken sel)
        {
            var b = Block(chart, block);
            var all = db.Parameters(b.Id, true).Where(p => !p.IsMember || p.IsStructure).ToList();
            if (sel == null || (sel.Type == JTokenType.String && (string)sel == "all")) return all;
            if (sel.Type == JTokenType.String && (string)sel == "connected") return all.Where(p => p.Connected || p.Source != null).ToList();
            var names = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); foreach (var x in (JArray)sel) names[(string)x] = true;
            var res = all.Where(p => names.ContainsKey(p.Name)).ToList();
            var missing = new List<string>(); foreach (var n in names.Keys) if (!res.Any(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase))) missing.Add(n);
            if (missing.Count > 0) throw new ArgumentException("pins not found on " + chart + "\\" + block + ": " + string.Join(", ", missing.ToArray()));
            return res;
        }

        private int ApplyVisibility(ulong blockId, Dictionary<ulong, bool> wanted)
        {
            int n = 0;
            foreach (var kv in wanted)
            {
                var a = new byte[ParaAttrOneSize + 4];
                BitConverter.GetBytes(kv.Value ? 1 : 0).CopyTo(a, 0);
                BitConverter.GetBytes(AttrVisible).CopyTo(a, 4);
                fixed (byte* p = a) CfcDb.Check("cfc_ParaAttrSet S7_visible", cfc_ParaAttrSet(kv.Key, p, db.Session));
                n++;
            }
            ForgetPins(blockId);
            return n;
        }
    }
}
