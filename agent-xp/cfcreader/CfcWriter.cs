using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Pcs7CfcReader
{
    /// <summary>
    /// Change operations on an open CFC database transaction. Names are resolved to object ids with the read API;
    /// the write functions of s7jdbmox.dll are declared in CfcDbWrite.cs.
    /// Every operation returns a small JSON detail (old/new value, created id...) for the preview.
    /// </summary>
    internal sealed unsafe partial class CfcWriter
    {
        private readonly CfcDb db;
        private readonly ulong project;
        private Dictionary<string, ulong> charts;                       // chart name -> id
        private readonly Dictionary<ulong, ulong> chartCpu = new Dictionary<ulong, ulong>(); // chart id -> cpu (chart folder) id
        private ulong firstCpu;
        private readonly Dictionary<ulong, List<CfcObject>> blocks = new Dictionary<ulong, List<CfcObject>>();
        private readonly Dictionary<ulong, List<CfcParameter>> paras = new Dictionary<ulong, List<CfcParameter>>();

        public CfcWriter(CfcDb db, ulong project) { this.db = db; this.project = project; }

        /// <summary>
        /// Operations available on CFC V9 and later. Values, interconnections, symbols, new blocks, I/O count, rename and
        /// block comment use the calls a 1.2.0 fork verified on CFC V9.0 SP7. The SFC operations use the V8.0 SP1
        /// implementation with the V9 differences known from the fork (attributes layout, sfc_LEleGetV8_3), but also
        /// sfc_SequencesGet, sfc_VarPathCheck and gl_BlockTypeGet, which the fork did not use: not verified on V9.
        /// Every operation runs in the preview first. The others are verified on V8.0 SP1 only and are refused on V9.
        /// </summary>
        private static readonly string[] V9Ops =
        {
            "setValue", "connect", "createBlock", "setComment", "renameBlock", "connectSymbol", "disconnectSymbol", "setInputCount",
            "getPins", "dumpBlocks",
            "sfcInsertStep", "sfcSetStep", "sfcSetTransition", "sfcAddAssignment", "sfcSetCondition", "sfcInsertBranch", "sfcInsertJump",
        };

        public JToken Apply(JObject c)
        {
            var op = ((string)c["op"] ?? "").Trim();
            if (!CfcDb.IsV8 && Array.IndexOf(V9Ops, op) < 0 && !op.StartsWith("hier", StringComparison.Ordinal))
                throw new NotSupportedException(op + " is verified on CFC V8.0 SP1 only (this is CFC V" + CfcDb.Major + "): available here are " +
                                                string.Join(", ", V9Ops));
            switch (op)
            {
                case "setValue": return SetValue(c);
                case "connect": return Connect(c);
                case "disconnect": return Disconnect(c);
                case "createBlock": return CreateBlock(c);
                case "createChart": return CreateChart(c);
                case "addInterfacePin": return AddInterfacePin(c);
                case "setComment": return SetComment(c);
                case "deleteBlock": return DeleteBlock(c);
                case "setVisible": return SetVisible(c);
                case "getPositions": return GetPositions(c);
                case "dumpBlocks": return DumpBlocks(c);
                case "getPins": return GetPins(c);
                case "setPosition": return SetPosition(c);
                case "checkLayout": return CheckLayout(c);
                case "probeAttributes": return ProbeAttributes(c);
                case "getAttributes": return GetAttributes(c);
                case "setPinAttributes": return SetPinAttributes(c);
                case "setBlockAttributes": return SetBlockAttributes(c);
                case "renameBlock": return RenameBlock(c);
                case "connectSymbol": return ConnectSymbol(c);
                case "disconnectSymbol": return DisconnectSymbol(c);
                case "setInputCount": return SetInputCount(c);
                default:
                    if (op.StartsWith("sfc", StringComparison.Ordinal)) return ApplySfc(op, c);
                    if (op.StartsWith("hier", StringComparison.Ordinal)) return ApplyHierarchy(op, c);
                    throw new ArgumentException("unknown op '" + op + "'");
            }
        }

        // ---------------------------------------------------------------- name resolution

        internal ulong ChartId(string name)
        {
            LoadCharts();
            if (charts.TryGetValue(name, out var id)) return id;
            throw new ArgumentException("chart '" + name + "' not found");
        }

        internal bool ChartExists(string name) { LoadCharts(); return charts.ContainsKey(name); }

        internal ulong ChartFolderCpu { get { LoadCharts(); return firstCpu; } }

        private void LoadCharts()
        {
            if (charts != null) return;
            charts = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            foreach (var cpu in db.Cpus(project))
            {
                if (firstCpu == 0) firstCpu = cpu.Id;
                foreach (var ch in db.Charts(cpu.Id))
                {
                    if (!charts.ContainsKey(ch.Name)) charts[ch.Name] = ch.Id;
                    chartCpu[ch.Id] = cpu.Id;
                }
            }
        }

        internal ulong CpuOf(ulong chartId) { LoadCharts(); return chartCpu.TryGetValue(chartId, out var c) ? c : firstCpu; }

        internal void AddChart(string name, ulong id, ulong cpu) { LoadCharts(); charts[name] = id; chartCpu[id] = cpu; }

        internal CfcObject Block(string chart, string block)
        {
            var chartId = ChartId(chart);
            if (!blocks.TryGetValue(chartId, out var list)) blocks[chartId] = list = db.Objects(chartId);
            var b = list.FirstOrDefault(o => string.Equals(o.Name, block, StringComparison.OrdinalIgnoreCase));
            return b ?? throw new ArgumentException("block '" + block + "' not found in chart '" + chart + "'");
        }

        internal void ForgetBlocks(string chart) { blocks.Remove(ChartId(chart)); }

        internal CfcParameter Pin(string chart, string block, string pin)
        {
            var b = Block(chart, block);
            if (!paras.TryGetValue(b.Id, out var list)) paras[b.Id] = list = db.Parameters(b.Id, true);
            var p = list.FirstOrDefault(x => string.Equals(x.Name, pin, StringComparison.OrdinalIgnoreCase));
            return p ?? throw new ArgumentException("pin '" + pin + "' not found on " + chart + "\\" + block);
        }

        internal void ForgetPins(ulong blockId) { paras.Remove(blockId); }

        /// <summary>"chart\block.pin" or { chart, block, pin } (prefix lets the same object hold "from"/"to").</summary>
        internal static PinRef PinRefOf(JObject c, string pathKey, string prefix = "")
        {
            var path = (string)c[pathKey];
            if (!string.IsNullOrEmpty(path)) return PinRef.Parse(path);
            var r = new PinRef
            {
                Chart = (string)c[prefix + "chart"] ?? (string)c["chart"],
                Block = (string)c[prefix + "block"],
                Pin = (string)c[prefix + "pin"],
            };
            if (string.IsNullOrEmpty(r.Chart) || string.IsNullOrEmpty(r.Block) || string.IsNullOrEmpty(r.Pin))
                throw new ArgumentException("'" + pathKey + "' (chart\\block.pin) or " + prefix + "chart/" + prefix + "block/" + prefix + "pin required");
            return r;
        }

        internal static string Req(JObject c, string key)
        {
            var v = (string)c[key];
            if (string.IsNullOrEmpty(v)) throw new ArgumentException("'" + key + "' is required");
            return v;
        }
    }

    internal sealed class PinRef
    {
        public string Chart, Block, Pin;

        /// <summary>"chart\block.pin"; the pin may contain dots (structure members): the block ends at the first dot after the last backslash.</summary>
        public static PinRef Parse(string path)
        {
            var bs = path.LastIndexOf('\\');
            if (bs <= 0) throw new ArgumentException("path must be chart\\block.pin: " + path);
            var dot = path.IndexOf('.', bs);
            if (dot < 0) throw new ArgumentException("path must be chart\\block.pin: " + path);
            return new PinRef { Chart = path.Substring(0, bs), Block = path.Substring(bs + 1, dot - bs - 1), Pin = path.Substring(dot + 1) };
        }

        public override string ToString() => Chart + "\\" + Block + "." + Pin;
    }
}
