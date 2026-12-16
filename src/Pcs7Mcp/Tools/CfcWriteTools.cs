using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;
using Pcs7Mcp.Backend;
using static Pcs7Mcp.Tools.ToolRunner;

namespace Pcs7Mcp.Tools;

/// <summary>
/// Changes to CFC/SFC charts through the CFC database API (Pcs7CfcReader.exe "apply" on the PCS 7 machine).
/// Registered only in read-write mode. confirm=false runs every change inside a transaction that is rolled back
/// (a real preview with old and new values); confirm=true commits, all or nothing.
/// </summary>
[McpServerToolType]
public sealed class CfcWriteTools(IPcs7Backend pcs7)
{
    private const string ChangesHelp =
        "Array of changes, applied in order in ONE transaction (all or nothing). Pins are 'chart\\block.pin' " +
        "(structure members with dots, e.g. 'TIC101\\PID.SP_Ext.Value'). Operations: " +
        "{op:'setValue', path, value} sets an input/parameter value; " +
        "{op:'connect', from:'chart\\block.out', to:'chart\\block.in'} interconnects two pins (also across charts); " +
        "{op:'disconnect', to:'chart\\block.in'} removes the interconnection on an input; " +
        "{op:'createBlock', chart, name, type, x?, y? | near?:'Block', dx?, dy?, visible?:'default'|'all'|'none'|[pins], archive?:'default'|'none', avoidOverlap?, comment?} inserts a block instance of a block type already in the program (archiving copied from the other instances of the type unless archive:'none') " +
        "(without x/y it is placed automatically in a free spot; a block on a sheet border or too close to another one is drawn by the CFC editor WITHOUT I/Os, the result warns about it); " +
        "{op:'deleteBlock', chart, block} deletes a block with its interconnections; " +
        "{op:'renameBlock', chart, block, name} renames a block (max 16 chars; interconnections follow, the OS tag names change: compile the OS); " +
        "{op:'connectSymbol', path, symbol} connects a pin to a symbol of the symbol table, {op:'disconnectSymbol', path, symbol?} removes it; " +
        "{op:'setInputCount', chart, block, count} number of I/Os of an extensible block (AND, OR...; also createBlock inputs:n); " +
        "{op:'setPosition', chart, block, x?, y? | near?} moves a block; {op:'getPositions', chart}; {op:'checkLayout', chart, fix?:false} lists (fix:true moves) blocks the editor shows without I/Os; " +
        "{op:'setVisible', chart, block, pins:[..]|'all'|'connected', visible} shows/hides pins; " +
        "{op:'setBlockAttributes', chart, block, operatorControl?, createBlockIcon?, blockIcon?:'1', readBack?} block OS attributes (S7_m_c = WinCC tags, block icon); " +
        "{op:'setPinAttributes', chart, block, pin, archive?:'none'|'shortterm'|'longterm', unit?, shortcut?, text0?, text1?} pin archiving (archive tags at OS compile) and the OS texts of a pin (max 16 chars, '' removes; only on pins whose block type declares S7_unit/S7_shortcut/S7_string_0/1, read back and refused otherwise); " +
        "{op:'getAttributes', chart, block, all?} reads them (archived structure members included); " +
        "{op:'createChart', name, parent} creates a chart inside a chart (top-level charts: SIMATIC Manager); " +
        "{op:'addInterfacePin', chart, name, dir:'IN'|'OUT'|'IN_OUT', type, value?, comment?} adds a chart I/O; " +
        "{op:'setComment', path|chart+block, comment} sets a pin, block or chart comment; " +
        "SFC (steps/transitions by name or number): {op:'sfcInsertStep', chart, after:step, name?, transitionName?}; " +
        "{op:'sfcInsertBranch', chart, after:step, transitions:[one per lane], step?} alternative branch then the joining step; " +
        "{op:'sfcInsertJump', chart, after:transition, target:step, step?, jumpTransition?, nextTransition?}; " +
        "{op:'sfcSetStep'|'sfcSetTransition', chart, step|transition, name?, comment?}; {op:'sfcAddAssignment', chart, step, action:'init'|'process'|'term', left, right}; " +
        "{op:'sfcSetCondition', chart, transition, operator:'AND'|'OR', terms:[{left, cmp?, right?}]}; {op:'sfcClearCondition', chart, transition}. " +
        "On CFC V9/V10 a subset is available: values, connect, symbols, createBlock, renameBlock, block comment, setInputCount (calls verified on CFC V9.0 SP7) and the SFC operations (not yet verified on V9: preview first, check in the editor); the others are refused with an explanation.";

    [McpServerTool(Name = "cfc_apply_changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Modifies CFC/SFC charts of a PCS 7 project directly in the CFC database: pin values, interconnections, new blocks, new charts, chart I/Os, comments, SFC, plant hierarchy. " +
                 "confirm=false (default) executes the changes in a transaction and rolls it back: the result shows, per change, what was resolved, the old and new value, or the error. " +
                 "confirm=true commits only if every change succeeds. Close the CFC/SFC editor of the project first. After a commit, compile the charts (s7_compile_charts) and check them in the editor. Never downloads to the PLC.")]
    public Task<string> ApplyChanges(
        [Description("Project name or path (as returned by s7_list_projects)")] string project,
        [Description(ChangesHelp)] JsonElement changes,
        [Description("false (default) = preview (rolled back); true = commit (only after explicit user approval)")] bool confirm = false,
        [Description("CFC database (ES_LOC\\<n>) when the project has several chart folders, e.g. \"1\"; default: the one containing the first chart named in the changes")] string? database = null)
    {
        var list = JToken.Parse(changes.ValueKind == JsonValueKind.String ? changes.GetString()! : changes.GetRawText());
        if (list is not JArray) throw new ArgumentException("changes must be a JSON array");
        var args = Args(new { project, confirm, database });
        args["changes"] = list;
        return RunAsync(() => pcs7.InvokeAsync("cfc_apply_changes", args));
    }
}
