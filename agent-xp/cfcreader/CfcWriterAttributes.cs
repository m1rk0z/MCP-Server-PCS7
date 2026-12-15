using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using static Pcs7CfcReader.CfcDbWrite;

namespace Pcs7CfcReader
{
    /// <summary>
    /// OS-relevant attributes of blocks and pins: operator control and monitoring (S7_m_c), block icon, archiving,
    /// unit, identifier, texts. Read with cfc_BlockGet / cfc_ParasGetAll / iea_PtvBlockInfoGet, written with
    /// iea_PtvBlockInfoSet (block, the Process Object View setter) and cfc_ParaAttrSet (pins).
    /// </summary>
    internal sealed unsafe partial class CfcWriter
    {
        [DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong iea_PtvBlockInfoGet(ulong block, int what, byte* outInfo /* 0x134 */, ushort session);
        [DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong iea_PtvBlockInfoSet(ulong block, byte* info /* 0x134 */, ushort session);
        [DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong cfc_ParasGetAll(int mode, ulong block, ulong* para, byte* outPara /* 0x5e0 */, ushort session);

        [DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong iea_PtvParaInfoGet(ulong para, int what, byte* outInfo /* 0x888 */, ushort session);

        /// <summary>{op:'probeAttributes', chart, block} - RE aid: raw iea_PtvBlockInfoGet(what 1..15) and cfc_ParasGetAll records.</summary>
        private JToken ProbeAttributes(JObject c)
        {
            var chart = Req(c, "chart"); var b = Block(chart, Req(c, "block"));
            var res = new JObject { ["block"] = chart + "\\" + b.Name };
            if (c["setFirst"] != null) SetPinAttributes((JObject)c["setFirst"]);
            var ptv = new JArray();
            for (int what = 1; what <= 15; what++)
            {
                var buf = new byte[0x200]; ulong rc;
                fixed (byte* p = buf) rc = iea_PtvBlockInfoGet(b.Id, what, p, db.Session);
                ptv.Add(new JObject { ["what"] = what, ["rc"] = "0x" + rc.ToString("X16"), ["hex"] = BitConverter.ToString(buf, 0, 0x134).Replace("-", "") });
            }
            res["ptv"] = ptv;
            var paras = new JArray();
            ulong id = 0;
            for (int mode = 1, n = 0; n < 400; mode = 2, n++)
            {
                var buf = new byte[0x800]; ulong rc;
                fixed (byte* p = buf) rc = cfc_ParasGetAll(mode, b.Id, &id, p, db.Session);
                if (id == 0 || (CfcDb.IsError(rc) && n > 0 && (rc & 0xFFFFFF) != 0)) { if (id == 0) break; }
                paras.Add(new JObject { ["id"] = "0x" + id.ToString("X16"), ["rc"] = "0x" + rc.ToString("X16"), ["hex"] = BitConverter.ToString(buf, 0, 0x5e0).Replace("-", "") });
                if (CfcDb.IsError(rc)) break;
            }
            res["paras"] = paras;
            return res;
        }

        // ---- pins -------------------------------------------------------------------------------------------------

        /// <summary>
        /// Archiving of one parameter, structure members included: iea_PtvParaInfoGet(para, 1, out[0x888]) +0x60C
        /// (0 none, 1 shortterm, 2 longterm; VERIFIED against TIC101/TIC102). -1 if the call fails.
        /// </summary>
        internal int ArchiveOf(ulong para)
        {
            var buf = new byte[0x1000]; ulong rc;
            fixed (byte* p = buf) rc = iea_PtvParaInfoGet(para, 1, p, db.Session);
            return CfcDb.IsError(rc) ? -1 : BitConverter.ToInt32(buf, 0x60C);
        }

        /// <summary>
        /// Archiving of a new block taken from the existing instances of the same type (the editor copies the type's
        /// default archiving, cfc_BlockCreate does not). Per pin the value most instances agree on; a pin gets it
        /// only if more than half of the instances archive it. mode: "default" (or null) | "none".
        /// </summary>
        private JToken DefaultArchiving(string chart, string blockName, string type, JToken mode)
        {
            var m = mode == null ? "default" : ((string)mode ?? "default").ToLowerInvariant();
            if (m == "none" || m == "false") return new JObject { ["mode"] = "none" };
            if (m != "default") throw new ArgumentException("archive on createBlock: 'default' (like the other instances of the type) or 'none'");
            var b = Block(chart, blockName);
            var votes = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            var sources = new List<string>();
            LoadCharts();
            foreach (var kv in charts)
            {
                List<CfcObject> objs;
                try { objs = db.Objects(kv.Value); } catch { continue; }
                foreach (var inst in objs)
                {
                    if (inst.Id == b.Id || !string.Equals(inst.Type, type, StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (var p in db.Parameters(inst.Id, true))
                    {
                        if (p.IsStructure) continue;
                        int a = ArchiveOf(p.Id);
                        if (!votes.TryGetValue(p.Name, out var v)) votes[p.Name] = v = new int[3];
                        if (a >= 0 && a < 3) v[a]++;
                    }
                    sources.Add(kv.Key + "\\" + inst.Name);
                    if (sources.Count >= 5) break;
                }
                if (sources.Count >= 5) break;
            }
            if (sources.Count == 0) return new JObject { ["mode"] = m, ["source"] = "no other instance of " + type + ": nothing archived" };
            var set = new JArray();
            foreach (var p in db.Parameters(b.Id, true))
            {
                if (p.IsStructure || !votes.TryGetValue(p.Name, out var v)) continue;
                if ((v[1] + v[2]) * 2 <= sources.Count) continue;   // archived by at most half of the instances
                int code = v[2] > v[1] ? 2 : 1;
                if (ArchiveOf(p.Id) == code) continue;
                SetPinAttr(p.Id, 11, code, null, 0, "S7_archive (" + p.Name + ")");
                set.Add(p.Name + (code == 2 ? " (longterm)" : ""));
            }
            return new JObject { ["mode"] = m, ["source"] = "like " + string.Join(", ", sources.ToArray()), ["archived"] = set };
        }

        internal sealed class PinAttrs
        {
            public ulong Id; public string Name, Unit, Shortcut, Text0, Text1; public int Archive, OperatorMonitor, Visible, ForTest;
        }

        // cfc_ParasGetAll out (0x5E0): +0x06 name, +0x158 S7_m_c, +0x164 S7_visible, +0x198 S7_string_0, +0x1B0 S7_string_1,
        // +0x1C8 S7_shortcut, +0x1E0 S7_unit, +0x37C S7_archive (0 none, 1 shortterm, 2 longterm) - see docs/re.
        private List<PinAttrs> ReadPinAttrs(ulong block)
        {
            var list = new List<PinAttrs>();
            ulong id = 0;
            for (int mode = 1, n = 0; n < 2000; mode = 2, n++)
            {
                var buf = new byte[0x800]; ulong rc;
                fixed (byte* p = buf) rc = cfc_ParasGetAll(mode, block, &id, p, db.Session);
                if (id == 0) break;
                list.Add(new PinAttrs
                {
                    Id = id, Name = Text(buf, 0x06, 0x19),
                    OperatorMonitor = BitConverter.ToInt32(buf, 0x158), Visible = BitConverter.ToInt32(buf, 0x164),
                    Text0 = Text(buf, 0x198, 0x10), Text1 = Text(buf, 0x1B0, 0x10), Shortcut = Text(buf, 0x1C8, 0x10), Unit = Text(buf, 0x1E0, 0x10),
                    Archive = BitConverter.ToInt32(buf, 0x37C),
                    ForTest = BitConverter.ToInt32(buf, 0x374),
                });
                if (CfcDb.IsError(rc)) break;
            }
            return list;
        }

        private static readonly string[] ArchiveNames = { "none", "shortterm", "longterm" };

        private static JObject PinJson(PinAttrs a) => new JObject
        {
            ["pin"] = a.Name, ["operatorMonitor"] = a.OperatorMonitor != 0, ["visible"] = a.Visible != 0,
            ["archive"] = a.Archive >= 0 && a.Archive < 3 ? ArchiveNames[a.Archive] : a.Archive.ToString(),
            ["unit"] = a.Unit, ["shortcut"] = a.Shortcut, ["text0"] = a.Text0, ["text1"] = a.Text1,
        };

        private void SetPinAttr(ulong para, int selector, int value, string text, int textSize, string what)
        {
            var a = new byte[ParaAttrOneSize + 4];
            byte[] t = text == null ? null : Buffer(text, textSize);
            if (selector == 11) BitConverter.GetBytes(value).CopyTo(a, 0x10); else BitConverter.GetBytes(value).CopyTo(a, 0);
            BitConverter.GetBytes(selector).CopyTo(a, 4);
            fixed (byte* pa = a)
            {
                if (t != null) fixed (byte* pt = t) { *(byte**)(pa + 0x14) = pt; CfcDb.Check("cfc_ParaAttrSet " + what, cfc_ParaAttrSet(para, pa, db.Session)); }
                else CfcDb.Check("cfc_ParaAttrSet " + what, cfc_ParaAttrSet(para, pa, db.Session));
            }
        }

        /// <summary>
        /// {op:'setPinAttributes', chart, block, pin, archive:'none'|'shortterm'|'longterm', unit, shortcut, text0, text1}
        /// Archive needs a pin that is operator-monitorable (S7_m_c in the block type) and an OS compile with archive tags.
        /// </summary>
        private JToken SetPinAttributes(JObject c)
        {
            var chart = Req(c, "chart"); var b = Block(chart, Req(c, "block")); var pin = Req(c, "pin");
            var a = ReadPinAttrs(b.Id).FirstOrDefault(x => string.Equals(x.Name, pin, StringComparison.OrdinalIgnoreCase));
            if (a == null)
            {
                // structure members (e.g. PV_Out.Value) are not returned by cfc_ParasGetAll: take the id from iea_ParasGetV6_0
                var m = db.Parameters(b.Id, true).FirstOrDefault(x => string.Equals(x.Name, pin, StringComparison.OrdinalIgnoreCase))
                        ?? throw new ArgumentException("pin not found: " + chart + "\\" + b.Name + "." + pin);
                var parent = ReadPinAttrs(b.Id).FirstOrDefault(x => pin.StartsWith(x.Name + ".", StringComparison.OrdinalIgnoreCase));
                a = new PinAttrs { Id = m.Id, Name = m.Name, OperatorMonitor = parent?.OperatorMonitor ?? 1, Unit = "", Shortcut = "", Text0 = "", Text1 = "" };
            }
            var done = new JArray();
            // APL pins are structures (AnaVal/BinVal: Value + ST); the OS archives the member: "<pin>#Value".
            // S7_archive on the structure itself is stored but ignored by the OS compile, so it goes to <pin>.Value.
            string target = a.Name; ulong targetId = a.Id;
            if (c["archive"] != null && pin.IndexOf('.') < 0)
            {
                var member = db.Parameters(b.Id, true).FirstOrDefault(x => string.Equals(x.Name, a.Name + ".Value", StringComparison.OrdinalIgnoreCase));
                if (member != null) { target = member.Name; targetId = member.Id; }
            }
            if (c["archive"] != null)
            {
                var v = ((string)c["archive"]).ToLowerInvariant();
                int code = v == "none" || v == "false" || v == "no" ? 0 : v == "shortterm" || v == "archive" || v == "archiving" ? 1 : v == "longterm" ? 2 : -1;
                if (code < 0) throw new ArgumentException("archive must be none, shortterm or longterm");
                if (code != 0 && a.OperatorMonitor == 0) throw new InvalidOperationException(pin + " is not operator-monitorable (S7_m_c false in the block type): it cannot be archived");
                SetPinAttr(targetId, 11, code, null, 0, "S7_archive (" + target + ")"); done.Add("archive on " + target);
            }
            // cfc_ParaAttrSet selectors 4 = S7_string_0, 5 = S7_string_1, 6 = S7_shortcut, 7 = S7_unit (text buffer 0x11; value 2 =
            // delete). VERIFIED on PCS 7 V8.0 SP1: stored only on pins whose block type declares the attribute (e.g. CPU_RT.OB30_ATTN
            // texts, MotSpdCL.RbkUnit unit, Intlk08.Logic texts); on other pins the call returns OK or 0x10293 and stores nothing,
            // so every write is read back and refused if it did not stick.
            var texts = new[] { new { Key = "text0", Sel = 4 }, new { Key = "text1", Sel = 5 }, new { Key = "shortcut", Sel = 6 }, new { Key = "unit", Sel = 7 } };
            foreach (var t in texts)
            {
                if (c[t.Key] == null) continue;
                var value = (string)c[t.Key] ?? "";
                if (value.Length > 16) throw new ArgumentException(t.Key + ": at most 16 characters");
                if (a.OperatorMonitor == 0) throw new InvalidOperationException(pin + " is not operator-monitorable (S7_m_c false in the block type): " + t.Key + " cannot be set");
                const string notDeclared = "the block type does not declare this attribute for the pin (S7_unit / S7_shortcut / S7_string_0 / S7_string_1 " +
                    "in the FB interface; such pins are grey in the Process Object View). APL analog blocks take the shown unit from PV_Unit/MV_Unit (setValue).";
                try
                {
                    if (value.Length == 0) SetPinAttr(a.Id, t.Sel, 2, "", 0x11, t.Key + " (" + a.Name + ")");   // value 2 = delete
                    else SetPinAttr(a.Id, t.Sel, 0, value, 0x11, t.Key + " (" + a.Name + ")");
                }
                catch (Exception ex) when (ex.Message.IndexOf("010293", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new NotSupportedException(t.Key + " refused on " + chart + "\\" + b.Name + "." + a.Name + ": " + notDeclared);
                }
                var back = ReadPinAttrs(b.Id).FirstOrDefault(x => x.Id == a.Id);
                string got = back == null ? null : t.Sel == 4 ? back.Text0 : t.Sel == 5 ? back.Text1 : t.Sel == 6 ? back.Shortcut : back.Unit;
                if (got != value)
                    throw new NotSupportedException(t.Key + " was not stored on " + chart + "\\" + b.Name + "." + a.Name + " (read back: '" + got + "'): " + notDeclared);
                done.Add(t.Key + " = '" + value + "'");
            }
            var now = ReadPinAttrs(b.Id).FirstOrDefault(x => x.Id == targetId);
            var res = new JObject { ["block"] = chart + "\\" + b.Name, ["set"] = done };
            if (now != null) res["now"] = PinJson(now);
            int arch = ArchiveOf(targetId);
            if (arch >= 0) res["archiveNow"] = new JObject { ["pin"] = target, ["archive"] = arch < 3 ? ArchiveNames[arch] : arch.ToString() };
            if (c["archive"] != null && target != a.Name)
                res["note"] = "archiving set on the structure member " + target + "; the OS compile creates the archive tag '" + b.Name + "." + target.Replace(".Value", "#Value") + "'";
            return res;
        }

        /// <summary>{op:'getAttributes', chart, block, all?:false} - block OS attributes and the pins with OS-relevant attributes.</summary>
        private JToken GetAttributes(JObject c)
        {
            var chart = Req(c, "chart"); var b = Block(chart, Req(c, "block"));
            bool all = (bool?)c["all"] ?? false;
            var buf = new byte[0x400]; var aux = new byte[0x400]; ulong id = 0; ulong rc;
            fixed (byte* p = buf) fixed (byte* x = aux) rc = cfc_BlockGet(b.Id, x, &id, p, db.Session);
            CfcDb.Check("cfc_BlockGet", rc);
            var pins = new JArray();
            foreach (var a in ReadPinAttrs(b.Id))
                if (all || a.OperatorMonitor != 0 || a.Archive != 0 || a.Unit != "" || a.Shortcut != "" || a.Text0 != "" || a.Text1 != "")
                    pins.Add(PinJson(a));
            var archived = new JArray();
            foreach (var p in db.Parameters(b.Id, true))
            {
                if (p.IsStructure) continue;
                int ar = ArchiveOf(p.Id);
                if (ar > 0) archived.Add(p.Name + (ar == 2 ? " (longterm)" : ""));
            }
            return new JObject
            {
                ["block"] = chart + "\\" + b.Name,
                ["archived"] = archived,
                ["operatorControlAndMonitoring"] = BitConverter.ToInt32(buf, 0x60) != 0,   // S7_m_c of the instance
                ["createBlockIcon"] = BitConverter.ToInt32(buf, 0x1C0) != 0,
                ["readBack"] = BitConverter.ToInt32(buf, 0x1D0) != 0,
                ["pins"] = pins,
            };
        }

        // ---- block (Process Object View setter) -------------------------------------------------------------------
        // iea_PtvBlockInfoSet(block, info[0x134], session): {flag, value} pairs, flag = 1 -> apply.
        //   +0x9C/+0xA0 S7_m_c (operator control and monitoring)   +0x8C/+0x90 create block icon
        //   +0xBC/+0xC0 S7_read_back                              +0x94/+0x98 S7_mes
        //   +0xA4 flag, +0xA8 char[0x10] block icon (UDA "ESBlockSymbol", e.g. "1" or "2" = variant of the type's icon)
        //   +0x1C flag, +0x20 char[0x50] comment                 +0x00 flag, +0x04 char[0x16] rename

        /// <summary>{op:'setBlockAttributes', chart, block, operatorControl?:bool, createBlockIcon?:bool, blockIcon?:string, readBack?:bool}</summary>
        private JToken SetBlockAttributes(JObject c)
        {
            var chart = Req(c, "chart"); var b = Block(chart, Req(c, "block"));
            var info = new byte[0x200];
            var done = new JArray();
            void Pair(string key, int flagOff)
            {
                if (c[key] == null) return;
                BitConverter.GetBytes(1).CopyTo(info, flagOff);
                BitConverter.GetBytes((bool)c[key] ? 1 : 0).CopyTo(info, flagOff + 4);
                done.Add(key);
            }
            Pair("operatorControl", 0x9C);
            Pair("createBlockIcon", 0x8C);
            Pair("readBack", 0xBC);
            if (c["blockIcon"] != null)
            {
                var icon = (string)c["blockIcon"] ?? "";
                if (icon.Length > 15) throw new ArgumentException("blockIcon longer than 15 characters");
                BitConverter.GetBytes(1).CopyTo(info, 0xA4);
                Put(info, 0xA8, icon, 0x0F);
                done.Add("blockIcon");
            }
            if (done.Count == 0) throw new ArgumentException("nothing to set: operatorControl, createBlockIcon, blockIcon, readBack");
            fixed (byte* p = info) CfcDb.Check("iea_PtvBlockInfoSet (" + chart + "\\" + b.Name + ")", iea_PtvBlockInfoSet(b.Id, p, db.Session));
            var now = (JObject)GetAttributes(new JObject { ["chart"] = chart, ["block"] = b.Name });
            now.Remove("pins");
            var res = new JObject { ["block"] = chart + "\\" + b.Name, ["set"] = done, ["now"] = now };
            var ignored = new JArray();
            if (c["operatorControl"] != null && (bool)c["operatorControl"] != (bool)now["operatorControlAndMonitoring"]) ignored.Add("operatorControl");
            if (c["createBlockIcon"] != null && (bool)c["createBlockIcon"] != (bool)now["createBlockIcon"]) ignored.Add("createBlockIcon");
            if (c["readBack"] != null && (bool)c["readBack"] != (bool)now["readBack"]) ignored.Add("readBack");
            if (ignored.Count > 0) res["warning"] = "not applied by the server (the block type has no operator control and monitoring, S7_m_c): " + string.Join(", ", ignored.Select(x => (string)x).ToArray());
            return res;
        }
    }
}
