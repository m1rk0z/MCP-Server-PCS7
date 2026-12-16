using System;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using static Pcs7CfcReader.CfcDbWrite;

namespace Pcs7CfcReader
{
    /// <summary>CFC operations (values, interconnections, comments, blocks, charts, chart I/Os).</summary>
    internal sealed unsafe partial class CfcWriter
    {
        private static readonly Encoding Ansi = Encoding.Default;

        // ------------------------------------------------------------------ values

        /// <summary>{op:'setValue', path, value} or {op:'setValue', path, reset:true} (back to the block type default).</summary>
        private JToken SetValue(JObject c)
        {
            var r = PinRefOf(c, "path");
            var pin = Pin(r.Chart, r.Block, r.Pin);
            var reset = (bool?)c["reset"] ?? false;
            var value = reset ? "" : ((string)c["value"] ?? throw new ArgumentException("'value' is required (or reset:true)"));
            if (pin.Direction == "OUT") throw new ArgumentException(r + " is an output: only inputs and in/outs take a value");
            var oldValue = db.ParaValue(pin.Id) ?? pin.Value;
            if (!CfcDb.IsV8) return SetValueV9(r, pin, value, reset, oldValue);

            var buf = Buffer(value, 0x101);
            ulong rc;
            fixed (byte* p = buf)
            {
                var v = new ValueSpec { Online = 0, Mode = reset ? 0 : 1, Value = p };
                if (!reset) CfcDb.Check("iea_ParaValueCheck (" + r + " = '" + value + "')", iea_ParaValueCheck(pin.Id, &v, db.Session));
                v = new ValueSpec { Online = 0, Mode = reset ? 0 : 1, Value = p };
                rc = cfc_ParaValueSet(pin.Id, 0, &v, db.Session);
            }
            CfcDb.Check("cfc_ParaValueSet (" + r + ")", rc);
            ForgetPins(Block(r.Chart, r.Block).Id);
            return new JObject { ["path"] = r.ToString(), ["old"] = oldValue, ["new"] = db.ParaValue(pin.Id), ["normalised"] = Text(buf) };
        }

        // ------------------------------------------------------------------ interconnections

        /// <summary>{op:'connect', from:'chart\\block.out', to:'chart\\block.in', kind?:1}</summary>
        private JToken Connect(JObject c)
        {
            var from = PinRefOf(c, "from", "from");
            var to = PinRefOf(c, "to", "to");
            var src = Pin(from.Chart, from.Block, from.Pin);
            var dst = Pin(to.Chart, to.Block, to.Pin);
            if (dst.Direction == "OUT") throw new ArgumentException("'to' must be an input: " + to);
            var kind = (int?)c["kind"] ?? 1;
            var before = dst.Source;
            if (!CfcDb.IsV8)
            {
                // CFC V9: iea_ParaConnectSet(source, sink, kind 1), as verified on V9.0 SP7 by the 1.2.0 fork
                if (!string.IsNullOrEmpty(before)) throw new ArgumentException(to + " is already interconnected (" + before + "): disconnect it first");
                var spec9 = new byte[0x400];
                BitConverter.GetBytes(1).CopyTo(spec9, 4);
                var info = new byte[0x100];
                ulong rc9, rc9b = 0;
                fixed (byte* s = spec9) fixed (byte* o = info) rc9 = iea_ParaConnectSet(src.Id, dst.Id, s, o, db.Session);
                if (CfcDb.IsError(rc9))
                    fixed (byte* s = spec9) fixed (byte* o = info) rc9b = iea_ParaConnectSet(dst.Id, src.Id, s, o, db.Session);
                if (CfcDb.IsError(rc9) && CfcDb.IsError(rc9b))
                    throw new CfcDbException("iea_ParaConnectSet (" + from + " -> " + to + ")", rc9, "reverse order also failed (0x" + rc9b.ToString("X16") + ")");
                ForgetPins(Block(to.Chart, to.Block).Id);
                var now = Pin(to.Chart, to.Block, to.Pin).Source;
                if (string.IsNullOrEmpty(now)) throw new InvalidOperationException("interconnection not stored on " + to);
                return new JObject { ["from"] = from.ToString(), ["to"] = to.ToString(), ["source"] = now };
            }

            // Static RE: para1 = sink (input), para2 = source (output) - the reverse order is tried if rejected.
            var rc = ConnectRaw(dst.Id, src.Id, kind);
            string order = "in,out";
            if (CfcDb.IsError(rc))
            {
                var rc2 = ConnectRaw(src.Id, dst.Id, kind);
                if (CfcDb.IsError(rc2))
                    throw new CfcDbException("cfc_ParaConnectSet (" + from + " -> " + to + ")", rc, "reverse order also failed (0x" + rc2.ToString("X16") + ")");
                order = "out,in";
            }
            ForgetPins(Block(to.Chart, to.Block).Id);
            var after = Pin(to.Chart, to.Block, to.Pin).Source;
            return new JObject { ["from"] = from.ToString(), ["to"] = to.ToString(), ["previousSource"] = before, ["source"] = after, ["argOrder"] = order };
        }

