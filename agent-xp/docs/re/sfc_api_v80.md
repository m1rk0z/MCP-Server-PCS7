# s7jdbmox.dll (PCS 7 V8.0) - SFC API, static reverse engineering

Scope: read and write SFC charts through the undocumented C API of `s7jdbmox.dll` (CFC/SFC database,
PCS 7 V8.0, x86). Method: offline static disassembly only (capstone) of `s7jdbmox.dll` (API),
`s7jdbmsx.dll` (server, `srv_*`) and `s7jdotsx.dll` (`tms_*`/`rms_*`). Nothing was executed.
`s7jieaea.dll` is a resource-only DLL (no code, no exports) and gave no information.

Tags:

- **VERIFIED**: read directly from the disassembly (argument offset, type check, struct offset, call made).
- **GUESS**: meaning inferred (field names, units, enum values) but not proven by the code.

Addresses below are virtual addresses in the V8.0 binaries (image base 0x10000000).

---------------------------------------------------------------------------------------------------

## 0. Conventions

- `cdecl`. Every argument takes a 4-byte slot; a 64-bit ID takes two slots (lo, hi). Return value is a
  64-bit status in EDX:EAX; error id = low 24 bits (`rms_ErrorIdGet`). **VERIFIED**.
- The last argument is always `ushort session`. The session offset was found for every function with the
  idiom `mov reg,[ebp+N]; and reg,0xFFFF; cmp reg,0xFFFF` (table in section 9). `0xFFFF` = the function
  opens its own transaction and commits it on success. **VERIFIED**.
- `gl_TransactionBegin(ushort* outSession, ushort inSession)` always calls
  `srv_TransactionBegin(in, 2, out)` (mode 2 = write-capable). `gl_TransactionCommit(ushort s)`,
  `gl_TransactionAbort(ushort s)` call `srv_TransactionCommit/Abort`. **VERIFIED**.
  The session opened by the existing `CfcDb` reader is therefore already write-capable; aborting it rolls back
  every write. Read-only API functions open `tms_TransactionBegin(s,1,..)` only when called with 0xFFFF.
- **Never use 0xFFFF on write functions during tests**: it auto-commits.
- Iterators (`mode` 1 = first, 2 = next) return: 0 = element returned and more follow; `0xA6` = element
  returned and it is the last; `0x24` = nothing returned. Several SFC iterators also take an in/out 8-byte
  `cursor` that the caller must keep between calls (start with 0). **VERIFIED** (`sfc_SequencesGet`,
  `sfc_TopographyGet`, `sfc_LEleGetV7_1`).
- Objects are database records: `tms_ObjectRead(s,id,&ptr)` / `tms_ObjectWrite(s,id,&ptr)`; record WORD 0 is
  the object type. Record offsets below are tagged "rec+X"; API struct offsets are tagged "out+X"/"in+X".
- Strings are ANSI, NUL-terminated, fixed-size buffers. Most setters run `srv_Expand(buf, 0, size)` on the
  input (pads/terminates the buffer to `size`), so the buffer must really be that size.

### 0.1 Object type ids (VERIFIED: the type constant each `srv_*Create` passes to the internal creator
`sub_1008c5f0` in s7jdbmsx.dll)

| type | object | type | object |
|---|---|---|---|
| 0x01 | Condition (transition / trigger condition root) | 0x14 | Chart |
| 0x03 | SSeq (step sequence; the RUN sequence is reported as type 3) | 0x15 | Family |
| 0x04 | TSeq (transition sequence) | 0x16 | BlockType (FB/FC type) |
| 0x05 | SimSeq (simultaneous branch) | 0x17 | Block (instance in a chart) |
| 0x06 | SelSeq (alternative branch) | 0x18 | Transition |
| 0x07 | Loop | 0x1A | CFC chart body (replication) |
| 0x08 | AssignmentStatement | 0x1B | ProcGroup (runtime group) |
| 0x09 | (Boolean) Expression | 0x1C | SFC chart body (replication) |
| 0x0A | Comparison | 0x1D | Step |
| 0x0C | ParaType | 0x20 | CPU / S7 program |
| 0x0D | Para (block I/O) | 0x28 | TriggerOperand |
| 0x0E | PrimExpr (operand: reference or constant) | 0x48 | Jump |
| 0x11 | Action | 0x55 | SeqTrigger |
| 0x13 | GlobalVar | 0x56 | Sequence |

Note: 0x23 and 0xA5 appear in many compares but they are iterator status codes, not object types.

### 0.2 Containment (VERIFIED from the type checks of the insert functions)

```
Chart(0x14) --srv_ReplicationIdGet--> SFC body(0x1C)   (type re-checked: not 0x1C -> 0x5002C)
Block(0x17) --rec+0x1D8--> BlockType(0x16)              (SFC-instance / SFC-type path, gl_BlockTypeGet)
  Sequences (sfc_SequencesGet): record type 3 is reported as "RUN" (GUESS: legacy/body-level record),
  others are Sequence(0x56); srv_SfcBodyCreate itself creates a 0x56 sequence
    topology: Step(0x1D), Transition(0x18), SimSeq(5), SelSeq(6), Loop(7), Jump(0x48), SSeq/TSeq branches
    Step(0x1D) -> Action(0x11) [type 1/2/3] -> AssignmentStatement(8) -> PrimExpr(0xE) left, right
    Transition(0x18) / SeqTrigger(0x55) -> Condition(1) -> Expression(9) [nestable] -> Comparison(0xA)
                                                                     -> PrimExpr(0xE) left [, right]
```

---------------------------------------------------------------------------------------------------

## 1. Creating an SFC chart

### gl_ChartCreateV701 / gl_ChartCreate  (VERIFIED)

```c
uint64 gl_ChartCreateV701(uint64 cpuId, uint64 parentId, InChart* in, uint64* outChartId, ushort session);
uint64 gl_ChartCreate    (uint64 cpuId, uint64 parentId, InChart* in, uint64* outChartId, ushort session);
```

- `cpuId` must be type 0x20 (else 0x5002C). `parentId` type selects the case (byte table 0x100A10F4,
  VERIFIED): 0 (null id) -> parent = CPU; 0x10 (HierNode, hierarchy folder) or 0x20 (CPU) -> used as is;
  0x14 (Chart) -> chart-in-chart (`srv_RootChartIdGet`, level checks, error 0xE7 / 0x100BF); 0x1F ->
  `srv_RelatedCpuIdGet`; anything else -> 0x50028. For a plain top-level chart pass `(cpu, cpu)`.
- **There is no separate SFC create function: the chart kind is a field of `InChart`.**

`InChart` (size >= 0x234; zero it):

| off | type | meaning | tag |
|---|---|---|---|
| 0x000 | char[0x101] | chart name (only 0x16 bytes = 22 chars are copied). V701: empty string -> name generated from prefix "CFC"/"SFC" | VERIFIED |
| 0x101 | char[0x101] | comment (0x100 bytes copied) | VERIFIED offset, GUESS meaning |
| 0x202 | char[0x29] | third text field, 0x28 bytes copied (author or version) | GUESS |
| 0x22C | int32 | **kind: 1 = CFC, 2 = SFC**; anything else -> error 0x10051 | VERIFIED |
| 0x230 | uint16 | CFC only: sheet count X (written to chart rec+0x65; 0 -> 1) | VERIFIED offset, GUESS meaning |
| 0x232 | uint16 | CFC only: sheet count Y (rec+0x67) | same |

Evidence (gl_ChartCreateV701):
```
100a096f mov ecx,[ebp+0x18] ; mov edx,[ecx+0x22c] ; cmp ...,1 -> memcpy(name,"CFC",3) ; cmp ...,2 -> memcpy(name,"SFC",3)
100a0c52 call srv_ChartWithReplicationCreate(s, parent, cpu, &local{name,kind@+0x2c,comment@+0x3a,..}, outChartId, &newId, 1, 1, autoGroups)
```
In s7jdbmsx `srv_ChartWithReplicationCreate` (kind 2 branch, 0x1003ed90..ee0b) resets the record as SFC and,
because the API passes 1 in the 8th slot, calls `srv_SfcBodyCreate(s, sfc, sfc, &seq)`, which calls
`srv_SeqCreate(...,0,2,...)` and `srv_ConditionRUNEqualTRUECreate`: **a new SFC already contains the RUN
sequence with a START step (rec+0x1A2 = 0), one transition and an END step (rec+0x1A2 = 1)**. VERIFIED by
code path; the exact initial content should be confirmed by reading it back.

Getting the SFC body id: the SFC functions accept the chart id directly; for type 0x14 they call
`srv_ReplicationIdGet` and require the result to be type 0x1C (VERIFIED: `sfc_SequencesGet` jump table
0x101C733E, entry for 0x14 -> 0x101C6FB0 -> `srv_ReplicationIdGet` -> `cmp type,0x1C` else 0x5002C).
A CFC chart therefore fails cleanly with 0x5002C. Type 0x17 (block) follows rec+0x1D8 (its BlockType).

**Side effect outside the DB transaction (VERIFIED call, effect GUESS):** after creation the function calls
`s7jdispx!IsSupported(cpu,"OES_ObjectCreate")` and `s7jdispx!OES_ObjectCreate(rms_AppWindowGet(), ...)`
(0x100A0E9E..0x100A0EED), i.e. it notifies the engineering system (SIMATIC Manager / OS objects).
`gl_TransactionAbort` may not undo that part.

---------------------------------------------------------------------------------------------------

## 2. Reading the structure

