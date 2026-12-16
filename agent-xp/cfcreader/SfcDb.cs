using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using static Pcs7CfcReader.SfcApi;

namespace Pcs7CfcReader
{
    /// <summary>
    /// Reads SFC charts (sequences, topology, steps, transitions, actions, conditions) through the transaction of a
    /// CfcDb. Offsets: docs/re/sfc_api_v80.md (sections 2.x) and its "Live verification" section.
    /// </summary>
    internal sealed unsafe class SfcDb
    {
        private const int ModeFirst = 1, ModeNext = 2;
        private static readonly Encoding Ansi = Encoding.Default;
        private readonly ushort s;

        public SfcDb(CfcDb db) { s = db.Session; }

        internal sealed class Item
        {
            public int Kind;
            public ulong Id;
            public byte[] Buf;
        }

        internal sealed class Seq
        {
            public ulong Id;
            public string Name, Comment;
            public int Priority, Flag68;
        }

        /// <summary>Topology element found by Walk: steps and transitions with the container they live in.</summary>
        internal sealed class Elem
        {
            public int Kind;            // 0 step, 1 transition
            public ulong Id, Container, Sequence;
            public string Name, Comment;
            public int Number, StepKind;
            public int Index;           // position in the container
        }

        // ------------------------------------------------------------------ iterators

        /// <summary>sfc_SequencesGet; null if the chart is not an SFC (0x5002C).</summary>
        public List<Seq> Sequences(ulong chart)
        {
            var list = new List<Seq>();
            var buf = new byte[SeqOut];
            ulong cursor = 0;
            fixed (byte* p = buf)
            {
                for (int mode = ModeFirst; list.Count < 1000; mode = ModeNext)
                {
                    Array.Clear(buf, 0, buf.Length);
                    int kind = 0; ulong id = 0;
                    var rc = sfc_SequencesGet(mode, chart, &kind, p, &id, &cursor, s);
                    var e = ErrId(rc);
                    if (e == ErrNotSfc && list.Count == 0) return null;
                    if (e == ItNone || id == 0) break;
                    if (e != ItMore && e != ItLast) throw new CfcDbException("sfc_SequencesGet", rc, null);
                    list.Add(new Seq { Id = id, Name = Str(buf, 0, 0x17), Comment = Str(buf, 0x17, 0x51), Flag68 = buf[0x68], Priority = buf[0x69] });
                    if (e == ItLast) break;
                }
            }
            return list;
        }

        /// <summary>Direct topology children of a sequence or branch, in order (sfc_TopographyGet).</summary>
        public List<Item> Topo(ulong parent)
        {
            var list = new List<Item>();
            ulong cursor = 0;
            for (int mode = ModeFirst; list.Count < 10000; mode = ModeNext)
            {
                var buf = new byte[TopoOut];
                int kind = -1; ulong rc;
                fixed (byte* p = buf) rc = sfc_TopographyGet(mode, parent, &kind, p, &cursor, s);
                var e = ErrId(rc);
                var id = BitConverter.ToUInt64(buf, 0);
                if (e == ItNone || id == 0) break;
                if (e != ItMore && e != ItLast) throw new CfcDbException("sfc_TopographyGet", rc, null);
                list.Add(new Item { Kind = kind, Id = id, Buf = buf });
                if (e == ItLast) break;
            }
            return list;
        }

        private static bool useV83 = !CfcDb.IsV8;

        /// <summary>sfc_LEleGetV7_1 (CFC V8) or sfc_LEleGetV8_3 (V9 and later), whichever the DLL exports.</summary>
        private ulong LEleGet(int mode, ulong parent, int* kind, byte* p, ulong* cursor)
        {
            if (useV83)
            {
                try { return sfc_LEleGetV8_3(mode, 0, parent, 0, kind, p, cursor, 0, s); }
                catch (EntryPointNotFoundException) { useV83 = false; }
            }
            return sfc_LEleGetV7_1(mode, 0, parent, 0, kind, p, cursor, 0, s);
        }