        private ulong ConnectRaw(ulong p1, ulong p2, int kind)
        {
            var spec = new byte[ConnectSpecSize];
            BitConverter.GetBytes(kind).CopyTo(spec, 4);
            int flag = 0; ulong gv = 0;
            fixed (byte* s = spec) return cfc_ParaConnectSet(p1, p2, s, &flag, &gv, db.Session);
        }

        /// <summary>{op:'disconnect', to:'chart\\block.in', from?:'chart\\block.out'} - without 'from' the current source of the input is used.</summary>
        private JToken Disconnect(JObject c)
        {
            var to = PinRefOf(c, "to", "to");
            var dst = Pin(to.Chart, to.Block, to.Pin);
            PinRef from;
            if (c["from"] != null || c["fromBlock"] != null) from = PinRefOf(c, "from", "from");
            else
            {
                if (string.IsNullOrEmpty(dst.Source)) throw new ArgumentException(to + " is not interconnected");
                from = PinRef.Parse(dst.Source.Replace("\\\\", "\\"));
            }
            var src = Pin(from.Chart, from.Block, from.Pin);
            var kind = (int?)c["kind"] ?? 1;
            var spec = new byte[ConnectSpecSize];
            BitConverter.GetBytes(kind).CopyTo(spec, 4);
            ulong rc;
            fixed (byte* s = spec) rc = cfc_ParaConnectDelete(dst.Id, src.Id, s, db.Session);
            if (CfcDb.IsError(rc))
            {
                ulong rc2;
                fixed (byte* s = spec) rc2 = cfc_ParaConnectDelete(src.Id, dst.Id, s, db.Session);
                if (CfcDb.IsError(rc2)) CfcDb.Check("cfc_ParaConnectDelete (" + from + " -> " + to + ")", rc);
            }
            ForgetPins(Block(to.Chart, to.Block).Id);
            return new JObject { ["from"] = from.ToString(), ["to"] = to.ToString(), ["source"] = Pin(to.Chart, to.Block, to.Pin).Source };
        }

        // ------------------------------------------------------------------ comments

        /// <summary>{op:'setComment', path, comment} (pin) | {chart, block, comment} (block) | {chart, comment} (chart).</summary>
        /// <summary>{op:'deleteBlock', chart, block} - deletes the block with its interconnections (iec_BlockDelete).</summary>
        private JToken DeleteBlock(JObject c)
        {
            var chart = Req(c, "chart");
            var b = Block(chart, Req(c, "block"));
            CfcDb.Check("iec_BlockDelete (" + chart + "\\" + b.Name + ")", iec_BlockDelete(b.Id, db.Session));
            ForgetBlocks(chart);
            return new JObject { ["deleted"] = chart + "\\" + b.Name };
        }

