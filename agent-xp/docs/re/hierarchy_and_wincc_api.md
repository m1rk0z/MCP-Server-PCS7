# Plant Hierarchy and WinCC picture automation on PCS 7 V8.0: what the binaries expose

Scope: PCS 7 V8.0 engineering station (Windows Server 2008 R2, STEP 7 V5.5 SP2 HF1, CFC V8.0 Upd1,
SFC V8.0, TH V8.0 Upd1, WinCC V7.0 SP3 Upd1, IEAPO V8.0 Upd1, VXM V7.1 SP3).
Method: everything here is **static analysis** (PE imports/exports, strings, x86 disassembly with capstone)
plus **read-only** registry queries and type-library dumps (`pythoncom.LoadTypeLib`) on the engineering VM.
On the VM only small read-only Python scripts were copied to a temporary folder and run (registry/PE/typelib readers),
then deleted. No SIEMENS program was started, nothing was registered, no setting or project was touched.
Nothing below has been executed against a project.
Confidence labels: **confirmed** (seen in code, typelib or registry), **inferred** (strong indirect evidence),
**hypothesis** (plausible, untested), **product knowledge** (general PCS 7 / WinCC knowledge, not derived from these binaries).

The local copy of `s7jdbmox.dll` (pcs7-agent-xp-re-dll) is byte-identical to the VM's
(MD5 `f29811f85fdd36843b60cc26b0d62d9a`), so all prototypes below are for CFC **V8.0**.

---

## 1. Summary

| Question | Answer |
|---|---|
| Is `gl_Hier*` in `s7jdbmox.dll` the STEP 7 Plant Hierarchy? | **No.** It manages CFC-internal database objects `HierNode` / `Hierelement` (the CFC object manager names them "Hierarchie-Behälter", hierarchy container). How they map to PH folders is **unconfirmed**. The real PH lives in the STEP 7 object store as OM objects of type `0x1101071`, managed by `s7jthomx.dll` through the AUT API (`s7aaapix.dll`); charts, pictures and reports hang under a PH folder through OM relation `0x1101084` (confirmed in the SIMATIC Manager registry). Writing through `gl_Hier*` would not create PH folders and risks desynchronising the project. |
| Does the SIMATIC Manager COM interface (`Simatic.Simatic`, S7ABATCX/S7HCOM_X) expose the PH? | **No.** No PH/TH/picture/OS collection or object. Only `DoVerb` and `_HObject` / `_CreateItem` give an indirect (undocumented) door into the AUT object model. |
| Is a "PCS 7 COM Interfaces" product installed? | **No.** Not in either Uninstall hive. What is installed instead: the **Automation Interface** (AI) framework with an adapter for the PH (`AIaS7PlantHierarchy.dll`), driven through `ServiceInvocation.dll` / `ServiceInvocationExportLibrary.dll` (C API) and `DataExchangeFramework.dll`. |
| Graphics Designer automation? | **Yes, three layers:** `grafexe.Application` (VBA object model, typelib in `grafexe.exe`), `CSApi` (ICSApi, `PDLCS*` methods, same exe) and `PDLCSAPI.dll` (flat C ODK API, `PDLCS*` exports). HMIGO (`HMIGenObjects.HMIGO`) in this version handles **tags, texts, alarms, archives only**; it has no screen/picture methods. |
| Block icons / OS compile | Confirmed from the SIMATIC Manager menu registry: "Create/update block icons" = menu verb `TH_PICTOBJ` → `s7jthomx.dll!THExtraPictureObjects(HOARRAY)` on project / PH folder; OS compile = generic OM verb `COMPILE` dispatched to the OS object's OM (`s7omwinx.dll`). Inferred: block icons are produced by `MasterGraphics.dll!MGCreateObjects` (loaded dynamically by `s7omwinx.dll`) from the `@PCS7Typicals*.pdl` templates. A command-line trigger was not searched for and none is known. |

---

## 2. Part A: Plant Hierarchy

### 2.1 Where the PH really lives

* **Master PH = OM object type `0x1101071` ("PlantHierarchyFolder")** in the STEP 7 project storage.
  * Registry `HKLM\SOFTWARE\Wow6432Node\Siemens\AutomationInterface\AddressTypes\TypeInfo\PlantHierarchyFolder`:
    `ObjType = 0x1101071`; sub-types `ProcessCell`, `Unit`, `EquipmentModule` (same ObjType) and `ControlModule`.
  * `...\Unmanaged\OD\TH`: `ObjTypeBegin = ObjTypeEnd = 0x1101071`, `DLL = AIaS7PlantHierarchy.dll`, `Prefix = TH`.
  * **Confirmed:** `AIaS7PlantHierarchy.dll!TH_ObjectCreate` pushes the string `"PlantHierarchyFolder"`, reads attribute `"Name"`,
    then calls `s7aaapix.dll!AUTCreateWithName(0x1101071, hParent, name, 0)`; `TH_ObjectDelete` checks
    `AUTGetObjectType(h) == 0x1101071` before `AUTDeleteObject`.
* **TH object manager:** `s7jthomx.dll` (imports ~90 `AUT*` functions, no `s7jdbmox` import). Exports the OM
  callbacks `OM*` and the menu functions `THExtra*`:
  `THExtraDefineTH, THExtraCheckConsistency, THExtraShowConsistProt, THExtraPictureObjects, THExtraShowPictureProt,
  THExtraCreateDiagnosis, THExtraShowDiagnoseProt, THExtraSetASAssign, THExtraSetOSAssign, THExtraAlignTH,
  THExtraUnAlignTH, THExtraUnLinkTHLeafs, THExtraPCellImport, THExtraDefineAdvDiagSettings, ...`.
  Its verb list string: `EDITATTR;PRINT;DEFINETH;CHECKCONS;SHOWPROT;MERGETH;ASS_RES;PICTOBJ;PICTPROT;DIAGNOSIS;DIAGPROT;TIA_DIAG;HELP;`
  and helper verbs `GET_AREA_AS_ASSIGN`, `GET_AREA_OS_ASSIGN`, `GET_ASSIGNED_PICTURE`.
