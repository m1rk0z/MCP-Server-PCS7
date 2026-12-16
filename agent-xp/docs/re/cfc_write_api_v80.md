# CFC database write API - PCS 7 V8.0 `s7jdbmox.dll` (static RE)

Scope: calling conventions of the CFC write functions exported by `s7jdbmox.dll` (CFC V8.0, x86, `cdecl`, plain C
exports). Offline static analysis only (capstone disassembly of the DLL files; nothing was executed).
Companion DLLs: `s7jdbmsx.dll` (`srv_*` server functions that do the real work), `s7jdotsx.dll` (`rms_*` result
helpers, `tms_*` object store).

Labels used below:

- **VERIFIED** = read directly from the disassembly: number/order of argument slots, value vs pointer, which
  pointer is written, struct offsets and copy lengths, object-type checks, error codes.
- **GUESS** = meaning inferred from names, from the server function a value is forwarded to, or from symmetry with
  other functions. Field *semantics* are GUESS unless a branch proves them.

Evidence lines are quoted from the raw disassembly (`address  mnemonic  operands ; annotation`). Notation in the
prototypes: `ARGn` = n-th 32-bit stack slot (`ARG0` = `[ebp+8]`). A `ulong` object ID takes two slots (lo, hi).
A `ushort` still takes one full 4-byte slot (cdecl).

---

## 0. Common conventions (all functions below)

| Item | Finding | Label |
|---|---|---|
| Return | 64-bit result in `EDX:EAX`; built with `rms_ResultSet(err, loc, module, &result)`; error id = low 24 bits (`rms_ErrorIdGet`). Success = error id 0 (upper bits may hold flags). | VERIFIED |
| Session | Always the **last** argument, `ushort`. | VERIFIED |
| Session `0xFFFF` | The function opens its own **write** transaction (`srv_TransactionBegin(0xFFFF, 2, &s)`), commits on success, aborts on failure. | VERIFIED |
| Caller session | With a real session the function neither commits nor aborts: the caller must call `gl_TransactionCommit` or `gl_TransactionAbort`, also after an error. | VERIFIED |
| Object type check | Most functions call `tms_ObjectTypeGet(idLo, idHi, &type)` and rejects wrong types (errors `0x5001e..0x50038`). | VERIFIED |
| Strings | ANSI `char`, NUL terminated, fixed-size fields. Many functions call `srv_Expand(buf, 0, len)` **on the caller's buffer**: it zero-fills from the end of the string up to `len` bytes, so the buffer must be writable and at least `len` bytes. | VERIFIED (see 0.1) |
| Online flag | Many input structs start with an `int` at +0 that, when non-zero, triggers `srv_OnOffModifyDone(..., "CFC_xxx")` (online/test-mode modification). Use **0** for offline engineering. | VERIFIED branch, meaning GUESS |
| Timestamps | Write functions call `srv_TimestampUpdate(...)` before the change (marks the chart/program as changed for the compiler). | VERIFIED |

### 0.1 `srv_Expand` (s7jdbmsx 0x100800f0) - writes into the caller's buffer

```
100800fe  mov    ecx, dword ptr [ebp + 8]      ; buf
10080102  call   0x10319d88   ; MSVCRT!strlen   ; fill char 0 -> start at end of string
10080128  mov    edx, dword ptr [ebp + 0x10]   ; len
10080137  sub    edx, eax                       ; remaining = len - strlen
1008014c  mov    eax, dword ptr [ebp - 8]
1008014f  mov    byte ptr [eax], 0              ; zero-fill up to buf+len
```

Consequence: never pass a marshalled string (`string`/`StringBuilder` of arbitrary size) where the function
expands; pass zeroed `byte[]` of the documented size.

### 0.2 Object types seen in the checks (`tms_ObjectTypeGet`)

| Code | Object | Evidence | Label |
|---|---|---|---|
| `0x0d` | Parameter (block I/O, chart interface item) | `cfc_ParaValueSet` requires it; `cfc_InterfaceItemValueSet` requires it | VERIFIED as "para" |
| `0x12` | AS task (OB) | `cfc_BlockCreate` checks the task argument against it; `srv_ProcSeqElemCreateV6_0` gets the OB number from it | GUESS (strong) |
| `0x14` | Chart as seen by the API (resolved with `srv_ReplicationIdGet` to `0x1a`) | `cfc_BlockCreate`, `cfc_ChartAttrSet`, `cfc_InterfaceItemInsert` | VERIFIED |
| `0x16` | Block type | `cfc_BlockCreate` arg 2, `cfc_BlockTypeGet` | VERIFIED |
| `0x17` | Block instance | `cfc_BlockCommSet`, `gl_BlockTypeGet` | VERIFIED |
| `0x1a` | Chart (internal replica of `0x14`) | `cfc_BlockCreate` after replication | VERIFIED |
| `0x1b` | Runtime group (`srv_ProcSeqElemCreateV6_0` generates a name of type 0x1b and then calls `srv_ProcGroupCreate`); accepted as `para1` of a connection next to `0x0d` (GUESS: the runtime group EN input) | `cfc_ParaConnectSet`, s7jdbmsx 100ba65f/100ba6cf | GUESS (strong) |
| `0x1c` | Run-sequence element / runtime group (replica of a `0x14` position) | `cfc_BlockCreate` run-sequence args | GUESS |
| `0x20` | CPU / chart folder (parent of charts and block types) | `gl_ChartCreate`, `gl_BlockTypesGet` | GUESS (strong) |

Note: the `gl_*IdGet` lookups in section 2 do **not** type-check their parent argument; the parent types given
there are GUESS.

---

## 1. Transactions

```c
UINT64 gl_TransactionBegin    (USHORT* session, USHORT inSession);            // VERIFIED: srv_TransactionBegin(inSession, 2, session) -> always WRITE mode
UINT64 gl_TransactionBeginV6_1(USHORT* session, int mode, USHORT inSession);  // VERIFIED: srv_TransactionBegin(ARG2, ARG1, ARG0); mode 1 = read, 2 = write (GUESS: iea_ParaIdAndInfoGet uses 1, write functions use 2)
UINT64 gl_TransactionCommit   (USHORT session);                                // VERIFIED
UINT64 gl_TransactionAbort    (USHORT session);                                // VERIFIED
```

```
100f86c6  CALL srv_TransactionBegin(w:ARG1, 2, ARG0)          ; gl_TransactionBegin
100f8748  CALL srv_TransactionBegin(w:ARG2, ARG1, ARG0)       ; gl_TransactionBeginV6_1
```

Note: `CfcDb.cs` (reader) already uses `gl_TransactionBegin`, i.e. a write transaction that it aborts.

---

## 2. Finding IDs by name

```c
// VERIFIED shape. owner not type-checked here; GUESS: block (0x17), chart or structured para (0x0d).
// name: <= 0x100 chars (lstrlen > 0x100 -> error 0x1008c), copied to a local buffer (caller buffer not modified).
// not found: srv error 0x15 -> 0x1004d.
UINT64 gl_ParaIdGet(UINT64 owner, const char* name, UINT64* paraId, USHORT session);

// VERIFIED. 'rec' is a STRUCT, not a string: block name at rec+0x19, 0x17 bytes (expanded in place).
// Bytes 0x00..0x18 are not read (GUESS: block type name of an OutBlock-like record). Not found -> 0x10047, *blockId = 0.
// The parent is passed RAW to srv_BlockIdGet (no srv_ReplicationIdGet), unlike gl_ChartIdGet/gl_BlockTypeIdGet. GUESS: chart id as returned by gl_ChartsGet.
UINT64 gl_BlockIdGet(UINT64 chart, BYTE* rec /* >= 0x30 */, UINT64* blockId, USHORT session);

// VERIFIED. name buffer writable, >= 0x101 bytes (expanded in place). Not found -> 0x10048, *chartId = 0.
UINT64 gl_ChartIdGet(UINT64 cpu, char* name /* [0x101] */, UINT64* chartId, USHORT session);

// VERIFIED. typeName buffer writable, >= 0x19 bytes. Not found -> 0x10046.
// GUESS: typeName = symbolic type name (same field as gl_BlockTypesGet out+0x04), e.g. "CTRL_PID".
UINT64 gl_BlockTypeIdGet(UINT64 cpu, char* typeName /* [0x19] */, UINT64* typeId, USHORT session);

// VERIFIED shape. taskName writable, >= 0x17 bytes (expanded in place). GUESS: "OB35" style name.
UINT64 gl_AsTaskIdGet(UINT64 cpu, char* taskName /* [0x17] */, UINT64* taskId, USHORT session);

// VERIFIED. obj = para (0x0d) or block (0x17); walks the parents up to the chart and returns the chart id.
UINT64 cfc_ChartIdGet(UINT64 obj, UINT64* chartId, USHORT session);

// VERIFIED. block (0x17) -> its block type id (block record +0x1d8).
UINT64 gl_BlockTypeGet(UINT64 block, UINT64* typeId, USHORT session);
```

Evidence `gl_BlockIdGet`:
```
1009d4bb  mov    ecx, dword ptr [ebp + 0x10]
1009d4be  add    ecx, 0x19
1009d4c2  call   0x1021fac6   ; s7jdbmsx!srv_Expand        (rec+0x19, 0, 0x17)
1009d4e2  mov    eax, dword ptr [ebp + 0x10]
1009d4e5  add    eax, 0x19
1009d4f0  call   0x1022eba8   ; MSVCRT!memcpy              (local, rec+0x19, 0x17)
1009d513  call   0x10220348   ; s7jdbmsx!srv_BlockIdGet    (s, local, chartLo, chartHi, ARG3)
```

Evidence `gl_ParaIdGet`:
```
100ad4d3  CALL lstrlenA(ARG2) ; cmp 0x100 -> err 0x1008c
100ad50d  CALL lstrcpyA(&L11c, ARG2)
100ad549  CALL srv_ParaIdGet(w:L10, &L11c, ARG0, ARG1, 0, 0, ARG3)
```

### 2.1 `iea_ParaIdAndInfoGet` - para id plus basic info in one call

```c
// VERIFIED. owner types accepted: 0x0d, 0x17, 0x1a, 0x1c; 0x14 is first resolved with srv_ReplicationIdGet.
// Runs with an internal READ transaction when session == 0xFFFF.
UINT64 iea_ParaIdAndInfoGet(UINT64 owner, const char* name /* <= 0x100 */, PARA_INFO* info /* 0x114, zeroed */,
                            UINT64* paraId, USHORT session);
```

`PARA_INFO` (0x114 bytes, memset by the function). Source = the `srv_ParaGet` record; the mapping of those record
fields was cross-checked against `iea_ParasGetV6_0`, whose output layout `CfcDb.cs` already uses.

| Off | Size | Content | Label |
|---|---|---|---|
| 0x000 | int | direction (record+0x00; same field as `OutPara+0x234`: 1 IN, 2 OUT, 3 IN_OUT) | VERIFIED mapping, meaning from CfcDb |
| 0x004 | char[0x100] | value text (record+0x246; same field as `OutPara+0x130`) | VERIFIED mapping |
| 0x108 | int | `rec+0x368 \| rec+0x364 \| rec+0x34` (OR of three flags) | VERIFIED, meaning unknown |
| 0x10c | int | record+0x24 (same field as `OutPara+0x238`) | VERIFIED, meaning unknown |
| 0x110 | int | data type code (record+0x04; same field as `OutPara+0x00` TypeCode) | VERIFIED mapping |

```
10154c86  CALL srv_ParaIdGet(w:L608, &L718, ARG0, ARG1, 0, 0, ARG4)
10154d13  CALL srv_ParaGet(w:L608, [eax], [eax + 4], &L604)          ; record base L604
10154d47  lea    eax, [ebp - 0x3be]   ; rec+0x246
10154d4e  mov    ecx, dword ptr [ebp + 0x14]
10154d51  add    ecx, 4
10154d55  call   0x1022eba8   ; MSVCRT!memcpy  (info+4, rec+0x246, 0x100)
10154d66  mov [edx], eax              ; info+0     = rec+0
10154d71  mov [ecx + 0x110], edx      ; info+0x110 = rec+4
10154d8c  mov [ecx + 0x108], eax      ; flags
10154d9b  mov [edx + 0x10c], eax      ; rec+0x24
```

