using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using static Pcs7CfcReader.SfcApi;

namespace Pcs7CfcReader
{
    /// <summary>
    /// SFC operations on existing SFC charts (docs/re/sfc_api_v80.md). Every op re-reads the chart inside the
    /// transaction and returns what it resolved and created, so a preview (aborted transaction) shows the effect.
    ///   sfcInsertStep     {chart, after, name?, comment?, transitionName?}
    ///   sfcSetStep        {chart, step, name?, comment?, supervisionMs?, minRunMs?, operatorConfirmation?}
    ///   sfcSetTransition  {chart, transition, name?, comment?}
    ///   sfcAddAssignment  {chart, step, action:'init'|'process'|'term', left:'Chart\\Block.IO', right:'TRUE'|'12.5'|'Chart\\Block.IO'}
    ///   sfcSetCondition   {chart, transition, operator:'AND'|'OR', terms:[{left, cmp:'='|'&lt;&gt;'|'&gt;'|'&gt;='|'&lt;'|'&lt;='|null, right?}]}
    /// Steps and transitions are addressed by name or by number.
    /// </summary>
    internal sealed unsafe partial class CfcWriter
    {
        private SfcDb sfcDb;
        private SfcDb Sfc => sfcDb ?? (sfcDb = new SfcDb(db));

        private JToken ApplySfc(string op, JObject c)
        {
            switch (op)
            {
                case "sfcInsertStep": return SfcInsertStep(c);
                case "sfcSetStep": return SfcSetStep(c);
                case "sfcSetTransition": return SfcSetTransition(c);
                case "sfcAddAssignment": return SfcAddAssignment(c);
                case "sfcSetCondition": return SfcSetCondition(c);
                case "sfcClearCondition": return SfcClearCondition(c);
                case "sfcInsertBranch": return SfcInsertBranch(c);
                case "sfcInsertJump": return SfcInsertJump(c);
                default: throw new ArgumentException("unknown op '" + op + "'");
            }
        }

        // ------------------------------------------------------------------ lookup

        private ulong SfcChart(JObject c, out string name)
        {
            name = Req(c, "chart");
            var id = ChartId(name);
            if (Sfc.Sequences(id) == null) throw new ArgumentException("chart '" + name + "' is not an SFC chart");
            return id;
        }

        private SfcDb.Elem FindElem(ulong chart, string chartName, string key, int kind)
        {
            var what = kind == 0 ? "step" : "transition";
            var all = Sfc.Walk(chart).Where(e => e.Kind == kind).ToList();
            var byName = all.Where(e => string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) return byName[0];
            if (byName.Count > 1) throw new ArgumentException(what + " name '" + key + "' is ambiguous in " + chartName + "; use the number");
            if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                var byNum = all.Where(e => e.Number == n).ToList();
                if (byNum.Count == 1) return byNum[0];
            }
            throw new ArgumentException(what + " '" + key + "' not found in SFC " + chartName + " (" + what + "s: " +
                                        string.Join(", ", all.Select(e => e.Number + ":" + e.Name).ToArray()) + ")");
        }

        private static JObject ElemJson(SfcDb.Elem e) =>
            new JObject { ["id"] = SfcDb.Hex(e.Id), ["number"] = e.Number, ["name"] = e.Name, ["comment"] = e.Comment };

        private static Dictionary<ulong, bool> IdSet(IEnumerable<ulong> ids)
        {
            var d = new Dictionary<ulong, bool>();
            foreach (var id in ids) d[id] = true;
            return d;
        }

        private static void SfcCheck(string what, ulong rc)
        {
            if (CfcDb.IsError(rc)) throw new CfcDbException(what, rc, "error id 0x" + ErrId(rc).ToString("X"));
        }

        // ------------------------------------------------------------------ topology

        private JToken SfcInsertStep(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            // 'after' is a step (a transition and a step follow it) or, if no step has that name, a transition
            // (a step and a transition follow it)
            var key = Req(c, "after");
            var all = Sfc.Walk(chart);
            bool afterTransition = !all.Any(e => e.Kind == 0 && string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase)) &&
                                   all.Any(e => e.Kind == 1 && string.Equals(e.Name, key, StringComparison.OrdinalIgnoreCase));
            var anchor = FindElem(chart, chartName, key, afterTransition ? 1 : 0);
            if (!afterTransition && anchor.StepKind == 1) throw new ArgumentException("cannot insert after the END step '" + anchor.Name + "' (API error 0x100CA): use the step before it");
            var before = IdSet(all.Select(e => e.Id));