* **PH relations (confirmed, SIMATIC Manager TH view definition** in
  `HKLM\SOFTWARE\Wow6432Node\Siemens\STEP7\2.0\Applications\s7tgtopx\Aspect\TH\T00112001\T01101071\*`, value `RelID`):

  | Parent → child | Child type | RelID |
  |---|---|---|
  | Project `0x112001` → PH folder | `0x1101071` | `0x1101080` |
  | PH folder → PH folder | `0x1101071` | `0x1101082` |
  | PH folder → CFC chart | `0x1101002` (`_S7J_ECPLAN_CT`) | **`0x1101084`** |
  | PH folder → SFC chart | `0x1101003` | **`0x1101084`** |
  | PH folder → picture | `0x1111002` | **`0x1101084`** |
  | PH folder → report | `0x1111006` | **`0x1101084`** |
  | PH folder → `0x1101038` | (not identified) | `0x1101094` |
  | PH folder → `0x110107A` | (not identified) | `0x110108A` |

  The same relation ids appear as immediates around `AUTAddLink` / `AUTRemoveLink` / `AUTGetLinkedObjects` in `s7jthomx.dll`
  (e.g. `AUTGetLinkedObjects(…, 0x1101084, …)` 28 call sites, `0x1101071` 37) and `AUTAddLink(h, 0x1101084, hTarget)` in `AIaS7ES.dll`.
  `AIaS7PlantHierarchy.dll!TH_RelationAdd` is an empty stub (immediate `ret`), so in the Automation Interface the chart/PH
  relation is owned by the counterpart adapter (`AIaS7ES.dll` for charts).
* **Picture in a PH folder:** pictures/reports are WinCC OM objects owned by `s7omwinx.dll` ("WinCC OM").
  It imports `PDLCSAPI.dll!PDLCSCreate / PDLCSOpen / PDLCSNewObjectEx / PDLCSSetPropertyEx / PDLCSSave` and contains
  `NewPdl0.Pdl`, `@PictureTemplate.pdl`, `%PH_STATION_NAME%`: inserting a picture into a PH folder creates the PDL in the OS project
  through the Graphics Designer C API (inferred from imports and strings).
* **SIMATIC Manager menu verbs** (`...\s7tgtopx\Menu\Verbs\*`, value `Resource` = `dll,resId;views types,Function(args)`), confirmed:

  | Menu verb | Applies to types | Implementation |
  |---|---|---|
  | `TH_PICTOBJ` (Create/update block icons) | `0x112010`, `0x112001`, `0x1101071` | `s7jthomx.THExtraPictureObjects(HOARRAY)` |
  | `TH_PICTPROT` | same | `s7jthomx.THExtraShowPictureProt(HOARRAY)` |
  | `TH_DEFINETH` (PH settings) | `0x112010`, `0x112001`, `0x112002`, `0x1101071` | `s7jthomx.THExtraDefineTH(HOARRAY)` |
  | `TH_CONSISTENCY` / `TH_SHOWPROT` | same | `THExtraCheckConsistency(HOARRAY)` / `THExtraShowConsistProt(HOARRAY)` |
  | `TH_SETASASSIGN` | `0x1101071`, `0x1101002`, `0x1101003` | `THExtraSetASAssign(HOARRAY)` |
  | `TH_SETOSASSIGN` | `0x1101071`, `0x1111002`, `0x1111006` | `THExtraSetOSAssign(HOARRAY)` |
  | `TH_DIAGNOSIS`, `TH_ALIGNTH`, `TH_UNALIGNTH`, `TH_UNLINKTH`, `TH_PCELL_IMPORT` | … | `THExtraCreateDiagnosis`, `THExtraAlignTH(HOBJECT)`, … |
  | `IEA_IMPORT` / `IEA_EXPORT` / `IEA_MODIFY` | project, PH folder | `s7jswgnx.SwgImport/SwgExport/SwgModify(HOBJECT)` |
  | `ProcessTag_IMPORT` / `_EXPORT` | project, PH folder, CFC | `s7jswgnx.ProcessTagImport/Export(HOBJECT)` |
  | `COMPILE`, `MAKE` | (any, OM-dispatched) | generic OM verb `COMPILE` → the object's OM |
  | `WINCCOBJIMP` (Import WinCC objects) | OS `0x1111001`, `0x111100A` | OM verb `OBJIMPORT` |

  `HOBJECT`/`HOARRAY` are AUT handles / AUT object arrays, so these functions are only callable from inside a SIMATIC Manager
  AUT session (not from an external process).

### 2.1a Operations and where they are implemented

| Operation | OM / AUT mechanism | Evidence | Confidence |
|---|---|---|---|
| Create PH folder | `AUTCreateObject` / `AUTCreateWithName(0x1101071, hParent, name, 0)` → TH OM `OMCreateObject` | AI adapter `TH_ObjectCreate` disassembly; `s7jthomx` calls `AUTCreateObject(…0x1101071…)` 8×; `s7jthomx` exports `OMCreateObject` | confirmed (call), signature order inferred |
| Rename PH folder | `AUTSetName(h, name)` → TH OM `OMSetName` | `s7jthomx` exports `OMSetName`; the AI TH adapter imports no `AUTSetName` (its `TH_AttributeSet` dispatches through a virtual handler) | inferred |
| Delete PH folder | `AUTDeleteObject(h)` → `OMDeleteObject` | `TH_ObjectDelete` disassembly | confirmed |
| Put chart / picture / report in folder | `AUTAddLink(hFolder?, 0x1101084, hChild)` (and `AUTRemoveLink` from the old folder), or move: `OMMoveObject*` | registry RelID table; `AIaS7ES` call site | relation id confirmed; argument direction inferred |
| Create picture in folder | WinCC OM create (type `0x1111002`) → `PDLCSCreate` in the OS project | `s7omwinx` imports | inferred |
| Assign folder to AS / OS | menu `TH_SETASASSIGN` / `TH_SETOSASSIGN` | registry | confirmed (UI function) |

### 2.2 `gl_Hier*` in `s7jdbmox.dll` (CFC database side)

CFC-DB object type codes are the 0-based index of the name table in `s7jdotsx.dll` **plus one**
(checked against `gl_ChartCreate`, which requires parent type `0x20` = `Cpu`):

| Code | Object | Code | Object |
|---|---|---|---|
| `0x10` | `HierNode` | `0x1f` | `Project` |
| `0x14` | `Chart` | `0x20` | `Cpu` |
| `0x1a` | `Cfc` | `0x1c` | `Sfc` |
| `0x3f` | `Hierelement` | | |

Evidence that this is CFC-internal and not the PH itself:

* `gl_Hier*` only touch CFC-DB services: `srv_HierNodeCreate/Exist/Delete`, `srv_HierElementCreate/Delete/NameCheck`,
  `srv_ObjectParentAssign`, `srv_ObjectHierMove`, `srv_ObjectHierRename`, `tms_*`. No AUT/OM call.
* The CFC/SFC object manager `s7jomcsx.dll` (ES OM inside SIMATIC Manager) imports `srv_HierNodeCreate` directly. Its only call site
  (confirmed by disassembly) is reached after a check that the OM object type is `0x1101014` or `0x1101015` and copies the
  constant string `"Hierarchie-Behälter"` (hierarchy container) as the node name. That string also appears in the OM's type-name list
  (`ESGetTypeName`), so it is probably a default/type name. That this code path belongs to `ESCreateObject` is string adjacency only.
  Types `0x1101014/15` are not identified (not present in the AI or menu registry).
  So the OM creates HierNodes as DB-side objects of some ES object type; **their relation to PH folders is unconfirmed.**