        private JToken SetComment(JObject c)
        {
            var comment = (string)c["comment"] ?? "";
            if (c["path"] != null)
            {
                var r = PinRefOf(c, "path");
                var pin = Pin(r.Chart, r.Block, r.Pin);
                var buf = new byte[4 + 0x51 + 8];
                BitConverter.GetBytes(comment.Length == 0 ? 0 : 1).CopyTo(buf, 0);
                Put(buf, 4, comment, 0x50);
                fixed (byte* p = buf) CfcDb.Check("cfc_ParaCommSet (" + r + ")", cfc_ParaCommSet(pin.Id, p, db.Session));
                return new JObject { ["path"] = r.ToString(), ["old"] = pin.Comment, ["new"] = comment };
            }
            var chart = Req(c, "chart");
            if (c["block"] != null && !CfcDb.IsV8)
            {
                // CFC V9: gl_ObjectCommentSet (buffer padded to 0x101, max 80 characters), verified on V9.0 SP7 by the 1.2.0 fork
                var b9 = Block(chart, (string)c["block"]);
                var cb9 = Buffer(comment, 0x141);
                if (Ansi.GetBytes(comment).Length > 80) throw new ArgumentException("block comment longer than 80 characters");
                fixed (byte* p = cb9) CfcDb.Check("gl_ObjectCommentSet", gl_ObjectCommentSet(b9.Id, p, db.Session));
                ForgetBlocks(chart);
                return new JObject { ["block"] = chart + "\\" + b9.Name, ["old"] = b9.Comment, ["new"] = Block(chart, b9.Name).Comment };
            }
            if (c["path"] == null && c["block"] == null && !CfcDb.IsV8)
                throw new NotSupportedException("chart and pin comments are verified on CFC V8.0 SP1 only; on this CFC version only block comments");
            if (c["block"] != null)
            {
                var b = Block(chart, (string)c["block"]);
                var buf = Buffer(comment, 0x51);
                fixed (byte* p = buf) CfcDb.Check("cfc_BlockCommSet", cfc_BlockCommSet(b.Id, p, db.Session));
                return new JObject { ["block"] = chart + "\\" + b.Name, ["old"] = b.Comment, ["new"] = Text(buf) };
            }
            var id = ChartId(chart);
            var old = db.Comment(id);
            var cb = Buffer(comment, 0x101);
            fixed (byte* p = cb) CfcDb.Check("cfc_ChartAttrSet", cfc_ChartAttrSet(id, p, db.Session));
            return new JObject { ["chart"] = chart, ["old"] = old, ["new"] = db.Comment(id) };
        }

        // ------------------------------------------------------------------ blocks

        /// <summary>{op:'createBlock', chart, name, type, x?, y?, sheet?, comment?} - the type must already be in the chart folder.</summary>
        private JToken CreateBlock(JObject c)
        {
            var chart = Req(c, "chart");
            var name = (string)c["name"] ?? "";
            var type = Req(c, "type");
            if (name.Length > 16) throw new ArgumentException("block name longer than 16 characters: " + name);
            var chartId = ChartId(chart);
            var cpu = CpuOf(chartId);
            var typeId = BlockTypeId(cpu, type);

            if (!CfcDb.IsV8) return CreateBlockV9(c, chart, name, type, chartId, typeId);
            var spec = new byte[BlockCreateSpecSize];
            Put(spec, 0x0C, name, 0x10);
            var place = Placement(chart, c);
            BitConverter.GetBytes(place.X).CopyTo(spec, 0x1E);
            BitConverter.GetBytes(place.Y).CopyTo(spec, 0x20);
            ulong task = 0, position = 0, pred = 0, newBlock = 0;
            var info = new byte[0x40];
            fixed (byte* s = spec) fixed (byte* inf = info)
                CfcDb.Check("cfc_BlockCreate (" + chart + "\\" + name + " : " + type + ")",
                    cfc_BlockCreate(chartId, typeId, s, &task, &position, &pred, &newBlock, inf, db.Session));
            if (newBlock == 0) throw new InvalidOperationException("cfc_BlockCreate returned no block id");
            var created = Text(spec, 0x0C, 0x11);

            {
                // cfc_BlockCreate ignores the position on some paths: set it explicitly (sheet 0 = computed by the editor)
                var pos = stackalloc ushort[3];
                pos[0] = place.X; pos[1] = place.Y; pos[2] = (ushort)((int?)c["sheet"] ?? 0);
                CfcDb.Check("cfc_BlockPosSet", cfc_BlockPosSet(newBlock, pos, db.Session));
            }
            if (!string.IsNullOrEmpty((string)c["comment"]))
            {
                var cb = Buffer((string)c["comment"], 0x51);
                fixed (byte* p = cb) CfcDb.Check("cfc_BlockCommSet", cfc_BlockCommSet(newBlock, p, db.Session));
            }
            if (c["inputs"] != null) SetIoCount(newBlock, (int)c["inputs"], chart + "\\" + created);
            ForgetBlocks(chart);
            var visibility = DefaultVisibility(chart, created, type, c["visible"]);
            var archiving = DefaultArchiving(chart, created, type, c["archive"]);
            // the height is known only now (visible rows): check the spot, move automatic placements to a free one
            var fitted = FitBlock(chart, newBlock, created, place, (bool?)c["avoidOverlap"] ?? place.How != "explicit");
            return new JObject
            {
                ["block"] = chart + "\\" + created, ["type"] = type, ["id"] = newBlock.ToString("X"), ["visibility"] = visibility, ["archiving"] = archiving,
                ["position"] = fitted,
                ["runSequence"] = new JObject { ["task"] = Text(info, 0x04, 0x17), ["predecessor"] = Text(info, 0x1B, 0x17) },
            };
        }