### 2.1 sfc_SequencesGet  (VERIFIED)

```c
uint64 sfc_SequencesGet(int mode, uint64 chartOrSfcId, int* outKind, OutSequence* out,
                        uint64* outSeqId, uint64* cursor, ushort session);
```
Parent (jump table 0x101C733E, index type-0x14): chart 0x14 (-> `srv_ReplicationIdGet`, must give 0x1C,
else 0x5002C), BlockType 0x16 or SFC body 0x1C (used directly), block 0x17 (-> rec+0x1D8); others 0x5002C.
Iterates link 7 with a filter.
`*outKind` is always 9. `out` is cleared with `memset(out,0,0x6A)`.

`OutSequence` (0x6A bytes):

| off | type | meaning | tag |
|---|---|---|---|
| 0x00 | char[0x17] | name (rec+0x114, 0x16 bytes); "RUN" for the SSeq(3) record | VERIFIED |
| 0x17 | char[0x51] | comment (rec+0x140, 0x50 bytes) | VERIFIED offset |
| 0x68 | byte | rec+0x113 (1 for RUN) | VERIFIED offset, meaning unknown |
| 0x69 | byte | priority (rec+0x112, set by `sfc_SequencePrioritySet`, 1..255) | VERIFIED |

### 2.2 sfc_SequenceAttributesGet  (VERIFIED)
```c
uint64 sfc_SequenceAttributesGet(uint64 seqId, OutSequence* out /*0x6A*/, ushort session);
```
Same layout as above (`srv_SSeqId2SeqId` is applied first, so an SSeq id is accepted).

### 2.3 sfc_TopographyGet  (VERIFIED)

```c
uint64 sfc_TopographyGet(int mode, uint64 parentId, int* outKind, OutTopo* out /*0x398*/,
                         uint64* cursor, ushort session);
```
`parentId` (table 0x101C837F): sequence (0x56/3), branch (SimSeq/SelSeq/Loop/SSeq/TSeq), SFC body 0x1C,
BlockType 0x16, chart 0x14 (-> `srv_ReplicationIdGet`, must be 0x1C) or block 0x17 (-> rec+0x1D8);
step/transition as parent -> 0x100C9. Iterates link 7 = direct children in order. Use recursion on branch kinds to walk a tree.

`*outKind` from the child type (table 0x101C83FB):

| outKind | child type | | outKind | child type |
|---|---|---|---|---|
| 0 | Step 0x1D | | 5 | SimSeq 5 |
| 1 | Transition 0x18 | | 6 | SelSeq 6 |
| 2 | SSeq 3 | | 7 | Jump 0x48 |
| 3 | TSeq 4 | | 9 | Sequence 0x56 |
| 4 | Loop 7 | | | |

`OutTopo` common: out+0x00 uint64 id. Kind-specific (all VERIFIED offsets):

Step (kind 0):

| off | type | source | meaning |
|---|---|---|---|
| 0x08 | int32 | | 1 if the step has actions or supervision/op-confirmation set (GUESS: "programmed" flag) |
| 0x10 | char[0x11] | rec+0xE0 (0x10) | name; if empty: START text (kind 0), END text (kind 1) or the number |
| 0x21 | char[0x51] | rec+0x100 (0x50) | comment |
| 0x72 | uint16 | rec+0x1A0 | step number |
| 0x74 | int32 | rec+0x1A2 (byte) | step kind: 0 = START, 1 = END, 2 = normal (GUESS from default names + `srv_SfcBodyCreate`) |
| 0x7C | int32 | rec+0x1A6 | supervision time (`gl_StepSupervisionTimeSet`); unit GUESS ms |
| 0x80 | int32 | rec+0x1AA (byte) | operator confirmation (`gl_StepOperatorConfirmationSet`) |
| 0x84 | int32 | rec+0x1AB (byte) | unknown flag (written by `sfc_StepAttributesSet` in+0x6C) |
| 0x88 | char[0x32] | rec+0x1AC | unknown text 50 chars (in+0x70) |
| 0xBC | uint16 | rec+0x1DE | unknown (in+0xA4) |
| 0xBE | char[0x202] | var string (`srv_VarStringGet`, len rec+0xDE) | WinCC text, GUESS "OS comment" |
| 0x2C0 | int32 | rec+0xD2 | minimum run time (`gl_StepMinRunTimeSet`) |
| 0x2C4 | int32 | rec+0xCB | step text present / count |
| 0x2C8 | char[] | `srv_StepTextGet` | step text (up to the 0x398 end) |

Transition (kind 1):

| off | type | source | meaning |
|---|---|---|---|
| 0x08 | int32 | | 1 if the transition has a condition (link 7 not empty) |
| 0x10 | char[0x11] | rec+0xEE | name (empty -> number) |
| 0x21 | char[0x51] | rec+0x10E | comment |
| 0x72 | uint16 | rec+0x1AE | number |
| 0x74 | int32 | rec+0x1B3 (byte) | unknown flag |
| 0x78 | char[0x32] | rec+0x1B4 | unknown text |
| 0xAC | uint16 | rec+0x1E6 | unknown |

Jump (kind 7): out+0x08 uint64 = jump target (link 0x18 parent). out+0x10 = target class (0 for a step;
4 or 5 for Loop/SimSeq targets - exact pairing not decoded). If the target is a step: out+0x14 name[0x11],
out+0x26 number, out+0x28 kind, out+0x2C rec+0x1AB, out+0x30 char[0x32], out+0x64 rec+0x1DE.
Other kinds: only out+0 is filled.

### 2.4 sfc_StepAttributesGet / sfc_TransitionAttributesGet  (VERIFIED)

```c
uint64 sfc_StepAttributesGet      (uint64 stepId,       OutStep* out,       ushort session);
uint64 sfc_TransitionAttributesGet(uint64 transitionId, OutTransition* out, ushort session);
```
`OutStep` (same fields as the step part of `OutTopo` shifted by -8):
0x00 int flag, 0x08 name[0x11], 0x19 comment[0x51], 0x6A number u16, 0x6C kind i32, 0x74 supervision i32,
0x78 opConfirm i32, 0x7C rec+0x1AB, 0x80 char[0x32], 0xB4 u16 rec+0x1DE, 0xB6 var string[0x202],
0x2B8 min run time i32, 0x2BC step text. Allocate >= 0x400.

`OutTransition`: 0x00 int hasCondition, 0x08 name[0x11], 0x19 comment[0x51], 0x6A number u16,
0x6C int rec+0x1B3, 0x70 char[0x32] rec+0x1B4, 0xA4 u16 rec+0x1E6. Allocate >= 0x100.

### 2.5 sfc_LEleGetV7_1 (language elements: actions, statements, conditions)  (VERIFIED)

```c
uint64 sfc_LEleGetV7_1(int mode, uint64 instanceCtx, uint64 parentId, int resolveExtern,
                       int* outKind, OutLEle* out /*0x418*/, uint64* cursor, int textLang,
                       ushort session);
```
- `parentId`: Step 0x1D, Transition 0x18, SeqTrigger 0x55, Action 0x11, AssignmentStatement 8,
  Condition 1, Expression 9, Comparison 0xA (link 7 children); also sequence 0x56/3, BlockType 0x16,
  chart 0x14 (-> `srv_ReplicationIdGet`, must be 0x1C) and block 0x17 (-> rec+0x1D8) (table 0x101DF1C3).
- `instanceCtx` (0 = none) and `resolveExtern` (1 with an SFC-instance block 0x17 in `instanceCtx` makes it
  report the external connection of an SFC instance): GUESS, pass 0, 0.
- `textLang`: passed to `srv_OsCommentGenerateV7_1`; GUESS language id, pass 0.
- Older variants: `sfc_LEleGet`/`V5_1` (session @0x24), `V6_0`/`V7_0` (session @0x2C) - not decoded.

`*outKind` from the child type (table 0x101DF235):

| outKind | child | filled fields (VERIFIED) |
|---|---|---|
| 0 | Action 0x11 | out+0 id, out+8 action type (rec+0x77: 1/2/3 = step init/processing/termination GUESS names, 4..6 see 3.4) |
| 1 | AssignmentStatement 8 | out+0 id, out+8 rec+0x37 (flag from in+0x460), generated OS comment texts at out+0x0C and out+0x20D, out+0x410 = 1 |
| 2 | PrimExpr 0xE | see below |
| 3 | Condition 1 | out+0 id |
| 4 | Expression 9 | out+0 id, out+8 operator rec+0x2E, out+0x0C rec+0x2F (GUESS negation) |
| 5 | Comparison 0xA | out+0 id, out+8 operator rec+0x36, out+0x0C rec+0x37, out+0x10 OS comment (var string), copy at out+0x211, out+0x414 |

PrimExpr (kind 2):

| off | type | meaning |
|---|---|---|
| 0x00 | uint64 | id |
| 0x08 | int32 | operand kind (rec+0xAC), see 4.2; 4 = constant |
| 0x0C | int32 | 1 = unresolved textual reference, or an access flag of the referenced I/O (GUESS) |
| 0x10 | char[0x200] | text: for kind 4 the value ("TRUE"/"FALSE", enum text, number); otherwise the path built by `srv_VarPathGet` (format in 4.1) or the textual reference |
| 0x214 | int32 | data type code (`srv_DataTypeCodeGet`) |
| 0x218 | uint16 | data type extra (e.g. string length, GUESS) |
| 0x21C | int32 | 1 = the referenced object lives in another CPU |
| 0x220 | uint64 | that CPU id |