* Other CFC code keeps a chart-to-"THC" (TH container) relation: `cfc_BlocksMove/Paste`, `gl_BlocksMoveV7_1`, `cfc_BlockMoveAndPosSet`
  call `srv_RootChartThcRelationGet` + `srv_ChartThcRelationAdd`; `gl_ChartDelete`, `iec_CfcDelete`, `iec_SfcDelete` call
  `srv_ChartThcRelationRemove`; `gl_ChartsGetV6_1` uses `srv_ChartsOfThcGet`. Nested charts inherit the TH container of their root chart.
* The DB schema in `s7jdotsx.dll` has attribute names `name`, `nameHier`, `virtualCfc`, `timeStamp`, `pclHier` close together
  (which record they belong to is not verified). `gl_ChartHierRename` writes a hierarchical name of a chart
  (`srv_ObjectHierRename` after `srv_ChartHierNameCheck`); product knowledge suggests this is the name used for OS tags.
* Ground-truth prototype from a decorated export: `?gl_ChartsGet@@YA_KW4MODE@@_KAAUOutHierarchy@@AA_KG@Z` =
  `u64 gl_ChartsGet(MODE mode, u64 parent, OutHierarchy& out, u64& chart, WORD session)`, an overload of the `gl_ChartsGet`
  already used by `CfcDb.cs` that returns an `OutHierarchy` record per chart. It confirms the call pattern used below and is
  the natural read-only call to inspect chart hierarchy data (struct layout still unknown).
* `Hierelement` carries, besides its name, an 80-char and a 259-char string (a path); `s7jdbmsx` has `srv_SelectHierPicts`.
  Hypothesis: elements are picture/report references kept for the hierarchy container.
* **Callers not determined.** No PE imports `gl_Hier*` by name. Many ES binaries contain the full list of `gl_*` names, but as an
  identical table in each file, which looks like a statically linked `GetProcAddress` loader, not evidence of use.

Prototypes (x86 `cdecl`, return `u64` result code as in the rest of the API, 64-bit ids passed in two stack slots,
`WORD session` last). `argbytes` = highest `[ebp+x]` used minus 4.

| Function | Prototype | Notes | Confidence |
|---|---|---|---|
| `gl_HierCreate` (28) | `u64 gl_HierCreate(u64 tsOwner, const char* name, u64 parent, u64* outHierNode, WORD session)` | `parent` must be `HierNode`(0x10) or `Project`(0x1f); name ≤ 24 chars, `srv_NameCheck`; `srv_HierNodeExist` then `srv_HierNodeCreate`; `srv_TimestampUpdate(tsOwner)` | medium |
| `gl_HierDelete` (12) | `u64 gl_HierDelete(u64 hierNode, WORD session)` | type 0x10; iterates children with `tms_PcLinkNext` and stops on the end-of-list codes 0x23/0xa5 (same pair as the loop end in `gl_HiersGet`), i.e. probably deletes only if empty | medium |
| `gl_HiersDelete` (12) | `u64 gl_HiersDelete(u64 hierNode, WORD session)` | `srv_EleSetDelete` (deep delete) | medium |
| `gl_HierRename` (16) | `u64 gl_HierRename(u64 hierNode, const char* newName, WORD session)` | ≤ 24 chars, uniqueness under parent | high |
| `gl_HierElementCreate` (20) | `u64 gl_HierElementCreate(u64 parent, const char* name, u64* outElem, WORD session)` | parent `HierNode`/`Project`; name ≤ 22 chars | medium |
| `gl_HierElementDelete` (12) | `u64 gl_HierElementDelete(u64 elem, WORD session)` | type 0x3f | high |
| `gl_HierElementRename` (16) | `u64 gl_HierElementRename(u64 elem, const char* newName, WORD session)` | type 0x3f | high |
| `gl_HierElementAttributesGet` (16) | `u64 gl_HierElementAttributesGet(u64 elem, OutHierElement* out, WORD session)` | `out` 0x170 bytes ≈ `{char name[24]; char text[81]; char path[260];}` | medium (layout low) |
| `gl_HierElementAttributesSet` (16) | `u64 gl_HierElementAttributesSet(u64 elem, const InHierElement* in, WORD session)` | writes the 81- and 260-char fields | medium (layout low) |
| `gl_HierElementsGet` (24) | `u64 gl_HierElementsGet(int mode, u64 parent, OutHierElement* out, u64* ioElem, WORD session)` | `mode` FIRST=1/NEXT=2 iterator, `tms_KeyNext` | medium |
| `gl_HiersGet` (32) | `u64 gl_HiersGet(int mode, u64 parent, int kind, void* filterArg, u64* ioChild, OutHier* out, WORD session)` | parent `HierNode`/`Project`; `kind` 1..6 selects one of 4 filters; `out` 0x278 bytes; child may be HierNode/Chart/Hierelement | low |
| `gl_HierGet`, `gld_HierGet` (16) | `u64 gl_HierGet(u64 obj, void* out, WORD session)` | thin wrapper over an internal routine | low |
| `gl_ObjectHierAssign` (20) | `u64 gl_ObjectHierAssign(u64 obj, u64 hierNode, WORD session)` | `obj` = `Chart`(0x14) or `Hierelement`(0x3f); deletes old parent link, `srv_ObjectParentAssign` | medium |
| `gl_ObjectHierMove` (20) | `u64 gl_ObjectHierMove(u64 obj, u64 target, WORD session)` | `obj` HierNode/Chart/Hierelement, `target` HierNode/Chart | medium |
| `gl_ChartHierRename` (16) | `u64 gl_ChartHierRename(u64 chart, const char* hierName, WORD session)` | sets chart `nameHier`; may merge with a virtual object | medium |
| `cfc_BlockHierGet` (16) | `u64 cfc_BlockHierGet(u64 obj, OutPath* out, WORD session)` | `obj` Chart/Block/Cfc; returns logical path (`srv_LogicalPathGet`), out 0x118 bytes | medium |

Read-only use is safe inside an aborted transaction (same pattern as `CfcDb.cs`). **Do not write through these functions.**

### 2.3 SIMATIC Manager command interface (`Simatic.Simatic`)

Typelib `S7ABATCX.TLB` ("Simatic 1.0 Type Library", `{9A853AC1-BA8E-11D1-BAD8-0060086A411D}`) and `S7HCOM_X.TLB`
(`{5AFDED71-C7C6-11D1-8ABD-008029EC9565}`, hardware: stations, racks, modules, subnets, connections).

Relevant facts:

* `S7ObjectBaseType`: Project 74, Station 1314968, Program 37, SWItem 64, OnlineBlock 44, Block 18, Container 63, Source 65,
  **Plan 68**, SymbolTable 19. `S7PlanType`: `S7CFCPlan = 0x1101002`, `S7SFCPlan = 0x1101003`; `S7ContainerType`: `S7PlanContainer = 0x1101001`.
* `S7CollectionID` only has Project, Station, Program, SWItem, OnlineBlock, SymbolTable, MemCard GUIDs. **No PH, OS, picture or TH collection.**
* Every item (`IS7StdItem2`, `IS7Plan3`, `IS7Project3`, ...) has:
  * `IS7StdCollection* DoVerb([in] BSTR Verb, [in,opt] BSTR Filename, [in,opt] long Flags)` (id 27): `S7ABATCX.DLL` imports
    `AUTDoVerb` and forwards seven arguments to it (confirmed import and call site).
  * `long _HObject` (id 8): the AUT handle of the object.
  * `Collection(BSTR ID)`, `Child(BSTR ID)`, `Parent`, `Remove()`, `Copy(IDispatch* parent)`, `Name` (put).
* `ISimatic4` has hidden helpers `_CreateItem(long hObj, _IS7StdItemInternal* parent)`, `_CreateCollection`, `_CreateChild`,
  `_Enter2Update(long hObj)`, `_Enter2Std(long hObj)`, `UnattendedServerMode`.
  **Hypothesis:** wrapping an AUT handle of a PH folder with `_CreateItem` and calling `DoVerb("PICTOBJ")` would run
  "Create/update block icons". Getting that handle still needs the AUT API. Untested.

### 2.4 Automation Interface (closest thing to "PCS 7 COM Interfaces" on this install)

* Registry root `HKLM\SOFTWARE\Wow6432Node\Siemens\AutomationInterface`: type map for Project, CPU, Charts, CFC, SFC, Block,
  ControlModule, EquipmentModule, PlantHierarchyFolder, IOTag, Alarm, ..., plus `Unmanaged\OD\*` adapters:
  `AIaS7Project, AIaS7ES, AIaS7Block, AIaS7ControlModule, AIaS7ProcessObject, AIaS7Hardware, AIaS7IOTag, AIaS7Alarm,
  AIaS7PlantHierarchy, AIaS7UnspecificControllerTarget`, broker `AIS7OdBroker.dll`, browser `AIS7Browser.dll`.
* `AIaS7PlantHierarchy.dll` exports `TH_ObjectCreate, TH_ObjectDelete, TH_ObjectImport, TH_AttributeGet/Set/Update,
  TH_AttributesGet/Set/Update, TH_RelationAdd/Remove/Update, TH_ParentGet, TH_ObjectNameGet, TH_TypeNameGet, ...`
  (called by the broker with framework structures; not meant to be called directly).
* Public-ish C entry point: `ServiceInvocationExportLibrary.dll` (`__stdcall`, loads `ServiceInvocation.dll`):
  `_AI_RegisterService@4, _AI_UnRegisterService@0, _AI_CreateAutomationWorkingContextService@36,
  _AI_OpenAutomationWorkingContextService@28, _AI_CloseAutomationWorkingContextService@8,
  _AI_GetRootObjectOfAutomationWorkingContextService@12, _AI_GetChildObjectsService@20, _AI_GetParentService@16,
  _AI_GetRelatedObjectsService@24, _AI_GetAttributeService@16, _AI_GetAttributesService@20, _AI_SetAttributeService@16,
  _AI_SetAttributesService@12, _AI_CreateService@24, _AI_DeleteService@8, _AI_ImportService@40,
  _AI_SerializationService@20, _AI_ComparisonService@32, _AI_GenerationService@28, _AI_TemplateUpdateService@28,
  _AI_GetTypeNameService@20, _AI_GetSpecializedTypeNameService@20, _AI_ObjectHandle2ObjectReferenceService@12,
  _AI_GetCounterPartService@12, _AI_SetCounterPartService@12, _AI_DoEditService@8, _AI_IsDoEditSupportedService@8`
  (stdcall byte counts from the decorated names; parameter semantics not yet reversed).
  `s7jdbmox.dll` itself uses Open/Close working context + `ObjectHandle2ObjectReference` (only in `gl_MigrateToControlModule`).
* The same framework backs VXM (Version Cross Manager: `s7jvxcax.exe` "VXM.Diff.Document", TH adapter `s7jvthx.dll`) and
  `DifferenceViewer.dll`. Automation ProgIDs present but without a loadable type library: `VXM.Diff.Document` (typelib `VXM_Diff`
  `{61454AA3-E408-11D5-950A-0800062485B5}` is registered on `s7jvxcax.exe`, but `LoadTypeLib` failed, unresolved), `CfcEditor`,
  `CFC-Plan` (`S7JCFCAX.EXE`), `SfcEditor`, `Sfc.Document` (`s7jsfcax.exe`), `S7jieaEx.Document` (`s7jieaEx.exe`),
  `S7JWZAPX.PCS7Wizard` (`S7JWZAPX.dll`); `s7jvxmcomx.dll` has none either. Their interfaces could only be learned at runtime
  (`IDispatch::GetTypeInfo`), which was not done.
* Other PCS 7 typelibs present but not PH-related: `IPCS7_edsx`, `ipcs7_sbapi_x`, `ipcs7_sciapi_x`, `IPCS7_EpeEvent_x`, `pcs7cmnsvcpublisher`.

### 2.5 Recommended approach (a): PH folders and chart/picture assignment

In order of preference:

1. **Supported, file-based:** the Import/Export Assistant (IEA, `s7jieaEx.exe`; menu verbs `IEA_IMPORT` and `ProcessTag_IMPORT`
   on project and PH folder, confirmed). Product knowledge: the import file's hierarchy column creates PH folders and chart
   instances from process tag types. Works for new charts made from templates, not for moving existing charts.
2. **GUI automation of SIMATIC Manager** (desktop MCP on the VM): Insert New Object > Hierarchy folder, rename (F2), drag chart
   or picture into the folder, Plant Hierarchy > Create/Update Block Icons. Slow, but runs the real OM code paths including the CFC mirror.
   Needs exclusive use of the desktop.
3. **Automation Interface (`ServiceInvocationExportLibrary.dll`)**, to be reversed further: open a working context on the project,
   `_AI_CreateService` with type `PlantHierarchyFolder` under the project or a folder, set `Name`, then add the
   chart relation (through the ES adapter). This goes through the same adapters VXM uses, so OM and CFC data should stay
   consistent. Most promising programmatic route, but nothing is known yet about its structures.