---

## 3. Parameter values

### 3.1 `cfc_ParaValueSet`

```c
// VERIFIED prototype.
UINT64 cfc_ParaValueSet(UINT64 para /* type 0x0d */, int force, VALUE_SPEC* v, USHORT session);
```

`VALUE_SPEC` (12 bytes) - same layout used by `gl_ParaValueSetV7_1`, `iea_ParaValueCheck`, `iea_ParaValueCheckV7_1`,
`cfc_ParaValueCheck`:

| Off | Type | Content | Label |
|---|---|---|---|
| 0x0 | int | online flag: non-zero -> `srv_OnOffModifyDone("CFC_PARA_VALUE_SET")`, and for CPU family 0/3 no timestamp update. Use 0. | VERIFIED branch, meaning GUESS |
| 0x4 | int | mode: 0 = reset to default (`srv_ValueReset`), 1 = set (`srv_ValueSet`), other -> 0x503e5 | VERIFIED |
| 0x8 | char* | **pointer** to value text. Copied with `lstrcpyA` into a 0x101 local, normalised, and on success **copied back** into the same buffer. Must be writable, >= 0x101 bytes, value <= 0x100 chars. | VERIFIED |

`force` (ARG2): forwarded to `srv_ValueSet`/`srv_ValueReset`; inside `srv_ValueSet` `== 1` takes the
`OES_IsForceable` / attribute `"forceValue"` path. When 0, a para whose record byte `+0xaf & 0x97 == 4` is rejected
with 0x1001e. **Use 0.** (VERIFIED branch, meaning GUESS: "force value" vs normal value.)

```
1002509b  call   tms_ObjectTypeGet ; cmp [ebp-0x134], 0xd -> else err 0x50020
1002519b  mov    ecx, dword ptr [ebp + 0x14]
1002519e  mov    edx, dword ptr [ecx + 4]      ; v->mode: 0 -> srv_ValueReset, 1 -> set
1002526d  mov    edx, dword ptr [ebp + 0x14]
10025270  mov    eax, dword ptr [edx + 8]      ; v->value (char*)
1002527b  call   dword ptr [0x1023002c]        ; lstrcpyA(local[0x101], v->value)
10025384  call   0x1021fd00   ; s7jdbmsx!srv_ValueSet(s, 0, paraLo, paraHi, local, force, 0, v->online, 0)
1002545c  mov    ecx, dword ptr [ebp + 0x14]
1002545f  mov    edx, dword ptr [ecx + 8]
10025463  call   dword ptr [0x1023002c]        ; lstrcpyA(v->value, local)  <- write back
10025593  push   0x1024646c   ;  'CFC_PARA_VALUE_SET'   (only if v->online != 0)
```

srv side (`srv_ValueSet`, s7jdbmsx):
```
1002c8fa  cmp ARG5, 1                                  ; ARG5 = force
1002ca64  CALL srv_ObjectAttrAdd(..., 'forceValue', 0, ARG4, 0x101)
```

Errors seen: 0x50020 wrong type, 0x1001e para not changeable, 0x100c8, 0x1000d, 0x100ce, 0x10258 (value
conversion/range).

### 3.2 Simpler variants (alternatives, same semantics)

```c
UINT64 gl_ParaValueSet    (UINT64 para, char* value /* [0x101] in/out */, int online, USHORT session); // VERIFIED shape
UINT64 gl_ParaValueSet2   (UINT64 para, char* value /* [0x101] in/out */, USHORT session);             // VERIFIED shape, uses srv_ParaValueSet
UINT64 gl_ParaValueSetV7_1(UINT64 para, VALUE_SPEC* v, USHORT session);                               // VERIFIED shape (no force arg)
```

### 3.3 Dry-run checks

```c
UINT64 cfc_ParaValueCheck     (UINT64 para, int flag, VALUE_SPEC* v, USHORT session); // VERIFIED shape: srv_ValueCheck(s, para, local, ARG2)
UINT64 iea_ParaValueCheck     (UINT64 para, VALUE_SPEC* v, USHORT session);           // VERIFIED: srv_ValueCheck(s, para, local, 1)
UINT64 iea_ParaValueCheckV7_1 (UINT64 para, int flag, VALUE_SPEC* v, USHORT session); // VERIFIED shape
```

`iea_ParaValueCheckV7_1`: para type `0x0d` or `0x1b`; copies `*(char**)(v+8)` to a 0x101 local, calls
`srv_ValueCheck(s, para, local, flag)` (`srv_ValueCheck` not analysed: meaning of `flag` unknown; `iea_ParaValueCheck`
hardcodes 1), writes the normalised text back to `v->value`, and rejects connected
inputs (`tms_InverseLinkGet` -> 0x1001e). It also normalises `TRUE/true/FALSE/false`. Nothing is written to the
database (no `srv_TimestampUpdate`, no set call).

```
10155b2e  CALL lstrcpyA(&L128, [edx + 8])
10155ba9  CALL srv_ValueCheck(w:L10, ARG0, ARG1, &L128, ARG2)
10155c36  CALL lstrcpyA([edx + 8], &L128)
```

---

## 4. Interconnections

### 4.1 `cfc_ParaConnectSet`

```c
// VERIFIED prototype (8 slots).
UINT64 cfc_ParaConnectSet(UINT64 para1, UINT64 para2, CONNECT_SPEC* spec,
                          int* outFlag, UINT64* outGlobalVarId, USHORT session);
```

- `para1`, `para2`: the two parameter ids. Type rules depend on `spec->kind` (table below).
- `outFlag` (ARG5): forwarded as `srv_ParaConnectSet` ARG7, which writes `*(int*)p = 0` first, and to
  `srv_TextualRef2ConnectionChange` (kind 9). VERIFIED as an `int*` out, meaning unknown.
- `outGlobalVarId` (ARG6): forwarded as `srv_ParaConnectSet` ARG8 (global var id from `srv_GlobalVarIdGet` /
  `srv_GlobalVarCreate`); set to 0 by `cfc_ParaConnectSet` on error. VERIFIED.

`CONNECT_SPEC` (in/out, >= 0x2e8 bytes; the function copies it into a 0x514-byte server record and copies the
fields back on success):

| Off | Size | Content | Label |
|---|---|---|---|
| 0x000 | int | online flag (non-zero -> `srv_OnOffModifyDone("CFC_PARA_CONNECT_SET")`). Use 0. | VERIFIED branch |
| 0x004 | int | **kind** 1..15 (switch) | VERIFIED |
| 0x008 | int | in/out. For kind 2 (global var): 1 -> (para1 -> address), 2 -> (address -> para1) | VERIFIED swap, meaning GUESS |
| 0x00c | int | in/out | VERIFIED copy |
| 0x010 | int | in/out; set to 1 or 2 from the `srv_GlobalVarNameCheck` result | VERIFIED |
| 0x014 | char[0x33] | global var / address / symbol text (kind 2; expanded to 0x34) | VERIFIED copy, meaning GUESS |
| 0x048 | char[0x50] | text, rewritten by `srv_GlobalVarCfcRepresentationGet` (GUESS: symbol comment) | VERIFIED copy |
| 0x099 | char[0x31] | text, rewritten by `srv_GlobalVarCfcRepresentationGet` | VERIFIED copy |
| 0x0cb | char[0x16] | text (copied both ways) | VERIFIED copy |
| 0x0e2 | char[0x200] | text, **input only** (GUESS: textual reference for kind 9) | VERIFIED copy |
| 0x2e4 | int | out | VERIFIED |

Kind -> type checks (from the two jump tables):

| kind | para1 must be | para2 | delete uses | Label / meaning |
|---|---|---|---|---|
| 1, 3, 14 | 0x0d or 0x1b | 0x0d | `srv_ConnectDelete` | VERIFIED checks (`iea_ParaConnectSet`: kind 14 not checked); **kind 1 = normal block-to-block interconnection** is GUESS |
| 8, 15 | 0x0d | 0x0d | `srv_ParaInterfaceAssignmentDelete` | VERIFIED; GUESS: chart-interface assignment |
| 2 | 0x0d | not checked | `srv_ConnectDelete` | VERIFIED; global operand (shared address / symbol) |
| 9 | not checked | forced to 0 | `srv_ConnectDelete` | VERIFIED; GUESS: textual interconnection (stored on para1) |
| 4-7, 10-13 | not checked | not checked | error 0x503e5 | VERIFIED |

**Direction: GUESS, leaning `para1 = sink (input)`, `para2 = source (output)`.** Evidence:

- `para1` may be type 0x1b (runtime group): a runtime group can only be the driven end (its enable input).
- kind 9 (textual interconnection) keeps `para1` and zeroes `para2`: the open reference is stored on the input.
- `srv_ConnectCheck` applies to its first id the same record test (`+0xaf & 4` -> 0x1001e) that `cfc_ParaValueSet`
  applies to the para it writes, and calls `srv_ConnectSinksGet` on its second id (the sinks of an output):
  ```
  1004dc45  mov dl, b:[ecx + 0xaf] ; and edx, 4 ; cmp edx, 4 -> err 0x1001e     ; first id (ARG1:2)
  1004ee80  CALL srv_ConnectSinksGet(w:ARG0, 1, ARG3, ARG4, ...)                 ; second id
  ```
- Against: for kind 2 the server orders the pair as (para, address) when `spec+8 == 1`, which does not settle it.

Confirm on the first test: call `cfc_ParaConnectSet(input, output, ...)`, read back the input with
`iea_ParasGetV6_0` (`Source` field) and **abort**; if it fails with a direction/type error, swap.

```
10023c85  mov    ecx, dword ptr [ebp + 0x18]
10023c88  mov    edx, dword ptr [ecx + 4]       ; spec->kind
10023cbb  jmp    dword ptr [ecx*4 + 0x10024544]  ; kind 1,3,14: para1 in {0xd,0x1b}; 2,8,15: para1 == 0xd
10023d35  mov    dword ptr [ebp + 0x10], 0       ; kind 9: para2 := 0
10023d85  cmp    dword ptr [ebp - 0x794], 0xd   ; kind 1,3,8,14,15: para2 == 0xd else 0x5001e
10023dc3  add    eax, 0x14
10023dc7  call   srv_Expand                      ; kind 2: (spec+0x14, 0, 0x34)
10023fe9  mov    eax, dword ptr [ebp + 0x20]     ; ARG6
10023fed  mov    ecx, dword ptr [ebp + 0x1c]     ; ARG5
1002400f  call   0x1021fcdc   ; s7jdbmsx!srv_ParaConnectSet(s, p1Lo, p1Hi, p2Lo, p2Hi, 0, &rec, ARG5, ARG6)
10024497  mov    ecx, dword ptr [ebp + 0x20]
1002449a  mov    dword ptr [ecx], 0              ; on error *outGlobalVarId = 0
```

srv side:
```
1006b844  mov edx, ARG7 ; mov [edx], 0                 ; *outFlag = 0
1006ba7c  CALL srv_GlobalVarIdGet(w:ARG0, &L10c, ARG1, ARG2, ARG8)
1006bd23  CALL srv_ConnectCheck(w:ARG0, src, src, dst, dst, rec, 1, 0, 0)
1006c0b6  CALL srv_ParaMultiConnectSet(w:ARG0, src.., dst.., rec, ARG7)
```

### 4.2 `iea_ParaConnectSet`

```c
// VERIFIED (7 slots). Same CONNECT_SPEC and kind table as 4.1; no online handling (spec+0 ignored),
// no outFlag (an internal local is passed instead).
UINT64 iea_ParaConnectSet(UINT64 para1, UINT64 para2, CONNECT_SPEC* spec, UINT64* outGlobalVarId, USHORT session);
```
```
1014c2f9  CALL srv_ParaConnectSet(w:L18, ARG0, ARG1, ARG2, ARG3, 0, &L538, &Lc, ARG5)
1014c467  mov eax, ARG5 ; mov [eax], 0 ; mov [eax + 4], 0
```

### 4.3 `cfc_ParaConnectDelete` / `iea_ParaConnectDelete`