        /// <summary>Language-element children (actions, statements, operands, condition parts) of an object (sfc_LEleGetV7_1 / V8_3).</summary>
        public List<Item> LEle(ulong parent)
        {
            var list = new List<Item>();
            ulong cursor = 0;
            for (int mode = ModeFirst; list.Count < 10000; mode = ModeNext)
            {
                var buf = new byte[LEleOut];
                int kind = -1; ulong rc;
                fixed (byte* p = buf) rc = LEleGet(mode, parent, &kind, p, &cursor);
                var e = ErrId(rc);
                var id = BitConverter.ToUInt64(buf, 0);
                if (e == ItNone || id == 0) break;
                if (e != ItMore && e != ItLast) throw new CfcDbException("sfc_LEleGetV7_1", rc, null);
                list.Add(new Item { Kind = kind, Id = id, Buf = buf });
                if (e == ItLast) break;
            }
            return list;
        }

        public byte[] StepAttr(ulong step)
        {
            var buf = new byte[StepOut];
            fixed (byte* p = buf) CfcDb.Check("sfc_StepAttributesGet", sfc_StepAttributesGet(step, p, s));
            return buf;
        }

        public byte[] TransAttr(ulong trans)
        {
            var buf = new byte[TransOut];
            fixed (byte* p = buf) CfcDb.Check("sfc_TransitionAttributesGet", sfc_TransitionAttributesGet(trans, p, s));
            return buf;
        }

        // ------------------------------------------------------------------ flat walk (for the writer)

        /// <summary>All steps and transitions of every sequence of an SFC chart, with their direct container.</summary>
        public List<Elem> Walk(ulong chart)
        {
            var seqs = Sequences(chart) ?? throw new ArgumentException("not an SFC chart");
            var list = new List<Elem>();
            foreach (var q in seqs) WalkInto(q.Id, q.Id, list, 0);
            return list;
        }

