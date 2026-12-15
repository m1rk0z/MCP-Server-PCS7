using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;

namespace Pcs7CfcReader
{
    /// <summary>Block positions: cfc_BlockGet (out 0x200: +0x16C x, +0x16E y, +0x170 sheet, +0x50/+0x52 visible IN/OUT counts).</summary>
    internal sealed unsafe partial class CfcWriter
    {
        [DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong cfc_BlockGet(ulong obj, void* unused, ulong* outId, byte* outBuf, ushort session);

        /// <summary>{op:'getPositions', chart} - read only: x, y, sheet of every block of the chart.</summary>
        private JToken GetPositions(JObject c)
        {
            var chart = Req(c, "chart");
            var arr = new JArray();
            foreach (var o in db.Objects(ChartId(chart)))
            {
                var buf = new byte[0x400];
                var aux = new byte[0x400];   // 2nd argument is a pointer the function uses (null -> access violation)
                ulong id = 0;
                ulong rc;
                fixed (byte* b = buf) fixed (byte* x = aux) rc = cfc_BlockGet(o.Id, x, &id, b, db.Session);
                arr.Add(new JObject
                {
                    ["block"] = o.Name,
                    ["x"] = BitConverter.ToUInt16(buf, 0x16C), ["y"] = BitConverter.ToUInt16(buf, 0x16E), ["sheet"] = BitConverter.ToUInt16(buf, 0x170),
                    ["visibleIn"] = BitConverter.ToUInt16(buf, 0x50), ["visibleOut"] = BitConverter.ToUInt16(buf, 0x52),
                    ["rc"] = CfcDb.IsError(rc) ? "0x" + rc.ToString("X16") : null,
                });
            }
            return new JObject { ["chart"] = chart, ["blocks"] = arr };
        }

        /// <summary>{op:'getPins', chart, block} - read only: every pin with direction, visibility, member flags.</summary>
        private JToken GetPins(JObject c)
        {
            var chart = Req(c, "chart"); var b = Block(chart, Req(c, "block"));
            var arr = new JArray();
            foreach (var p in db.Parameters(b.Id, true))
                arr.Add(new JObject { ["pin"] = p.Name, ["dir"] = p.Direction, ["visible"] = p.Visible, ["member"] = p.IsMember, ["struct"] = p.IsStructure, ["id"] = "0x" + p.Id.ToString("X16") });
            return new JObject { ["block"] = chart + "\\" + b.Name, ["pins"] = arr };
        }

        /// <summary>{op:'dumpBlocks', chart, blocks:[...]} - read only, RE aid: hex of the cfc_BlockGet out/aux buffers.</summary>
        private JToken DumpBlocks(JObject c)
        {
            var chart = Req(c, "chart");
            var arr = new JArray();
            foreach (var name in (JArray)c["blocks"])
            {
                var o = Block(chart, (string)name);
                var buf = new byte[0x400]; var aux = new byte[0x400]; ulong id = 0; ulong rc;
                fixed (byte* b = buf) fixed (byte* x = aux) rc = cfc_BlockGet(o.Id, x, &id, b, db.Session);
                arr.Add(new JObject
                {
                    ["block"] = o.Name, ["id"] = "0x" + o.Id.ToString("X16"), ["outId"] = "0x" + id.ToString("X16"),
                    ["rc"] = "0x" + rc.ToString("X16"),
                    ["out"] = BitConverter.ToString(buf).Replace("-", ""), ["aux"] = BitConverter.ToString(aux).Replace("-", ""),
                });
            }
            return new JObject { ["chart"] = chart, ["blocks"] = arr };
        }
    }
}

namespace Pcs7CfcReader
{
    internal sealed unsafe partial class CfcWriter
    {
        /// <summary>
        /// {op:'setPosition', chart, block, x, y} or {.., near:'Block', dx, dy} or {..} alone (free spot found automatically).
        /// Explicit positions are kept and a conflict is reported (avoidOverlap:true moves to the nearest free spot).
        /// </summary>
        private JToken SetPosition(JObject c)
        {
            var chart = Req(c, "chart");
            var b = Block(chart, Req(c, "block"));
            var place = Placement(chart, c);
            var pos = stackalloc ushort[3];
            pos[0] = place.X; pos[1] = place.Y; pos[2] = (ushort)((int?)c["sheet"] ?? 0);
            CfcDb.Check("cfc_BlockPosSet (" + chart + "\\" + b.Name + ")", CfcDbWrite.cfc_BlockPosSet(b.Id, pos, db.Session));
            var fit = FitBlock(chart, b.Id, b.Name, place, (bool?)c["avoidOverlap"] ?? place.How != "explicit");
            fit["block"] = chart + "\\" + b.Name;
            return fit;
        }
    }
}

namespace Pcs7CfcReader
{
    /// <summary>
    /// CFC chart geometry (CFC V8.0, default block width), calibrated in the editor on a test chart:
    /// grid units, x to the right, y UPWARDS, (x, y) = top-left corner of the block.
    /// A chart has 6 sheets in 3 rows x 2 columns. A block whose footprint crosses a sheet border or comes too close to
    /// another block is drawn by the editor "in positioning conflict": a light box WITHOUT I/Os (CFC manual, "overlapping
    /// blocks"). It still compiles and runs, but nobody can see or wire its pins. So placements are checked here.
    /// </summary>
    internal static class CfcLayout
    {
        // block x per sheet column: [34..122] and [199..288] (30/33 and 124 conflict; 34/35, 199, 288 seen in editor-made charts; 122/287 verified)
        public static readonly int[] ColXMin = { 34, 199 }, ColXMax = { 122, 288 };
        public const int RowHeight = 60;              // sheet rows: y 120..179, 60..119, 0..59
        public const int TopRowBase = 120, Rows = 3, Columns = 2;   // 6 sheets: 2 columns x 3 rows (blocks found at x 202..288 and y down to 12)
        public const int DefiniteOverlapX = 12;       // bodies overlap (a block is ~11 wide); 12..23 depends on the block width (small logic blocks sit 20 apart)
        public const int MinPitchX = 24;              // blocks closer than 24 in x must be vertically apart (23 conflicts)
        public const int MinGapY = 2;                 // vertical free space between two blocks (0 and 1 conflict)
        public const int HeaderHeight = 3;            // block height = 3 + max(visible inputs, visible outputs)