        private ulong BlockTypeId(ulong cpu, string type)
        {
            var buf = Buffer(type, 0x19);
            ulong id = 0;
            fixed (byte* p = buf)
            {
                var rc = gl_BlockTypeIdGet(cpu, p, &id, db.Session);
                if (CfcDb.IsError(rc) || id == 0)
                    throw new CfcDbException("gl_BlockTypeIdGet (" + type + ")", rc,
                        "block type not in the chart folder: insert it once from the library in the CFC editor. Types available: " + string.Join(", ", BlockTypes(cpu).Take(60).ToArray()));
            }
            return id;
        }

        /// <summary>Block types present in a chart folder (gl_BlockTypesGet, name at +0x04).</summary>
        internal System.Collections.Generic.List<string> BlockTypes(ulong cpu)
        {
            var list = new System.Collections.Generic.List<string>();
            var buf = new byte[0x200];
            fixed (byte* p = buf)
            {
                for (int mode = 1; list.Count < 5000; mode = 2)
                {
                    Array.Clear(buf, 0, buf.Length);
                    ulong id = 0;
                    var rc = gl_BlockTypesGet(mode, cpu, 0, p, &id, db.Session);
                    if (id == 0) break;
                    list.Add(Text(buf, 0x04, 0x18) + " (" + Text(buf, 0x84, 0x0C) + ")");
                    if (CfcDb.IsError(rc)) break;
                }
            }
            return list;
        }