        private void WalkInto(ulong container, ulong seq, List<Elem> list, int depth)
        {
            if (depth > 50) return;
            var items = Topo(container);
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.Kind == 0 || it.Kind == 1)
                {
                    var b = it.Buf;
                    list.Add(new Elem
                    {
                        Kind = it.Kind, Id = it.Id, Container = container, Sequence = seq, Index = i,
                        Name = NameOf(it), Comment = CommentOf(it), Number = BitConverter.ToUInt16(b, 0x72),
                        StepKind = it.Kind == 0 ? BitConverter.ToInt32(b, 0x74) : -1,
                    });
                }
                else if (it.Kind >= 2 && it.Kind <= 7) WalkInto(it.Id, seq, list, depth + 1);   // branches, lanes, loops, jumps
            }
        }

        // ------------------------------------------------------------------ JSON dump

        public JObject ChartJson(ulong chart, string name)
        {
            var o = new JObject { ["name"] = name, ["id"] = Hex(chart) };
            var seqs = Sequences(chart);
            if (seqs == null) { o["sfc"] = false; return o; }
            o["sfc"] = true;
            var arr = new JArray();
            foreach (var q in seqs)
            {
                var so = new JObject { ["name"] = q.Name, ["id"] = Hex(q.Id), ["type"] = Hex2(TypeOf(q.Id)) };
                if (q.Comment != null) so["comment"] = q.Comment;
                so["priority"] = q.Priority;
                so["flag68"] = q.Flag68;
                try { so["actions"] = LEleJson(q.Id, 0); } catch (Exception ex) { so["actionsError"] = ex.Message; }
                try { so["topology"] = TopoJson(q.Id, 0); } catch (Exception ex) { so["topologyError"] = ex.Message; }
                arr.Add(so);
            }
            o["sequences"] = arr;
            return o;
        }

        private static readonly string[] TopoKinds = { "step", "transition", "sseq", "tseq", "loop", "simultaneous", "alternative", "jump", "8", "sequence" };

        private JArray TopoJson(ulong parent, int depth)
        {
            var arr = new JArray();
            if (depth > 50) return arr;
            var items = Topo(parent);
            foreach (var it in items)
            {
                var b = it.Buf;
                var kn = it.Kind >= 0 && it.Kind < TopoKinds.Length ? TopoKinds[it.Kind] : it.Kind.ToString();
                var e = new JObject { ["t"] = kn, ["id"] = Hex(it.Id) };
                try
                {
                    switch (it.Kind)
                    {
                        case 0: StepJson(e, it.Id, b); break;
                        case 1: TransJson(e, it.Id, b); break;
                        case 7:
                            var target = BitConverter.ToUInt64(b, 0x08);
                            e["target"] = Hex(target);
                            e["targetClass"] = BitConverter.ToInt32(b, 0x10);
                            if (!CfcDb.IsV8)
                            {
                                // CFC V9: the target name is read from the step (the topology record layout is verified on V8 only)
                                try { e["targetName"] = Str(StepAttr(target), 0x08, 0x11); } catch { }
                            }
                            else if (BitConverter.ToInt32(b, 0x10) == 0)
                            {
                                e["targetName"] = Str(b, 0x14, 0x11);
                                e["targetNumber"] = BitConverter.ToUInt16(b, 0x26);
                            }
                            // a jump inserted with sfc_TopoEleInsert holds lanes (the step before it and the jumping transition)
                            var inner = TopoJson(it.Id, depth + 1);
                            if (inner.Count > 0) e["items"] = inner;
                            break;
                        default:
                            if (it.Kind >= 2 && it.Kind <= 6) e["items"] = TopoJson(it.Id, depth + 1);
                            break;
                    }
                }
                catch (Exception ex) { e["error"] = ex.Message; }
                arr.Add(e);
            }
            return arr;
        }

        /// <summary>
        /// Name and comment of a step / transition. CFC V8: in the topology record (+0x10 / +0x21). V9 and later: read from
        /// the attributes (+0x08 / +0x19), as the 1.2.0 fork did on CFC V9.0 SP7.
        /// </summary>
        private string NameOf(Item it) => CfcDb.IsV8 ? Str(it.Buf, 0x10, 0x11) : Str(AttrOf(it), 0x08, 0x11);
        private string CommentOf(Item it) => CfcDb.IsV8 ? Str(it.Buf, 0x21, 0x51) : Str(AttrOf(it), 0x19, 0x51);
        private byte[] AttrOf(Item it) => it.Kind == 0 ? StepAttr(it.Id) : TransAttr(it.Id);

        private void StepJson(JObject e, ulong id, byte[] topo)
        {
            e["number"] = BitConverter.ToUInt16(topo, 0x72);
            var it = new Item { Id = id, Buf = topo, Kind = TypeOf(id) == 0x1D ? 0 : 1 };
            e["name"] = NameOf(it);
            var cm = CommentOf(it); if (cm != null) e["comment"] = cm;
            var k = BitConverter.ToInt32(topo, 0x74);
            e["kind"] = k == 0 ? "START" : k == 1 ? "END" : k == 2 ? "normal" : k.ToString();
            var a = StepAttr(id);
            e["programmed"] = BitConverter.ToInt32(a, 0x00);
            e["supervision"] = BitConverter.ToInt32(a, 0x74);
            e["minRunTime"] = BitConverter.ToInt32(a, 0x2B8);
            e["operatorConfirmation"] = BitConverter.ToInt32(a, 0x78);
            e["raw7C"] = BitConverter.ToInt32(a, 0x7C);
            var t80 = Str(a, 0x80, 0x32); if (t80 != null) e["text80"] = t80;
            e["rawB4"] = BitConverter.ToUInt16(a, 0xB4);
            var os = Str(a, 0xB6, 0x202); if (os != null) e["osText"] = os;
            var st = Str(a, 0x2BC, 0x100); if (st != null) e["stepText"] = st;
            var acts = LEleJson(id, 0);
            if (acts.Count > 0) e["actions"] = acts;
        }

        private void TransJson(JObject e, ulong id, byte[] topo)
        {
            e["number"] = BitConverter.ToUInt16(topo, 0x72);
            var it = new Item { Id = id, Buf = topo, Kind = TypeOf(id) == 0x1D ? 0 : 1 };
            e["name"] = NameOf(it);
            var cm = CommentOf(it); if (cm != null) e["comment"] = cm;
            var a = TransAttr(id);
            e["hasCondition"] = BitConverter.ToInt32(a, 0x00);
            e["raw6C"] = BitConverter.ToInt32(a, 0x6C);
            var t70 = Str(a, 0x70, 0x32); if (t70 != null) e["text70"] = t70;
            e["rawA4"] = BitConverter.ToUInt16(a, 0xA4);
            var cond = LEleJson(id, 0);
            if (cond.Count > 0)
            {
                e["condition"] = cond;
                e["conditionText"] = string.Join(" ; ", cond.Select(c => (string)c["text"]).Where(x => x != null).ToArray());
            }
        }

        /// <summary>Recursive dump of the language elements under parent. Each node has a rendered "text".</summary>
        public JArray LEleJson(ulong parent, int depth)
        {
            var arr = new JArray();
            if (depth > 30) return arr;
            foreach (var it in LEle(parent)) arr.Add(NodeJson(it, depth));
            return arr;
        }

        public static string ActionTypeName(int t) => t == 1 ? "init" : t == 2 ? "process" : t == 3 ? "term" : "type" + t;

        public static string CmpSymbol(int op)
        {
            switch (op)
            {
                case 1: return null;
                case 2: return ">";
                case 3: return ">=";
                case 4: return "=";
                case 5: return "<>";
                case 6: return "<";
                case 7: return "<=";
                default: return "?op" + op;
            }
        }

        private JObject NodeJson(Item it, int depth)
        {
            var b = it.Buf;
            var o = new JObject { ["k"] = it.Kind, ["id"] = Hex(it.Id) };
            switch (it.Kind)
            {
                case 0: // action
                {
                    var t = BitConverter.ToInt32(b, 8);
                    o["t"] = "action"; o["type"] = t; o["typeName"] = ActionTypeName(t);
                    var ch = LEleJson(it.Id, depth + 1);
                    o["statements"] = ch;
                    o["text"] = ActionTypeName(t) + ": " + string.Join("; ", ch.Select(c => (string)c["text"]).ToArray());
                    break;
                }
                case 1: // assignment statement
                {
                    o["t"] = "assign"; o["flag"] = BitConverter.ToInt32(b, 8);
                    var ch = LEleJson(it.Id, depth + 1);
                    o["operands"] = ch;
                    var l = ch.Count > 0 ? (string)ch[0]["text"] : "?";
                    var r = ch.Count > 1 ? (string)ch[1]["text"] : "?";
                    o["text"] = l + " := " + r;
                    var os = Str(b, 0x0C, 0x201); if (os != null) o["osText"] = os;
                    break;
                }
                case 2: // operand
                {
                    o["t"] = "operand";
                    o["text"] = Str(b, 0x10, 0x200);
                    o["operandKind"] = BitConverter.ToInt32(b, 0x08);
                    o["flag0C"] = BitConverter.ToInt32(b, 0x0C);
                    o["dataType"] = BitConverter.ToInt32(b, 0x214);
                    o["dataTypeExtra"] = BitConverter.ToUInt16(b, 0x218);
                    if (BitConverter.ToInt32(b, 0x21C) != 0) o["otherCpu"] = Hex(BitConverter.ToUInt64(b, 0x220));
                    break;
                }
                case 3: // condition
                {
                    o["t"] = "condition";
                    var ch = LEleJson(it.Id, depth + 1);
                    o["items"] = ch;
                    o["text"] = string.Join(" ; ", ch.Select(c => (string)c["text"]).ToArray());
                    break;
                }
                case 4: // boolean expression
                {
                    var op = BitConverter.ToInt32(b, 8);
                    o["t"] = "expression"; o["operator"] = op; o["flag0C"] = BitConverter.ToInt32(b, 0x0C);
                    var ch = LEleJson(it.Id, depth + 1);
                    o["items"] = ch;
                    var sep = op == ExprAnd ? " AND " : op == ExprOr ? " OR " : " op" + op + " ";
                    o["text"] = "(" + string.Join(sep, ch.Select(c => (string)c["text"]).ToArray()) + ")";
                    break;
                }
                case 5: // comparison
                {
                    var op = BitConverter.ToInt32(b, 8);
                    o["t"] = "comparison"; o["operator"] = op; o["flag0C"] = BitConverter.ToInt32(b, 0x0C);
                    var os = Str(b, 0x10, 0x201); if (os != null) o["osText"] = os;
                    var ch = LEleJson(it.Id, depth + 1);
                    o["operands"] = ch;
                    var l = ch.Count > 0 ? (string)ch[0]["text"] : "?";
                    var sym = CmpSymbol(op);
                    o["text"] = sym == null ? l : l + " " + sym + " " + (ch.Count > 1 ? (string)ch[1]["text"] : "?");
                    break;
                }
                default:
                    o["t"] = "kind" + it.Kind;
                    o["text"] = "?";
                    break;
            }
            return o;
        }

        /// <summary>Boolean expression operator codes (rec+0x2E). Only 1 was seen in editor-made conditions (presumed AND);
        /// 2 for OR is a GUESS and is refused by the writer. See docs "Live verification".</summary>
        public const int ExprAnd = 1, ExprOr = 2;

        // ------------------------------------------------------------------ helpers

        public static int TypeOf(ulong id) => (int)((id >> 32) & 0xFFFF);
        public static string Hex(ulong id) => "0x" + id.ToString("X16");
        private static string Hex2(int t) => "0x" + t.ToString("X2");

        internal static string Str(byte[] b, int offset, int max)
        {
            int end = offset;
            int limit = Math.Min(b.Length, offset + max);
            while (end < limit && b[end] != 0) end++;
            return end == offset ? null : Ansi.GetString(b, offset, end - offset);
        }
    }
}