        public struct Box { public string Name; public int X, Y, H; }

        public static int Height(int visIn, int visOut) => HeaderHeight + Math.Max(Math.Max(visIn, visOut), 1);

        /// <summary>Sheet (1..6) that fully contains the box, 0 when it crosses a border or lies outside the sheets.</summary>
        public static int Sheet(Box b) => Sheet(b, 0);

        /// <summary>slack = extra units tolerated at the bottom (2 when checking editor-made charts: big APL blocks).</summary>
        public static int Sheet(Box b, int slack)
        {
            for (int col = 0; col < Columns; col++)
            {
                if (b.X < ColXMin[col] || b.X > ColXMax[col]) continue;
                for (int row = 0; row < Rows; row++)
                {
                    int bottom = TopRowBase - row * RowHeight, top = bottom + RowHeight - 1;
                    // a block taller than a sheet cannot fit anyway: accept it when its top is in the row
                    if (b.Y <= top && b.Y >= bottom && (b.Y - b.H >= bottom - slack || b.H >= RowHeight - 2)) return row * Columns + col + 1;
                }
            }
            return 0;
        }

        public static bool Collide(Box a, Box b) => Collide(a, b, MinPitchX);

        public static bool Collide(Box a, Box b, int pitch)
        {
            if (Math.Abs(a.X - b.X) >= pitch) return false;
            return !(a.Y - a.H - b.Y >= MinGapY || b.Y - b.H - a.Y >= MinGapY);
        }

        /// <summary>For existing charts: "definite" (sheet border, bodies overlapping) or "possible" (closer than 24, depends on the block widths), null = fine.</summary>
        public static string Severity(Box b, IEnumerable<Box> others, out string problem)
        {
            problem = null;
            if (Sheet(b, 2) == 0) { problem = "crosses a sheet border or lies outside the sheets"; return "definite"; }
            string sev = null;
            foreach (var o in others)
            {
                if (Collide(b, o, DefiniteOverlapX)) { problem = "overlaps " + o.Name; return "definite"; }
                if (sev == null && Collide(b, o)) { problem = "closer than 24 to " + o.Name + " (a conflict only for wide blocks)"; sev = "possible"; }
            }
            return sev;
        }