```c
// VERIFIED (6 slots). Only spec+0 (online, cfc_ only) and spec+4 (kind) are read.
UINT64 cfc_ParaConnectDelete(UINT64 para1, UINT64 para2, CONNECT_SPEC* spec, USHORT session);
UINT64 iea_ParaConnectDelete(UINT64 para1, UINT64 para2, CONNECT_SPEC* spec, USHORT session);
```

Type rules (`cfc_`): para1 type 0 -> para2 must be 0x0d; 0x0d -> para2 in {0x0d, 0x13, 0x1b}; 0x13 -> para2 must
be 0x0d (0 -> 0x10052); 0x1b -> para2 0 or 0x0d; else 0x50037/0x50038. Then by kind: {1,2,3,9,14} ->
`srv_ConnectDelete(s, p1, p2, 0,0,0,0)`; {8,15} -> `srv_ParaInterfaceAssignmentDelete(s, p1, p2)`; others -> 0x503e5.
Server error 0x21 / 0x10052 (GUESS: "no such connection") is passed through.

```
100248ba  mov    ecx, dword ptr [ebp + 0x18] ; mov edx, [ecx + 4]   ; kind
10024905  call   0x1021fcee   ; s7jdbmsx!srv_ConnectDelete
10024998  call   0x1021fce8   ; s7jdbmsx!srv_ParaInterfaceAssignmentDelete
10024a4a  CALL srv_OnOffModifyDone(w:L18, ARG0, ARG1, 'CFC_PARA_CONNECT_DELETE')   ; only if spec->online
```

---

## 5. Comments

```c
// VERIFIED. para type 0x0d.
UINT64 cfc_ParaCommSet(UINT64 para, PARA_COMM* c, USHORT session);
// PARA_COMM: +0 int mode (1 = set via srv_ParaCommSet, 0 = reset via srv_ParaCommReset, other -> 0x503e5)
//            +4 char comment[0x51]  (expanded in place to 0x51; after the call the current comment is copied back)

// VERIFIED. block type 0x17 (else 0x5001f). comment buffer writable, >= 0x51 bytes (<= 80 chars).
// Empty string -> srv_ObjectCommentReset and the block type comment (type record +0x11a, 0x50) is copied back.
UINT64 cfc_BlockCommSet(UINT64 block, char* comment /* [0x51] */, USHORT session);

// VERIFIED. chart type 0x14 (else 0x50021). Sets ONLY the chart comment (srv_ObjectCommentSet).
// Buffer writable, >= 0x101 bytes (expanded in place; 0x100 copied).
UINT64 cfc_ChartAttrSet(UINT64 chart, char* comment /* [0x101] */, USHORT session);
```

```
1002583a  mov    dword ptr [ebp - 0x74], edx    ; c->mode
1002583d  cmp    dword ptr [ebp - 0x74], 0 ; je reset
10025843  cmp    dword ptr [ebp - 0x74], 1 ; je set
1002585f  call   0x1021fd12   ; s7jdbmsx!srv_ParaCommSet(s, para, local[0x51] = c+4)
1001102e  cmp L11c, 0x17                           ; cfc_BlockCommSet
10011104  CALL srv_ObjectCommentSet(w:L110, ARG0, ARG1, &L10c)
100224e9  CALL srv_ObjectCommentSet(w:L110, ARG0, ARG1, &L10c)  ; cfc_ChartAttrSet
```

---

## 6. Blocks

### 6.1 `cfc_BlockCreate`

```c
// VERIFIED prototype (11 slots; session = ARG10).
UINT64 cfc_BlockCreate(UINT64 chart     /* 0x14 */,
                       UINT64 blockType /* 0x16, must belong to the same CPU (tms_NeighbourCheck, else 0x10082) */,
                       BLOCK_CREATE_SPEC* spec,
                       UINT64* task        /* in/out, see below */,
                       UINT64* position    /* in/out, see below */,
                       UINT64* predecessor /* in/out; set to the new block id at the end */,
                       UINT64* newBlock    /* out */,
                       BYTE*   runSeqInfo  /* out, 0x36 bytes, memset by the function */,
                       USHORT  session);
```

`BLOCK_CREATE_SPEC` (>= 0x22 bytes):

| Off | Type | Content | Label |
|---|---|---|---|
| 0x00 | int | online flag (-> `srv_OnOffModifyDone("CFC_BLOCK_CREATE")`). Use 0. | VERIFIED branch |
| 0x04 | int | install mode: 1 = validate `task`/`position`/`predecessor` and store task/position in the chart record (+0x45/+0x4d) | VERIFIED branch, meaning GUESS |
| 0x08 | int | with mode 1: `== 2` -> `*task = *position; *position = *predecessor` before inserting | VERIFIED, meaning unknown |
| 0x0c | char[0x11] | block name, <= 16 chars, expanded in place. **Empty -> auto-generated** (`srv_ObjectNameGenerate`). | VERIFIED |
| 0x1e | ushort | x position | VERIFIED copy, GUESS meaning |
| 0x20 | ushort | y position; if x or y is 0, both become 1 | VERIFIED |

Run-sequence arguments (pointers are always dereferenced, so always pass valid pointers):

- mode 1: `*task` required, type 0x12 (else 0x50025; 0 -> 0x10065). `*position` optional, type 0x14 (resolved to
  0x1c) / 0x17 / 0x1b / 0x1c. `*predecessor` optional, type 0x14 (-> 0x1c) / 0x17 / 0x1c.
- Then always: `srv_ProcSeqElemCreateV6_0(s, newBlock, cpu, &kind=2, *task, *position, ...)`. With kind 2 the
  server calls `srv_LocalRunSeqPtrCheckAndUpdate(chart, &task, &position, 1)`, i.e. it fills/fixes the pair from the
  chart's own installation pointer. GUESS: **mode 0 with `*task = *position = 0` gives the editor's default
  placement** (like dropping a block from the catalog).
- End: `*predecessor = *newBlock` (so consecutive calls chain).
- `runSeqInfo` (0x36): +0x04 char[0x17], +0x1b char[0x17], +0x32 ushort, +0x34 ushort, filled from
  `srv_ProcSeqElemTaskAssignGet` (GUESS: task name / predecessor name and two indexes).

After the create it calls `IsSupported(cpu, "OES_ObjectCreate")` and, if supported, `OES_ObjectCreate(rms_AppWindowGet(), ...)`
(an OS/engineering hook). Errors 0x7d/0x7e come from there. GUESS: may need a window/app context; watch for it in
the first test.

```
1000ece4  cmp L228, 0x14                             ; chart arg
1000ed4b  mov    eax, dword ptr [ebp + 0x18]
1000ed4e  add    eax, 0xc
1000ed52  call   srv_Expand                          ; (spec+0xc, 0, 0x11)
1000ed66  CALL rms_StringCompare(spec+0xc, "")       ; empty -> name generated
1000eda6  call   srv_NameCheck(s, spec+0xc, 0x17, chartLo, chartHi, 0, 0)
1000ef11  cmp L234, 0x16                             ; block type arg
1000ef3e  cmp    dword ptr [eax + 4], 1              ; spec->mode
1000f1fc  cmp    dword ptr [ebp - 0x254], 0x12       ; *task
1000f25b  CALL tms_NeighbourCheck(typeLo, typeHi, chartLo, chartHi) -> 0x10082
1000f3dc  mov    cx, word ptr [eax + 0x1e]           ; x
1000f3e9  mov    ax, word ptr [edx + 0x20]           ; y
1000f600  CALL srv_BlockCreate(w:L134, chartRepl, &rec, ARG8)
1000f7b3  call   srv_ProcSeqElemCreateV6_0(s, *newBlock, cpu, &L160(=2), *task, *position, &L124, &L148, 0, 0)
1000fa01  mov    ecx, dword ptr [ebp + 0x24] ; mov edx, [ebp+0x28] ; *predecessor = *newBlock
```

### 6.2 `cfc_BlockPosSet`

```c
// VERIFIED. obj type 0x14 (chart in chart), 0x17 (block) or 0x22 (GUESS: text field). Else 0x5001f.
UINT64 cfc_BlockPosSet(UINT64 obj, BLOCK_POS* pos, USHORT session);
// BLOCK_POS: +0 ushort x, +2 ushort y, +4 ushort sheet (checked against chart record +0x6b -> 0x1000d)
// x == 0 OR y == 0 marks the object as "position undefined" (counter in chart record +0x6f; same test in
// iec_FunctionBlockUpdate 0x10182764/0x10182777). VERIFIED branch. Units: see section 13.3.
```
```
100106a8  mov    ax, w:[edx + 4]   ; pos->sheet
100106b1  mov    dx, w:[ecx + 0x6b] ; chart sheet count -> 0x1000d
1001084c  mov cx, w:[eax] ; mov w:[edx + 0x1ca], cx   ; x
1001085c  mov cx, w:[eax + 2] ; mov w:[edx + 0x1cc], cx ; y
1001086d  mov cx, w:[eax + 4] ; mov w:[edx + 0xe6], cx  ; sheet
```

### 6.3 `cfc_BlockAttrSetAll` (quick look, semantics GUESS)

```c
// VERIFIED shape: obj type 0x16 (type) or 0x17 (block); BLOCK_ATTR >= 0x4d bytes.
UINT64 cfc_BlockAttrSetAll(UINT64 obj, BLOCK_ATTR* a, USHORT session);
```
`BLOCK_ATTR`: dwords at +0x00 .. +0x30 (13 dwords) and `char[0x19]` at +0x34, copied into a 0x78-byte record for
`srv_BlockAttributesSet`. Pairs `(+0x08,+0x0c)` and `(+0x10,+0x14)` are validated: if `+0x08 == 1` then `+0x0c` must be
0 or 1 (same for +0x10/+0x14), else 0x503e5 -> GUESS: "change mask + value" pairs. Meaning of the fields: unknown;
do not use without a read-back function (`gl_BlockAttrSet`/`cfc_BlockGet` were not analysed).

### 6.4 Block types

```c
// VERIFIED. Iterator: mode 1 = first, 2 = next. cpu type 0x20 (checked when mode 1, else 0x50027).
// scope: 0, or an object of type 0x15/0x20 different from cpu (GUESS: library / other folder).
// The LAST element is returned WITH data and a non-zero status (from tms_KeyNext; 100a9e13 picks a different result
// code), the call after that returns error 0x1e with *typeId = 0. Loop like CfcDb: stop when *typeId == 0, keep an
// element whose status is non-zero, then stop. Iterator state is kept in GLOBALS: do not interleave two iterations.
UINT64 gl_BlockTypesGet(int mode, UINT64 cpu, UINT64 scope, OUT_BLOCKTYPE* out /* 0x90, zeroed */,
                        UINT64* typeId, USHORT session);

// VERIFIED. type 0x16. out 0x80 bytes (zeroed).
UINT64 cfc_BlockTypeGet(UINT64 blockType, BYTE* out /* 0x80 */, USHORT session);
```

`OUT_BLOCKTYPE` (0x90) from the type record:

| Off | Size | Content | Label |
|---|---|---|---|
| 0x00 | int | record+0x1ba (byte; GUESS: FB/FC/SFB/SFC kind, selects the prefix below) | VERIFIED copy |
| 0x04 | char[0x18] | record+0xea - type name | VERIFIED copy, GUESS meaning |
| 0x1d | char[0x50] | record+0x11a - type comment (same field `cfc_BlockCommSet` uses to reset a block comment) | VERIFIED |
| 0x70 | int | record+0x1be | VERIFIED copy |
| 0x74 | int | record+0x1c0 | VERIFIED copy |
| 0x78 | byte | record+0xe8 or `srv_ParaTypeLenGet` result | VERIFIED copy |
| 0x7c | int | `record+0x1bf == 0` | VERIFIED |
| 0x80 | ? | filled by `srv_FBehaviourCheck` | VERIFIED call |
| 0x84 | char[] | `"FB"/"FC"/"SFB"/"SFC"` + number (`_itoa`), e.g. `FB61` | VERIFIED |

`cfc_BlockTypeGet` out (0x80): +0x00 int (record+0x1ba), +0x04 char[0x18] (record+0xea), +0x1d char[0x50]
(record+0x11a), +0x6e ushort, +0x70 ushort (I/O counts, GUESS), +0x74 int (record+0x1d1), +0x78/+0x79 bytes,
+0x7c FBehaviour.