            // after a step (0,0,1,0) is verified on CFC V8.0 SP1, (1,1,0,1) is the set used on V9.0 SP7 by the 1.2.0 fork;
            // after a transition the fork used (0,1,1,1)
            var sets = afterTransition ? new[] { (0, 1, 1, 1), (1, 0, 0, 0) }
                     : CfcDb.IsV8 ? new[] { (0, 0, 1, 0), (1, 1, 0, 1) } : new[] { (1, 1, 0, 1), (0, 0, 1, 0) };
            var used = TopoInsertAny(anchor, (afterTransition ? "step after transition " : "step after ") + anchor.Name, sets);

            var now = Sfc.Walk(chart);
            var added = now.Where(e => !before.ContainsKey(e.Id)).ToList();
            var step = added.Where(e => e.Kind == 0).ToList();
            var trans = added.Where(e => e.Kind == 1).ToList();
            if (step.Count != 1 || trans.Count != 1)
                throw new InvalidOperationException("sfc_TopoEleInsert: expected 1 new step and 1 new transition, found " + step.Count + " and " + trans.Count);

            var detail = new JObject { ["after"] = ElemJson(anchor), ["call"] = used };
            var name = (string)c["name"]; var comment = (string)c["comment"];
            if (name != null || comment != null) detail["stepSet"] = SetStepAttrs(step[0].Id, name, comment);
            var tname = (string)c["transitionName"]; var tcomment = (string)c["transitionComment"];
            if (tname != null || tcomment != null) detail["transitionSet"] = SetTransAttrs(trans[0].Id, tname, tcomment);

