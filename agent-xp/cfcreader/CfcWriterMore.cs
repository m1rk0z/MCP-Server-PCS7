using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using static Pcs7CfcReader.CfcDbWrite;
using static Pcs7CfcReader.SfcApi;

namespace Pcs7CfcReader
{
    /// <summary>
    /// Block rename, pin-symbol connections, I/O count of extensible blocks, SFC alternative branches and jumps.
    /// Signatures: docs/re/cfc_write_api_v80.md section 15 (also present in CFC V9.0 SP7).
    /// </summary>
    internal sealed unsafe partial class CfcWriter
    {
        private const int MaxBlockName = 16;
        private const int SymbolConnectKind = 2;

        // ------------------------------------------------------------------ block rename

        /// <summary>{op:'renameBlock', chart, block, name} - interconnections stay; the OS tag names of the block change.</summary>
        private JToken RenameBlock(JObject c)
        {
            var chart = Req(c, "chart");
            var b = Block(chart, Req(c, "block"));
            var name = Req(c, "name");
            if (name.Length > MaxBlockName) throw new ArgumentException("block name longer than " + MaxBlockName + " characters: " + name);
            if (name.IndexOfAny(new[] { '\\', '.', '"', '\'', '/' }) >= 0) throw new ArgumentException("\\ . \" ' / are not allowed in block names: " + name);
            if (!string.Equals(name, b.Name, StringComparison.OrdinalIgnoreCase) &&
                db.Objects(ChartId(chart)).Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("a block named '" + name + "' already exists in " + chart);
            var buf = new byte[0x40];
            Put(buf, 0, name, MaxBlockName);
            fixed (byte* p = buf) CfcDb.Check("cfc_BlockRename (" + chart + "\\" + b.Name + " -> " + name + ")", cfc_BlockRename(b.Id, p, db.Session));
            ForgetBlocks(chart);
            var now = db.Objects(ChartId(chart)).FirstOrDefault(o => o.Id == b.Id);
            if (now == null || !string.Equals(now.Name, name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("rename not stored: the block is now named '" + (now?.Name ?? "?") + "'");
            return new JObject
            {
                ["block"] = chart + "\\" + now.Name, ["old"] = b.Name, ["type"] = b.Type,
                ["note"] = "The OS tag names of the block change: compile the OS after compiling the charts.",
            };
        }

        // ------------------------------------------------------------------ pin <-> symbol

        /// <summary>{op:'connectSymbol', path:'chart\\block.pin', symbol} - the symbol must exist in the symbol table.</summary>
        private JToken ConnectSymbol(JObject c)
        {
            var r = PinRefOf(c, "path");
            var symbol = Req(c, "symbol");
            var pin = Pin(r.Chart, r.Block, r.Pin);
            if (pin.IsStructure) throw new ArgumentException(r + " is a structure: connect its members");
            if (!string.IsNullOrEmpty(pin.TagSymbol) || !string.IsNullOrEmpty(pin.TagAddress))
                throw new ArgumentException(r + " is already connected to " + (pin.TagSymbol ?? pin.TagAddress) + ": disconnectSymbol first");
            if (!string.IsNullOrEmpty(pin.Source) || (pin.Sinks != null && pin.Sinks.Count > 0))
                throw new ArgumentException(r + " is interconnected to another pin: disconnect it first");
            if (pin.Direction == "OUT")
            {
                var writers = OutputsWritingSymbol(CpuOf(ChartId(r.Chart)), symbol);
                if (writers.Count > 0) throw new ArgumentException("symbol '" + symbol + "' is already written by " + string.Join(", ", writers.ToArray()) + ": one output only");
            }
            // spec +8: CFC V8.0 SP1 takes 1 for an input reading a symbol (2 and 0 refused); V9.0 SP7 accepts iea_ParaConnectSet with 0
            var tried = new List<string>();
            string used = null;
            foreach (var attempt in (CfcDb.IsV8 ? new[] { "cfc:1", "cfc:2", "iea:1", "iea:0" } : new[] { "iea:0", "iea:1", "cfc:1", "cfc:2" }))
            {
                var spec = new byte[0x400];
                BitConverter.GetBytes(SymbolConnectKind).CopyTo(spec, 4);
                BitConverter.GetBytes(int.Parse(attempt.Substring(4))).CopyTo(spec, 8);
                Put(spec, 0x14, symbol, 0x33);
                ulong rc;
                fixed (byte* s = spec)
                {
                    if (attempt.StartsWith("cfc")) { int flag = 0; ulong gv = 0; rc = cfc_ParaConnectSet(pin.Id, 0, s, &flag, &gv, db.Session); }
                    else { var info = new byte[0x100]; fixed (byte* o = info) rc = iea_ParaConnectSet(pin.Id, 0, s, o, db.Session); }
                }
                if (!CfcDb.IsError(rc)) { used = attempt; break; }
                tried.Add(attempt + " 0x" + rc.ToString("X16"));
            }
            if (used == null)
                throw new InvalidOperationException("connection of " + r + " to symbol '" + symbol + "' refused (" + string.Join("; ", tried.ToArray()) +
                    "): check that the symbol exists in the symbol table with a matching data type, and that an output does not write an address twice");
            ForgetPins(Block(r.Chart, r.Block).Id);
            var now = Pin(r.Chart, r.Block, r.Pin);
            if (!string.Equals(now.TagSymbol, symbol, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("connection not stored: " + r + " now shows '" + (now.TagSymbol ?? now.TagAddress ?? "nothing") + "'");
            return new JObject { ["path"] = r.ToString(), ["symbol"] = now.TagSymbol, ["address"] = now.TagAddress, ["symbolComment"] = now.TagComment, ["call"] = used };
        }

        /// <summary>{op:'disconnectSymbol', path, symbol?} - removes the connection of a pin to a symbol (symbol, if given, must match).</summary>
        private JToken DisconnectSymbol(JObject c)
        {
            var r = PinRefOf(c, "path");
            var pin = Pin(r.Chart, r.Block, r.Pin);
            var want = (string)c["symbol"];
            if (pin.TagGlobalVar == 0 || (string.IsNullOrEmpty(pin.TagSymbol) && string.IsNullOrEmpty(pin.TagAddress)))
                throw new ArgumentException(r + " is not connected to a symbol");
            if (!string.IsNullOrEmpty(want) && !string.Equals(want, pin.TagSymbol, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(r + " is connected to '" + (pin.TagSymbol ?? pin.TagAddress) + "', not to '" + want + "'");
            var spec = new byte[0x400];
            BitConverter.GetBytes(SymbolConnectKind).CopyTo(spec, 4);
            fixed (byte* s = spec)
                CfcDb.Check("iea_ParaConnectDelete (" + r + ")", iea_ParaConnectDelete(pin.Id, pin.TagGlobalVar, s, db.Session));
            ForgetPins(Block(r.Chart, r.Block).Id);
            var now = Pin(r.Chart, r.Block, r.Pin);
            if (!string.IsNullOrEmpty(now.TagSymbol) || !string.IsNullOrEmpty(now.TagAddress))
                throw new InvalidOperationException("still connected to " + (now.TagSymbol ?? now.TagAddress));
            return new JObject { ["path"] = r.ToString(), ["removed"] = pin.TagSymbol ?? pin.TagAddress };
        }

        private List<string> OutputsWritingSymbol(ulong cpu, string symbol)
        {
            var list = new List<string>();
            LoadCharts();
            foreach (var kv in charts)
            {
                if (CpuOf(kv.Value) != cpu) continue;
                foreach (var o in db.Objects(kv.Value))
                    foreach (var p in db.Parameters(o.Id, false))
                        if (p.Direction == "OUT" && string.Equals(p.TagSymbol, symbol, StringComparison.OrdinalIgnoreCase))
                            list.Add(kv.Key + "\\" + o.Name + "." + p.Name);
            }
            return list;
        }

        // ------------------------------------------------------------------ extensible blocks

        /// <summary>{op:'setInputCount', chart, block, count} - number of I/Os of an extensible block (AND, OR, ADD...).</summary>
        private JToken SetInputCount(JObject c)
        {
            var chart = Req(c, "chart");
            var b = Block(chart, Req(c, "block"));
            var count = (int?)c["count"] ?? throw new ArgumentException("'count' is required");
            var before = db.Parameters(b.Id, false).Count;
            SetIoCount(b.Id, count, chart + "\\" + b.Name);
            ForgetPins(b.Id);
            return new JObject { ["block"] = chart + "\\" + b.Name, ["count"] = count, ["pinsBefore"] = before, ["pinsAfter"] = db.Parameters(b.Id, false).Count };
        }

        internal void SetIoCount(ulong block, int count, string what)
        {
            if (count < 1 || count > 1000) throw new ArgumentException("count must be 1..1000");
            var info = new byte[0x40];
            BitConverter.GetBytes((short)count).CopyTo(info, 4);
            fixed (byte* p = info)
                CfcDb.Check("cfc_ParasGenChange (" + what + ", " + count + ")", cfc_ParasGenChange(block, p, db.Session), "the block type may not be extensible");
        }

        // ------------------------------------------------------------------ SFC branches and jumps

        /// <summary>
        /// {op:'sfcInsertBranch', chart, after:step, transitions:[names, one per lane], step?:name of the step after the join}
        /// Alternative branch after a step: one lane per transition, then the joining step.
        /// </summary>
        private JToken SfcInsertBranch(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var anchor = FindElem(chart, chartName, Req(c, "after"), 0);
            var lanes = (c["transitions"] as JArray)?.Select(t => (string)t).ToList() ?? new List<string>();
            int n = lanes.Count > 0 ? lanes.Count : ((int?)c["lanes"] ?? 0);
            if (n < 2) throw new ArgumentException("an alternative branch needs at least 2 lanes: give 'transitions' (one name per lane)");
            CheckFreeNames(chart, new List<string>(lanes) { (string)c["step"] });
            var before = IdSet(Sfc.Walk(chart).Select(e => e.Id));
            var used = TopoInsertAny(anchor, "alternative branch after step " + anchor.Name,
                new[] { (6, n, 0, n), (0, n, 6, n), (0, 0, 6, n) });

            var items = Sfc.Topo(anchor.Container);
            int at = items.FindIndex(i => i.Id == anchor.Id);
            var branch = at >= 0 && at + 1 < items.Count ? items[at + 1] : null;
            if (branch == null || branch.Kind < 2 || branch.Kind > 6) throw new InvalidOperationException("the branch was not found after " + anchor.Name);
            var laneIds = Sfc.Topo(branch.Id);
            var detail = new JObject { ["after"] = ElemJson(anchor), ["call"] = used, ["branchKind"] = branch.Kind, ["lanes"] = laneIds.Count };
            var laneArr = new JArray();
            for (int k = 0; k < laneIds.Count; k++)
            {
                var t = Sfc.Topo(laneIds[k].Id).FirstOrDefault(i => i.Kind == 1);
                if (t == null) { laneArr.Add("lane " + (k + 1) + ": no transition"); continue; }
                if (k < lanes.Count && !string.IsNullOrEmpty(lanes[k])) laneArr.Add(SetTransAttrs(t.Id, lanes[k], null));
                else laneArr.Add(new JObject { ["id"] = SfcDb.Hex(t.Id) });
            }
            detail["transitions"] = laneArr;
            var added = Sfc.Walk(chart).Where(e => !before.ContainsKey(e.Id)).ToList();
            var join = added.Where(e => e.Kind == 0 && e.Container == anchor.Container).ToList();
            if (join.Count == 1 && !string.IsNullOrEmpty((string)c["step"])) detail["step"] = SetStepAttrs(join[0].Id, (string)c["step"], null);
            detail["added"] = new JArray(Sfc.Walk(chart).Where(e => !before.ContainsKey(e.Id)).Select(e => (e.Kind == 0 ? "S" : "T") + e.Number + ":" + e.Name).ToArray());
            return detail;
        }

        /// <summary>
        /// {op:'sfcInsertJump', chart, after:transition, step?, jumpTransition?, nextTransition?, target:step}
        /// After a transition: a step, then a jump (its transition jumps to 'target') and the transition that continues.
        /// </summary>
        private JToken SfcInsertJump(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var anchor = FindElem(chart, chartName, Req(c, "after"), 1);
            var target = FindElem(chart, chartName, Req(c, "target"), 0);
            CheckFreeNames(chart, new[] { (string)c["step"], (string)c["jumpTransition"], (string)c["nextTransition"] });
            var before = IdSet(Sfc.Walk(chart).Select(e => e.Id));
            var used = TopoInsertAny(anchor, "jump after transition " + anchor.Name, new[] { (7, 1, 1, 1), (1, 1, 7, 1) });

            var items = Sfc.Topo(anchor.Container);
            int at = items.FindIndex(i => i.Id == anchor.Id);
            var jump = items.Skip(at + 1).FirstOrDefault(i => i.Kind == 7);
            if (jump == null) throw new InvalidOperationException("the jump was not found after " + anchor.Name + " (kinds after it: " +
                string.Join(",", items.Skip(at + 1).Take(3).Select(i => i.Kind.ToString()).ToArray()) + ")");
            var detail = new JObject { ["after"] = ElemJson(anchor), ["call"] = used, ["jump"] = SfcDb.Hex(jump.Id) };
            ulong oldTarget = 0; int oldKind = 0;
            SfcCheck("sfc_JumpToModify (-> " + target.Name + ")", sfc_JumpToModify(jump.Id, target.Id, &oldKind, &oldTarget, db.Session));
            detail["target"] = ElemJson(target);

            var added = Sfc.Walk(chart).Where(e => !before.ContainsKey(e.Id)).ToList();
            var parts = Sfc.Topo(jump.Id);
            ulong InLane(int kind) { var lane = parts.FirstOrDefault(p => p.Kind == kind); return lane == null ? 0 : (Sfc.Topo(lane.Id).FirstOrDefault()?.Id ?? 0); }
            var stepId = InLane(2);
            var jumpTransId = InLane(3);
            var next = added.FirstOrDefault(e => e.Kind == 1 && e.Container == anchor.Container);
            if (stepId != 0 && !string.IsNullOrEmpty((string)c["step"])) detail["step"] = SetStepAttrs(stepId, (string)c["step"], null);
            if (jumpTransId != 0 && !string.IsNullOrEmpty((string)c["jumpTransition"])) detail["jumpTransition"] = SetTransAttrs(jumpTransId, (string)c["jumpTransition"], null);
            if (next != null && !string.IsNullOrEmpty((string)c["nextTransition"])) detail["nextTransition"] = SetTransAttrs(next.Id, (string)c["nextTransition"], null);
            detail["added"] = new JArray(Sfc.Walk(chart).Where(e => !before.ContainsKey(e.Id)).Select(e => (e.Kind == 0 ? "S" : "T") + e.Number + ":" + e.Name).ToArray());
            return detail;
        }

        /// <summary>sfc_TopoEleInsert with the first parameter set the DLL accepts; returns the set used.</summary>
        private string TopoInsertAny(SfcDb.Elem anchor, string what, (int KindA, int A, int KindB, int B)[] sets)
        {
            var tried = new List<string>();
            foreach (var containerFirst in new[] { true, false })
            {
                var container = containerFirst ? anchor.Container : anchor.Sequence;
                if (!containerFirst && container == anchor.Container) continue;
                foreach (var t in sets)
                {
                    ulong a = 0; ushort n = 0;
                    var rc = sfc_TopoEleInsert(container, anchor.Id, t.KindA, (ushort)t.A, t.KindB, (ushort)t.B, &a, &n, 1, db.Session);
                    var set = "(" + t.KindA + "," + t.A + "," + t.KindB + "," + t.B + ")";
                    if (!CfcDb.IsError(rc)) return set;
                    tried.Add(set + " 0x" + rc.ToString("X16"));
                }
            }
            throw new InvalidOperationException("sfc_TopoEleInsert refused the " + what + ": " + string.Join("; ", tried.ToArray()));
        }

        private void CheckFreeNames(ulong chart, IEnumerable<string> names)
        {
            var all = Sfc.Walk(chart);
            foreach (var n in names)
            {
                if (string.IsNullOrEmpty(n)) continue;
                if (n.Length > 16) throw new ArgumentException("SFC name longer than 16 characters: " + n);
                if (all.Any(e => string.Equals(e.Name, n, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("the name '" + n + "' is already used in the SFC");
            }
        }
    }
}