### 6.5 Bringing a block type into the chart folder

- `cfc_BlockCreate` only accepts a type that is already in the same CPU's chart folder (`tms_NeighbourCheck`).
- The import entry points are `typ_S7BlockTypeCreate` / `typ_S7BlockTypeCreateV6_0` (and `typ_S7BlockTypeUpdate*`).
  They take ~132 bytes of arguments: the CPU id, a **0x70-byte header struct passed by value** (`rep movsd` of 0x1c
  dwords), an interface description pointer, `UINT64* outTypeId` and the session. The caller must supply the
  complete block interface (the CFC editor builds it by reading the S7 FB). VERIFIED shape only; **not practical**
  without further RE.
- Practical route (GUESS): import the type once by hand in the CFC editor (or copy a block from a chart/library
  that already contains it: `gl_BlocksCopy` / `cfc_BlocksCopy`, not analysed), then look it up with
  `gl_BlockTypeIdGet` / `gl_BlockTypesGet`.

---

## 7. Charts

```c
// VERIFIED (7 slots).
UINT64 gl_ChartCreate    (UINT64 cpu /* 0x20 */, UINT64 parent, CHART_SPEC* spec, UINT64* newChart, USHORT session);
UINT64 gl_ChartCreateV701(UINT64 cpu /* 0x20 */, UINT64 parent, CHART_SPEC* spec, UINT64* newChart, USHORT session);
```

`parent`: 0 (top level of `cpu`), type 0x20, 0x10, 0x1f (resolved with `srv_RelatedCpuIdGet`) or 0x14 (chart in
chart). VERIFIED jump table; meaning of 0x10/0x1f unknown.

`CHART_SPEC` (0x230 bytes; V701 0x234):

| Off | Size | Content | Label |
|---|---|---|---|
| 0x000 | char[0x101] | chart name, <= 22 chars (0x16 copied); area expanded in place to 0x101. V701: empty -> auto name `CFC<n>`/`SFC<n>` written back. | VERIFIED |
| 0x101 | char[0x101] | comment (0x100 copied) | VERIFIED copy, meaning GUESS |
| 0x202 | char[0x29] | text, 0x28 copied (GUESS: author) | VERIFIED copy |
| 0x22c | int | kind: 1 = CFC, 2 = SFC, else 0x10051 | VERIFIED (V701 picks "CFC"/"SFC" prefixes from it) |
| 0x230 | ushort | V701 only: x of the chart-in-chart block in `parent` (0 -> 1) | VERIFIED write to record +0x65 |
| 0x232 | ushort | V701 only: y (0 -> 1) | VERIFIED write to record +0x67 |

```
1009fbe4  cmp L218, 0x20                               ; cpu
1009fc19  CALL srv_Expand(ARG4, 0, 0x101)               ; name
1009fc2b  add ecx, 0x101 ; srv_Expand(..., 0x101)       ; comment
1009fc41  add edx, 0x202 ; srv_Expand(..., 0x29)
1009fc66  CALL srv_NameCheck(w:L1e0, ARG4, 0x14, 0, 0, 0, 0)
100a0022  mov ecx, [eax + 0x22c]                        ; kind
100a00b4  CALL srv_ChartWithReplicationCreate(w:L1e0, parent, cpu, &rec, ARG5, &L1c, 1, 1, autoGroups)
100a09a7  CALL memcpy(&L294, 'CFC', 3)                  ; V701 auto name
100a0d2e  mov w:[edx + 0x65], cx                        ; V701 +0x230
```

Like `cfc_BlockCreate`, it calls `OES_ObjectCreate` when the CPU supports it.

---

## 8. Chart interface (I/O of the chart itself)

```c
// VERIFIED (15 slots). checkOnly != 0 -> runs all checks (srv_CfcParaInsertCheck) and returns without writing.
UINT64 cfc_InterfaceItemInsert(int checkOnly,
                               UINT64 chart       /* 0x14 */,
                               int    ioKind      /* GUESS: 1 IN, 2 OUT, 3 IN_OUT */,
                               const char* name   /* 0x18 bytes copied, <= 24 chars */,
                               int    dataType,
                               USHORT strLen      /* passed to srv_TextToIecConvert; GUESS: STRING[n] length */,
                               IF_VALUE* initValue,
                               BYTE*  attr        /* >= 0x264 bytes, see below */,
                               UINT64 position    /* 0 or a para 0x0d; GUESS: insert before/after this item */,
                               UINT64 owner       /* 0 = chart, or a para 0x0d (GUESS: structured item) */,
                               UINT64* newItem,
                               USHORT session);

// VERIFIED. item type 0x0d. v->dataType must equal the item's type (type record +0xa8) else 0x503e5.
UINT64 cfc_InterfaceItemValueSet(int checkOnly, UINT64 item, IF_VALUE* v, USHORT session);

// VERIFIED. item type 0x0d.
UINT64 cfc_InterfaceItemDataTypeSet(int checkOnly, UINT64 item, int dataType, USHORT strLen, USHORT session);
```

`IF_VALUE` (>= 0x109 bytes) - note: **inline** text, unlike `VALUE_SPEC`:

| Off | Type | Content | Label |
|---|---|---|---|
| 0x0 | int | data type code (checked by ValueSet; not read by Insert, which uses the `dataType` argument) | VERIFIED |
| 0x4 | int | must be non-zero, else 0x503fe | VERIFIED |
| 0x8 | char[0x101] | value text (inline, `strcpy` into a 0x101 local: cap at 0x100). Empty -> data type default (`srv_DatatypeDefaultValueGet`) | VERIFIED |

`attr` (Insert, ARG8): dwords +0x00..+0x2c, +0x44, +0x48, +0x60, +0x64, +0x7c, +0x80, +0x98, +0xf0, +0x1f8..+0x20c,
+0x228..+0x234, +0x23c, +0x24c and strings +0x30[0x11], +0x4c[0x11], +0x68[0x11], +0x84[0x11], +0x9c[0x51]
(GUESS: comment, expanded), +0xf4[0x101], +0x240[0xb], +0x250[0x19]. Copied into the `srv_CfcParaInsert`
record. Field meanings **unknown**: start with an all-zero 0x264 buffer and `checkOnly = 1`.

```
1002886a  cmp L38c, 0x14                       ; chart
1002895f  cmp L38c, 0xd                        ; position (if non-zero)
100289a9  cmp L38c, 0xd                        ; owner (if non-zero)
100289d5  cmp [edx + 4], 0 -> 0x503fe          ; initValue->valid
10028a2a  call strcpy(local, initValue + 8)
10028bd6  CALL memcpy(&L4f0, ARG4, 0x18)       ; name
10028ac1  CALL srv_TextToIecConvert(w:L380, ARG5, w:ARG6, &L104, &L370)
1002903a  cmp    dword ptr [ebp + 8], 0 ; jne skip-write   ; checkOnly
100290d7  CALL srv_CfcParaInsert(w:L380, owner, position, &L4f0, &L36c, &L3c4, ARG13)
1002b55c  cmp eax, [edx]                        ; ValueSet: v->dataType == type record +0xa8
1002b95a  CALL srv_CfcParaValueSet(w:L11c, ARG1, ARG2, &L104)
1002b049  CALL srv_CfcParaDataTypeCheck(w:Lc, ARG1, ARG2, ARG3, w:ARG4)
1002b1aa  CALL srv_CfcParaDataTypeSet(w:Lc, ARG1, ARG2, ARG3, w:ARG4)
```

Data type codes are not decoded here (same code space as `OutPara+0x00` `TypeCode` in `CfcDb.cs`; read them from an
existing item first).

---

## 9. Consistency check / compile related exports (names only, not analysed)

- Code generation: `gen_S7DoCodeGeneration`, `gen_S7DoCodeGeneration_V712`, `gen_S7DifferenceCompiler`,
  `gen_S7DifferenceCompiler_V712`, `gen_S7DifferenceDbCodeGenerator`, `gen_S7DifferenceRunningSeqCodeGenerator`,
  `gen_S7DifferenceSequenceCodeGenerator`, `gen_S7DifferenceSfc*CodeGenerator`, `gen_S7DifferencesCount`,
  `gen_S7CodeGenerationModeCheck/Set`, `gen_S7GenDateSet`, `gen_TimestampsSet`.
  GUESS: these are data-access helpers for the CFC compiler (which lives in the CFC application, not in this DLL);
  calling them alone will not produce a compiled program.
- Checks: `cfc_CfcObjectCheck`, `cfc_ParasGenCheck`, `cfc_CpuCfcObjectsPosUndefCheck`, `cfc_ParaIkConnectionCheck`,
  `gen_S7IkConsistencyCheck`, `gen_S7IkConsistencySet`, `cfc_S7IkConsistencySet`, `gen_S7IkConsistensyFlagSet`,
  `gen_S7DbModificationCheck`, `gen_S7LoadingModeCheck`, `gen_S7UploadCheck`, `gl_ObjectCheck`, `gl_ConnectCheck`
  (two C++ overloads), `iea_ConnectCheck`.

Practical: compile with the existing `s7_compile_charts` tool (CFC application) after the DB changes are committed.

---

## 10. Method

Disassembly: capstone over the PE files; recursive descent per export, with jump-table following, import-thunk
resolution and string annotation. The extended scripts used for this note were kept outside the repository
(session scratchpad), on top of `tools/re/dis.py`, `imp.py`, `args.py`.

---

## 11. Recommended call sequences

### 11.1 Minimal test: change one parameter value (first run with Abort)

1. `gl_RegisterApp()`, `gl_TaskConnect(name)` (as in `CfcDb`).
2. `gl_TransactionBegin(&s, 0xFFFF)`.
3. Get the ids with the **reader path already proven in `CfcDb.cs`**: `gl_ProjectIdGet` -> `gl_CpusGet` ->
   `gl_ChartsGet` -> `iea_CfcObjectsGetV6_0` (block by name) -> `iea_ParasGetV6_0` (para by name, old value).
   This way a first failure can only come from the write call.
4. (Later, separately) cross-check the by-name lookups: `gl_BlockIdGet(chart, rec{+0x19 = name})`,
   `gl_ParaIdGet(block, name)`, `iea_ParaIdAndInfoGet(block, name, &info, &para)` must return the same ids.
5. Keep the old value for the restore.
6. Dry run: `iea_ParaValueCheck(para, &{0, 1, buf}, s)` with `buf` = 0x101 writable bytes holding the new value.
7. `cfc_ParaValueSet(para, 0 /*force*/, &{0 /*online*/, 1 /*set*/, buf}, s)`.
8. Read back: `gl_ParaValueGet2(para, val, s)` or `iea_ParaIdAndInfoGet` again.
9. **`gl_TransactionAbort(s)`** on the first run; repeat with `gl_TransactionCommit(s)` only on a copy of the project,
   with the CFC editor closed, and only after explicit approval.

### 11.2 Interconnection

Begin -> ids of output para (block A) and input para (block B) -> `CONNECT_SPEC{online 0, kind 1}` ->
`cfc_ParaConnectSet(in, out, &spec, &flag, &gv, s)` (order GUESS, see 4.1; swap if rejected) -> check that the
input's `Source` (`iea_ParasGetV6_0`) shows block A -> Abort (first run) / Commit.
Undo: `cfc_ParaConnectDelete(in, out, &spec{kind 1}, s)`.

### 11.3 New block

Begin -> `gl_BlockTypeIdGet(cpu, "TYPE"[0x19], &type)` (type must already be in the chart folder) ->
`cfc_BlockCreate(chart, type, &spec{0, 0, 0, "NAME", x, y}, &task=0, &pos=0, &pred=0, &newBlock, info[0x36], s)` ->
optional `cfc_BlockPosSet`, `cfc_BlockCommSet`, `cfc_ParaValueSet` on its paras -> Commit -> compile in CFC.
If mode 0 with zero task fails, use `gl_AsTaskIdGet(cpu, "OB35"[0x17], &task)` and mode 1.

### 11.4 New chart

Begin -> `gl_ChartCreateV701(cpu, 0, &spec{name, comment, "", kind 1, 0, 0}, &chart, s)` -> blocks as 11.3 -> Commit.