4. **AUT API in-process** (`s7aaapix.dll`: `AUTOpenObjectSet`, `AUTCreateWithName(0x1101071, hParent, name, 0)`,
   `AUTAddLink` with relation `0x1101084`, `AUTSetName`, `AUTDoVerb`). Undocumented, needs the SIMATIC Manager object-set
   context; argument order of `AUTAddLink` and `AUTCreateWithName` is inferred from call sites only; a mistake can corrupt the
   project. Research only. Note that `IS7StdItem.DoVerb` in the Simatic COM interface forwards to `AUTDoVerb`, so OM verbs such as
   `COMPILE` or `OBJIMPORT` may be reachable from COM if an item for the right object can be obtained (hypothesis).
5. **Not recommended:** `gl_Hier*` writes. They create CFC-DB shadow objects without the OM object.

Pictures: create the PDL with Graphics Designer automation (section 3), then in SIMATIC Manager use the OS verb
`OBJIMPORT` ("Import WinCC objects", present in `s7omwinx.dll`'s verb list) to bring it into the PH, then move it into the folder.
Alternatively insert the picture directly in the PH folder (option 2), which makes `s7omwinx.dll` create the PDL itself.

Minimal test sequence (always on a **copy** of the project, nobody else having it open; read-only steps first):

1. Read-only: in the existing CFC reader, open an aborted transaction and call `gl_HiersGet(FIRST, projectId, kind=1..6, ...)`
   and `gl_HierElementsGet` under the project. Compare the names returned with the PH folders seen in SIMATIC Manager.
   This settles whether HierNodes map one-to-one to PH folders, to (PH folder × chart folder) containers, or to something else.
2. Read-only: `?gl_ChartsGet@@YA_KW4MODE@@_KAAUOutHierarchy@@AA_KG@Z` and `cfc_BlockHierGet` on a known chart; dump the raw
   `OutHierarchy` buffer and look for the PH path.
3. Read-only: list the AUT links of a PH folder (`AUTGetLinkedObjects(hFolder, 0x1101084, …)`) inside a SIMATIC session to see its charts/pictures.
4. Write test (copy only): precondition, the target PH folder has an AS assignment (charts) and an OS assignment (pictures),
   otherwise SIMATIC Manager refuses or creates nothing (`TH_SETASASSIGN` / `TH_SETOSASSIGN`). Create one PH folder and move one
   chart with option 2 or 3; then re-run steps 1 to 3 and check Plant Hierarchy > Check Consistency (`TH_CONSISTENCY`) and an OS compile.

Risks: project corruption if OM and CFC DB diverge; SIMATIC Manager locks (another user on the same project);
CFC "virtual object" merges when renaming hierarchical names; OS tag names change when charts move in the PH
if the PH name is part of the OS designation, which breaks existing picture connections and archives.

---

## 3. Part B: WinCC V7.0 SP3 Graphics Designer automation

### 3.1 Registered servers

| ProgID | CLSID | Server | Typelib |
|---|---|---|---|
| `grafexe.Application` (CurVer `Grafexe.Application.1`) | `{19BF8FB2-1536-11D4-9672-0080C714CEA7}` | `WINCC\bin\grafexe.exe` (LocalServer32) | "WinCC Graphics Designer 1.0 Type Library" `{0B7466A1-3457-11CE-9E08-0020AF363645}` in `grafexe.exe` |
| `CSApi` | `{8E84FC45-BDEA-11CE-BA6D-0020AF2EF19F}` | `grafexe.exe` | same |
| `WinCC.Graphics.Document` | `{0B7466A0-3457-11CE-9E08-0020AF363645}` | `grafexe.exe` | same |
| `Pdlserv.Document`, `PdlServer.App` | `{21E4D440-8246-11CF-A48D-0020AF2EF215}` | `PDLSERV.EXE` | none loadable |
| `HMIGenObjects.HMIGO(.1)` | `{89BD0E0C-E8FC-4F0B-B641-D9263D95CDEF}` | `WINCC\bin\HMIGENOBJECTS.DLL` | "HMI General Objects" `{FAAA8282-2F91-47D4-9F7A-3CDF05C611EB}` |
| `CCSSMConf.CCSSMConf.1` | | `WINCC\bin\CCSSMCONF.DLL` | Split Screen Manager configuration |
| `CCSSMGdo.CCSSMGdo.1` | | `WINCC\bin\CCSSMGDO.DLL` | Split Screen Manager GDO |
| `WinCC.CCHierarchyMx.1`, `WinCC.CCHierarchySrv.1` | | `CCPTMMXSERVER.DLL`, `CCPtmRTServer.exe` | Picture Tree Manager |
| `FaceplateScripting.*` | | `Common Files\Siemens\bin\FaceplateScripting.dll` | faceplate instance tags at runtime |

Also present: interop assemblies `WINCC\bin\Interop.GRAFEXELib.dll`, `Interop.CCCSAPILib.dll`, the test tool
`WINCC\uTools\PDLCSApiTest.exe`, and `CCODKGDO.tlb` (`HMIODK`, `ODKDM`, `ODKTextLib`: tags, archives, texts, single alarms).

### 3.2 VBA object model (`grafexe.Application`)

```
IHMIApplication {5AD27B19-F038-40B4-B788-8110336B5623}
  ActiveDocument, Documents, Visible (get/put), ProjectName, ProjectType, IsConnectedToProject,
  CurrentDataLanguage (get/put), SymbolLibraries, DefaultHMIObjects, Version, Commandline,
  DisableVBAEvents (get/put), DisablePerformanceWarnings (get/put), CopyPasteSettings, AddIns,
  ShowPropertiesDialog(), ShowTagDialog(), LoadDefaultConfig(BSTR), SaveDefaultConfig(BSTR)
IHMIDocuments {5598BADA-A845-4E32-AF86-B2CA9465C21F}
  IHMIDocument* Add([opt] HMIOpenDocumentType mode)
  IHMIDocument* Open(BSTR FileName, [opt] HMIOpenDocumentType mode)   ' 1 = visible, 2 = invisible
  Close(BSTR FileName), CloseAll(), SaveAll(), Item(VARIANT), Count
IHMIDocument {2F049420-E50E-44B7-A363-C943CE40955A}
  Save(), SaveAs(BSTR PathName), Close(), Import(HMIImportExportType, BSTR Path), Export(HMIImportExportType, BSTR Path)
  HMIObjects, Selection, Layers, Views, Events, Properties, Name, Path, Modified, Width, Height, BackColor, ...
  CopySelection(), PasteClipboard(), MoveSelection(VARIANT x, VARIANT y), IsRTLayerVisible / SetRTLayerVisible,
  CommonVBSCode (get/put), SetDeclutterObjectSize(long, long), LockedByCreatorID
IHMIObjects {676DD5CF-98FD-470E-92A7-FE1952CB96FD}
  IHMIObject* AddHMIObject(BSTR ObjectName, BSTR ProgID)          ' ProgID/type name, e.g. "HMIRectangle" (product knowledge; enumerate DefaultHMIObjects)
  IHMIObject* AddActiveXControl(BSTR ObjectName, BSTR ProgID)
  IHMIObject* AddOLEObject(BSTR ObjectName, BSTR ServerName, [opt] HMIOLEObjectCreationType, [opt] VARIANT_BOOL UseSymbol)
  IHMIObject* AddDotNetControl(BSTR, BSTR ControlType, VARIANT_BOOL InGAC, BSTR AssemblyInfo)
  IHMIObject* AddWPFControl(BSTR, BSTR, VARIANT_BOOL, BSTR)
  IHMICollection* Find([opt] VARIANT ObjectType, [opt] VARIANT ObjectName, [opt] VARIANT PropertyName)
  Item(VARIANT), Count
IHMIObject {BC8943AA-054F-4B7A-BAAF-CE51824C00D1}
  Type, ObjectName, Layer, Left, Top, Width, Height, Visible, Operation, PasswordLevel, ToolTipText (all IHMIProperty*)
  Properties (IHMIProperties: Item(VARIANT name)), Events, Selected, GroupParent, Delete(), ConnectionPoints
IHMIProperty {6AAC15F8-E207-48FF-982E-4D27583CB796}
  value (get/put, default member), Name, DisplayName, IsDynamicable, Dynamic, IsPublished
  IHMIActionDynamic* CreateDynamic(HMIDynamicCreationType DynType, [opt] BSTR Code)  ' 0 tag direct, 1 tag indirect, 2 C, 3 VBS, 4 Dynamic Dialog
  IHMIActionDynamic* CreateDynamicDialog(BSTR Code, long lResultType)
  DeleteDynamic(), DynamicStateType
IHMIFaceplateProperty {11E1AA32-...}: as IHMIProperty plus LDTexts, LDFonts, LDFontsType, ParentCookie
IHMIFaceplateObjects {25D764CF-...}: Parent, OriginalPropertyName(BSTR PublishedName)
IHMIEvent: Actions (IHMIActions.AddAction(HMIActionCreationType 0 C / 1 VBS / 2 direct connection)), EventType, EventName
IHMIScriptInfo: SourceCode (get/put), Trigger (IHMITrigger: Type, CycleType, VariableTriggers.Add(BSTR VarName, HMIVariableCycleType))
IHMIDirectConnection: SourceLink / DestinationLink (IHMISourceLink / IHMIDestLink: AutomationName, ObjectName, Type)
IHMIDynamicDialog: SourceCode, ResultType, AnalogResultInfos, BinaryResultInfo, BitResultInfo, CheckSyntax(...), ConvertToScript()
IHMILayers / IHMILayer: Name (get/put), MinZoom, MaxZoom, Number, LDNames
IHMISymbolLibrary: FolderItems, GetItemByPath(BSTR), FindByDisplayName(BSTR)
IHMIFolderItems: AddFolder(BSTR), AddItem(BSTR, IHMIObject*), AddFromClipBoard(BSTR), FindByDisplayName(BSTR)
IHMIFolderItem: Name, Type, DisplayName, PathName, CopyToClipboard(), Delete()
IHMISelectedObjects: CreateGroup(), CreateCustomizedObject(), Align*, SelectAll(), DeleteAll(), CopySelection(), DuplicateSelection()
```

Enums: `HMIImportExportType` EMF 0 / PDL 1; `HMIOpenDocumentType` Visible 1 / Invisible 2;
`HMIDynamicCreationType` VariableDirect 0, VariableIndirect 1, CScript 2, VBScript 3, DynamicDialog 4;
`HMIVariableCycleType` OnChange 0, 250ms 1, 500ms 2, 1s 3, 2s 4, 5s 5, 10s 6, 1min 7, ..., Window 235, Picture 255.

### 3.3 Classic ODK interface (`CSApi`, `ICSApi` {8E84FC46-BDEA-11CE-BA6D-0020AF2EF19F})

Project- and picture-addressed calls; return `char` (BOOL):

```
PDLCSCreate(Project, Picture)                          PDLCSOpen(Project, Picture) / PDLCSOpenEx(Project, Picture, flags)
PDLCSSave / PDLCSSaveAs / PDLCSSaveAll / PDLCSClose / PDLCSCloseAll
PDLCSNewObject(Project, Picture, ObjectTypeName, ObjectName)
PDLCSNewObjectEx(Project, Picture, guid.Data1, Data2, Data3, Data4_1, Data4_2, ObjectName)
PDLCSDeleteObject(Project, Picture, ObjectName)
PDLCSCopyObject(Project, SrcPicture, SrcObject, DstPicture, DstObject, flags)     <- block icon from a template picture
PDLCSSetProperty(Project, Picture, Object, Prop, VARIANT value) / PDLCSGetProperty(..., VARIANT* value)
PDLCSCreateProperty(Project, Picture, Object, Prop)
PDLCSEnumProperty(Ex) / PDLCSEnumPropertyType(Ex) / PDLCSEnumObjList(Ex) / PDLCSEnumGroupObjList / PDLCSEnumAvailableObjType
PDLCSSetLink(Project, Picture, Object, Prop, long LinkType, long Cycle, BSTR TagName)   <- tag connection
PDLCSRemoveLink(...same...) / VARIANT PDLCSGetLink(Project, Picture, Object, Prop)
PDLCSSetDirectConnect(Project, Picture, Object, Prop, VARIANT)
PDLCSSetAction(Project, Picture, Object, Prop, long BlobLen, VARIANT Code, long flags, long Trigger) / PDLCSGetAction / PDLCSDelAction
PDLCSEnumDynamics(...), PDLCSChangeStrings(...), PDLCSChangeProperties(Project, Picture, Prop, VARIANT structArray, long hWnd)
PDLCSImport(Project, Picture, DestPicture, flags), LoadPicture(Project, Picture), StartApp(long), ShowApp(), TerminateApp()
```

`PDLCSAPI.dll` exports the same functions as a flat C API (plus `PDLCSSetPropertyEx`, `PDLCSGetPropertyEx`, `PDLCSCreateEx`,
`PDLCSOpenWithID`, `PDLCSEnumObjByProperty`, `PDLCSSequenceLock/Release`, `PDLCSRegisterAPI`, `PDLCSSetCreatorID`, ...).
SIMATIC Manager (`s7omwinx.dll`) and the faceplate designer use this C API. Exact C signatures need the WinCC ODK headers
(`pdlcsapi.h`); not on the VM.

### 3.4 Block icons, Split Screen Manager, OS compile

* **Create/update block icons** = menu verb `TH_PICTOBJ` on project / PH folder → `s7jthomx.dll!THExtraPictureObjects(HOARRAY)`
  (confirmed, menu registry), log `TH_PICTPROT` → `THExtraShowPictureProt`.
  Template pictures `@PCS7Typicals*.pdl` (string `@PCS7TypicalsSFCTypes.pdl` in `s7jthomx.dll`; the template mechanism itself is product knowledge).
  `WINCC\bin\MasterGraphics.dll` exports `MGCreateObjects, MGChangeObjects(2), MGCreateMaintenanceObjects, MGCreateLBMObjects,
  MGExportObjects(2), MGImportObjects` and references `@PCS7Typicals`; `s7omwinx.dll` loads it dynamically
  (strings `MasterGraphics.dll`, `MGCreateObjects`, `MGCreateMaintenanceObjects`). Inferred chain:
  SIMATIC Manager PH verb → WinCC OM → `MGCreateObjects`. Not verified by cross-reference.
* **OS compile**: OS-object verbs in `s7omwinx.dll`:
  `EDIT;EDITATTR;PRINT;HELP;OBJIMPORT;OSSIMULATION;OSEXPORTPCK;SERVERDATA;PROTOCOL;DOWNLOAD;COMPILE;SHOW_DOWNLOAD_LOG;
  MAKE_SET_SETTINGS;MAKE_CHECK_SETTINGS;MAKE_COMPILE;MAKE_LOAD;MAKE_SHOW_LOG;MAKE_GET_TS_LOG;MAKE_GET_ONLINE_STATUS;WINCCOMVERB;`
  and `CWinCC_Itf::OnCompileSilent`. The SIMATIC Manager menu entry `COMPILE` is registered as a generic OM verb (`(Default)=OM`,
  `Verb=COMPILE`), i.e. dispatched through `AUTDoVerb` to the selected object's OM. Whether `IS7StdItem.DoVerb("COMPILE")` reaches it
  depends on getting an item for the OS object, which the Simatic collections do not offer (hypothesis, see 2.3).
  A command-line trigger was not searched for; none is known.
  Product knowledge: "Derive picture hierarchy from plant hierarchy" is a PH setting (`TH_DEFINETH`) and the picture tree is
  pushed into WinCC PTM during OS compile.
* **Split Screen Manager**: `CCSSMConf` (`ICCSSMConf` {8FF02667-37E4-4ED2-9D6C-8170B614422B}): `Connect(BSTR project, long lang)`,
  `DisConnect()`, `ReadArea/WriteArea`, `ReadLayoutData/WriteLayoutData`, `ImportData(BSTR file)`, `WriteTagLoggingCycles`, many settings
  (`OverwriteDynwiz`, `OverwriteScreenComp`, `CountFaceplatesMonitor`, ...). This is the OS Project Editor back end.
* **Picture Tree Manager**: `PtmGDO` (`ICCPtmGDO`): `Connect(path, mode, localID)`, `InsertNode`, `InsertPictureIntoNode`,
  `RemoveNode`, `SaveHierarchy`, `GetRootNode`, ... In PCS 7 with "derive picture hierarchy from PH" enabled, PTM is overwritten
  at OS compile, so editing it directly is pointless.

### 3.5 Recommended approach (b): WinCC picture editing

1. Use **`grafexe.Application`** (out-of-process COM, late binding is fine) for creating/editing pictures:
   `Documents.Open(path, hmiOpenDocumentTypeInvisible)`, `HMIObjects.AddHMIObject`, `Properties("X").value = ...`,
   `Properties("OutputValue").CreateDynamic(hmiDynamicCreationTypeVariableDirect, "tag")`, `Save`, `Close`.
2. Use **`CSApi`** when a picture/object/property path is all you have, or for `PDLCSCopyObject` (copy a block icon from
   `@PCS7Typicals.pdl` into a process picture) and `PDLCSSetLink`.
3. For PCS 7 block icons, prefer the system function (Create/update block icons) so that `tagname`/server prefix and
   faceplate links are filled in consistently; use automation only to place, resize or retarget icons afterwards.
4. Tags, texts, archives, single alarms: `HMIGenObjects.HMIGO` or `HMIODK` (not pictures).

Preconditions and risks:

* Graphics Designer works on the project currently open in WinCC Explorer (`ProjectName`, `IsConnectedToProject`). The OS project
  must be open, normally in the interactive desktop session. A COM client started over SSH runs in a non-interactive session and
  will start its own `grafexe.exe` there (or fail): run the automation inside the logged-on user's session.
* Another person using Graphics Designer at the same time: concurrent edits of the same PDL, modal dialogs blocking the server.
  Check `LockedByCreatorID` and open documents first.
* OS compile and "Create/update block icons" overwrite icons and dynamics they generate; manual changes to generated objects can be lost.
* Tag names in PCS 7 come from the PH/chart/block path; a rename in the PH invalidates connections made by hand.

Minimal test sequence (copy of the OS project, interactive session, Graphics Designer otherwise closed):

1. `app = CreateObject("grafexe.Application")`; read `app.ProjectName`, `app.Version`, `app.IsConnectedToProject`.
2. Discover names instead of assuming them: enumerate `app.DefaultHMIObjects` (object `Type` names / ProgIDs) and, via `CSApi`,
   `PDLCSEnumAvailableObjType(project, i)`; open an existing process picture invisibly and list an I/O field's `Properties`
   to find the output-value property name.
3. `doc = app.Documents.Add(2)`; `doc.SaveAs("<GraCS>\zz_test.pdl")`.
4. `o = doc.HMIObjects.AddHMIObject("io1", <ProgID from step 2>)`; set `Left/Top/Width/Height`;
   `o.Properties(<value property>).CreateDynamic(0, "<existing tag>")`; `doc.Save()`; `doc.Close()`.
5. Re-open and enumerate `HMIObjects` / `Properties` / `Dynamic` to check.
6. `CSApi`: list the objects of the template picture (`PDLCSEnumObjList(project, "<@PCS7Typicals…>.pdl", i)`), then
   `PDLCSCopyObject(project, "<template>.pdl", "<icon>", "zz_test.pdl", "icon1", 0)` and read back its properties.
7. Delete `zz_test.pdl` from the copy.

---

## 4. Files and objects referenced

* `STEP7\S7BIN\s7jdbmox.dll`, `s7jdbmsx.dll`, `s7jdotsx.dll` (CFC DB API, services, schema)
* `STEP7\S7BIN\s7jthomx.dll` (TH object manager), `s7jomcsx.dll` (CFC/SFC object manager), `s7omwinx.dll` (WinCC object manager)
* `STEP7\S7BIN\AI*.dll`, `ServiceInvocation.dll`, `ServiceInvocationExportLibrary.dll`, `DataExchangeFramework.dll`, `CLIMediator.dll`
* `STEP7\S7BIN\S7ABATCX.DLL/.TLB`, `S7HCOM_X.DLL/.TLB` (Simatic command interface)
* `WINCC\bin\grafexe.exe`, `PDLCSAPI.dll`, `ccCSApi.dll`, `MasterGraphics.dll`, `HMIGENOBJECTS.DLL`, `CCSSMCONF.DLL`, `CCSSMGDO.DLL`,
  `CCPTMMXSERVER.DLL`; `WINCC\interfaces\CCODKGDO.tlb`, `CCPtmGdo.tlb`, `CCPtmAso.tlb`, `CCGraphicsASO.tlb`
* Registry: `HKCR\grafexe.Application`, `HKCR\CSApi`, `HKCR\HMIGenObjects.HMIGO`,
  `HKLM\SOFTWARE\Wow6432Node\Siemens\AutomationInterface`

## 5. Open points

* Reverse the `_AI_*Service` parameter structures (start from `s7jdbmox!gl_MigrateToControlModule`, the only known caller).
* Confirm the direction of `AUTAddLink(…, 0x1101084, …)` (folder → child) by reading AUT links of a known PH folder.
* Confirm the HierNode ↔ PH folder mapping with the read-only test in 2.5 step 1; identify OM types `0x1101014/15`.
* Runtime `IDispatch::GetTypeInfo` on `CFC-Plan`, `S7jieaEx.Document`, `S7JWZAPX.PCS7Wizard`, `VXM.Diff.Document` (needs starting them: not done).
* Get the WinCC ODK header for exact `PDLCSAPI.dll` C signatures, or use the `CSApi` COM wrapper instead.
* Prototypes of `THExtraPictureObjects` and `MGCreateObjects`, if a headless "create block icons" is wanted.

---

## 6. GUI automation of SIMATIC Manager (implemented: `phtool\Pcs7PhTool.exe`, verified live on a sandbox copy)

Option 2 of section 2.5, now implemented. English menus (PCS 7 V8.0). The tool resolves menu items by caption at run time
(`WM_INITMENU`/`WM_INITMENUPOPUP`, then `PostMessage(WM_COMMAND, id)`), reads the tree/list views with
`TVM_*`/`LVM_*` in remote memory, and refuses any `PLC` menu command or anything containing "Download".

| Operation | UI path (plant view unless noted) | Dialogs met | How the tool answers |
|---|---|---|---|
| Plant view | `View > Plant View` (opens a second project window "<project> (Plant View) -- <folder>") | none | `WM_MDIACTIVATE` between the two project windows |
| Insert PH folder | select parent in tree, `Insert > Technological Objects > Hierarchy Folder` (menu caption "1 Hierarchy Folder") | none; default name depends on level (`Unit(n)`, `Function(n)`), no label edit; list does not repaint until F5 | new folder found by diffing the parent's children |
| Rename PH folder | `Edit > Object Properties...` | "Properties - Hierarchy Folder -- <path>" (property sheet; Name = Edit 1012 on the "General" page, OK = 1) | title checked against the expected path, WM_SETTEXT, OK. "Picture name for OS" follows the new name |
| Move chart | chart in a PH folder: plant view list, `Edit > Cut`; not in PH: component view, program `Charts` folder, `Edit > Cut`. Then target folder in tree, `Edit > Paste` | none; status bar "'Insert CFC': was executed successfully for 1 of 1 objects." | verified in the target list; the chart stays the same object (no copy) |
| Move picture | picture known to SIMATIC Manager: component view, OS object list (column "PH Assignment"), `Edit > Cut`; target folder, `Edit > Paste` | none; status bar "'Insert Picture': ..." | a PDL made in Graphics Designer is not listed until `Options > OS > Import WinCC objects` (OS selected; box "Import WinCC objects (310:89)", OK) |
| Block icons | folder in tree, `Options > Plant Hierarchy > Create/Update Block Icons...` | "Create/Update Block Icons" (picture list = ListBox 1114, HID composition ComboBox 1025, "Lower hierarchy levels included" ComboBox 1026; OK/Apply/Cancel); at the end "Create/Update Block Icons (3283:5053)": compile the OSs ... "Do you want to view the function log now?" Yes/No | OK; then Yes: only Yes writes `<project>\AMOBJS\THPOFile.log` and opens it in WordPad, which the tool reads and closes |
| Check consistency | folder or project in tree, `Options > Plant Hierarchy > Check Consistency` | "Check Consistency - Log": one tab per finding category (e.g. "Names with Parentheses"), list 1073 with "Object type / Project / library / Path in the plant view / Path in the component view", Close = 8 | each tab read with `TCM_SETCURFOCUS`, then Close. Logs also in `AMOBJS\Cons*.log` |
| OS compile | component view, OS object in tree, `Edit > Compile` (Ctrl+B) | "Wizard: Compile OS" in a separate process `s7uvmapx.exe`, appears after ~10 s while SIMATIC Manager stays enabled: Introduction / Assignment of areas to Operator Stations / network connections / data and scope (default: Tags and messages, SFC Visualization, Picture Tree, Entire OS with memory reset, Create server data) / summary (Edit 1024) with "Compile" (12325). End: "Compile OS (302:300)" "The compilation was completed without errors and warnings." | wizard buttons need real mouse clicks (PSM_PRESSBUTTON greys Next and stalls); the tool brings the wizard to the foreground and clicks Next/Compile, then waits until s7uvmapx has ended |

Pitfalls seen:
* "s7omwinx: This action is not possible because project ...\OS(1).Mcp is open on computer ." (empty computer name) came
  in two situations: (1) on the copied project before WinCC Explorer had been reopened with "Start server locally" (the OS
  project still named the server of the original computer; after the reopen the compile worked), most likely the main cause;
  (2) a second `Edit > Compile` while a compile wizard was still starting. The tool refuses to start while an `s7uvmapx`
  process exists and reports the message otherwise.
* Create/Update Block Icons removes the icons of a picture whose folder charts have no operator control and monitoring
  blocks ("All the block icons in the picture will be deleted" in THPOFile.log).
* The compile log is `<project>\TRANSFER.LOG`, rewritten by every compile; the tool returns its header, the lines with
  error/warning and its end.
* A mouse click on an already selected tree or list item starts an in-place rename: the tool never clicks items, it selects
  them with `TVM_SELECTITEM` / `LVM_SETITEMSTATE` and expands branches with a posted VK_RIGHT (lazy branches).
* `BM_CLICK` is lost when the dialog is not the active window: buttons are pressed with `WM_COMMAND(id, BN_CLICKED)` to the parent.
* Closing WinCC Explorer offers "Exit WinCC Explorer" / "Close project and exit WinCC Explorer"; reopening a copied OS project
  asks "WinCC Explorer - Server not available" (configured server missing) with "Start server locally".