        /// <summary>Why the box would be drawn without I/Os, null when it is fine.</summary>
        public static string Problem(Box b, IEnumerable<Box> others)
        {
            if (Sheet(b) == 0) return "crosses a sheet border or lies outside the sheets";
            foreach (var o in others) if (Collide(b, o)) return "too close to " + o.Name;
            return null;
        }

        /// <summary>Nearest free position to (x, y): same sheet first, then the other sheets in order.</summary>
        public static Box? FindFree(Box want, List<Box> others)
        {
            Box? best = null; long bestD = long.MaxValue;
            int wantSheet = Sheet(want);
            for (int col = 0; col < Columns; col++)
                for (int row = 0; row < Rows; row++)
                {
                    int sheet = row * Columns + col + 1;
                    int bottom = TopRowBase - row * RowHeight, top = bottom + RowHeight - 1;
                    for (int y = top; y - want.H >= bottom; y--)
                        for (int x = ColXMin[col]; x <= ColXMax[col]; x++)
                        {
                            var b = new Box { Name = want.Name, X = x, Y = y, H = want.H };
                            long d = (long)Math.Abs(x - want.X) + 2L * Math.Abs(y - want.Y);
                            if (wantSheet != 0 && sheet != wantSheet) d += 100000L * sheet;   // other sheets only if the wanted one is full
                            if (d >= bestD) continue;
                            bool ok = true;
                            foreach (var o in others) if (Collide(b, o)) { ok = false; break; }
                            if (ok) { best = b; bestD = d; }
                        }
                }
            return best;
        }
    }

    internal sealed unsafe partial class CfcWriter
    {
        internal struct Pos { public ushort X, Y; public string How; }

        private const int EmptyChartX = 40, EmptyChartY = 175;

        private (ushort x, ushort y)? PositionOf(ulong blockId)
        {
            var b = BoxOf(blockId, null);
            return b == null ? ((ushort, ushort)?)null : ((ushort)b.Value.X, (ushort)b.Value.Y);
        }

        /// <summary>Position and height of a block from cfc_BlockGet (+0x16C x, +0x16E y, +0x50/+0x52 visible IN/OUT rows).</summary>
        private CfcLayout.Box? BoxOf(ulong blockId, string name)
        {
            var buf = new byte[0x400]; var aux = new byte[0x400]; ulong id = 0;
            ulong rc;
            fixed (byte* b = buf) fixed (byte* x = aux) rc = cfc_BlockGet(blockId, x, &id, b, db.Session);
            if (CfcDb.IsError(rc)) return null;
            return new CfcLayout.Box
            {
                Name = name, X = BitConverter.ToUInt16(buf, 0x16C), Y = BitConverter.ToUInt16(buf, 0x16E),
                H = CfcLayout.Height(BitConverter.ToUInt16(buf, 0x50), BitConverter.ToUInt16(buf, 0x52)),
            };
        }

        private List<CfcLayout.Box> Boxes(string chart, ulong exclude)
        {
            var list = new List<CfcLayout.Box>();
            foreach (var o in db.Objects(ChartId(chart)))
            {
                if (o.Id == exclude) continue;
                var b = BoxOf(o.Id, o.Name);
                if (b != null && (b.Value.X != 0 || b.Value.Y != 0)) list.Add(b.Value);
            }
            return list;
        }

        /// <summary>First guess for a new block: x/y explicit; near:'Block' with dx/dy (default one column to the right); or automatic.</summary>
        private Pos Placement(string chart, JObject c)
        {
            if (c["x"] != null && c["y"] != null) return new Pos { X = (ushort)(int)c["x"], Y = (ushort)(int)c["y"], How = "explicit" };
            if (c["near"] != null)
            {
                var nb = Block(chart, (string)c["near"]);
                var p = PositionOf(nb.Id) ?? throw new InvalidOperationException("position of " + nb.Name + " not readable");
                return new Pos { X = (ushort)(p.x + ((int?)c["dx"] ?? CfcLayout.MinPitchX)), Y = (ushort)(p.y + ((int?)c["dy"] ?? 0)), How = "near " + nb.Name };
            }
            // automatic: right of the right-most block of the most populated row (rows = y within 6 units);
            // the start of sheet 1 if the chart is empty. The final spot is checked by FitBlock.
            var pts = Boxes(chart, 0);
            if (pts.Count == 0) return new Pos { X = EmptyChartX, Y = EmptyChartY, How = "auto (empty chart)" };
            int bestCount = -1, rowY = 0, rowX = 0;
            foreach (var q in pts)
            {
                var row = pts.Where(r => Math.Abs(r.Y - q.Y) <= 6).ToList();
                if (row.Count > bestCount || (row.Count == bestCount && q.Y > rowY))
                { bestCount = row.Count; rowY = q.Y; rowX = 0; foreach (var r in row) if (r.X > rowX) rowX = r.X; }
            }
            return new Pos { X = (ushort)(rowX + CfcLayout.MinPitchX), Y = (ushort)rowY, How = "auto (right of the row with most blocks)" };
        }