---

## 12. Draft C# P/Invoke (same style as `CfcDb.cs`)

```csharp
// Draft - signatures from static RE of CFC V8.0 s7jdbmox.dll. See docs/re/cfc_write_api_v80.md for VERIFIED/GUESS.
// All text buffers are fixed-size zeroed byte[] (ANSI); several functions zero-pad or write back into them.
internal static unsafe class CfcDbWrite
{
    private const string Dll = "s7jdbmox.dll";

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct ValueSpec            // VALUE_SPEC, 12 bytes
    {
        public int Online;             // 0 = offline engineering change
        public int Mode;               // 1 = set, 0 = reset to default
        public byte* Value;            // -> writable buffer >= 0x101 bytes, normalised value written back
    }

    public const int ConnectSpecSize = 0x2E8;   // CONNECT_SPEC: +0 online, +4 kind (1 = block interconnection, GUESS)
    public const int BlockCreateSpecSize = 0x24; // +0 online, +4 mode, +8 variant, +0x0C name[0x11], +0x1E x, +0x20 y
    public const int ChartSpecSize = 0x234;      // +0 name[0x101], +0x101 comment[0x101], +0x202 [0x29], +0x22C kind, +0x230 x, +0x232 y
    public const int IfValueSize = 0x10C;        // +0 dataType, +4 valid(!=0), +8 value[0x101] inline

    // Transactions
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_TransactionBegin(ushort* session, ushort inSession);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_TransactionBeginV6_1(ushort* session, int mode, ushort inSession);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_TransactionCommit(ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_TransactionAbort(ushort session);

    // Lookups
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ParaIdGet(ulong owner, byte* name, ulong* para, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_BlockIdGet(ulong chart, byte* rec /* >=0x30, name at +0x19 */, ulong* block, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ChartIdGet(ulong cpu, byte* name /* [0x101] */, ulong* chart, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_BlockTypeIdGet(ulong cpu, byte* typeName /* [0x19] */, ulong* type, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_AsTaskIdGet(ulong cpu, byte* taskName /* [0x17] */, ulong* task, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ChartIdGet(ulong obj, ulong* chart, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_BlockTypeGet(ulong block, ulong* type, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaIdAndInfoGet(ulong owner, byte* name, byte* info /* [0x114] */, ulong* para, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_BlockTypesGet(int mode, ulong cpu, ulong scope, byte* outType /* [0x90] */, ulong* type, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockTypeGet(ulong type, byte* outInfo /* [0x80] */, ushort session);

    // Values
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaValueSet(ulong para, int force, ValueSpec* v, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ParaValueSet(ulong para, byte* value /* [0x101] */, int online, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ParaValueSetV7_1(ulong para, ValueSpec* v, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaValueCheck(ulong para, ValueSpec* v, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaValueCheckV7_1(ulong para, int flag, ValueSpec* v, ushort session);

    // Interconnections (spec = byte[ConnectSpecSize])
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaConnectSet(ulong para1 /* GUESS: input */, ulong para2 /* GUESS: output */, byte* spec, int* outFlag, ulong* outGlobalVar, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaConnectSet(ulong para1, ulong para2, byte* spec, ulong* outGlobalVar, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaConnectDelete(ulong para1, ulong para2, byte* spec, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong iea_ParaConnectDelete(ulong para1, ulong para2, byte* spec, ushort session);

    // Comments
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaCommSet(ulong para, byte* comm /* +0 int mode, +4 char[0x51] */, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockCommSet(ulong block, byte* comment /* [0x51] */, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ChartAttrSet(ulong chart, byte* comment /* [0x101] */, ushort session);

    // Blocks
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong cfc_BlockCreate(ulong chart, ulong blockType, byte* spec, ulong* task, ulong* position,
                                               ulong* predecessor, ulong* newBlock, byte* runSeqInfo /* [0x36] */, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockPosSet(ulong obj, ushort* pos /* x, y, sheet */, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockAttrSetAll(ulong obj, byte* attr /* >=0x4D, GUESS */, ushort session);

    // Charts
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ChartCreate(ulong cpu, ulong parent, byte* spec /* [0x230] */, ulong* newChart, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ChartCreateV701(ulong cpu, ulong parent, byte* spec /* [0x234] */, ulong* newChart, ushort session);

    // Chart interface
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
    public static extern ulong cfc_InterfaceItemInsert(int checkOnly, ulong chart, int ioKind, byte* name /* [0x19] */, int dataType,
                                                       ushort strLen, byte* initValue /* [IfValueSize] */, byte* attr /* [0x264] */,
                                                       ulong position, ulong owner, ulong* newItem, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_InterfaceItemValueSet(int checkOnly, ulong item, byte* value /* [IfValueSize] */, ushort session);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_InterfaceItemDataTypeSet(int checkOnly, ulong item, int dataType, ushort strLen, ushort session);

    // Example: set one value inside a caller transaction (caller commits or aborts).
    public static ulong SetValue(ulong para, string value, ushort session)
    {
        var buf = new byte[0x101];
        var src = System.Text.Encoding.Default.GetBytes(value);
        if (src.Length > 0x100) throw new ArgumentException("value too long");
        Buffer.BlockCopy(src, 0, buf, 0, src.Length);
        fixed (byte* p = buf)
        {
            var v = new ValueSpec { Online = 0, Mode = 1, Value = p };
            return cfc_ParaValueSet(para, 0, &v, session);   // value normalised by CFC is now in buf
        }
    }
}
```

Notes for the draft:
- `ushort` arguments in the middle of the list (`strLen`) still occupy one 4-byte slot; the .NET marshaller pushes
  them as 4 bytes for cdecl, which matches.
- `gl_BlockIdGet`: build `rec = new byte[0x30]` and put the name at offset 0x19.
- `CONNECT_SPEC` for a plain interconnection: `new byte[0x2E8]`, `BitConverter` kind 1 at offset 4, everything else 0.

---

## 13. Follow-up after the first V8.0 tests (pin visibility, top-level charts, positions)

Test feedback that this section builds on (from the field test on a project copy): `cfc_ParaValueSet`,
`cfc_ParaConnectSet` (**para1 = INPUT, para2 = OUTPUT confirmed**), `cfc_ParaConnectDelete`, `cfc_BlockCommSet`,
`cfc_BlockCreate` (mode 0, task/pos/pred = 0 -> installed in OB35 after the chart), `cfc_InterfaceItemInsert`
(attr all zero, dataType 8 = REAL) work. Result word: hi dword = `(funcId << 8) | x`, lo dword = `level << 24 | errId`.

### 13.1 Pin visibility (`S7_visible`)

#### `cfc_ParaAttrSet` / `gl_ParaAttrSetV8_0` - set ONE attribute of one parameter

```c
// VERIFIED (4 slots). para type 0x0d (else 0x50020).
UINT64 cfc_ParaAttrSet   (UINT64 para, PARA_ATTR_ONE* a, USHORT session);
// VERIFIED shape, same struct; always passes online = 0 to the server (no srv_OnOffModifyDone).
UINT64 gl_ParaAttrSetV8_0(UINT64 para, PARA_ATTR_ONE* a, USHORT session);
```

`PARA_ATTR_ONE` (0x1c bytes):

| Off | Type | Content | Label |
|---|---|---|---|
| 0x00 | int | value for selectors 1, 2, 3, 4-7, 12, 13, 14 | VERIFIED |
| 0x04 | int | **selector** 1..16 (other -> 0x503e5) | VERIFIED |
| 0x08 | int | value for selector 9 | VERIFIED |
| 0x0c | int | value for selector 10 | VERIFIED |
| 0x10 | int | value for selector 11 (must be 0, 1 or 2) | VERIFIED |
| 0x14 | char* | **pointer** to a writable text buffer for selectors 4-8 (0x11 bytes; 8: 0x101), 15 (0xb), 16 (0x19); expanded in place | VERIFIED |
| 0x18 | int | online flag (non-zero -> `srv_OnOffModifyDone("CFC_PARA_ATTR_SET")`). Use 0. | VERIFIED branch |

Selector -> server record field -> attribute (record built for `srv_ParaAttributesSet`, 0x260 bytes, every entry is
`{int set_flag; value}`):

| Sel | Record | Server action (s7jdbmsx `srv_ParaAttributesSet`) | Label |
|---|---|---|---|
| 1 | +0x00/+0x04 | `srv_AttrSetWithMapping(para, "inverted", rec+4)` (negation) | VERIFIED |
| **2** | +0x08/+0x0c | **`srv_AttrSet(para, "S7_visible", rec+0xc)`** + updates the block's visible-pin counters. Value must be 0 or 1. | VERIFIED |
| 3 | +0x10/+0x14 | `srv_AttrSet(para, "S7_dynamic", rec+0x14)` | VERIFIED |
| 4-7 | +0x30.. +0x84 (+ text 0x11 each) | `srv_SupplementAttrSet` | VERIFIED call; GUESS: S7_shortcut / S7_unit / S7_string_0 / S7_string_1 (the IEA UI lists exactly these columns) |
| 8 | +0xf8 (+ text 0x101) | `srv_SupplementAttrSet` | VERIFIED call; GUESS: S7_enum |
| 9, 10 | +0x18, +0x20 | stored in the para object | VERIFIED write, meaning unknown |
| 11 | +0x200/+0x204 | `srv_ParaAttrArchiveSet` (0/1/2) | VERIFIED |
| 12 | +0x208/+0x20c | `srv_AttrSet("S7_mes")` | VERIFIED |
| 13, 14 | +0x218/+0x228, +0x210/+0x220 | force attributes (`forceActive`, `forceActiveOnline`, `forceEnable`) | VERIFIED strings; do not use |
| 15 | +0x230 (=3)/+0x234 text 0xb | `atoi` -> `srv_ParaOP_LevelSet` | VERIFIED |
| 16 | +0x240 (=3)/+0x244 text 0x19 | `srv_ParaBLK_JumpTextSet` | VERIFIED |

Evidence:
```
cfc_ParaAttrSet (mox)
10025c3d  mov eax, [edx + 4]                     ; a->selector, jump table 0x10026303
10025d6a  mov dword ptr [ebp - 0x260], 1         ; sel 2: rec+0x08 = 1 (set flag)
10025d74  mov edx, dword ptr [ebp + 0x10]
10025d77  mov eax, dword ptr [edx]
10025d79  mov dword ptr [ebp - 0x25c], eax       ; rec+0x0c = a->value
10026031  CALL srv_ParaAttributesSet(w:L278, ARG0, ARG1, &L268, [ecx + 0x18])

srv_ParaAttributesSet (msx)
10033888  mov ecx, dword ptr [ebp + 0x14] ; cmp dword ptr [ecx + 8], 1 ; jne skip
10033bad  CALL srv_AttrGet(..., 'S7_visible', &L90)       ; old value (instance para, type 0x0d)
10033c55  mov al, b:[edx + 0xb0]                           ; type para (0x0c): visible flag in the record
10033d38  mov ecx, ARG3 ; mov edx, [ecx + 0xc]
10033d5d  CALL srv_AttrSet(w:ARG0, ARG1, ARG2, 'S7_visible', &L90)
```
The server also keeps the block's visible-pin counters in step (`L94` = +1/-1), and with selector 2 it refuses to
go over 0xa0 (160) visible pins on one side (`cmp ..., 0xa0`; GUESS: "too many visible I/Os").

`cfc_ParaAttrSetAll(para, PARA_ATTRS* all, s)` (VERIFIED shape): `all` has the **server record layout** (values at
+0x04, +0x0c (visible), +0x14, +0x1c, +0x24, +0x2c, strings at +0x30/+0x4c/+0x68/+0x84 (0x11), +0x9c (0x51 comment),
+0xf4 (0x101), +0x214/+0x21c/+0x22c/+0x234, +0x238 online, +0x240 (0xb), +0x250 (0x19)). It reads the current
attributes with `srv_ParaAttributesGet` and sets the "changed" flags itself. It needs a complete, correct
record, so **use `cfc_ParaAttrSet` with selector 2 instead**.

#### Why created blocks show no pins (analysis)