### 2.6 sfc_PrimExprAttributesGetV7_1  (VERIFIED shape)
```c
uint64 sfc_PrimExprAttributesGetV7_1(uint64 primExprId, uint64 instanceCtx, int resolveExtern,
                                     char* outText /*0x208*/, ushort session);
```
Returns only the operand text (path or value). Older: `sfc_PrimExprAttributesGet`/`V6_0` (3 slots + session),
`V6_1` (5 slots).

### 2.7 Lookups by name  (VERIFIED)
```c
uint64 gl_SfcSequenceIdGet(uint64 chartOrSfcId, char* seqName, uint64* outSeqId, ushort s);
uint64 gl_StepIdGet       (uint64 sequenceId /*0x56*/, char* stepName, uint64* outStepId, ushort s);   // link 2 = all steps
uint64 gl_TransitionIdGet (uint64 sequenceId, char* transName, uint64* outId, ushort s);
uint64 gl_StepNumberGet   (uint64 stepId, void* outNumber, ushort s);        // out type GUESS uint16*
uint64 gl_TransitionNumberGet(uint64 transitionId, void* outNumber, ushort s);
uint64 gl_ChartIdGet      (uint64 cpuOrParentId, char* chartName, uint64* outChartId, ushort s);  // slots VERIFIED, arg meaning GUESS
uint64 gl_BlockIdGet      (uint64 chartId, char* blockName /*0x17*/, uint64* outBlockId, ushort s);
uint64 gl_ParaIdGet       (uint64 blockId, char* ioName /*0x101*/, uint64* outParaId, ushort s);
uint64 gl_BlockTypeGet    (uint64 blockId, uint64* outBlockTypeId, ushort s);   // block rec+0x1D8
uint64 gl_BlockTypeIdGetV6_0(uint64 anyIdInCpu, char* typeName /*0x19*/, uint64* outTypeId, ushort s);
```
Note: `gl_StepIdGet` checks the type 0x56; whether the RUN SSeq(3) id is accepted was not confirmed (GUESS:
use `gl_SfcSequenceIdGet(chart,"RUN",...)` or walk `sfc_TopographyGet`).

---------------------------------------------------------------------------------------------------

## 3. Writing

**Important quirk (VERIFIED in raw bytes for TopoEleInsert, ActionInsert, AssignmentStatementInsert,
ConditionInsert, BooleanExpressionInsert, ComparisonInsert):** the `uint64* out` parameter of the insert
functions receives the *anchor* id (predecessor / parent passed in), **not** the id of the created element;
the new id stays in a local variable. Example `sfc_ActionInsert` 0x101E7DBB:
`mov ecx,[ebp+0x14]; mov edx,[ebp-0x2C]; mov [ecx],edx` where `[ebp-0x2C]` is the insert position and the
new action is in `[ebp-0x20]`. After every insert, re-read the parent (`sfc_TopographyGet` /
`sfc_LEleGetV7_1`) and take the element that follows the anchor.

### 3.1 Sequences  (VERIFIED)
```c
uint64 sfc_SequenceInsert(uint64 chartOrSfcId, uint64 insertAfter, uint64* outSeqId, ushort s);
uint64 sfc_SequencePrioritySet(uint64 seqId, int priority /*1..255, low byte*/, ushort s);
uint64 sfc_SequenceDelete(uint64 seqId, ushort s);
```
`insertAfter`: the chart/SFC itself (type 0x14/0x16) for the first position, or an existing sequence
(0x56/3) of the same SFC. Calls `srv_SfcBodyCreate(s, sfc, after, outSeqId)` (new sequence with START,
transition, END; `outSeqId` here IS written by the server). Priority -> rec+0x112.

### 3.2 Topology: sfc_TopoEleInsert  (VERIFIED)
```c
uint64 sfc_TopoEleInsert(uint64 sequenceId, uint64 afterElem,
                         int kindA, ushort branchesA, int kindB, ushort branchesB,
                         uint64* outAnchor, ushort* outCount, ushort repeat, ushort session);
```
- Element kinds: **0 = Step, 1 = Transition, 4 = Loop, 5 = SimSeq (simultaneous), 6 = SelSeq
  (alternative), 7 = Jump**; 2, 3 invalid (error 0x503E5). `branchesX` = branch count for 4/5/6.
- The pair must mix a step-like kind {0,4,5,7} with a transition-like kind {1,6} (else 0x503E5).
- Order is chosen automatically from `afterElem`'s type (table 0x101CF472): after Step/Jump/Loop/SimSeq/TSeq
  the transition-like kind is created first; after Transition/SelSeq/SSeq/Sequence the step-like one first.
- `afterElem` must belong to `sequenceId` (else 0x100C9); after an END step (rec+0x1A2 = 1) -> 0x100CA;
  a top-level Sequence id as `afterElem` -> error (use the START step).
- The pair is created `repeat` times; `*outCount = 2*repeat`; `*outAnchor = afterElem`.
- Calls `srv_StepCreate/TransitionCreate/LoopCreate/SimSeqCreate/SelSeqCreate/JumpCreate`
  (0x101CEDC1..0x101CF20C).

Example: insert a step after START in RUN: `sfc_TopoEleInsert(run, startStep, 0, 0, 1, 0, &a, &n, 1, s)`
gives START -> Tnew -> Snew -> (old T1) -> END.

Other topology functions (not decoded; session offsets in section 9): `sfc_TopoEleDelete`,
`sfc_TopoEleMove`, `sfc_TopoEleCopy`, `sfc_TopoEleEnclose`, `sfc_TopoEleReplace[2]`, `sfc_JumpToModify`,
`sfc_JumpOrderChange`, `sfc_SequenceExpand/Reduce`.

### 3.3 Step / transition properties

```c
uint64 sfc_StepAttributesSet      (uint64 stepId,       InStep* in,       ushort s);   // VERIFIED
uint64 sfc_TransitionAttributesSet(uint64 transitionId, InTransition* in, ushort s);   // VERIFIED
uint64 gl_StepSupervisionTimeSet     (uint64 stepId, int value, int flag, ushort s);   // rec+0x1A6
uint64 gl_StepMinRunTimeSet          (uint64 stepId, int value, int flag, ushort s);   // rec+0xD2
uint64 gl_StepOperatorConfirmationSet(uint64 stepId, int value /*low byte*/, int flag, ushort s); // rec+0x1AA
```
The three `gl_Step*Set`: type must be 0x1D (else 0x5002E). `flag != 0` increments a change counter
(rec+0xCF / 0xD0 / 0xD1) and passes 0 to `srv_TimestampUpdate`; `flag == 0` calls
`srv_SimMapping(...,3,{6|5|7})`. `sfc_StepAttributesSet` always takes the same `srv_SimMapping` path,
so **flag = 0 is the normal offline-engineering path** (VERIFIED equivalence); flag != 0 is GUESS
"online/test-mode change". Time unit GUESS ms (PCS 7 TIME).

`sfc_StepAttributesSet` overwrites every field below. Read with `sfc_StepAttributesGet` first and copy
**field by field** (`InStep` is not `OutStep` with one shift: name/comment are at Out-8, the fields from the
supervision time on are at Out-0x10, and `InStep` has no number/kind):

| in off | type | -> record | meaning |
|---|---|---|---|
| 0x000 | char[0x11] | rec+0xE0 | name (16 chars). Checked by `srv_NameCheck(type 0x1D)` and unique in the SFC (0x10020). Equal to the default START/END text or the number -> stored empty |
| 0x011 | char[0x51] | rec+0x100 | comment (80 chars) |
| 0x064 | int32 | rec+0x1A6 | supervision time (SimMapping 5) |
| 0x068 | byte (int slot) | rec+0x1AA | operator confirmation (SimMapping 7) |
| 0x06C | byte (int slot) | rec+0x1AB | unknown |
| 0x070 | char[0x33] | rec+0x1AC | unknown text (50) |
| 0x0A4 | uint16 | rec+0x1DE | unknown |
| 0x0A6 | char[0x202] | var string | WinCC text (GUESS OS comment), `srv_VarStringSet` |
| 0x2A8 | int32 | rec+0xD2 | minimum run time (SimMapping 6) |
| 0x2AC | char[] | step text | `srv_StepTextUpdate` (length GUESS <= 0xD0) |

`InTransition`: 0x00 name[0x11] (rec+0xEE; equal to the number -> stored empty), 0x11 comment[0x51]
(rec+0x10E), 0x64 byte rec+0x1B3, 0x68 char[0x33] rec+0x1B4, 0x9C uint16 rec+0x1E6. Size >= 0xA0.

### 3.4 Actions  (VERIFIED)
```c
uint64 sfc_ActionInsert(uint64 parentId, int actionType, uint64* outAnchor,
                        uint32 unused0, uint32 unused1, uint32 unused2, ushort session);
```
- `parentId`: Step 0x1D or Sequence 0x56 (or chart/SFC -> SFC body 0x1C). Slots 0x18..0x20 are never read
  (pass 0); the session is at [ebp+0x24].
- `actionType` -> rec+0x77. For steps 1, 2, 3 are kept in this order (initialization, processing,
  termination - GUESS names, VERIFIED ordering) and a type can exist only once per parent (else 0x503E5).
  5/6 are ordered the same way under sequences/triggers; 4 links the action to the SFC body
  (`srv_TopoEleSfcGet` + `tms_PcLinkInsert(link 4)`). GUESS: 4..6 = SFC/sequence-level actions.