namespace Pcs7CfcReader
{
    /// <summary>
    ///   Pcs7CfcReader sfc --project-dir &lt;dir&gt; [--charts a,b] [--out file.json]
    /// Dumps every SFC chart (CFC charts are listed with "sfc": false only when named in --charts).
    /// </summary>
    internal static class SfcCommand
    {
        public static int Run(System.Collections.Generic.Dictionary<string, string> opts, string projectDir, System.Collections.Generic.List<string> dbs)
        {
            string Opt(string k) => opts.TryGetValue(k, out var v) ? v : null;
            var wanted = Opt("charts")?.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();
            var root = new JObject { ["projectDir"] = projectDir, ["readAt"] = DateTime.Now.ToString("s") };
            var charts = new JArray();
            using (var db = new CfcDb())
            {
                var sfc = new SfcDb(db);
                foreach (var dbPath in dbs)
                {
                    ulong project;
                    try { project = db.ProjectId(dbPath); } catch { continue; }
                    foreach (var cpu in db.Cpus(project))
                        foreach (var ch in db.Charts(cpu.Id))
                        {
                            bool named = wanted != null && wanted.Any(w => string.Equals(w, ch.Name, StringComparison.OrdinalIgnoreCase));
                            if (wanted != null && !named) continue;
                            JObject o;
                            try { o = sfc.ChartJson(ch.Id, ch.Name); }
                            catch (Exception ex) { o = new JObject { ["name"] = ch.Name, ["error"] = ex.Message }; }
                            if ((bool?)o["sfc"] == false && !named) continue;
                            o["database"] = dbPath;
                            o["chartFolder"] = cpu.Name;
                            charts.Add(o);
                        }
                }
            }
            root["charts"] = charts;
            var text = root.ToString(Newtonsoft.Json.Formatting.Indented);
            var output = Opt("out");
            if (output == null) Console.Out.Write(text);
            else
            {
                System.IO.File.WriteAllText(output, text, new UTF8Encoding(false));
                Console.Out.Write(new JObject { ["out"] = System.IO.Path.GetFullPath(output), ["charts"] = charts.Count }.ToString(Newtonsoft.Json.Formatting.None));
            }
            return 0;
        }
    }
}