        /// <summary>
        /// After the block exists (its height is known): checks the spot. Automatic/near placements move to the nearest free
        /// spot; explicit ones stay where asked unless avoidOverlap:true, and report the conflict.
        /// </summary>
        private JObject FitBlock(string chart, ulong blockId, string name, Pos place, bool move)
        {
            var me = BoxOf(blockId, name) ?? throw new InvalidOperationException("position of " + name + " not readable");
            var others = Boxes(chart, blockId);
            var problem = CfcLayout.Problem(me, others);
            var res = new JObject { ["x"] = me.X, ["y"] = me.Y, ["height"] = me.H, ["how"] = place.How };
            if (problem == null) { res["sheet"] = CfcLayout.Sheet(me); return res; }
            if (!move)
            {
                res["sheet"] = 0;
                res["warning"] = "position conflict (" + problem + "): the CFC editor draws the block WITHOUT I/Os until it is moved. Use avoidOverlap:true or another x/y.";
                return res;
            }
            var free = CfcLayout.FindFree(me, others);
            if (free == null) { res["warning"] = "no free spot on the 6 sheets (" + problem + ")"; return res; }
            var pos = stackalloc ushort[3];
            pos[0] = (ushort)free.Value.X; pos[1] = (ushort)free.Value.Y; pos[2] = 0;
            CfcDb.Check("cfc_BlockPosSet", CfcDbWrite.cfc_BlockPosSet(blockId, pos, db.Session));
            res["x"] = free.Value.X; res["y"] = free.Value.Y; res["sheet"] = CfcLayout.Sheet(free.Value);
            res["how"] = place.How + ", moved to the nearest free spot (" + problem + ")";
            return res;
        }

        /// <summary>{op:'checkLayout', chart, fix?:false} - blocks the editor draws without I/Os: 'definite' (sheet border, overlap) and 'possible' (closer than 24); fix:true moves the definite ones.</summary>
        private JToken CheckLayout(JObject c)
        {
            var chart = Req(c, "chart");
            bool fix = (bool?)c["fix"] ?? false;
            var all = Boxes(chart, 0);
            var arr = new JArray();
            // a block of a conflicting pair is reported; with fix it is moved and the next ones see the new layout
            var names = new List<string>(); foreach (var x in all) names.Add(x.Name);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names)
            {
                CfcLayout.Box b = default(CfcLayout.Box); foreach (var x in all) if (x.Name == n) b = x;
                var others = all.Where(o => o.Name != n).ToList();
                var severity = CfcLayout.Severity(b, others, out var problem);
                if (severity == null) continue;
                var item = new JObject { ["block"] = n, ["x"] = b.X, ["y"] = b.Y, ["height"] = b.H, ["severity"] = severity, ["problem"] = problem };
                if (fix && severity == "definite")
                {
                    var free = CfcLayout.FindFree(b, others);
                    if (free != null)
                    {
                        var pos = stackalloc ushort[3];
                        pos[0] = (ushort)free.Value.X; pos[1] = (ushort)free.Value.Y; pos[2] = 0;
                        CfcDb.Check("cfc_BlockPosSet", CfcDbWrite.cfc_BlockPosSet(Block(chart, n).Id, pos, db.Session));
                        item["movedTo"] = new JObject { ["x"] = free.Value.X, ["y"] = free.Value.Y, ["sheet"] = CfcLayout.Sheet(free.Value) };
                        var moved = free.Value;
                        all = all.Select(o => o.Name == n ? moved : o).ToList();
                    }
                    else item["movedTo"] = null;
                }
                arr.Add(item);
            }
            return new JObject { ["chart"] = chart, ["blocks"] = all.Count, ["conflicts"] = arr };
        }
    }
}