### 3.5 Assignment statements  (VERIFIED)
```c
uint64 sfc_AssignmentStatementInsert(uint64 actionId, uint64 insertAfter, InStatement* in,
                                     uint64* outAnchor, ushort session);
```
`actionId` must be type 0x11 (else 0x100C9). `insertAfter` = the action itself (first position) or an
existing statement (type 8) (else 0x100CA). `InStatement` = left `InOperand` at 0x000 + right `InOperand`
at 0x230 + `int flag` at 0x460 (-> rec+0x37). Left and right data type codes must be equal (0x10056).
Sequence: `srv_AssignStateCreate` -> `srv_PrimExprCreate` (left) -> `srv_SfcAccess` (left reference) ->
`srv_PrimExprCreate` (right) -> `srv_SfcAccess` or, for a constant, `srv_ValueToIecConvert` + `srv_ValueSet`.

### 3.6 Conditions  (VERIFIED)
```c
uint64 sfc_ConditionInsert        (uint64 transitionOrTrigger /*0x18|0x55*/, uint64* outAnchor, ushort s);
uint64 sfc_BooleanExpressionInsert(uint64 parent /*Condition 1 | Expression 9*/, uint64 insertAfter /*1|9*/,
                                   InBoolOp* in, uint64* outAnchor, ushort s);
uint64 sfc_ComparisonInsert       (uint64 expressionId /*9*/, uint64 insertAfter /*9|0xA*/,
                                   InComparison* in, uint64* outAnchor, ushort s);
uint64 sfc_ComparisonAttributesSet(uint64 comparisonId /*0xA*/, char* osComment /*0x201*/, ushort s);
```
- `InBoolOp`: int at 0x00 -> rec+0x2E (operator), int at 0x04 -> rec+0x2F. GUESS: operator AND/OR,
  0x04 = negation; read an existing condition with `sfc_LEleGetV7_1` (kind 4) to get the codes.
- `InComparison`: same layout as `InStatement`; int at 0x460 -> rec+0x36 = comparison operator, byte at 0x464
  -> rec+0x37. Operator codes (VERIFIED: s7jdbmsx `srv_OsCommentGenerateV7_1` 0x100ACDB6, switch on
  rec+0x36 - 2 selecting the strings at 0x100ACDF6..0x100AD060):

  | rec+0x36 | 1 | 2 | 3 | 4 | 5 | 6 | 7 |
  |---|---|---|---|---|---|---|---|
  | operator | single operand | `>` | `>=` | `=` | `<>` | `<` | `<=` |

  Operator 1: the data type check and the right operand are skipped (0x101E99F2, 0x101EA556). Assignments
  are rendered with code 4 as `:=`.
- Tree: Condition (1) -> Expression (9) -> Comparison (0xA) -> PrimExpr; expressions can nest.
- `sfc_ComparisonAttributesSet` only sets the comparison OS comment (var string, length at rec+0x34).

### 3.7 Others seen (not decoded)
`sfc_ConstantSet(uint64 primExprId, char* value, ushort s)` (type 0xE, `srv_ValueSet`),
`sfc_LEleDelete` (session @0x20), `sfc_StepProgramUpdate[V6_0]` / `sfc_TransitionConditionUpdate[V6_0]`
(replace the whole program from another object via `srv_LEleDeepDelete` + copy, GUESS; not needed for
building), `sfc_Sfc*Set` (chart-level options, 2 args + session), `sfc_OsRelevanceFlagsSet`,
`sfc_OsCommentsReset`, `sfc_TriggerGet` / `sfc_TriggerAttributesGet/Set` / `sfc_TriggerConditionUpdate`
(sequence start conditions, SeqTrigger 0x55), `sfc_JumpToModify` (needed to set the target after inserting a
Jump, kind 7), `sfc_KindOfSfcGet`, `sfc_SfcAttributesGet[V6_0|V6_2]`.

---------------------------------------------------------------------------------------------------

## 4. Operands

### 4.1 Path text format (VERIFIED, `srv_VarPathGet` in s7jdbmsx)
Chart segments joined with `\`, then `.` + block name + `.` + I/O name, struct members appended with `.`:
`Chart\Block.IO` or `Chart\Block.IO.Member`. Same format as the CFC sink paths already used in `CfcDb.cs`
(`{chart}\{block}.{io}`). Constants are plain text (`TRUE`, `FALSE`, numbers, enum text).

### 4.2 sfc_VarPathCheck - resolve a text into operand data  (VERIFIED)
```c
uint64 sfc_VarPathCheck(uint64 contextId, char* text, int dataTypeCode, ushort dataTypeExtra,
                        OutVarPath* out /*0x218*/, ushort session);