> **Superseded (14/12/2026, see 14.1).** The visibility analysis below is correct as far as it goes, but the
> "FB drawn as an empty box" seen in the editor was **not** a visibility problem: it is the CFC editor's
> *positioning conflict* display (block touching a sheet border or too close to another block).


- `srv_BlockCreate` -> `srv_BlockParasCreate` (s7jdbmsx 0x100274..) reads each **type** parameter's visible flag
  (type-para record byte `+0xb0`) and counts visible inputs/outputs into the block record (`+0x1c0` visible IN,
  `+0x1c2` visible OUT, `+0x1c4` visible IN_OUT, `+0x1c6` all IN, `+0x1c8` all OUT). VERIFIED:
  ```
  100278f5  mov dl, b:[ecx + 0xb0]   ; type para visible
  100279f1  cmp L34, 1 -> visible counters += n
  10027e88  mov w:[ecx + 0x1c0], dx ; 10027e9c mov w:[eax + 0x1c2], cx ; 10027ead mov w:[edx + 0x1c4], ax
  ```
- The **instance** parameters are created by `srv_ParaCreate` / `srv_GenericParaCreate`, which do **not** set the
  `S7_visible` attribute (no reference to the string). For instance paras (type 0x0d) visibility is read via
  `srv_AttrGet(para, "S7_visible")`, i.e. from the attribute (with the attribute's built-in default when absent).
  VERIFIED absence of a write; the consequence (all pins hidden) matches the test.
- No exported "apply type defaults" function was found in either DLL (searched exports and strings for
  `visib`, `DefaultAttr`, `ParaAttr`). The editor most likely sets visibility itself after insert (GUESS).

**Recipe (GUESS, test with Abort first):** after `cfc_BlockCreate`, for every parameter of the new block
(`iea_ParasGetV6_0(mode, block, 1, ...)`) set `S7_visible` from the type default:
1. Get the default: either read an editor-placed instance of the same type (OutPara `+0x24c`, see below), or the
   type parameter's flag. The type-para record byte `+0xb0` is not exposed by a known getter; the simplest source is
   an existing instance or the block type's FB attribute `S7_visible` (default 1 if not set to `false`).
2. `cfc_ParaAttrSet(para, &{value = 1, selector = 2, 0, 0, 0, NULL, online = 0}, s)` for each pin that should be
   visible (skip structure members, `IsMember`).
3. Check with `cfc_BlockGet` out `+0x50`/`+0x52` (visible IN / OUT counters, see 13.3) and OutPara `+0x24c`.

#### Correct `Visible` offset in `iea_ParasGetV6_0` output

`OutPara+0x240` is **not** visibility: it comes from `srv_ParaGet` record `+0x2c`, which is the attribute **`S7_m_c`**.
`S7_visible` is record `+0x44`, copied to **`OutPara+0x24c`** (int, 0/1). `inverted` is record `+0x48` ->
`OutPara+0x254`.

```
srv_ParaGet (msx)
100308d8  CALL srv_AttrGet(w:ARG0, ARG1, ARG2, 'S7_visible', &L20)
1003091d  mov [edx + 0x44], eax                        ; rec+0x44 = S7_visible
1003097b  mov [edx + 0x48], eax                        ; rec+0x48 = inverted
1003104f  CALL srv_AttrGet(..., 'S7_m_c', &L20) ; 10031094 mov [ecx + 0x2c], edx   ; rec+0x2c = S7_m_c
iea_ParasGetV6_0 (mox), record base L974
10149b2a  mov eax, L948 ; mov [edx + 0x240], eax      ; rec+0x2c -> OutPara+0x240  (S7_m_c)
10149b84  mov eax, dword ptr [ebp - 0x930]
10149b8a  mov dword ptr [edx + 0x24c], eax             ; rec+0x44 -> OutPara+0x24c  (S7_visible)
10149b93  mov edx, dword ptr [ebp - 0x92c]
10149b99  mov dword ptr [ecx + 0x254], edx             ; rec+0x48 -> OutPara+0x254  (inverted)
```
Fix in `CfcDb.cs`: `Visible = BitConverter.ToInt32(buf, 0x24C) != 0` (VERIFIED for V8.0; re-check on V10, where
+0x240 seemed to work - the V10 layout may differ).

### 13.2 Top-level chart creation

**Finding (VERIFIED): on V8.0 `gl_ChartCreate` / `gl_ChartCreateV701` cannot create a top-level chart.**

- `gl_ChartCreate` requires `cpu` type 0x20, and maps `parent`: 0 -> `cpu`; 0x10/0x20 -> unchanged; 0x1f ->
  `srv_RelatedCpuIdGet(parent)` (= the CPU, type 0x20); 0x14 -> nested chart; anything else -> 0x50028.
- It then calls `srv_ChartLevelCheck(s, 1, 0, 0, parent)`. Its jump table for the parent type
  (byte table 0x100467fb, targets 0x100467eb) accepts 0 and 0x14 as they are, replicates 0x1a/0x1c, turns 0x1f into
  0 (top level), and rejects every other type, including **0x20 (> 0x1f -> `ja` -> 0x5001e)**.
- So every top-level route (0, 0x1f, 0x20) reaches the check as type 0x20 and fails. Only nested charts
  (parent 0x14) pass.

```
gl_ChartCreate
1009fd41  mov edx, [ebp+8] ; mov [ebp+0x10], edx ...   ; parent 0  -> parent = cpu
1009fd66  call srv_RelatedCpuIdGet ; 1009fda8 mov [ebp+0x10], edx   ; parent 0x1f -> cpu
1009fef9  call srv_ChartLevelCheck(s, 1, 0, 0, parentLo, parentHi)
srv_ChartLevelCheck (msx)
100463fe  cmp L40, 0x1f ; ja error 0x5001e
          table: 0x00 ok, 0x14 ok, 0x1a/0x1c replicate, 0x1f -> parent = 0, others error
```

The server create function itself accepts a CPU as parent: `srv_ChartWithReplicationCreate` takes
parent type 0x14 (nested) or **0x1f/0x20 (top level, parent replica = 0)**, and CPU type 0x1e/0x20:
```
1003e145  cmp [ebp-0x620], 0x1e / 0x20          ; cpu arg type
1003e1eb  cmp [ebp-0x624], 0x14 -> nested ; <=0x1e -> error ; 0x1f..0x20 -> 1003e272: parentRepl = 0 (top level)
```

**Option A (recommended, GUESS: bypasses only the level check): call the server directly** with exactly the
arguments `gl_ChartCreate` would have used. The session from `gl_TransactionBegin` is the server session
(`gl_TransactionBegin` just forwards to `srv_TransactionBegin`).

```c
// s7jdbmsx.dll, cdecl, 11 slots. VERIFIED from the call in gl_ChartCreate (0x100a00b4).
UINT64 srv_ChartWithReplicationCreate(USHORT s, UINT64 parent /* = cpu for top level */, UINT64 cpu /* 0x20 */,
                                      BYTE* rec /* 0x172 */, UINT64* newChart, UINT64* newChartReplica,
                                      int one1 /* 1 */, int one2 /* 1 */, int autoGroups /* !AutoGroupsSuppressed(cpu), use 1 */);
// rec (0x172, zeroed): +0x00 name char[0x16] (zero-padded), +0x2c int kind (1 = CFC, 2 = SFC),
//                      +0x34 ushort, +0x36 ushort (0 -> 1; GUESS: position), +0x3a comment char[0x100], +0x13a char[0x28]
// Copy offsets VERIFIED (gl_ChartCreate 100a000a..100a005f: memcpy(rec, spec, 0x16); rec+0x2c = spec+0x22c;
// memcpy(rec+0x3a, spec+0x101, 0x100); memcpy(rec+0x13a, spec+0x202, 0x28)).
```

Steps `gl_ChartCreate` performs around it, to replicate (all exported by s7jdbmsx):
1. `srv_NameCheck(s, name /* expanded to 0x101 */, 0x14, 0, 0, 0, 0)` (7 slots) - name syntax.
2. `srv_ObjectNameExist(s, nameBuf /* 0x44, name in first 0x16 */, 0x14, parentLo, parentHi, UINT64* existing)`
   (6 slots) - error 0x18/0x79 means "exists" (GUESS from the branches).
3. `srv_ChartWithReplicationCreate(...)` as above.
4. `srv_TimestampUpdate(s, newChart, kind == 2 ? 1 : 0, 0)`.
5. (`OES_ObjectCreate` hook: skipped; the editor/OS side may not know the chart until the next refresh - GUESS.)

**Option B (only mox exports, GUESS):** create the chart **nested** in an existing top-level chart
(`gl_ChartCreateV701(cpu, existingChart /*0x14*/, ...)`, which passes the level check), then move it to the top
level with `cfc_BlockMoveAndPosSet(newChart, 0 /* destination: top level */, &pos, s)`:

```c
// VERIFIED shape (6 slots). obj type 0x14 (chart) or 0x17 (block); dest 0 or a chart 0x14.
// pos: +0 ushort x, +2 ushort y, +4 ushort sheet (checked against the destination chart when dest != 0).
UINT64 cfc_BlockMoveAndPosSet(UINT64 obj, UINT64 destChart, USHORT* pos, USHORT session);
```
`destChart = 0` is explicitly accepted (`cmp L304, 0 -> L270 = 1`) and passes `srv_ChartLevelCheck(s, 1, oldParent, 0)`
(type 0 is allowed). The function uses `srv_EleSetMove` and for charts recreates the replica with
`srv_ChartWithReplicationCreate`. More moving parts than option A; it also calls `OES_ObjectMovePre/Post`.

`gl_ChartsCopy` (not a single-chart template copy):
```c
// VERIFIED (7 slots). src/dst must be type 0x10 or 0x1f, dstCpu type 0x20 -> srv_EleSetCopy(s, src, dst, dstCpu).
UINT64 gl_ChartsCopy(UINT64 srcSet, UINT64 dstSet, UINT64 dstCpu, USHORT session);
```
GUESS: 0x1f is the CPU's chart container (`srv_RelatedCpuIdGet` follows link 0xb from a 0x1f object to the CPU;
`gl_ChartIdGet` gets the container with `dots_RepresentativeIdGet2(cpu, 1, &c)`), and 0x10 is an element/selection
set. With a 0x1f source it would copy **all** charts of the source folder: not suitable as "copy one template".

### 13.3 Block positions (`cfc_BlockPosSet`)

What the code shows (VERIFIED):
- The block record stores `x` at +0x1ca, `y` at +0x1cc (ushort each) and the sheet at +0xe6 (ushort). `cfc_BlockPosSet`
  writes the three values as given; no scaling and no range check on x/y. The only check is the sheet:
  `pos->sheet` must be <= chart record word `+0x6b` (error 0x1000d).
- "Undefined position" = `x == 0 || y == 0`. Such objects are listed by `srv_SelectRealCfcObjectsWithoutPosition`
  and placed by the server autoplacer.
- `cfc_BlockGet` reads them back (see below), and `srv_CfcAutoplacing` (s7jdbmsx) recomputes all three
  (`101876e3 mov w:[edx + 0x1ca], ax`, `1018771a mov w:[ecx + 0x1cc], dx`, `10187751 mov w:[edx + 0xe6], ax`) using a layout
  engine imported from **`s7jcomfx.dll!gl_ChartAutoplace`** (not in our DLL set). It reads the CPU record byte
  `+0x117` (default 2) and word `+0x118` (default 0x32 = 50) as layout parameters.

Not determinable from these DLLs: the unit and origin of x/y and how the editor maps them to sheets. That logic is
in the CFC editor / `s7jcomfx.dll`. The test (x = 20, y = 300 -> top left; x = 200 -> another sheet) suggests chart-global
coordinates in small raster units, with the sheet derived from x/y by the editor rather than from the `sheet` field
(GUESS).

**Calibrate empirically (read-only):** place 2-3 blocks by hand in the editor (corners of sheet 1 and one on another
sheet), then read their stored values with `cfc_BlockGet`:

```c
// VERIFIED shape (6 slots). obj type 0x14 or 0x17. out = 0x200 bytes (zeroed by the function).
// ARG2 is not referenced; ARG3 receives a UINT64 from record +0x1e0 (GUESS: block type id).
UINT64 cfc_BlockGet(UINT64 obj, void* unused, UINT64* outId, BYTE* out /* 0x200 */, USHORT session);
// out: +0x004 int (rec+0x1bc), +0x04c ushort #IN (rec+0x1c6), +0x04e ushort #OUT (rec+0x1c8),
//      +0x050 ushort visible IN + IN_OUT (rec+0x1c0 + rec+0x1c4), +0x052 ushort visible OUT (rec+0x1c2),
//      +0x168 int graphic type (rec+0x1ce), +0x16c ushort x, +0x16e ushort y, +0x170 ushort sheet, +0x1bc, +0x1c0 int
```
```
10015a3a  mov ax, w:[edx + 0x1ca] ; mov w:[ecx + 0x16c], ax
10015a51  mov ax, w:[edx + 0x1cc] ; mov w:[ecx + 0x16e], ax
10015a68  mov ax, w:[edx + 0xe6]  ; mov w:[ecx + 0x170], ax
10015a92  mov dx, w:[ecx + 0x1c0] ; add cx, w:[eax + 0x1c4] ; mov w:[eax + 0x50], dx
10015aba  mov ax, w:[edx + 0x1c2] ; mov w:[ecx + 0x52], ax
```
Then use the same (x, y, sheet) triples in `cfc_BlockPosSet`.

Alternative: let CFC place the block. Set `x = y = 0` with `cfc_BlockPosSet` (position undefined), then call
`s7jdbmsx!srv_CfcAutoplacing(USHORT s, UINT64 chart, int flag)` (4 slots; chart type 0x14/0x17/0x1a/0x1c/0x22
accepted; meaning of `flag` unknown, try 0). GUESS; `gl_ChartAutoplace` lives in `s7jcomfx.dll`, which must be
loadable in the process.

### 13.4 P/Invoke additions

```csharp
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct ParaAttrOne               // PARA_ATTR_ONE, 0x1C bytes
{
    public int Value;                   // selector 2: 1 = visible, 0 = hidden
    public int Selector;                // 2 = S7_visible, 1 = inverted, 3 = S7_dynamic, 12 = S7_mes
    public int Value9, Value10, Value11;
    public byte* Text;                  // only for text selectors (4-8, 15, 16); null otherwise
    public int Online;                  // 0
}
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_ParaAttrSet(ulong para, ParaAttrOne* a, ushort session);
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ParaAttrSetV8_0(ulong para, ParaAttrOne* a, ushort session);
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockGet(ulong obj, IntPtr unused, ulong* outId, byte* out0x200, ushort session);
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong cfc_BlockMoveAndPosSet(ulong obj, ulong destChart, ushort* pos, ushort session);
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong gl_ChartsCopy(ulong srcSet, ulong dstSet, ulong dstCpu, ushort session);

// Server DLL (same session value as gl_TransactionBegin returns)
[DllImport("s7jdbmsx.dll", CallingConvention = CallingConvention.Cdecl)]
public static extern ulong srv_ChartWithReplicationCreate(ushort s, ulong parent, ulong cpu, byte* rec0x172,
                                                          ulong* newChart, ulong* newChartReplica, int one1, int one2, int autoGroups);
[DllImport("s7jdbmsx.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong srv_NameCheck(ushort s, byte* name0x101, int type, int z1, int z2, int z3, int z4);
[DllImport("s7jdbmsx.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong srv_ObjectNameExist(ushort s, byte* name0x44, int type, ulong parent, ulong* existing);
[DllImport("s7jdbmsx.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong srv_TimestampUpdate(ushort s, ulong obj, int flag, int zero);
[DllImport("s7jdbmsx.dll", CallingConvention = CallingConvention.Cdecl)] public static extern ulong srv_CfcAutoplacing(ushort s, ulong chart, int flag);

// Make one pin visible (caller transaction):
//   var a = new ParaAttrOne { Value = 1, Selector = 2 };  rc = cfc_ParaAttrSet(para, &a, s);
// Top-level chart, option A:
//   rec = new byte[0x172]; name -> rec[0..0x15]; BitConverter kind 1 -> rec[0x2C];
//   rc = srv_ChartWithReplicationCreate(s, cpu, cpu, rec, &chart, &repl, 1, 1, 1);
//   srv_TimestampUpdate(s, chart, 0, 0);
```
`srv_NameCheck` (7 slots) and `srv_ObjectNameExist` (6 slots): slot counts from the call sites in `gl_ChartCreate`
(VERIFIED); argument meanings beyond name/type/parent are GUESS.


---

## 14. Follow-up 14-15/12/2026: layout conflicts, delete, OS attributes

### 14.1 "FB without pins" = positioning conflict (VERIFIED in the editor)

The CFC manual (V7.1 p.20/104, V9 p.70/122) says that a block overlapping another object or a sheet border is drawn
"in its normal size but without block I/Os and in another color". That is exactly the light-cyan empty box seen for
API-created FBs: they had been placed across the right sheet border (x = 125/139) or across the sheet-row border
(y = 120). Moved into a free area with `cfc_BlockPosSet`, the same blocks show all their pins and connections; FCs had
simply landed in free spots. Nothing is missing in the database (block record and pin attributes were byte-identical
to an editor-placed instance, `cfc_BlockGet` diff).

Geometry, calibrated with test blocks in ProcSimC (grid units, y upwards, (x, y) = top-left of the block):

| Rule | Value | Evidence |
|---|---|---|
| Sheets | 6 per chart: 3 rows x 2 columns | blocks of editor-made charts at x 199..288 and y down to 12 |
| Sheet rows | y 120..179, 60..119, 0..59 (top of block <= 179/119/59, bottom >= 120/60/0; editor-made APL blocks reach 2 below) | T120 conflict, T119 ok, C2L top 179 ok, B60 bottom 60 ok |
| Block x inside a sheet column | 34..122 and 199..288 | x 30/33/124 conflict, 36/122/202/287 ok; 34/35, 199, 288 used in editor-made charts |
| Block height | 3 + max(visible IN+IN_OUT, visible OUT) = 3 + max(`cfc_BlockGet` +0x50, +0x52) | Lag 4 rows = 7, 6 rows = 9 (H1) |
| Horizontal pitch | >= 24 between standard blocks (Lag) when the vertical extents overlap; small logic blocks (Or04, NOT) sit 20-22 apart in editor-made charts | 23 conflict, 24 ok |
| Vertical gap | >= 2 between two blocks in the same columns | 0, 1 conflict, 2 ok |

The **later** block of a conflicting pair is the one drawn without I/Os. The cfcreader applies the model in
`createBlock` / `setPosition` (auto and `near` placements move to the nearest free spot, explicit ones are kept with a
warning) and offers `checkLayout`: 'definite' = sheet border or bodies closer than 12, 'possible' = closer than 24 (depends on the
block widths, which are not modelled); `fix:true` moves only the definite ones. Checked on the 17 editor-made charts
of the sandbox: no definite hit.

Fields seen on the way (not needed for the fix): `cfc_BlockGet` out `+0x174`/`+0x175` = block record `+0xF0`/`+0xE5`
(max type-text widths of visible inputs, recomputed by `srv_ParaTypeLenGet`; `srv_ParaAttributesSet` writes `+0xE5 = 0`
unless it recomputes - harmless), `+0x1CC` = record `+0xE1` "overlap position" (`cfc_CfcObjectOverlapPositionSet(obj,
ushort, s)`), `cfc_BlocksPosUndefOrVirtualGet` iterates blocks of a chart. A block created at (0, 0) is not returned by
the chart's object list afterwards (not pursued).

### 14.2 Deleting a block

```c
// VERIFIED (V8.0): deep delete of one block (type 0x17): interconnections, OES object, run sequence entry.
UINT64 iec_BlockDelete(UINT64 block, USHORT session);
```
`cfc_BlocksDelete(int, UINT64 chart, ?, USHORT s)` deletes the editor's *selected* objects of a chart
(`srv_SelectedObjectsGet`) - not usable without a selection (`gl_ObjectSelect` would set one).

### 14.3 Block OS attributes: `iea_PtvBlockInfoSet` (Process Object View setter)

```c
// VERIFIED (V8.0) for the four pairs below, read back with cfc_BlockGet.
UINT64 iea_PtvBlockInfoSet(UINT64 block /* 0x17 */, BYTE* info /* 0x134 */, USHORT session);
UINT64 iea_PtvBlockInfoGet(UINT64 block, int column, BYTE* out /* 0x134 */, USHORT session);  // one POV column per call
```

`info` = {int flag, value} pairs, flag 1 = apply; the setter builds the `srv_BlockAttributesSet` record (0x78):

| info | Attribute | server record | read back (`cfc_BlockGet` out) | Label |
|---|---|---|---|---|
| +0x9C/+0xA0 | `S7_m_c` operator control and monitoring | +0x08/+0x0C | +0x60 | VERIFIED |
| +0x8C/+0x90 | create block icon | +0x20/+0x24 -> block rec +0x1BF | +0x1C0 | VERIFIED |
| +0xBC/+0xC0 | `S7_read_back` | +0x30/+0x34 | +0x1D0 | VERIFIED |
| +0x94/+0x98 | `S7_mes` | +0x28/+0x2C | +0x1D4 | VERIFIED copy |
| +0x84/+0x88 | block rec +0x1CF (error 0x10096 in some states) | +0x18/+0x1C | +0x1BC | meaning unknown |
| +0x7C/+0x80 | block rec +0xDA | +0x10/+0x14 | | unknown |
| +0xE4/+0xE8 | block rec +0xCD | +0x38/+0x3C | | unknown |
| +0xA4 flag, +0xA8 char[0x10] | block icon text (UDA `ESBlockSymbol`) | `srv_ObjectUdaUpdate` | | VERIFIED call, value not read back |
| +0x00 flag, +0x04 char[0x16] | rename (`srv_ObjectCompleteRename`) | | | VERIFIED call |
| +0x1C flag, +0x20 char[0x50] | comment | | | VERIFIED call |
| +0x74 flag, +0x78 int | `Ptv_IeaId` | | | |
| +0xC4 flag, +0xC8 char[0x18] | `Ptv_Name` | | | |
| +0xEC flag, +0xF0 char[0x18] | GUESS `S7_block_group` | | | |

On a block type without `S7_m_c` (e.g. `Lag`) the server silently ignores `S7_m_c` = 1.

`gl_BlockAttrSet(block, int in[8], s)` is a smaller variant (pairs: rec +0x00, `S7_m_c`, rec +0x1CF, create icon).

### 14.4 Pin OS attributes

`cfc_ParaAttrSet` selectors (13.1) mapped to attributes through `srv_SupplementAttrSet` (string table at
s7jdbmsx `0x103378fc`): **4 = `S7_string_0`, 5 = `S7_string_1`, 6 = `S7_shortcut`, 7 = `S7_unit`** (value at +0x00:
2 = delete, otherwise set; text pointer at +0x14). The server applies the texts only for some data types (switch on
the type-parameter record `+0xA8`) and needs an operator-monitorable pin: on `Lag.LagTime` it returns 0x10293.
**Open:** on PIDConL pins the call succeeds but the texts were not found again in `cfc_ParasGetAll` output - not
offered by the tool until checked in the I/O properties dialog.

**11 = `S7_archive`** (`srv_ParaAttrArchiveSet`, value at **+0x10**: 0 none, 1 shortterm ("Archiving"), 2 longterm).
**On APL structured pins it must be set on the member `<pin>.Value`** (id from `iea_ParasGetV6_0`): set on the
structure it is stored (and read back by `cfc_ParasGetAll`) but the OS compile ignores it. VERIFIED end to end:
`TIC101.ER.Value`, `TIC102.MV.Value`, `TIC102.PV_Out.Value` -> OS compile "Update archive tags ... created" (3).
A block created by `cfc_BlockCreate` does **not** get the type's default archiving (TIC102.SP/RbkOut... were not
created while the editor-made TIC101 has them): set it explicitly.

Reading (VERIFIED shape):
```c
UINT64 cfc_ParasGetAll(int mode /* 1 first, 2 next */, UINT64 block, UINT64* para, BYTE* out /* 0x5E0 */, USHORT s);
```
out: +0x06 name, +0x158 `S7_m_c` of the pin, +0x164 `S7_visible`, +0x198/+0x1B0/+0x1C8/+0x1E0 four supplement
texts (type value overridden by the instance; +0x1E0 showed "°C" on PIDConL.PV_Unit), **+0x37C archive** (0/1/2).
`iea_ParasGetV6_0` out has the four texts at +0x278/+0x289/+0x29A/+0x2AB but no archive field.