            now = Sfc.Walk(chart);
            var ns = now.FirstOrDefault(e => e.Id == step[0].Id);
            var nt = now.FirstOrDefault(e => e.Id == trans[0].Id);
            detail["newTransition"] = ElemJson(nt);
            detail["newStep"] = ElemJson(ns);
            detail["transitionHasCondition"] = BitConverter.ToInt32(Sfc.TransAttr(nt.Id), 0);
            detail["order"] = string.Join(" | ", now.Where(e => e.Container == ns.Container).OrderBy(e => e.Index)
                                                   .Select(e => (e.Kind == 0 ? "S" : "T") + e.Number + ":" + e.Name).ToArray());
            return detail;
        }

        // ------------------------------------------------------------------ step / transition attributes

        private JToken SfcSetStep(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var step = FindElem(chart, chartName, Req(c, "step"), 0);
            var detail = new JObject { ["step"] = ElemJson(step) };
            detail["attributes"] = SetStepAttrs(step.Id, (string)c["name"], (string)c["comment"]);

            var sup = (int?)c["supervisionMs"];
            var min = (int?)c["minRunMs"];
            var conf = c["operatorConfirmation"];
            if (!CfcDb.IsV8 && (sup.HasValue || min.HasValue || (conf != null && conf.Type != JTokenType.Null)))
                throw new NotSupportedException("step times and operator confirmation are verified on CFC V8.0 SP1 only; on this CFC version name and comment");
            if (sup.HasValue) SfcCheck("gl_StepSupervisionTimeSet", gl_StepSupervisionTimeSet(step.Id, sup.Value, 0, db.Session));
            if (min.HasValue) SfcCheck("gl_StepMinRunTimeSet", gl_StepMinRunTimeSet(step.Id, min.Value, 0, db.Session));
            if (conf != null && conf.Type != JTokenType.Null)
                SfcCheck("gl_StepOperatorConfirmationSet", gl_StepOperatorConfirmationSet(step.Id, (bool)conf ? 1 : 0, 0, db.Session));

            var a = Sfc.StepAttr(step.Id);
            detail["now"] = new JObject
            {
                ["name"] = SfcDb.Str(a, 0x08, 0x11), ["comment"] = SfcDb.Str(a, 0x19, 0x51),
                ["supervisionMs"] = BitConverter.ToInt32(a, 0x74), ["minRunMs"] = BitConverter.ToInt32(a, 0x2B8),
                ["operatorConfirmation"] = BitConverter.ToInt32(a, 0x78),
            };
            return detail;
        }

        /// <summary>
        /// sfc_StepAttributesGet -> copy every field into InStep (offsets differ: see docs 3.3) -> sfc_StepAttributesSet.
        /// The re-read buffer is compared with the original outside the fields that were meant to change.
        /// </summary>
        private JObject SetStepAttrs(ulong step, string name, string comment)
        {
            var o = Sfc.StepAttr(step);
            var i = new byte[StepOut];
            if (!CfcDb.IsV8) return SetAttrsV9(step, o, name, comment, true);
            Array.Copy(o, 0x08, i, 0x000, 0x11);     // name
            Array.Copy(o, 0x19, i, 0x011, 0x51);     // comment
            Array.Copy(o, 0x74, i, 0x064, 4);        // supervision time
            Array.Copy(o, 0x78, i, 0x068, 4);        // operator confirmation
            Array.Copy(o, 0x7C, i, 0x06C, 4);        // rec+0x1AB
            Array.Copy(o, 0x80, i, 0x070, 0x32);     // rec+0x1AC text
            Array.Copy(o, 0xB4, i, 0x0A4, 2);        // rec+0x1DE
            Array.Copy(o, 0xB6, i, 0x0A6, 0x202);    // OS text (var string)
            Array.Copy(o, 0x2B8, i, 0x2A8, 4);       // minimum run time
            Array.Copy(o, 0x2BC, i, 0x2AC, 0xD0);    // step text
            if (name != null) PutText(i, 0x000, 0x11, name, "step name");
            if (comment != null) PutText(i, 0x011, 0x51, comment, "step comment");
            fixed (byte* p = i) SfcCheck("sfc_StepAttributesSet", sfc_StepAttributesSet(step, p, db.Session));
            var n = Sfc.StepAttr(step);
            var r = new JObject { ["name"] = SfcDb.Str(n, 0x08, 0x11), ["comment"] = SfcDb.Str(n, 0x19, 0x51) };
            var diff = DiffRanges(o, n, 0x400, name != null ? (0x08, 0x19) : (0, 0), comment != null ? (0x19, 0x6A) : (0, 0));
            if (diff.Length > 0) r["unexpectedChanges"] = diff;
            return r;
        }

        private JToken SfcSetTransition(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var t = FindElem(chart, chartName, Req(c, "transition"), 1);
            return new JObject { ["transition"] = ElemJson(t), ["now"] = SetTransAttrs(t.Id, (string)c["name"], (string)c["comment"]) };
        }

        private JObject SetTransAttrs(ulong trans, string name, string comment)
        {
            var o = Sfc.TransAttr(trans);
            if (!CfcDb.IsV8) return SetAttrsV9(trans, o, name, comment, false);
            var i = new byte[TransOut];
            Array.Copy(o, 0x08, i, 0x00, 0x11);      // name
            Array.Copy(o, 0x19, i, 0x11, 0x51);      // comment
            Array.Copy(o, 0x6C, i, 0x64, 4);         // rec+0x1B3
            Array.Copy(o, 0x70, i, 0x68, 0x32);      // rec+0x1B4 text
            Array.Copy(o, 0xA4, i, 0x9C, 2);         // rec+0x1E6
            if (name != null) PutText(i, 0x00, 0x11, name, "transition name");
            if (comment != null) PutText(i, 0x11, 0x51, comment, "transition comment");
            fixed (byte* p = i) SfcCheck("sfc_TransitionAttributesSet", sfc_TransitionAttributesSet(trans, p, db.Session));
            var n = Sfc.TransAttr(trans);
            var r = new JObject { ["name"] = SfcDb.Str(n, 0x08, 0x11), ["comment"] = SfcDb.Str(n, 0x19, 0x51) };
            var diff = DiffRanges(o, n, 0x100, name != null ? (0x08, 0x19) : (0, 0), comment != null ? (0x19, 0x6A) : (0, 0));
            if (diff.Length > 0) r["unexpectedChanges"] = diff;
            return r;
        }

        /// <summary>
        /// CFC V9 and later: the input record of sfc_Step/TransitionAttributesSet is the output of the Get from +8
        /// (name at +0, comment at +0x11), as verified on CFC V9.0 SP7 by the 1.2.0 fork; on V8.0 the layouts differ.
        /// </summary>
        private JObject SetAttrsV9(ulong id, byte[] o, string name, string comment, bool step)
        {
            var i = new byte[o.Length];
            Array.Copy(o, 8, i, 0, o.Length - 8);
            if (name != null) PutText(i, 0x00, 0x11, name, step ? "step name" : "transition name");
            if (comment != null) PutText(i, 0x11, 0x51, comment, step ? "step comment" : "transition comment");
            fixed (byte* p = i)
                SfcCheck(step ? "sfc_StepAttributesSet" : "sfc_TransitionAttributesSet",
                    step ? sfc_StepAttributesSet(id, p, db.Session) : sfc_TransitionAttributesSet(id, p, db.Session));
            var n = step ? Sfc.StepAttr(id) : Sfc.TransAttr(id);
            var r = new JObject { ["name"] = SfcDb.Str(n, 0x08, 0x11), ["comment"] = SfcDb.Str(n, 0x19, 0x51) };
            if (name != null && SfcDb.Str(n, 0x08, 0x11) != name) throw new InvalidOperationException("name not stored (read back '" + SfcDb.Str(n, 0x08, 0x11) + "')");
            return r;
        }

        private static void PutText(byte[] b, int off, int size, string text, string what)
        {
            var src = Ansi.GetBytes(text);
            if (src.Length > size - 1) throw new ArgumentException(what + " longer than " + (size - 1) + " characters: " + text);
            Array.Clear(b, off, size);
            System.Buffer.BlockCopy(src, 0, b, off, src.Length);
        }

        /// <summary>Byte ranges that differ between two buffers, outside the expected ranges [from, to).</summary>
        private static string DiffRanges(byte[] a, byte[] b, int len, params (int From, int To)[] expected)
        {
            var parts = new List<string>();
            for (int k = 0; k < len; k++)
            {
                if (a[k] == b[k] || expected.Any(r => k >= r.From && k < r.To)) continue;
                int start = k;
                while (k + 1 < len && a[k + 1] != b[k + 1]) k++;
                parts.Add("0x" + start.ToString("X") + "-0x" + k.ToString("X"));
            }
            return string.Join(",", parts.ToArray());
        }

        // ------------------------------------------------------------------ operands

        private sealed class Operand
        {
            public int Kind;            // 0 block I/O, 4 constant
            public string Chart, Block, Io, Text;
            public int DataType;
            public ushort Extra;
            public ulong BlockType;
            public ulong BlockId;
        }

        private static bool LooksLikePath(string s) => s.IndexOf('\\') > 0 && s.IndexOf('.', s.LastIndexOf('\\')) > 0;

        /// <summary>
        /// Resolves "Chart\Block.IO" with the CFC name lookup first (the SFC API may create a missing chart or block),
        /// then with sfc_VarPathCheck for the data type. Canonical names are used in the operand.
        /// </summary>
        private Operand PathOperand(ulong context, string path)
        {
            var r = PinRef.Parse(path);
            if (r.Pin.IndexOf('.') >= 0) throw new ArgumentException("structure members are not supported in SFC operands: " + path);
            var pin = Pin(r.Chart, r.Block, r.Pin);                 // throws if chart, block or I/O does not exist
            var blk = Block(r.Chart, r.Block);
            LoadCharts();
            var chartName = charts.Keys.FirstOrDefault(k => string.Equals(k, r.Chart, StringComparison.OrdinalIgnoreCase));
            var canonical = chartName + "\\" + blk.Name + "." + pin.Name;
            var vp = VarPathCheck(context, canonical, 0, 0);
            var kind = BitConverter.ToInt32(vp, 0x10);
            if (kind != 0) throw new ArgumentException("sfc_VarPathCheck: " + canonical + " resolved as operand kind " + kind + ", expected 0 (block I/O)");
            ulong bt = 0;
            SfcCheck("gl_BlockTypeGet (" + chartName + "\\" + blk.Name + ")", gl_BlockTypeGet(blk.Id, &bt, db.Session));
            return new Operand
            {
                Kind = 0, Chart = chartName, Block = blk.Name, Io = pin.Name, Text = canonical,
                DataType = BitConverter.ToInt32(vp, 0), Extra = BitConverter.ToUInt16(vp, 4), BlockType = bt, BlockId = blk.Id,
            };
        }

        private Operand ValueOperand(ulong context, string text, Operand left)
        {
            if (LooksLikePath(text))
            {
                var p = PathOperand(context, text);
                if (p.DataType != left.DataType) throw new ArgumentException("data type mismatch: " + left.Text + " (code " + left.DataType + ") vs " + p.Text + " (code " + p.DataType + ")");
                return p;
            }
            var vp = VarPathCheck(context, text, left.DataType, left.Extra);
            var kind = BitConverter.ToInt32(vp, 0x10);
            if (kind != 4) throw new ArgumentException("'" + text + "' is not a constant (operand kind " + kind + "): write paths as Chart\\Block.IO");
            return new Operand { Kind = 4, Text = SfcDb.Str(vp, 0x14, 0x201) ?? text, DataType = left.DataType, Extra = left.Extra };
        }

        private byte[] VarPathCheck(ulong context, string text, int dataType, ushort extra)
        {
            var t = new byte[0x208];
            PutText(t, 0, 0x201, text, "operand");
            var o = new byte[VarPathOut];
            ulong rc;
            fixed (byte* pt = t) fixed (byte* po = o) rc = sfc_VarPathCheck(context, pt, dataType, extra, po, db.Session);
            SfcCheck("sfc_VarPathCheck ('" + text + "')", rc);
            return o;
        }

        private static void PutOperand(byte[] b, int at, Operand op)
        {
            BitConverter.GetBytes(op.Kind).CopyTo(b, at);
            if (op.Kind == 0)
            {
                PutText(b, at + 0x004, 0x101, op.Chart, "chart name");
                PutText(b, at + 0x105, 0x017, op.Block, "block name");
                PutText(b, at + 0x11C, 0x101, op.Io, "I/O name");
                BitConverter.GetBytes(op.BlockType).CopyTo(b, at + 0x228);
            }
            else PutText(b, at + 0x004, 0x101, op.Text, "constant");
            BitConverter.GetBytes(op.DataType).CopyTo(b, at + 0x220);
            BitConverter.GetBytes(op.Extra).CopyTo(b, at + 0x224);
        }

        /// <summary>Chart count and block count of the operand charts: the inserts must not create objects.</summary>
        private string CreationSnapshot(IEnumerable<Operand> ops)
        {
            int nCharts = 0;
            foreach (var cpu in db.Cpus(project)) nCharts += db.Charts(cpu.Id).Count;
            var parts = new List<string> { "charts=" + nCharts };
            foreach (var ch in ops.Where(o => o != null && o.Kind == 0).Select(o => o.Chart.ToUpperInvariant()).Distinct())
                parts.Add(ch + "=" + db.Objects(ChartId(ch)).Count);
            return string.Join(";", parts.ToArray());
        }

        private void GuardNoCreation(string before, IEnumerable<Operand> ops)
        {
            var after = CreationSnapshot(ops);
            if (after != before) throw new InvalidOperationException("the SFC insert created charts or blocks (" + before + " -> " + after + "): aborted");
        }

        // ------------------------------------------------------------------ actions

        private JToken SfcAddAssignment(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var step = FindElem(chart, chartName, Req(c, "step"), 0);
            var actName = ((string)c["action"] ?? "init").Trim().ToLowerInvariant();
            int type = actName == "init" ? 1 : actName == "process" ? 2 : actName == "term" ? 3 : throw new ArgumentException("action must be init, process or term");
            var detail = new JObject { ["step"] = ElemJson(step), ["action"] = actName };

            var action = Sfc.LEle(step.Id).FirstOrDefault(x => x.Kind == 0 && BitConverter.ToInt32(x.Buf, 8) == type);
            ulong actionContext = action?.Id ?? step.Id;

            // resolve both operands before any insert
            var left = PathOperand(actionContext, Req(c, "left"));
            var right = ValueOperand(actionContext, Req(c, "right"), left);
            detail["left"] = left.Text + " (type " + left.DataType + ")";
            detail["right"] = right.Text + (right.Kind == 4 ? " (constant)" : " (type " + right.DataType + ")");
            var snap = CreationSnapshot(new[] { left, right });

            if (action == null)
            {
                var before = IdSet(Sfc.LEle(step.Id).Select(x => x.Id));
                ulong a = 0;
                SfcCheck("sfc_ActionInsert (" + actName + ")", sfc_ActionInsert(step.Id, type, &a, 0, 0, 0, db.Session));
                action = Sfc.LEle(step.Id).FirstOrDefault(x => x.Kind == 0 && !before.ContainsKey(x.Id) && BitConverter.ToInt32(x.Buf, 8) == type)
                         ?? throw new InvalidOperationException("sfc_ActionInsert: new action not found");
                detail["actionCreated"] = SfcDb.Hex(action.Id);
            }

            var stmts = Sfc.LEle(action.Id).Where(x => x.Kind == 1).ToList();
            var afterId = stmts.Count > 0 ? stmts[stmts.Count - 1].Id : action.Id;
            var known = IdSet(stmts.Select(x => x.Id));

            var buf = new byte[StatementSize + 0x20];
            PutOperand(buf, 0x000, left);
            PutOperand(buf, 0x230, right);
            BitConverter.GetBytes(1).CopyTo(buf, 0x460);       // statement flag: 1 in every editor-made statement
            ulong anchor = 0;
            fixed (byte* p = buf) SfcCheck("sfc_AssignmentStatementInsert (" + left.Text + " := " + right.Text + ")",
                                           sfc_AssignmentStatementInsert(action.Id, afterId, p, &anchor, db.Session));
            GuardNoCreation(snap, new[] { left, right });

            var added = Sfc.LEle(action.Id).Where(x => x.Kind == 1 && !known.ContainsKey(x.Id)).ToList();
            if (added.Count != 1) throw new InvalidOperationException("sfc_AssignmentStatementInsert: " + added.Count + " new statements found");
            detail["statement"] = SfcDb.Hex(added[0].Id);
            detail["actionNow"] = (string)Sfc.LEleJson(step.Id, 0).FirstOrDefault(x => (string)x["id"] == SfcDb.Hex(action.Id))?["text"];
            return detail;
        }

        // ------------------------------------------------------------------ conditions

        private static int CmpCode(string cmp)
        {
            switch (cmp)
            {
                case null: case "": return 1;
                case ">": return 2;
                case ">=": return 3;
                case "=": case "==": return 4;
                case "<>": case "!=": return 5;
                case "<": return 6;
                case "<=": return 7;
                default: throw new ArgumentException("cmp must be =, <>, >, >=, <, <= or null: " + cmp);
            }
        }

        private ulong InsertExpression(ulong parent, ulong after, int opCode)
        {
            var before = IdSet(Sfc.LEle(parent).Select(x => x.Id));
            int[] bop = { opCode, 0, 0, 0 };
            ulong a = 0;
            fixed (int* pb = bop) SfcCheck("sfc_BooleanExpressionInsert", sfc_BooleanExpressionInsert(parent, after, pb, &a, db.Session));
            var added = Sfc.LEle(parent).Where(x => x.Kind == 4 && !before.ContainsKey(x.Id)).ToList();
            if (added.Count != 1) throw new InvalidOperationException("sfc_BooleanExpressionInsert: " + added.Count + " new expressions found");
            return added[0].Id;
        }

        /// <summary>{op:'sfcClearCondition', chart, transition} - deletes the condition of a transition (sfc_LEleDelete).</summary>
        private JToken SfcClearCondition(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var t = FindElem(chart, chartName, Req(c, "transition"), 1);
            var old = Sfc.LEleJson(t.Id, 0);
            var detail = new JObject { ["transition"] = ElemJson(t), ["old"] = string.Join(" ; ", old.Select(x => (string)x["text"]).ToArray()) };
            if (old.Count == 0) { detail["note"] = "no condition"; return detail; }
            ulong a = 0;
            SfcCheck("sfc_LEleDelete (condition of " + t.Name + ")", sfc_LEleDelete(t.Id, t.Id, &a, (ushort)old.Count, db.Session));
            detail["remaining"] = Sfc.LEle(t.Id).Count;
            detail["hasCondition"] = BitConverter.ToInt32(Sfc.TransAttr(t.Id), 0);
            return detail;
        }

        /// <summary>
        /// Condition tree = the canonical one the server/editor build (docs 14): root -> 2 groups -> 2 leaves each,
        /// one comparison per leaf. Expression operator 1 = AND, 2 = OR. Input:
        ///   terms (max 4) + operator AND|OR       -> all nodes with that operator
        ///   groups:[{operator, terms(max 2)}, {..}] + operator (root) -> (A g1 B) root (C g2 D)
        /// term: {left, cmp, right} | {left} (BOOL, = TRUE) | {left, not:true} (BOOL, = FALSE)
        /// </summary>
        private JToken SfcSetCondition(JObject c)
        {
            var chart = SfcChart(c, out var chartName);
            var t = FindElem(chart, chartName, Req(c, "transition"), 1);
            int Op(JToken v, string def)
            {
                var s = ((string)v ?? def).Trim().ToUpperInvariant();
                return s == "AND" ? SfcDb.ExprAnd : s == "OR" ? SfcDb.ExprOr : throw new ArgumentException("operator must be AND or OR: " + s);
            }
            // leaves[0..3] = terms or null; ops: root, g1, g2
            var leafTerms = new JObject[4];
            int rootOp, g1Op, g2Op;
            if (c["groups"] is JArray groups)
            {
                if (groups.Count == 0 || groups.Count > 2) throw new ArgumentException("'groups' must have 1 or 2 groups");
                rootOp = Op(c["operator"], "AND");
                g1Op = g2Op = SfcDb.ExprAnd;
                for (int gi = 0; gi < groups.Count; gi++)
                {
                    var g = (JObject)groups[gi];
                    var gt = (g["terms"] as JArray) ?? throw new ArgumentException("group " + (gi + 1) + ": 'terms' required");
                    if (gt.Count == 0 || gt.Count > 2) throw new ArgumentException("group " + (gi + 1) + ": 1 or 2 terms");
                    var op = Op(g["operator"], "AND");
                    if (gi == 0) g1Op = op; else g2Op = op;
                    for (int k = 0; k < gt.Count; k++) leafTerms[gi * 2 + k] = (JObject)gt[k];
                }
            }
            else
            {
                var terms = (c["terms"] as JArray) ?? throw new ArgumentException("'terms' or 'groups' is required");
                if (terms.Count == 0 || terms.Count > 4) throw new ArgumentException("1 to 4 terms (the condition tree has 4 leaves); use 'groups' for mixed AND/OR");
                var op = Op(c["operator"], "AND");
                rootOp = g1Op = g2Op = op;
                if (op == SfcDb.ExprOr && terms.Count <= 2) rootOp = g2Op = SfcDb.ExprAnd;   // (A OR B) AND (empty group)
                for (int k = 0; k < terms.Count; k++) leafTerms[k] = (JObject)terms[k];
            }

            var existing = Sfc.LEleJson(t.Id, 0);
            if (existing.Count > 0)
                throw new InvalidOperationException("transition " + t.Number + ":" + t.Name + " already has a condition: " +
                                                    string.Join(" ; ", existing.Select(x => (string)x["text"]).ToArray()));

            // resolve every operand first (context: the transition). A leaf ("box" in the editor's condition dialog,
            // rows 1-5, 6-10, 11-15, 16-20) holds up to 5 comparisons combined with the leaf operator: a term may be
            // a box {operator:'AND'|'OR', terms:[...max 5]}.
            var parsed = new List<(Operand L, Operand R, int Code)>[4];
            var leafOps = new int[] { SfcDb.ExprAnd, SfcDb.ExprAnd, SfcDb.ExprAnd, SfcDb.ExprAnd };
            for (int k = 0; k < 4; k++)
            {
                var term = leafTerms[k];
                if (term == null) continue;
                var rows = new List<JObject>();
                if (term["terms"] is JArray box)
                {
                    if (box.Count == 0 || box.Count > 5) throw new ArgumentException("a box holds 1 to 5 terms");
                    leafOps[k] = Op(term["operator"], "AND");
                    foreach (JObject x in box) rows.Add(x);
                }
                else rows.Add(term);
                parsed[k] = new List<(Operand L, Operand R, int Code)>();
                foreach (var row in rows)
                {
                    var l = PathOperand(t.Id, Req(row, "left"));
                    var neg = (bool?)row["not"] ?? false;
                    var cmp = (string)row["cmp"];
                    Operand r; int code;
                    if (string.IsNullOrEmpty(cmp))
                    {
                        // single BOOL operand: written as "A = TRUE" / "A = FALSE" (operator 1 has no right operand and the
                        // code generator always reads it -> "Invalid object type"; docs 14)
                        if (l.DataType != 1) throw new ArgumentException("a term without cmp needs a BOOL operand: " + l.Text + " has type code " + l.DataType);
                        code = 4; r = ValueOperand(t.Id, neg ? "FALSE" : "TRUE", l);
                    }
                    else
                    {
                        if (neg) throw new ArgumentException("'not' is only for single BOOL terms; invert the comparison instead");
                        code = CmpCode(cmp);
                        if (code == 1) throw new ArgumentException("cmp must be one of = <> > >= < <=");
                        r = ValueOperand(t.Id, Req(row, "right"), l);
                    }
                    parsed[k].Add((l, r, code));
                }
            }
            var ops = parsed.Where(x => x != null).SelectMany(x => x).SelectMany(x => new[] { x.L, x.R }).ToList();
            var snap = CreationSnapshot(ops);

            // The code generator (GEN_S7_COMPARISONS_GET) rejects a flat Condition -> Expression -> Comparisons tree
            // ("Expression ID incorrect"). Mirror the tree the SFC editor builds (see docs, Live verification):
            //   Condition -> root Expression -> 2 Expressions -> 2 leaf Expressions each; one comparison per leaf,
            //   unused leaves stay empty. All operators 1 (presumed AND). One comparison per leaf is this tool's layout;
            //   only one comparison in leaf 1 is compile-proven.
            ulong a = 0;
            SfcCheck("sfc_ConditionInsert", sfc_ConditionInsert(t.Id, &a, db.Session));
            var cond = Sfc.LEle(t.Id).FirstOrDefault(x => x.Kind == 3) ?? throw new InvalidOperationException("sfc_ConditionInsert: condition not found");
            var detail = new JObject { ["transition"] = ElemJson(t), ["condition"] = SfcDb.Hex(cond.Id) };
            var pre = Sfc.LEle(cond.Id);
            if (pre.Count > 0) throw new InvalidOperationException("sfc_ConditionInsert created " + pre.Count + " children: unexpected");

            var root = InsertExpression(cond.Id, cond.Id, rootOp);
            var g1 = InsertExpression(root, root, g1Op);
            var g2 = InsertExpression(root, g1, g2Op);
            var leaves = new List<ulong>();
            foreach (var g in new[] { g1, g2 })
            {
                var i0 = leaves.Count;
                var l1 = InsertExpression(g, g, leafOps[i0]);
                var l2 = InsertExpression(g, l1, leafOps[i0 + 1]);
                leaves.Add(l1); leaves.Add(l2);
            }

            for (int k = 0; k < 4; k++)
            {
                if (parsed[k] == null) continue;
                var leaf = leaves[k];
                ulong after = leaf;                       // first row: after the leaf itself, then after the previous comparison
                foreach (var (l, r, code) in parsed[k])
                {
                    var before = new Dictionary<ulong, bool>(); foreach (var x in Sfc.LEle(leaf)) if (x.Kind == 5) before[x.Id] = true;
                    var buf = new byte[StatementSize + 0x20];
                    PutOperand(buf, 0x000, l);
                    PutOperand(buf, 0x230, r);
                    BitConverter.GetBytes(code).CopyTo(buf, 0x460);
                    fixed (byte* p = buf) SfcCheck("sfc_ComparisonInsert (" + l.Text + ")", sfc_ComparisonInsert(leaf, after, p, &a, db.Session));
                    var added = Sfc.LEle(leaf).Where(x => x.Kind == 5 && !before.ContainsKey(x.Id)).ToList();
                    if (added.Count != 1) throw new InvalidOperationException("sfc_ComparisonInsert: " + added.Count + " new comparisons in the box");
                    after = added[0].Id;
                }
            }
            GuardNoCreation(snap, ops);
            var now = Sfc.LEleJson(t.Id, 0);
            detail["conditionNow"] = string.Join(" ; ", now.Select(x => (string)x["text"]).ToArray());
            detail["hasCondition"] = BitConverter.ToInt32(Sfc.TransAttr(t.Id), 0);
            detail["operators"] = new JObject { ["root"] = rootOp, ["group1"] = g1Op, ["group2"] = g2Op, ["codes"] = "1 = AND, 2 = OR" };
            return detail;
        }
    }
}