```
`contextId`: the action/condition/... being edited (or SFC); it locates the SFC (`srv_LEleTopoEleGet`,
`srv_TopoEleSfcGet`). Path -> `srv_VarPath2ObjectId`; if it is not a path, the text is converted as a constant
with the given data type (`srv_TextToIecConvert`), or as a quoted string when `dataTypeCode` is 0x21..0x40.

`OutVarPath`: 0x000 int dataTypeCode, 0x004 uint16 extra, 0x008 uint64 resolved object id (para),
0x010 int operand kind, 0x014 char[0x201] normalized text, 0x216 uint16.

Operand kind written at out+0x10 by owner type of the resolved object (VERIFIED, 0x101E06CD):

| kind | owner | meaning (GUESS wording) |
|---|---|---|
| 0 | Block 0x17 | CFC block I/O `Chart\Block.IO` |
| 1 | GlobalVar 0x13 | shared/global variable |
| 2 | ProcGroup 0x1B | runtime group I/O |
| 3 | own SFC 0x1C | I/O of this SFC |
| 4 | - | constant |
| 5 | CFC chart 0x1A | chart interface I/O |
| 6 | other SFC 0x1C | I/O of another SFC |
| 7 | BlockType 0x16 | block-type I/O |

### 4.3 InOperand (0x230 bytes) used by AssignmentStatementInsert / ComparisonInsert  (VERIFIED offsets)

| off | type | meaning |
|---|---|---|
| 0x000 | int32 | kind (same numbering as 4.2; 0..4 accepted, 5 -> error 0x503FD, >5 skipped) |
| 0x004 | char[0x101] | kind 0: **chart name**; kind 1: global var name (0x34); kinds 2/3: first name (0x17); kind 4: constant text |
| 0x01B | char[0x19] | kinds 2/3: second name (overlaps the field above) |
| 0x105 | char[0x17] | kind 0: block name (22 chars) |
| 0x11C | char[0x101] | kind 0: **I/O name** (srv_SfcAccess copies 0x18 bytes for `srv_ParaIdGet`; struct members GUESS `IO.Member`) |
| 0x220 | int32 | data type code (from `sfc_VarPathCheck` out+0) |
| 0x224 | uint16 | data type extra, used only when 0x21 <= code <= 0x40 (from out+4) |
| 0x228 | uint64 | kind 0: **must be a BlockType (0x16) id** (else 0x50022) -> use `gl_BlockTypeGet(blockId)` |

Kind-0 triple order is chart @+0x004, block @+0x105, I/O @+0x11C (VERIFIED in s7jdbmsx `srv_SfcAccess`
kind-0 branch: `memcpy(buf, text+0, 0x100)` -> `srv_CfcIdGet` at 0x1006184E; `memcpy(buf, text+0x101, 0x16)`
-> `srv_BlockIdGet` at 0x10061914; `memcpy(buf, text+0x118, 0x18)` -> `srv_ParaIdGet` at 0x10061C2D; `text` =
InOperand+4). Note this is NOT the order of the `OutPath` of `iea_ConnectedParaPathGetV6_1` (io, block, chart).
`srv_SfcAccess` resolves chart -> block -> I/O by name and **creates the block from the block type
id if it does not exist** (`srv_ObjectNameGenerate(0x17)` + `srv_BlockCreate`); other branches of the same
function also call `srv_ChartWithReplicationCreate` (0x10060F11, 0x10062167) - GUESS that this is why the
type id is mandatory. For kinds 0..3 the name is validated first by `srv_VarNameCheck` (kind 1 text is replaced
by the normalized name).

> **WARNING:** a misspelled chart or block name in an operand may silently CREATE a chart/block instead of
> failing. Always pre-resolve the operand with `gl_ChartIdGet` / `gl_BlockIdGet` / `gl_ParaIdGet` (or
> `sfc_VarPathCheck`) and abort if any lookup fails, before calling an insert function.

---------------------------------------------------------------------------------------------------

## 5. Minimal test sequence (on a COPY of a project; never on a plant project)

Read first (existing SFC):
1. `gl_RegisterApp`, `gl_TaskConnect`, `gl_TransactionBegin(&s, 0xFFFF)`; `gl_ProjectIdGet`, `gl_CpusGet`,
   `gl_ChartsGet` (as in `CfcDb.cs`).
2. For each chart: `sfc_SequencesGet(mode, chart, &k, seq, &seqId, &cur, s)`. For a chart id the function
   calls `srv_ReplicationIdGet` and requires type 0x1C, so a CFC chart returns 0x5002C (VERIFIED): this tells
   SFC from CFC.
3. For each sequence: `sfc_TopographyGet` recursively; for steps/transitions `sfc_StepAttributesGet` /
   `sfc_TransitionAttributesGet`.
4. For each step/transition: `sfc_LEleGetV7_1(mode, 0, id, 0, &k, buf, &cur, 0, s)` recursively
   (action -> statements -> PrimExpr; condition -> expression -> comparison -> PrimExpr). Record the operator
   codes and data type codes found (they settle the GUESS items).
5. `gl_TransactionAbort(s)`.

Reference dump (before any write): in the SFC editor, on the project copy, make one SFC by hand with one
extra step (an initialization action with one assignment `Chart\Block.IO := TRUE`) and one transition
(condition with one comparison). Dump it with the read sequence above and keep the dump: it gives the real
tree shape of a condition (Condition -> Expression -> Comparison), the boolean operator codes (rec+0x2E /
0x2F), the action type codes and the data type codes. Build the write tests as a mirror of that dump.

Write test A (existing hand-made SFC, DB-only changes, explicit session, always aborted):
1. `gl_TransactionBegin(&s, 0xFFFF)`.
2. `sfc_SequencesGet(1, chart, ...)` -> RUN id; `sfc_TopographyGet(RUN)` -> START step (kind 0, out+0x74 = 0).
3. `sfc_TopoEleInsert(RUN, start, 0,0, 1,0, &a, &n, 1, s)`; re-read topography -> `Tnew`, `Snew`.
4. `sfc_StepAttributesGet(Snew)` -> copy field by field to `InStep`, set name "S_TEST", comment;
   `sfc_StepAttributesSet`. `gl_StepSupervisionTimeSet(Snew, 5000, 0, s)`.
5. `sfc_ActionInsert(Snew, <type from dump>, &a, 0,0,0, s)`; `sfc_LEleGetV7_1(Snew)` -> new action id.
6. Pre-resolve the operand: `gl_ChartIdGet`, `gl_BlockIdGet`, `gl_ParaIdGet` must all succeed (see WARNING
   in 4.3). Left: `sfc_VarPathCheck(action, "Chart\\Block.IO", 0,0, &vp, s)`; right:
   `sfc_VarPathCheck(action, "TRUE", vp.dataType, vp.extra, &vc, s)`. Fill `InStatement` (left kind 0:
   chart @+4, block @+0x105, IO @+0x11C, type code, `gl_BlockTypeGet(block)` @+0x228; right kind 4 + "TRUE" +
   same type code). `sfc_AssignmentStatementInsert(action, action, &in, &a, s)`.
7. Condition: first check `OutTransition`+0 / `sfc_LEleGetV7_1(Tnew)` - a new transition may already have a
   condition. Only if empty: `sfc_ConditionInsert(Tnew, &a, s)`, then mirror the dump:
   `sfc_BooleanExpressionInsert(cond, cond, &op, &a, s)`, `sfc_ComparisonInsert(expr, expr, &cmp, &a, s)`,
   re-reading after each insert to get the new id.
8. Read everything back, compare with the reference dump, then `gl_TransactionAbort(s)`.

Write test B (only after A works; on a disposable project copy): `InChart{name="SFC_TEST", kind=2}`,
`gl_ChartCreateV701(cpu, cpu, &in, &chart, s)`, read back RUN/START/T/END, then abort and check in SIMATIC
Manager whether the `OES_ObjectCreate` side effect left anything behind. Commit only in a later, reviewed step.

Every status: check `(rc & 0xFFFFFF) != 0`. Known codes seen here: 0x100C9 / 0x100CA wrong parent / position,
0x5002C..0x5002F wrong object type, 0x503E5 inconsistent data or invalid kind, 0x10056 type mismatch,
0x10020 name not unique, 0x1000A/0x1000B/0x1008D invalid name, 0x50022 operand id has the wrong type,
0x503FD operand kind not allowed.

---------------------------------------------------------------------------------------------------

## 6. Solid vs guessed (summary)

VERIFIED prototypes (argument count, order, types, out struct offsets): `gl_ChartCreate[V701]` (+ kind field),
`gl_Transaction*`, `sfc_SequencesGet`, `sfc_SequenceAttributesGet`, `sfc_SequenceInsert`,
`sfc_SequencePrioritySet`, `sfc_TopographyGet`, `sfc_TopoEleInsert`, `sfc_StepAttributesGet/Set`,
`sfc_TransitionAttributesGet/Set`, `gl_StepSupervisionTimeSet`, `gl_StepMinRunTimeSet`,
`gl_StepOperatorConfirmationSet`, `sfc_LEleGetV7_1`, `sfc_PrimExprAttributesGetV7_1` (shape),
`sfc_ActionInsert`, `sfc_AssignmentStatementInsert`, `sfc_ConditionInsert`, `sfc_BooleanExpressionInsert`,
`sfc_ComparisonInsert`, `sfc_ComparisonAttributesSet`, `sfc_VarPathCheck`, `gl_StepIdGet`,
`gl_SfcSequenceIdGet`, `gl_BlockIdGet`, `gl_ParaIdGet`, `gl_BlockTypeGet`, `gl_BlockTypeIdGetV6_0`.

Also VERIFIED: comparison operator codes 1..7 (section 3.6), object type ids, chart kind field.

GUESS: action type names, boolean operator codes (rec+0x2E/0x2F), data type code values, time units, the `flag` of `gl_Step*Set`, the meaning of rec+0x1AB / 0x1AC / 0x1DE (step) and
0x1B3 / 0x1B4 / 0x1E6 (transition), `instanceCtx`/`resolveExtern`/`textLang` of the V7_1 readers, InChart+0x202,
operand kinds 2/3 field split, the exact initial content of a new SFC (START-T-END expected).

---------------------------------------------------------------------------------------------------

## 7. C# P/Invoke draft (same style as CfcDb.cs: byte buffers + explicit offsets)

```csharp
internal static unsafe class SfcApi
{
    private const string Dll = "s7jdbmox.dll";
    private const CallingConvention C = CallingConvention.Cdecl;

    // transactions
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_TransactionBegin(ushort* session, ushort inSession);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_TransactionCommit(ushort session);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_TransactionAbort(ushort session);

    // chart creation (InChart: name@0 [0x101], comment@0x101 [0x101], text@0x202 [0x29], kind@0x22C int (1 CFC, 2 SFC))
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_ChartCreateV701(ulong cpu, ulong parent, byte* inChart, ulong* chart, ushort s);