        /// <summary>
        /// CFC V9: cfc_BlockCreate with the name only (no position, visibility or archiving changes: those calls are
        /// verified on V8.0 SP1 only), as the 1.2.0 fork did on V9.0 SP7. The CFC editor places the block.
        /// </summary>
        private JToken CreateBlockV9(JObject c, string chart, string name, string type, ulong chartId, ulong typeId)
        {
            if (db.Objects(chartId).Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("a block named '" + name + "' already exists in " + chart);
            var spec = new byte[BlockCreateSpecSize + 0x10];
            Put(spec, 0x0C, name, 0x10);
            ulong task = 0, position = 0, pred = 0, newBlock = 0;
            var info = new byte[0x40];
            fixed (byte* s = spec) fixed (byte* inf = info)
                CfcDb.Check("cfc_BlockCreate (" + chart + "\\" + name + " : " + type + ")",
                    cfc_BlockCreate(chartId, typeId, s, &task, &position, &pred, &newBlock, inf, db.Session));
            if (newBlock == 0) throw new InvalidOperationException("cfc_BlockCreate returned no block id");
            var created = Text(spec, 0x0C, 0x11);
            if (c["inputs"] != null) SetIoCount(newBlock, (int)c["inputs"], chart + "\\" + created);
            if (!string.IsNullOrEmpty((string)c["comment"])) SetComment(new JObject { ["chart"] = chart, ["block"] = created, ["comment"] = (string)c["comment"] });
            ForgetBlocks(chart);
            return new JObject
            {
                ["block"] = chart + "\\" + created, ["type"] = type, ["id"] = newBlock.ToString("X"),
                ["runSequence"] = new JObject { ["task"] = Text(info, 0x04, 0x17), ["predecessor"] = Text(info, 0x1B, 0x17) },
                ["note"] = "CFC V9: placed by CFC; x/y, visibility and archiving options are applied on CFC V8 only.",
            };
        }

        /// <summary>CFC V9: gl_ParaValueSet2 with the same text format as gl_ParaValueGet2, read back.</summary>
        private JToken SetValueV9(PinRef r, CfcParameter pin, string value, bool reset, string oldValue)
        {
            if (reset) throw new NotSupportedException("reset to the type default is verified on CFC V8.0 SP1 only");
            if (pin.IsStructure) throw new ArgumentException(r + " is a structure: write its members");
            if (!string.IsNullOrEmpty(pin.Source)) throw new ArgumentException(r + " is interconnected (" + pin.Source + ")");
            if (!string.IsNullOrEmpty(pin.TagSymbol) || !string.IsNullOrEmpty(pin.TagAddress)) throw new ArgumentException(r + " is connected to " + (pin.TagSymbol ?? pin.TagAddress));
            var buf = Buffer(value, 0x101);
            fixed (byte* p = buf) CfcDb.Check("gl_ParaValueSet2 (" + r + " = '" + value + "')", gl_ParaValueSet2(pin.Id, p, db.Session));
            ForgetPins(Block(r.Chart, r.Block).Id);
            var now = db.ParaValue(pin.Id);
            return new JObject { ["path"] = r.ToString(), ["old"] = oldValue, ["new"] = now };
        }

        // ------------------------------------------------------------------ charts

        /// <summary>{op:'createChart', name, comment?, sfc?:false}</summary>
        private JToken CreateChart(JObject c)
        {
            var name = Req(c, "name");
            if (name.Length > 22) throw new ArgumentException("chart name longer than 22 characters: " + name);
            if (ChartExists(name)) throw new ArgumentException("chart '" + name + "' already exists");
            var sfc = (bool?)c["sfc"] ?? false;
            var cpu = CpuObject();
            var spec = new byte[ChartSpecSize];
            Put(spec, 0x000, name, 0x100);
            Put(spec, 0x101, (string)c["comment"] ?? "", 0x100);
            BitConverter.GetBytes(sfc ? 2 : 1).CopyTo(spec, 0x22C);
            // CFC V8.0: gl_ChartCreate* cannot create a top-level chart (srv_ChartLevelCheck rejects the CPU as parent,
            // docs/re 13.2). A chart is created as chart-in-chart inside a host chart and, for top level, moved out
            // with cfc_BlockMoveAndPosSet(chart, 0, pos) - all through the API, inside the same transaction.
            var parentName = (string)c["parent"];
            LoadCharts();
            string host = !string.IsNullOrEmpty(parentName) ? parentName
                : charts.Keys.FirstOrDefault(n => !n.StartsWith("@")) ?? throw new InvalidOperationException("no chart to host the new chart");
            ulong id = 0;
            if (string.IsNullOrEmpty(parentName))
                throw new NotSupportedException("CFC V8.0: a top-level chart cannot be created through the CFC database API " +
                    "(gl_ChartCreate rejects it; the server-level call leaves a chart without sheets). Create the chart in SIMATIC Manager " +
                    "(Charts folder > Insert New Object > CFC), then add blocks with createBlock. A chart inside another chart works: set 'parent'.");
            var hostId = ChartId(host);
            fixed (byte* s = spec) CfcDb.Check("gl_ChartCreateV701 (" + name + " in " + host + ")", gl_ChartCreateV701(cpu, hostId, s, &id, db.Session));
            if (id == 0) throw new InvalidOperationException("gl_ChartCreateV701 returned no chart id");
            var created = Text(spec, 0, 0x101);
            string level = "in " + host;

            AddChart(created, id, cpu);
            return new JObject { ["chart"] = created, ["kind"] = sfc ? "SFC" : "CFC", ["id"] = id.ToString("X"), ["level"] = level };
        }

        /// <summary>
        /// The CPU object (type 0x20) that owns the chart folder. gl_CpusGet returns the chart folder object; the CPU is
        /// obtained with gl_CpuIdGet from it or from one of its charts.
        /// </summary>
        private ulong CpuObject()
        {
            var folder = ChartFolderCpu;
            if (CfcDbIds.TypeOf(folder) == 0x20) return folder;
            var tried = new System.Collections.Generic.List<string> { "folder " + folder.ToString("X16") + " type 0x" + CfcDbIds.TypeOf(folder).ToString("X") };
            var candidates = new System.Collections.Generic.List<ulong> { folder };
            LoadCharts();
            candidates.AddRange(charts.Values.Take(1));
            var buf = new byte[4096];
            foreach (var obj in candidates)
            {
                fixed (byte* p = buf)
                {
                    var rc = CfcDbIds.gl_CpuIdGet(obj, out var cpu, p, db.Session);
                    tried.Add("gl_CpuIdGet(" + obj.ToString("X16") + ") rc 0x" + rc.ToString("X16") + " -> " + cpu.ToString("X16") + " type 0x" + CfcDbIds.TypeOf(cpu).ToString("X"));
                    if (!CfcDb.IsError(rc) && CfcDbIds.TypeOf(cpu) == 0x20) return cpu;
                }
            }
            throw new InvalidOperationException("CPU object (type 0x20) not found: " + string.Join("; ", tried.ToArray()));
        }

        /// <summary>{op:'addInterfacePin', chart, name, dir:'IN'|'OUT'|'IN_OUT', type:'BOOL'|'INT'|'REAL'|..., value?, comment?}</summary>
        private JToken AddInterfacePin(JObject c)
        {
            var chart = Req(c, "chart");
            var name = Req(c, "name");
            if (name.Length > 24) throw new ArgumentException("pin name longer than 24 characters");
            var dir = ((string)c["dir"] ?? "IN").ToUpperInvariant();
            int ioKind = dir == "IN" ? 1 : dir == "OUT" ? 2 : dir == "IN_OUT" ? 3 : throw new ArgumentException("dir must be IN, OUT or IN_OUT");
            int dataType = TypeCode(Req(c, "type"));
            var chartId = ChartId(chart);

            var nameBuf = Buffer(name, 0x19);
            var val = new byte[IfValueSize + 8];
            BitConverter.GetBytes(dataType).CopyTo(val, 0);
            BitConverter.GetBytes(1).CopyTo(val, 4);
            Put(val, 8, (string)c["value"] ?? "", 0x100);
            var attr = new byte[IfAttrSize + 16];
            if (!string.IsNullOrEmpty((string)c["comment"])) Put(attr, 0x9C, (string)c["comment"], 0x50);
            ulong item = 0;
            fixed (byte* n = nameBuf) fixed (byte* v = val) fixed (byte* a = attr)
            {
                CfcDb.Check("cfc_InterfaceItemInsert check (" + chart + "." + name + ")",
                    cfc_InterfaceItemInsert(1, chartId, ioKind, n, dataType, 0, v, a, 0, 0, &item, db.Session));
                CfcDb.Check("cfc_InterfaceItemInsert (" + chart + "." + name + ")",
                    cfc_InterfaceItemInsert(0, chartId, ioKind, n, dataType, 0, v, a, 0, 0, &item, db.Session));
            }
            return new JObject { ["chart"] = chart, ["pin"] = name, ["dir"] = dir, ["typeCode"] = dataType, ["id"] = item.ToString("X") };
        }

        /// <summary>Elementary data type codes as read from OutPara+0x00 (see Program.TypeName).</summary>
        private static int TypeCode(string type)
        {
            switch (type.ToUpperInvariant())
            {
                case "BOOL": return 1;
                case "BYTE": return 2;
                case "CHAR": return 3;
                case "WORD": return 4;
                case "INT": return 5;
                case "DWORD": return 6;
                case "DINT": return 7;
                case "REAL": return 8;
                default:
                    if (int.TryParse(type, out var n)) return n;
                    throw new ArgumentException("type must be BOOL, BYTE, CHAR, WORD, INT, DWORD, DINT, REAL or a numeric type code");
            }
        }

        // ------------------------------------------------------------------ buffers

        private static byte[] Buffer(string text, int size)
        {
            var b = new byte[size + 8];
            Put(b, 0, text, size - 1);
            return b;
        }

        private static void Put(byte[] b, int offset, string text, int max)
        {
            var src = Ansi.GetBytes(text ?? "");
            if (src.Length > max) throw new ArgumentException("text longer than " + max + " characters: " + text);
            System.Buffer.BlockCopy(src, 0, b, offset, src.Length);
        }

        private static string Text(byte[] b, int offset = 0, int max = int.MaxValue)
        {
            int end = offset, limit = Math.Min(b.Length, max == int.MaxValue ? b.Length : offset + max);
            while (end < limit && b[end] != 0) end++;
            return Ansi.GetString(b, offset, end - offset);
        }

        // SFC and plant hierarchy: CfcWriterSfc.cs / CfcWriterHier.cs
        private JToken ApplyHierarchy(string op, JObject c) => throw new NotImplementedException(op + ": not implemented yet");
    }
}