### 14.5 Archiving of structure members, default archiving of new blocks (VERIFIED 15/12/2026)

`cfc_ParasGetAll` does not return structure members, so the archiving of `<pin>.Value` is read with the Process
Object View getter:
```c
UINT64 iea_PtvParaInfoGet(UINT64 para, int what /* 1..9 */, BYTE* out /* 0x888 */, USHORT s);
```
With `what` = 1: **+0x60C = archiving** (0 none, 1 shortterm, 2 longterm), also for members (the function resolves
the root parameter with `srv_RootParaIdOfStructElemGet`). Checked against `TIC101.SP.Value` = 1 (editor-made),
`TIC102.SP.Value` = 0, `TIC102.MV.Value` = 1 and `TIC102.PV_Out.Value` = 2 (set by the tool). +0x04 member name,
+0x1D comment. On parameters of the block type (`gl_ParaIdGet(typeId, ...)` finds them) it returns 0x50020 (wrong
object type): the type's default archiving cannot be read this way.

`cfc_BlockCreate` does not copy the type's default archiving. `createBlock` now copies it from the existing instances
of the same type (up to 5; per member the majority value; a member is archived only if more than half of them
archive it), option `archive: "none"` to skip. VERIFIED: PIDConL `TIC103` created via API -> OS compile "created"
the 9 archive tags of the editor-made instances (CPI_In, MV, MV_HiAct, MV_LoAct, PV_Out, PV_ToleHi, PV_ToleLo,
RbkOut, SP). `AutAct.Value` is archived in the instances too but the OS compile creates no tag for it (same for
the editor-made instances).

### 14.6 Unit, identifier, text 0/1 of pins (VERIFIED on PCS 7 V8.0 SP1, copy of a plant project)

`cfc_ParaAttrSet` selectors **4 = `S7_string_0` (text 0), 5 = `S7_string_1` (text 1), 6 = `S7_shortcut`, 7 = `S7_unit`**
(text pointer at +0x14, buffer 0x11; value 2 = delete). Read back with `cfc_ParasGetAll` (+0x198, +0x1B0, +0x1C8,
+0x1E0). The value is stored **only on pins whose block type declares the attribute** in its interface:

| Pin | Before | Written (preview, then commit + restore for the unit) |
|---|---|---|
| `@CPU_RT.OB30_ATTN` (CPU_RT) | text0 "0", text1 "1" | "MCP0" / "MCP1" |
| `<motor>.RbkUnit` (MotSpdCL, APL) | unit "%" | "rpm", committed, read back in a new transaction, restored "%" |
| `<interlock>.Logic` (Intlk08, APL) | texts "OR"/"AND" | text0 "O" |

On a pin that does not declare it the call returns 0x10293 (e.g. `DISP_32_REAL.REAL_01` unit/shortcut, `EN` texts)
or OK without storing anything (e.g. `REAL_01` text0): these pins are grey in the Process Object View. So the earlier
conclusion "read-only on APL blocks" was wrong: APL pins that declare the attribute (e.g. `RbkUnit`) are writable;
the unit shown by APL analog faceplates comes from `PV_Unit` / `MV_Unit` (setValue). `setPinAttributes` writes
unit / shortcut / text0 / text1 and refuses with this explanation when the read-back does not match.
`iea_PtvParaInfoSet` (the POV setter) is not needed.

### 14.7 Message texts of block instances (NOT solved)

- The CFC block object has type 0x17. `gl_AlarmsGetV6_0_1(mode, block, &id, out[0x38], s)` returns the alarm
  *parameters* (type 0x0D, e.g. `MsgEvID1`, name at +0; +0x18..+0x37 link data); it stopped after MsgEvID1 although
  PIDConL has MsgEvID1 and MsgEvID2.
- `gl_AlarmTextsGet(mode, block, out[0x58] /* +0 index 1..16, +4 char[0x50] */, s)` and
  `gl_AlarmTextSet(block, {int index, char[0x50]}, s)` work through a link 0x19 from the block; on APL instances it
  does not exist (code 0x24 / 0x102b2), even after an Event text was changed in the POV Messages tab
  (`TIC102 MsgEvID1 SIG_1` = "MCPTEST_EVENT"): the instance texts are kept by the message server (MSS, s7aaapix
  `AUT*` / `MSS_*` calls in s7jdbmsx), not in the CFC database.
- `gl_EDCAlarmReadV5_2(obj, int* isEdc, out[0x1864], s)` returns nothing unless `srv_EDCBehaviourCheck` marks the
  block as EDC ("alarm_16" types).
- Practical routes today: the POV Messages tab (columns Origin, OS area, Event, Batch ID, Info text...), or
  SIMATIC Manager "Options > Manage multilingual texts" export/import.

#### 14.7.1 Multilingual text export/import (VERIFIED, V8.0)

- Export (project selected, "Text display" types S7UserTexts + S7SystemTextLibrary, option "Enter the location of
  where the text is used"): one CSV per text type, cp1252, records separated by CRLF, the location list inside a
  quoted field separated by LF. Header: 6 lines (`$_Languages`, `"9(1) <lang>";"512(32) $_Undefined"` when no target
  language is chosen, `$_Typ(S7UserTexts)`, export date). Each record: `"source";"target";"loc1\nloc2..."`, where a
  location is `Project\Station\CPU\Program\Charts\<chart>\<block>\<block>` or `...\Blocks\FBnnn\FBnnn`.
- The message texts of the CFC instances ARE in `S7UserTexts.csv` (e.g. `$$BlockComment$$ PV - Low alarm limit
  violated` used by 22 instances + FB1845/FB1874). A text changed on one instance in the POV gets its own record
  (`"MCPTEST_EVENT";...;"...\CascadeSim\TIC102\TIC102"`). So the export reads the instance texts, but as a set per user: it does not give the message (MsgEvID/SIG) or
  the column (Event, Info text, Origin), and it also lists non-message texts (hierarchy names under `S7jTHOMx-TL`).
- Import (folder with only S7UserTexts.csv; 8 warnings for the missing CSVs; dialog asks the target language when the
  export had none: choosing the source language overwrites the source texts) is a GLOBAL replace by source text: the
  location column is ignored. Test: record `PV - Low alarm limit violated` -> `MCP_IMPORT_LOWALARM` with only TIC101
  as location changed all 22 instances and both FB types. A text used by one instance only is changed only there.
- Consequence: per-instance change through import works only for texts already unique to that instance (set once in
  the POV); for shared texts it changes every user, including the block types. Restored with an inverse import
  (verified by a third export identical to the first).
- Headless: the command interface has the same export, `IS7Project3.S7LSTExport(Path, Format, SrcLang, SrcSubLang,
  TgtLang, TgtSubLang, TextType, WithLocation, Overwrite)` (typelib of S7ABATCX.DLL, which calls
  `S7UFSTSX!S7LSTExportKSS`). Format 1 = .xls, 2 = .csv; TextType 1 = titles and comments, 2 = display texts;
  languages are Windows primary/sub ids (9/1 English, 7/1 German); target must be a real language (same as source is
  fine). No dialog with `UnattendedServerMode`; output identical to the GUI export except the target language header.
  Used by the read-only operation `s7_export_texts`. `S7LSTImport` / `S7LSTChangeLanguage` exist too and are not used.

## 15. Block rename, symbols, I/O count, SFC branches and jumps; CFC V9 (16/12/2026)

The functions below are exported by s7jdbmox.dll of CFC V8.0 SP1 and of CFC V9.0 SP7. A fork of pcs7-mcp 1.2.0
used them on V9.0 SP7; this section records what was verified again on V8.0 SP1 (copy of a plant project: preview,
commit, read back in a new transaction, chart compile with 0 errors and 0 warnings).

### 15.1 CFC

```c
UINT64 cfc_BlockRename(UINT64 block /* 0x17 */, char* name /* buffer >= 0x11, max 16 characters */, USHORT s);
UINT64 cfc_ParasGenChange(UINT64 block, BYTE* info /* +4 WORD = new I/O count */, USHORT s);
```
- Rename: interconnections stay on the block and the partners show the new name. The OS tag names of the block
  change, so the OS has to be compiled again. VERIFIED V8.0 SP1.
- I/O count of an extensible block (AND, OR...): AND with 2 inputs -> 3 -> 4, pins read back. VERIFIED V8.0 SP1.

Pin <-> symbol of the symbol table: `cfc_ParaConnectSet(pin, 0, spec, &flag, &globalVar, s)` with spec kind 2 (+4),
the symbol name at +0x14 (char[0x33]) and **spec+8 = 1** (section 4.1). On V8.0 SP1 the values 0 and 2 at +8 are
refused (error ...0102BC) for an input; 1 works. The V9 fork used `iea_ParaConnectSet(pin, 0, spec, out[0x100], s)`
with +8 = 0. Delete: `iea_ParaConnectDelete(pin, globalVar, spec{kind 2}, s)`, where globalVar is the id at +0x430 of
the iea_ParasGetV6_0 record. VERIFIED V8.0 SP1 (connect, delete, connect again, commit, compile).

### 15.2 SFC

`sfc_TopoEleInsert(container, after, kindA, pA, kindB, pB, ids, &n, 1, s)` parameter sets accepted on V8.0 SP1:

| Insert | after | Set | Result |
|---|---|---|---|
| transition + step | step | (0,0,1,0) | as section SFC docs |
| step + transition | transition | (0,1,1,1) | new step, then new transition |
| alternative branch | step | (6,n,0,n) | branch (kind 6) with n lanes (kind 3), each with one transition; then the joining step |
| jump | transition | (7,1,1,1) | jump object (type 0x48) holding a step lane (kind 2) and a transition lane (kind 3), then the transition that continues |

- `sfc_JumpToModify(jump, targetStep, int* oldKind, UINT64* oldTarget, s)` sets the target. VERIFIED V8.0 SP1.
- The jumps made by the SFC editor have the same structure: the step before the jump and the jumping transition are
  children of the jump object. The topology reader now lists them (before, they were hidden).
- Names: sfc_Step/TransitionAttributesSet as in the SFC docs (V8 layout).

### 15.3 Differences on CFC V9 (from the V9.0 SP7 fork; not re-verified here)

| Item | V8.0 SP1 | V9.0 SP7 |
|---|---|---|
| `iea_ParasGetV6_0` record, pin visible | int at +0x24C (+0x240 = S7_m_c) | byte at +0x240 |
| Step/transition attributes Set input | own layout (SFC docs 3.3) | the Get output from +8 (name +0, comment +0x11) |
| Language elements | `sfc_LEleGetV7_1` | `sfc_LEleGetV8_3` (V8.0 has no V8_3 export) |
| Pin value | `cfc_ParaValueSet` + `iea_ParaValueCheck` | `gl_ParaValueSet2(para, text, s)` |
| Pin-pin interconnection | `cfc_ParaConnectSet(sink, source, kind 1)` | `iea_ParaConnectSet(source, sink, kind 1)` |
| Block comment | `cfc_BlockCommSet` | `gl_ObjectCommentSet` (padded to 0x101, max 80) |
| Step after a step | (0,0,1,0) | (1,1,0,1) |

The reader selects the paths with the major file version of s7jdbmox.dll (800.x -> 8, 900.x -> 9). The variable
PCS7_CFC_MAJOR forces another version for tests: with 9 on the V8.0 SP1 DLL the SFC read gave the same result as the
V8 paths, and the V9 write paths (value, interconnection, symbol, new block, rename, comment, I/O count, SFC step)
passed a preview; the operations not covered on V9 are refused with an explanation. This tests the branching only,
not the V9 records. The SFC operations on V9 also call sfc_SequencesGet, sfc_VarPathCheck and gl_BlockTypeGet, which
the fork did not use. The CFC read path is unchanged for V10 (the previous V10 reader treated any non-zero code as
the end of an iterator; the shared reader checks the low 24 bits, which V10 sets on the last element as well).
