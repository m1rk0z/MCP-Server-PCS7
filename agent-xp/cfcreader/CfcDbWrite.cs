using System.Runtime.InteropServices;

namespace Pcs7CfcReader
{
    /// <summary>
    /// Write functions of s7jdbmox.dll (CFC V8.0, static RE: docs/re/cfc_write_api_v80.md).
    /// All text buffers are fixed-size zeroed byte[] (ANSI): several functions pad or write back into them.
    /// The session is always the last argument; with a caller session the caller commits or aborts.
    /// </summary>
    internal static unsafe class CfcDbWrite
    {
        private const string Dll = "s7jdbmox.dll";

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct ValueSpec                         // VALUE_SPEC, 12 bytes
        {
            public int Online;                          // 0 = engineering change (not online)
            public int Mode;                            // 1 = set, 0 = reset to the block type default
            public byte* Value;                         // writable buffer >= 0x101; normalised value written back
        }

        public const int ConnectSpecSize = 0x2E8;       // +0 online, +4 kind
        public const int BlockCreateSpecSize = 0x24;    // +0 online, +4 mode, +8 variant, +0x0C name[0x11], +0x1E x, +0x20 y
        public const int ChartSpecSize = 0x234;         // +0 name[0x101], +0x101 comment[0x101], +0x202 [0x29], +0x22C kind, +0x230 x, +0x232 y
        public const int IfValueSize = 0x10C;           // +0 dataType, +4 valid(!=0), +8 value[0x101] inline
        public const int IfAttrSize = 0x264;

        // Lookups
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ParaIdGet(ulong owner, byte* name, ulong* para, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_BlockTypeIdGet(ulong cpu, byte* typeName /* [0x19] */, ulong* type, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_AsTaskIdGet(ulong cpu, byte* taskName /* [0x17] */, ulong* task, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_BlockTypesGet(int mode, ulong cpu, ulong scope, byte* outType /* [0x90] */, ulong* type, ushort session);

        // Values
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaValueSet(ulong para, int force, ValueSpec* v, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaValueCheck(ulong para, ValueSpec* v, ushort session);

        // Interconnections
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaConnectSet(ulong para1, ulong para2, byte* spec, int* outFlag, ulong* outGlobalVar, ushort session);
        // pin <-> symbol of the symbol table: spec +4 kind 2, +0x14 symbol name; delete with p2 = the global variable (pin record +0x430)
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaConnectSet(ulong para1, ulong para2, byte* spec, byte* outInfo, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaConnectDelete(ulong para1, ulong para2, byte* spec, ushort session);

        // block rename (name buffer >= 0x11, max 16 characters) and I/O count of extensible blocks (info +4 = WORD count)
        // CFC V9 paths (verified on V9.0 SP7 by the 1.2.0 fork): value as text, object comment
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ParaValueSet2(ulong para, byte* value, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ObjectCommentSet(ulong obj, byte* comment, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockRename(ulong block, byte* name, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParasGenChange(ulong block, byte* info, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaConnectDelete(ulong para1, ulong para2, byte* spec, ushort session);

        // Comments
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaCommSet(ulong para, byte* comm /* +0 int mode, +4 char[0x51] */, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockCommSet(ulong block, byte* comment /* [0x51] */, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ChartAttrSet(ulong chart, byte* comment /* [0x101] */, ushort session);

        // Blocks
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern ulong cfc_BlockCreate(ulong chart, ulong blockType, byte* spec, ulong* task, ulong* position,
                                                   ulong* predecessor, ulong* newBlock, byte* runSeqInfo /* [0x36] */, ushort session);
        // VERIFIED shape (V8.0): deep delete of one block (type 0x17) incl. its OES object; own transaction when session = 0xFFFF.
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iec_BlockDelete(ulong block, ushort session);
        // VERIFIED shape: writes block record +0xE1 (cfc_BlockGet out +0x1CC), the editor's "overlap position" of a block.
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_CfcObjectOverlapPositionSet(ulong obj, ushort value, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockPosSet(ulong obj, ushort* pos /* x, y, sheet */, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockMoveAndPosSet(ulong obj, ulong destChart, ushort* pos /* x, y, sheet */, ushort session);

        // PARA_ATTR_ONE (0x1C): +0 value, +4 selector (2 = S7_visible, 1 = inverted, 3 = S7_dynamic, 12 = S7_mes), +8/+0xC/+0x10 values, +0x14 char* text, +0x18 online (0)
        public const int ParaAttrOneSize = 0x1C;
        public const int AttrVisible = 2;
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaAttrSet(ulong para, byte* attr, ushort session);

        // Charts
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ObjectParentGet(ulong obj, ulong* parent, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ChartCreate(ulong cpu, ulong parent, byte* spec /* [0x230] */, ulong* newChart, ushort session);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ChartCreateV701(ulong cpu, ulong parent, byte* spec /* [0x234] */, ulong* newChart, ushort session);


        // Chart interface
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern ulong cfc_InterfaceItemInsert(int checkOnly, ulong chart, int ioKind, byte* name /* [0x19] */, int dataType,
                                                           ushort strLen, byte* initValue /* [IfValueSize] */, byte* attr /* [IfAttrSize] */,
                                                           ulong position, ulong owner, ulong* newItem, ushort session);
    }
}

namespace Pcs7CfcReader
{
    internal static unsafe class CfcDbIds
    {
        /// <summary>Object type code is bits 32..47 of the id (s7jdotsx!tms_ObjectTypeGet).</summary>
        public static int TypeOf(ulong id) => (int)((id >> 32) & 0xFFFF);

        [System.Runtime.InteropServices.DllImport("s7jdbmox.dll", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl,
            EntryPoint = "?gl_CpuIdGet@@YA_K_KAA_KAAUOutCpu@@G@Z")]
        public static extern ulong gl_CpuIdGet(ulong obj, out ulong cpu, byte* outCpu, ushort session);
    }
}
