using System.Runtime.InteropServices;

namespace Pcs7CfcReader
{
    /// <summary>
    /// SFC functions of s7jdbmox.dll (PCS 7 V8.0, static RE + live checks: docs/re/sfc_api_v80.md).
    /// cdecl, 64-bit ids take two slots, the session is always the last argument. Never pass 0xFFFF to a write
    /// function (it opens and commits its own transaction). The insert functions write the ANCHOR id to their
    /// out argument, not the id of the new element: re-read the parent to find it.
    /// </summary>
    internal static unsafe class SfcApi
    {
        private const string Dll = "s7jdbmox.dll";
        private const CallingConvention C = CallingConvention.Cdecl;

        // status ids (low 24 bits) of the iterators
        public const int ItMore = 0, ItLast = 0xA6, ItNone = 0x24;
        public const int ErrNotSfc = 0x5002C;

        // buffer sizes (over-allocated on purpose: the sizes come from static analysis)
        public const int SeqOut = 0x200, TopoOut = 0x800, StepOut = 0x800, TransOut = 0x400, LEleOut = 0x800, VarPathOut = 0x400;
        public const int OperandSize = 0x230, StatementSize = 0x468;

        // read
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_SequencesGet(int mode, ulong chartOrSfc, int* kind, byte* outSeq, ulong* seq, ulong* cursor, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TopographyGet(int mode, ulong parent, int* kind, byte* outTopo, ulong* cursor, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_StepAttributesGet(ulong step, byte* outStep, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TransitionAttributesGet(ulong trans, byte* outTrans, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_LEleGetV8_3(int mode, ulong instanceCtx, ulong parent, int resolveExtern, int* kind, byte* outLEle, ulong* cursor, int textLang, ushort s);   // CFC V9 and later
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_LEleGetV7_1(int mode, ulong instanceCtx, ulong parent, int resolveExtern, int* kind, byte* outLEle, ulong* cursor, int textLang, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_VarPathCheck(ulong context, byte* text, int dataType, ushort dataTypeExtra, byte* outVarPath, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_BlockTypeGet(ulong block, ulong* blockType, ushort s);

        // write: topology and attributes
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TopoEleInsert(ulong seq, ulong after, int kindA, ushort branchesA, int kindB, ushort branchesB, ulong* anchor, ushort* count, ushort repeat, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_JumpToModify(ulong jump, ulong targetStep, int* oldKind, ulong* oldTarget, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_StepAttributesSet(ulong step, byte* inStep, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TransitionAttributesSet(ulong trans, byte* inTrans, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepSupervisionTimeSet(ulong step, int value, int flag, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepMinRunTimeSet(ulong step, int value, int flag, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepOperatorConfirmationSet(ulong step, int value, int flag, ushort s);

        // write: language elements
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ActionInsert(ulong parent, int actionType, ulong* anchor, int unused0, int unused1, int unused2, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_AssignmentStatementInsert(ulong action, ulong after, byte* inStatement, ulong* anchor, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ConditionInsert(ulong transOrTrigger, ulong* anchor, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_BooleanExpressionInsert(ulong parent, ulong after, int* inBoolOp, ulong* anchor, ushort s);
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ComparisonInsert(ulong expr, ulong after, byte* inComparison, ulong* anchor, ushort s);

        /// <summary>Deletes 'count' language elements that follow 'after' under 'parent' (after = the parent itself for the
        /// first child). Decoded live: sfc_LEleDelete(transition, transition, &amp;a, 1, s) removes the condition.</summary>
        [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_LEleDelete(ulong parent, ulong after, ulong* anchor, ushort count, ushort s);

        public static int ErrId(ulong rc) => (int)(rc & 0xFFFFFF);
    }
}