    // read
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_SequencesGet(int mode, ulong chartOrSfc, int* kind, byte* outSeq /*0x6A*/, ulong* seq, ulong* cursor, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_SequenceAttributesGet(ulong seq, byte* outSeq /*0x6A*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TopographyGet(int mode, ulong parent, int* kind, byte* outTopo /*0x398*/, ulong* cursor, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_StepAttributesGet(ulong step, byte* outStep /*>=0x400*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TransitionAttributesGet(ulong trans, byte* outTrans /*>=0x100*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_LEleGetV7_1(int mode, ulong instanceCtx, ulong parent, int resolveExtern, int* kind, byte* outLEle /*0x418*/, ulong* cursor, int textLang, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_PrimExprAttributesGetV7_1(ulong primExpr, ulong instanceCtx, int resolveExtern, byte* outText /*0x208*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_VarPathCheck(ulong context, byte* text, int dataType, ushort dataTypeExtra, byte* outVarPath /*0x218*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_SfcSequenceIdGet(ulong chartOrSfc, byte* name, ulong* seq, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepIdGet(ulong seq, byte* name, ulong* step, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_TransitionIdGet(ulong seq, byte* name, ulong* trans, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_BlockIdGet(ulong chart, byte* name, ulong* block, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_BlockTypeGet(ulong block, ulong* blockType, ushort s);

    // write: structure
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_SequenceInsert(ulong chartOrSfc, ulong after, ulong* seq, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_SequencePrioritySet(ulong seq, int prio, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TopoEleInsert(ulong seq, ulong after, int kindA, ushort branchesA, int kindB, ushort branchesB, ulong* anchor, ushort* count, ushort repeat, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_StepAttributesSet(ulong step, byte* inStep /*>=0x400*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_TransitionAttributesSet(ulong trans, byte* inTrans /*>=0xA0*/, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepSupervisionTimeSet(ulong step, int value, int flag, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepMinRunTimeSet(ulong step, int value, int flag, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong gl_StepOperatorConfirmationSet(ulong step, int value, int flag, ushort s);

    // write: language elements (out* receives the ANCHOR id, not the new id)
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ActionInsert(ulong parent, int actionType, ulong* anchor, int unused0, int unused1, int unused2, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_AssignmentStatementInsert(ulong action, ulong after, byte* inStatement /*0x468*/, ulong* anchor, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ConditionInsert(ulong transOrTrigger, ulong* anchor, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_BooleanExpressionInsert(ulong parent, ulong after, int* inBoolOp /*2 ints*/, ulong* anchor, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ComparisonInsert(ulong expr, ulong after, byte* inComparison /*0x468*/, ulong* anchor, ushort s);
    [DllImport(Dll, CallingConvention = C)] public static extern ulong sfc_ComparisonAttributesSet(ulong comparison, byte* osComment /*0x201*/, ushort s);

    // InOperand writer (0x230 bytes at base)
    public static void PutOperand(byte[] b, int baseOff, int kind, string chartOrText, string block, string io,
                                  int dataType, ushort dtExtra, ulong blockTypeId)
    {
        BitConverter.GetBytes(kind).CopyTo(b, baseOff + 0x000);
        Ansi(b, baseOff + 0x004, 0x101, chartOrText); // kind 0: chart name; kind 4: constant text
        Ansi(b, baseOff + 0x105, 0x017, block);
        Ansi(b, baseOff + 0x11C, 0x101, io);
        BitConverter.GetBytes(dataType).CopyTo(b, baseOff + 0x220);
        BitConverter.GetBytes(dtExtra).CopyTo(b, baseOff + 0x224);
        BitConverter.GetBytes(blockTypeId).CopyTo(b, baseOff + 0x228);
    }
    // InStatement / InComparison: left @0x000, right @0x230, int @0x460 (statement flag / comparison operator), byte @0x464 (comparison)

    private static void Ansi(byte[] b, int off, int max, string s)
    {
        if (s == null) return;
        var bytes = System.Text.Encoding.Default.GetBytes(s);
        Array.Copy(bytes, 0, b, off, Math.Min(bytes.Length, max - 1));
    }
}
```

---------------------------------------------------------------------------------------------------

## 8. Evidence index (selected)

| claim | where |
|---|---|
| chart kind field +0x22C, CFC/SFC prefixes | gl_ChartCreateV701 0x100A096F..0x100A0A64, 0x100A0D93 |
| SFC body auto-created | s7jdbmsx srv_ChartWithReplicationCreate 0x1003ECC1 (kind 2) -> 0x1003EE0B srv_SfcBodyCreate |
| START/END = rec+0x1A2 0/1 | s7jdbmsx srv_SfcBodyCreate 0x100419AF / 0x10041A40 |
| sequence struct 0x6A | sfc_SequencesGet 0x101C6E83 memset, 0x101C719E..0x101C71DA |
| topology kinds | sfc_TopographyGet table 0x101C83FB, switch 0x101C79D2 |
| TopoEleInsert kinds and order | sfc_TopoEleInsert 0x101CE997 (validation), 0x101CEB54 (order), 0x101CEDA1 (create switch) |
| anchor returned in out | 0x101CED47, 0x101E7DBB, 0x101E8FDB, 0x101E93AB |
| step setter offsets | sfc_StepAttributesSet 0x101D4FB0..0x101D5332 |
| gl_Step*Set record offsets | 0x101303FD (rec+0xD2), 0x101300ED (rec+0x1A6), 0x10130717 (rec+0x1AA) |
| LEle child kinds | sfc_LEleGetV7_1 table 0x101DF235, switch 0x101DDBB1 |
| operand layout | sfc_AssignmentStatementInsert 0x101E81B6..0x101E8D97, sfc_ComparisonInsert 0x101E99EF.. |
| comparison op 1 skips right side | 0x101E99F2, 0x101EA556 |
| operand kinds | sfc_VarPathCheck 0x101E06CD |
| path separators | s7jdbmsx srv_VarPathGet strings 0x1033932C "." , 0x10339334 "\" |
| object types | s7jdbmsx: srv_*Create -> sub_1008C5F0(type) |
| chart -> SFC body | sfc_SequencesGet table 0x101C733E: [0x14]=0x101C6FB0 (ReplicationIdGet + cmp 0x1C), [0x17]=0x101C6F41 (rec+0x1D8) |
| chart-create parent cases | gl_ChartCreateV701 byte table 0x100A10F4, switch 0x100A0700 |
| comparison operator codes | s7jdbmsx srv_OsCommentGenerateV7_1 0x100A8842 (rec+0x36), 0x100ACDC8 (sub 2), strings 0x100ACDF6.. |

## 9. Session-argument offsets (VERIFIED, `and 0xFFFF / cmp 0xFFFF` anchor)

Slots before session = (offset - 8) / 4 (a 64-bit id counts 2).

```
gl_ChartCreate[V701] 0x20 | gl_StepIdGet 0x18 | gl_TransitionIdGet 0x18 | gl_SfcSequenceIdGet 0x18
gl_StepNumberGet 0x14 | gl_TransitionNumberGet 0x14 | gl_SfcSequenceNumberGet 0x14
gl_StepMinRunTimeSet 0x18 | gl_StepSupervisionTimeSet 0x18 | gl_StepOperatorConfirmationSet 0x18
sfc_ActionInsert 0x24 | sfc_AssignmentStatementInsert 0x20 | sfc_BooleanExpressionInsert 0x20
sfc_ComparisonInsert 0x20 | sfc_ComparisonAttributesSet 0x14 | sfc_ConditionInsert 0x14 | sfc_ConstantSet 0x14
sfc_LEleDelete 0x20 | sfc_LEleGet 0x24 | sfc_LEleGetV5_1 0x24 | sfc_LEleGetV6_0 0x2C | sfc_LEleGetV7_0 0x2C
sfc_LEleGetV7_1 0x30 | sfc_PrimExprAttributesGet 0x14 | V6_0 0x14 | V6_1 0x1C | V7_1 0x20
sfc_SequenceAttributesGet 0x14 | sfc_SequenceDelete 0x10 | sfc_SequenceExpand 0x2C | sfc_SequenceInsert 0x1C
sfc_SequencePrioritySet 0x14 | sfc_SequenceReduce 0x1C | sfc_SequencesGet 0x24
sfc_StepAttributesGet/Set 0x14 | sfc_TransitionAttributesGet/Set 0x14 | sfc_TriggerAttributesGet/Set 0x14
sfc_StepProgramUpdate[V6_0] 0x18 | sfc_TransitionConditionUpdate[V6_0] 0x18 | sfc_TriggerConditionUpdate 0x18
sfc_TopoEleCopy 0x38 | sfc_TopoEleDelete 0x24 | sfc_TopoEleEnclose 0x28 | sfc_TopoEleInsert 0x34
sfc_TopoEleMove 0x40 | sfc_TopoEleReplace 0x24 | sfc_TopoEleReplace2 0x18 | sfc_TopographyGet 0x20
sfc_TriggerGet 0x18 | sfc_VarDefined 0x18 | sfc_VarPathCheck 0x20 | sfc_JumpToModify 0x20 | sfc_JumpOrderChange 0x18
sfc_Sfc*Set / sfc_SfcAttributesGet[V6_0|V6_2] / sfc_SfcShortInfoGet / sfc_KindOfSfcGet 0x14
```

## 10. Tools

The analysis scripts were written to the session scratchpad (not committed): `fa.py` (recursive-descent
function listing with jump tables, import/export names and pushed-argument reconstruction), `xref2.py`
(callers of exports), `impx.py` (callers of imports such as `srv_*`), `ctype.py` (object type passed to the
s7jdbmsx creator), `sess.py` (session offset table). They extend `tools/re/dis.py`; copy them into
`tools/re/` if they should be kept.

---------------------------------------------------------------------------------------------------

## 11. Live verification (PCS 7 V8.0, sandbox copy of the APL example project)

Tool: `Pcs7CfcReader sfc --project-dir <dir> [--charts a,b] [--out f.json]` (cfcreader/SfcDb.cs) and the
`sfc*` ops of `apply` (cfcreader/CfcWriterSfc.cs). All calls use the reader's own transaction session.

### 11.1 Read side - confirmed
- Iterators: `sfc_SequencesGet`, `sfc_TopographyGet`, `sfc_LEleGetV7_1` behave as in section 0 (0 / 0xA6 / 0x24,
  8-byte cursor kept per level). `sfc_SequencesGet` on a CFC chart returns 0x5002C: used to tell SFC from CFC.
- The RUN sequence is reported as a Sequence record (id type 0x56), name "RUN", priority 1, out+0x68 = 1.
- `OutTopo` step/transition offsets (name 0x10, comment 0x21, number 0x72, kind 0x74) and `OutStep` / `OutTransition`
  offsets of 2.4 are correct. Step kind 0 = START, 1 = END, 2 = normal (VERIFIED). START/END names come back as
  "START"/"END"; an unnamed transition comes back as its number.
- **Time unit = ms** (VERIFIED: a step with minimum run time 120000 is a 2-minute wait; values written with
  `gl_StepMinRunTimeSet`/`gl_StepSupervisionTimeSet` read back unchanged).
- **Action type 1 = initialization ("init")** (VERIFIED in the dump). 3 = termination written with `sfc_ActionInsert`
  and read back (VERIFIED read-back, not compiled-checked for semantics). 2 = processing: NOT tested.
- Assignment statement flag (out+8 / in+0x460) = 1 in every editor-made statement; we write 1.
- **Data type codes = CFC codes**: 1 BOOL, 5 INT, 8 REAL (VERIFIED on operands of both sides of statements and
  comparisons). PrimExpr operand kind 0 = block I/O `Chart\Block.IO`, 4 = constant (VERIFIED).
- Constant BOOL normalised by `sfc_VarPathCheck` to "1"; read back as "TRUE".
- Comparison operator 4 = `=` (VERIFIED in the dump); the rest of the table in 3.6 was used for writing (`>=` written
  and read back).

### 11.2 Condition tree built by the SFC editor (VERIFIED, every condition in the example)
```
Condition(1)
  Expression op=1 flag=0                 (root)
    Expression op=1                      (group 1)
      Expression op=1 -> Comparison      (leaf 1)
      Expression op=1 (empty)            (leaf 2)
    Expression op=1                      (group 2)
      Expression op=1 (empty)            (leaf 3)
      Expression op=1 (empty)            (leaf 4)
```
All expression operators in the example are 1 (rec+0x2E), rec+0x2F = 0. Only code 1 was observed: presumed AND
(GUESS - empty leaves would be neutral for AND as well as OR, so the dump does not prove it). **The OR code is unknown**
(`sfc_BooleanExpressionInsert` does not validate the value): the tool refuses `operator:'OR'`.
The tool puts one comparison per leaf (max 4 terms): this layout is the tool's choice, only the 1-comparison-in-leaf-1
case is observed and compile-proven.

### 11.3 Code generator constraints (learned from compiles, s7_compile_charts)
- A flat tree `Condition -> Expression -> Comparison(s)` is accepted by the DB API but the compile stops with a modal
  "System error": `Expression ID incorrect`, `GEN_S7_COMPARISONS_GET`, location 2. **Mirror the editor tree above.**
- The editor tree with one INT comparison `= 0` in leaf 1 compiles cleanly (VERIFIED by compile).
- Leaf 1 `INT = 0` + leaf 2 single-operand BOOL comparison (operator 1, stored without a right PrimExpr because
  `sfc_ComparisonInsert` skips it) stops the compile with `Invalid object type` (`SCH_OBJECT_TYPE_CHECK` <-
  `TMS_OBJECT_READ` <- `GEN_S7_COMPARISONS_GET`, location 28). Two things changed at once (second filled leaf AND
  operator 1): the missing right operand is the likely cause but NOT isolated. The tool therefore writes a boolean
  term as `operand = TRUE` (operator 4) - this form is NOT compile-tested yet. Pending tests (one variable each):
  (a) a single BOOL `= TRUE` term in leaf 1; (b) two `=` terms in leaves 1 and 2.
  How the editor stores a single-operand term is still unknown.
- For operator 1 the right operand kind at in+0x230 is still validated: a zeroed kind-0 operand fails with 0x50022
  (no BlockType id); kind 4 passes.
- **Every compile that hits these errors opens a modal dialog on the engineering desktop and blocks the agent**
  until it is closed by hand.

### 11.4 Write side - confirmed
- `sfc_TopoEleInsert(container, step, 0,0, 1,0, &a, &n, 1, s)` after a normal step: n = 2, new transition then new
  step after the anchor (numbers = next free). The new transition has no condition (OutTransition+0 = 0).
  `after` = END is rejected by the tool (API 0x100CA).
- `sfc_StepAttributesSet` / `sfc_TransitionAttributesSet` with the field-by-field copy of 3.3: a no-op round trip
  leaves the Get buffer byte-identical (checked on START, a normal step, a named and an unnamed transition).
  A duplicate step name gives 0x10020.
- `gl_StepSupervisionTimeSet` / `gl_StepMinRunTimeSet` with flag 0: OK (read back). `gl_StepOperatorConfirmationSet`
  only called with 0 (no-op); value 1 NOT tested.
- While a chart compile is pending (e.g. blocked by a modal error dialog) every write returns 0x20125 (database
  locked by the compile); reads still work.
- `sfc_ActionInsert(step, type, &a, 0,0,0, s)`, `sfc_AssignmentStatementInsert(action, after, in, &a, s)` with the
  InOperand layout of 4.3 (chart/block/IO canonical names, BlockType id from `gl_BlockTypeGet`): OK for
  REAL := constant, BOOL := constant, BOOL := block I/O. Different data types are refused before the call (0x10056).
- `sfc_ConditionInsert` creates an empty Condition; `sfc_BooleanExpressionInsert(parent, after, {op,0}, ...)` with
  `after` = parent (first child) or the previous sibling expression; `sfc_ComparisonInsert(leaf, leaf, ...)`.
- `sfc_LEleDelete(uint64 parent, uint64 after, uint64* outAnchor, ushort count, ushort s)` (session 0x20, decoded from
  the code: type pairs Step/Action, Action/Statement, Transition/Condition, Condition/Expression,
  Expression/Comparison): `sfc_LEleDelete(transition, transition, &a, 1, s)` deletes the condition with its tree.
- Insert functions return the anchor, as predicted: new ids are found by diffing the children before/after.
- No chart or block was created by any insert (guard: chart count and block count of the operand charts compared
  before/after each insert).

### 11.5 Status codes seen live
0x100CA (after END), 0x10020 (step name not unique), 0x50022 (operand without BlockType id), 0x5002C (not an SFC),
0x20125 (write while a compile holds the database).

---------------------------------------------------------------------------------------------------

## 14. SFC condition code generation

Static analysis of `gen_S7ExpressionsGet`, `gen_S7ComparisonsGet`, `gen_S7ComparisonsGetV7_1` (s7jdbmox) and
of the s7jdbmsx functions they call. Important limit: these exports are only the **data access layer** of the code
generator. The generator itself (which walks the tree and emits S7 code) is in a DLL we do not have, so its walk
order is inferred from what these functions accept or reject. Two further sources turned out to be decisive:

- **`s7jdbmsx!srv_ConditionRUNEqualTRUECreate`** (0x100A4250): the server's own builder of a default condition
  (`RUN = TRUE` for a sequence trigger). It shows the canonical tree and how a single BOOL term is stored.
- **The IEC importer in s7jdbmox** (`iec_PrivSfcBoolExprCreate` 0x10192BB0, `iec_PrivSfcComparisonCreate`
  0x10192380, used by `iec_SfcWriteAll*`). It shows which operator values are legal.

### 14.1 Canonical tree (VERIFIED, `srv_ConditionRUNEqualTRUECreate`)

`srv_ExpressionCreate(s, parent, after, &new)` / `srv_ComparisonCreate(s, parent, after, &new)` calls, in order:
```
100a44b3  srv_ConditionCreate(s, trigger, trigger, &cond)
100a4512  srv_ExpressionCreate(s, cond, cond, &E)          ; root
100a4579  srv_ExpressionCreate(s, E,  E,  &G1)             ; group 1 (first child of root)
100a45e0  srv_ExpressionCreate(s, E,  G1, &G2)             ; group 2 (after G1)
100a4647  srv_ExpressionCreate(s, G1, G1, &L1)             ; leaf 1 (first child of G1)
100a46ae  srv_ComparisonCreate(s, L1, L1, &C)              ; the comparison, in leaf 1
100a474c  mov byte [C + 0x36], 4                           ; operator '='
100a4756  mov byte [C + 0x37], 0
100a481b  srv_PrimExprCreate(C, C, {kind 6/7, ...})  + srv_Connect(..., RUN)   ; left operand = RUN
100a49c5  srv_PrimExprCreate(C, left, {kind 4 = constant, dtype 1 BOOL})       ; right operand
100a4b4f  srv_ValueSet(right, "1")                         ; string at 0x10339a24 = "1" (TRUE)
100a4bee  srv_ExpressionCreate(s, G1, L1, &L2)             ; leaf 2 (empty)
100a4c55  srv_ExpressionCreate(s, G2, G2, &L3)             ; leaf 3 (empty)
100a4cbc  srv_ExpressionCreate(s, G2, L3, &L4)             ; leaf 4 (empty)
```
`srv_ExpressionCreate` always initialises `rec+0x2E = 1`, `rec+0x2F = 0` (`100a4e56 mov byte [ecx+0x2e],1`,
`100a4e5d mov byte [edx+0x2f],0`). This is exactly the tree observed in every editor-made condition (11.2).
So the shape is a fixed format, not an editor habit: **Condition -> 1 root -> 2 groups -> 2 leaves each ->
comparisons in the leaves**.

### 14.2 What the generator accessors accept (VERIFIED)

```c
// 6 slots. parent: Expression (9), or Transition (0x18) / SeqTrigger (0x55): then it first follows link 7 to
// the Condition and iterates the Condition's children. Iterates the children (link 7) of the parent.
uint64 gen_S7ExpressionsGet(int mode /*1 first, 2 next*/, uint64 parent, OutExpr* out /*0x10*/,
                            uint64* cursor /*in/out, start 0*/, ushort session);
// OutExpr: +0x00 uint64 id, +0x08 int op (rec+0x2E), +0x0C int rec+0x2F.

// 5 slots. expr must be type 9 (else 0x50033, location 2). Iterates the children (link 7) of expr.
// The cursor is a GLOBAL (0x10255DC0): never interleave two iterations.
uint64 gen_S7ComparisonsGetV7_1(int mode, uint64 expr, OutCmp* out /*0x950*/, ushort session);
uint64 gen_S7ComparisonsGet    (int mode, uint64 expr, OutCmp* out /*0x950*/, ushort session);  // same shape
```

Status values:

| Function | Child found | Return |
|---|---|---|
| ExpressionsGet | Expression (9) | 0 (more follow) / 0xB1 (last), `out` filled |
| ExpressionsGet | Comparison (0xA) | 0 / 0xB1 with `out` **all zero (id 0)**: the 0x36 set at location 6 is overwritten by `rms_ResultSet` (it does not keep the first error) |
| ExpressionsGet | none | 0x36 (location 9) |
| ComparisonsGetV7_1 | Comparison (0xA) | 0 / 0xB0 (last), `out` filled |
| ComparisonsGetV7_1 | Expression (9) | 0x34 (nothing returned) |
| ComparisonsGetV7_1 | none | 0x34 (location 0x35) |

```
gen_S7ExpressionsGet
100887f2  cmp [child type], 9   -> fill out: id, b[rec+0x2e] -> out+8, b[rec+0x2f] -> out+0xc
100887f8  cmp [child type], 0xa -> 1008882c RESULT 0x36 loc 6 -> 10088860 RESULT Lc (0/0xb1) loc 8 (overwrites)
gen_S7ComparisonsGetV7_1
1008ad64  cmp type(expr), 9  ; else RESULT 0x50033 loc 2                 <- "Expression ID incorrect", location 2
1008ae9f  cmp child type, 9  -> L128 = 0x34 ; cmp 0xa -> fill
1008aee1  b[rec+0x36] -> out+0x08 ; 1008aef2 b[rec+0x37] -> out+0x0C
1008af21  srv_PrimExprsGet(cmp, out+0x18 /*left*/, out+0x4B8 /*right*/)
1008bd1b  tms_ObjectRead(out+0x4B8 /*right PrimExpr id*/) ; error -> RESULT 0x503FF loc 0x1C   <- location 28
```

**Location 2 (VERIFIED):** `gen_S7Comparisons*` was called with an id that is not an Expression (type 9).
With the flat tree `Condition -> Expression -> Comparison`, `gen_S7ExpressionsGet(root)` returns the comparison
child as **id 0**, and the generator then asks for the comparisons of that id 0 -> 0x50033. GUESS for the
generator's walk (not in our DLLs), but this is the only way to reach location 2.

**Location 28 (VERIFIED):** the **right** operand is read **unconditionally**. There is no branch on the operator
(no compare of `out+8` anywhere in the function) between `srv_PrimExprsGet` and the `tms_ObjectRead` at 0x1008BD1B.
A comparison without a right PrimExpr gives id 0 at out+0x4B8, `tms_ObjectRead(0)` fails in
`SCH_OBJECT_TYPE_CHECK` -> "Invalid object type", location 28. So the failure of the earlier test was caused by
**operator 1 without a right operand**, not by the second filled leaf.

Tree rules that follow (VERIFIED unless marked):
- An Expression must hold **either** sub-expressions **or** comparisons, never both: comparisons below a group are
  returned as id 0 by `gen_S7ExpressionsGet`, and sub-expressions below a leaf make `gen_S7ComparisonsGet` return 0x34.
  The IEC importer enforces the same split: an expression node has either a list of child expressions
  (`in+8 != 0`, `in+0xC`, next at `+0x10`, empty list -> 0x102C7) or a list of comparisons (`in+8 == 0`, next at `+0x664`).
- Empty leaves are allowed (status 0x34, no comparison): VERIFIED by the compile of the editor tree.
- Depth / fan-out: the server builder and the editor always use 1 root, 2 groups, 2 leaves per group. **Use exactly
  this shape.** Whether the (unavailable) generator accepts other depths is unknown (GUESS: it walks a fixed 3 levels).
- Comparisons per leaf: no limit in the accessors (they iterate all link-7 children). The limit of the editor dialog
  is unknown. GUESS: keep 1 comparison per leaf until more is compile-tested.

### 14.3 Operators

**Expression operator `rec+0x2E`: legal values are 1 and 2 (VERIFIED).** The IEC importer rejects anything else:
```
10192d04  mov eax, ARG1 ; mov ecx, [eax]            ; in+0 = operator
10192d0f  cmp ecx, 0 ; jle error ; cmp ecx, 2 ; jle ok
10192d45  error 0x102D0 (iec_08.cpp line 0x3FD)     ; "invalid value"
10192d52  mov b:[rec + 0x2e], in+0 ; 10192d5e mov b:[rec + 0x2f], in+4
```
Which one is AND and which is OR: **not determinable statically** (no string or switch maps them in these DLLs;
the strings "AND"/"OR"/"NOT" in s7jdbmsx belong to the CFC GOP library block types). GUESS: **1 = AND, 2 = OR**,
because 1 is the default of `srv_ExpressionCreate` and of every editor-made node, and AND is the editor's default
logic box. Confirm by eye without compiling: write a condition with group op 2, open the transition in the SFC
editor and check whether the box shows `>=1`/OR.

**`rec+0x2F` (expression) and `rec+0x37` (comparison):** only copied (out+0x0C in both accessors, `srv_ExpressionCopy`,
`srv_ComparisonCopy`). The server builder and the editor always write 0. No code found that uses them to negate.
Meaning unknown (GUESS: negation flag). **Always write 0.**

**Comparison operator `rec+0x36`:**
- The generator accessor always needs a right operand (14.2), for every operator.
- The IEC importer **rejects operator 1** and operator 0:
  ```
  10192510  cmp [in + 0x660], 0 ; jne -> else error 0x102C7 (line 0x27C)
  10192544  cmp [in + 0x660], 1 ; jne -> else error 0x102D0 (line 0x282)   ; operator 1 = invalid
  10192581  mov b:[rec + 0x36], al
  10192654  cmp [in + 0x660], 1 ; ... right operand created from in+0x330
  ```
- The server's own BOOL term is `operand = TRUE`: operator 4, right operand = constant (kind 4), data type 1 BOOL,
  value "1" (14.1).

Conclusion (VERIFIED for the DB/generator side): **operator 1 must not be used**. A single BOOL operand is written as
`A = TRUE` (operator 4) with a BOOL constant on the right. There is no evidence of an editor "NOT operand"
representation other than a comparison: write NOT A as `A = FALSE` (operator 4) or `A <> TRUE` (operator 5).

### 14.4 Recipes

All nodes are created with `sfc_ConditionInsert` / `sfc_BooleanExpressionInsert` / `sfc_ComparisonInsert` exactly
in the order of 14.1:
- root under the condition with `after = condition`;
- G1 under root `after = root`, G2 `after = G1`;
- leaves L1/L2 under G1 (`after = G1`, then `L1`), L3/L4 under G2 (`after = G2`, then `L3`).

`flag` (`in+4` -> rec+0x2F) is always 0. Comparisons go only into leaves, at most one per leaf (see 14.2), and every
comparison has a right operand. BOOL term = `X = TRUE` (op 4, right = constant BOOL "1").

| Case | root op | G1 op | G2 op | L1 | L2 | L3 | L4 | Label |
|---|---|---|---|---|---|---|---|---|
| (d) A | 1 | 1 | 1 | `A = TRUE` | - | - | - | VERIFIED form (server builder `RUN = TRUE`) |
| (e) NOT A | 1 | 1 | 1 | `A = FALSE` (or `A <> TRUE`, op 5) | - | - | - | form VERIFIED, NOT semantics by value |
| (a) A AND B | 1 | 1 | 1 | `A = TRUE` | `B = TRUE` | - | - | shape VERIFIED, op 1 = AND GUESS |
| (b) A OR B | 1 | **2** | 1 | `A = TRUE` | `B = TRUE` | - | - | op 2 = OR GUESS |
| (c) (A AND B) OR (C AND D) | **2** | 1 | 1 | `A = TRUE` | `B = TRUE` | `C = TRUE` | `D = TRUE` | op meanings GUESS |

Open risk for OR (GUESS): with root op 2 the empty group/leaf handling matters. In (b) G2 and its leaves are empty and
the root is AND (op 1), as in all editor trees, so an empty G2 cannot turn the result TRUE. In (c) every leaf is
filled. **Avoid an OR node that has an empty child** until it is tested online.

Order of tests (each one variable):
1. (d) alone. Expected to compile, because the form is identical to the server builder.
2. (a).
3. Write (b), open it in the SFC editor to read the logic box (no compile), then compile.
4. (c).

### 14.5 Read-only validator before compiling

After writing, walk the transition the way the generator does. Run it in the caller's session and only read:
```
gen_S7ExpressionsGet(1/2, transition, &root, &c0, s)          -> exactly 1 root (id != 0)
  gen_S7ExpressionsGet(1/2, root.id, &g, &c1, s)               -> 2 groups, every id != 0
    gen_S7ExpressionsGet(1/2, g.id, &leaf, &c2, s)             -> 2 leaves, every id != 0
      gen_S7ExpressionsGet(1, leaf.id, &x, &c3, s)             -> must return 0x36 (no sub-expressions)
      gen_S7ComparisonsGetV7_1(1/2, leaf.id, &cmp, s)          -> 0/0xB0 per comparison, 0x34 = empty leaf;
                                                                  any other status = the compile would fail there
```
An id 0 from `gen_S7ExpressionsGet` means a comparison sits where an expression is expected (location 2).
An error with location 0x1C from `gen_S7ComparisonsGetV7_1` means a missing or invalid right operand
(location 28). These accessors write nothing (they only use `tms_ObjectRead`, `srv_*Get`, `srv_Value*Convert`).
GUESS: they do not lock the database.

`OutCmp` (0x950, memset by the function; two operand blocks of 0x4A0 bytes: left at +0x10, right at +0x4B0):

| off (left) | off (right) | content | Label |
|---|---|---|---|
| 0x000 | - | uint64 comparison id | VERIFIED |
| 0x008 | - | int operator (rec+0x36) | VERIFIED |
| 0x00C | - | int rec+0x37 | VERIFIED |
| 0x010 | 0x4B0 | int operand kind (PrimExpr rec+0xAC, 4 = constant) | VERIFIED (left); right by symmetry |
| 0x018 | 0x4B8 | uint64 PrimExpr id, replaced by the connected source object id for references (`srv_ConnectSourcesGet`) | VERIFIED |
| 0x020 | 0x4C0 | int (initialised 0; 1 when the resource is in another CPU/`srv_S7ResourceGet` == 0x63, GUESS) | VERIFIED init |
| 0x130 | 0x5D0 | int, initialised 3 | VERIFIED init |
| 0x392 | 0x832 | char[0x100] constant value text (`srv_ValueFromIecConvert` mode 5) | VERIFIED |
| 0x494 | 0x934 | int flag (1 when the source is in a chart-in-chart, GUESS) | VERIFIED init |

`OutExpr` (0x10): +0 uint64 id, +8 int operator, +0xC int rec+0x2F.

P/Invoke:
```csharp
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
static extern ulong gen_S7ExpressionsGet(int mode, ulong parent, byte* out0x10, ulong* cursor, ushort s);
[DllImport("s7jdbmox.dll", CallingConvention = CallingConvention.Cdecl)]
static extern ulong gen_S7ComparisonsGetV7_1(int mode, ulong expr, byte* out0x950, ushort s);
```
