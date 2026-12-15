using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;
using Pcs7Mcp.Backend;
using static Pcs7Mcp.Tools.ToolRunner;

namespace Pcs7Mcp.Tools;

/// <summary>
/// Plant Hierarchy (PH) and OS compile of a PCS 7 V8 project. The PH is not reachable through the SIMATIC COM interface:
/// the agent drives the SIMATIC Manager window of the interactive session with its own menu commands (Pcs7PhTool.exe).
/// </summary>
[McpServerToolType]
public sealed class PhTools(IPcs7Backend pcs7)
{
    internal const string Preconditions =
        "Preconditions: SIMATIC Manager must be open on the PCS 7 machine with this project, in the interactive session of the agent, " +
        "with no dialog open; nobody may use that desktop while the tool runs (it selects tree items and posts menu commands). ";

    [McpServerTool(Name = "ph_read", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Reads the Plant Hierarchy (plant view) of a PCS 7 project: every hierarchy folder with its subfolders and the objects it contains " +
                 "(CFC/SFC charts and process tags with AS assignment, pictures and reports with OS assignment). " +
                 "includeUnassigned=true also lists the charts and pictures that are not in the plant hierarchy (from the component view). " +
                 Preconditions + "Changes only the selection in SIMATIC Manager, never the project.")]
    public Task<string> Read(
        [Description("Project name as shown in SIMATIC Manager")] string project,
        [Description("Only this folder and below, e.g. \"Area1\\\\Unit1\" (default: whole plant hierarchy)")] string? path = null,
        [Description("Maximum folder depth below path (default: unlimited)")] int? depth = null,
        [Description("Also list charts and pictures not assigned to any folder")] bool includeUnassigned = false)
        => RunAsync(() => pcs7.InvokeAsync("ph_read", Args(new { project, path, depth, includeUnassigned })));
}

/// <summary>Plant Hierarchy changes, block icons, consistency check and OS compile (read-write mode only).</summary>
[McpServerToolType]
public sealed class PhWriteTools(IPcs7Backend pcs7)
{
    private const string ChangesHelp =
        "Array of changes executed in order. Paths are below the project, e.g. 'Area1\\\\Unit1'. Operations: " +
        "{op:'createFolder', parent, name} inserts a hierarchy folder (Insert > Technological Objects > Hierarchy Folder, then renamed); " +
        "{op:'renameFolder', path, name}; " +
        "{op:'moveChart', chart, to, source?} moves a CFC/SFC chart into a folder (Edit > Cut / Edit > Paste; a chart not yet in the plant hierarchy is taken from its chart folder in the component view); " +
        "{op:'movePicture', picture, to, source?} same for a WinCC picture (it must be known to SIMATIC Manager: pictures made in Graphics Designer need Options > OS > Import WinCC objects first). " +
        "source = component view container ('Station\\\\CPU\\\\Program\\\\Charts' or 'PC Station\\\\WinCC Appl.\\\\OS') when the name is not unique. No delete operation.";

    [McpServerTool(Name = "ph_apply_changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Changes the Plant Hierarchy of a PCS 7 project through SIMATIC Manager's own commands: create and rename hierarchy folders, move charts and pictures between folders. " +
                 "confirm=false (default) changes nothing: it resolves every path, name and source and reports the planned steps or the error. " +
                 "confirm=true executes the changes in order and verifies each one; the first failure stops the run and there is NO rollback (changes already done stay). " +
                 "Moving a chart can change the hierarchical names used by the OS (tags, alarms): compile the OS afterwards. " +
                 PhTools.Preconditions)]
    public Task<string> ApplyChanges(
        [Description("Project name as shown in SIMATIC Manager")] string project,
        [Description(ChangesHelp)] JsonElement changes,
        [Description("false (default) = preview, nothing changed; true = execute (only after explicit user approval)")] bool confirm = false)
    {
        var list = JToken.Parse(changes.ValueKind == JsonValueKind.String ? changes.GetString()! : changes.GetRawText());
        if (list is not JArray) throw new ArgumentException("changes must be a JSON array");
        var args = Args(new { project, confirm });
        args["changes"] = list;
        return RunAsync(() => pcs7.InvokeAsync("ph_apply_changes", args));
    }

    [McpServerTool(Name = "ph_update_block_icons", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Runs Plant Hierarchy > Create/Update Block Icons on a hierarchy folder: places or updates the PCS 7 block icons in the pictures of that folder (and of the lower levels set in the dialog). " +
                 "confirm=false opens the dialog, returns the list of pictures it would process and cancels. confirm=true presses OK, waits for the end and returns the messages and the block icons log. " +
                 "It overwrites block icons generated earlier and REMOVES the block icons of a picture when the charts of its folder have no operable blocks. " +
                 "The OS project must be open in WinCC Explorer. " + PhTools.Preconditions)]
    public Task<string> UpdateBlockIcons(
        [Description("Project name as shown in SIMATIC Manager")] string project,
        [Description("Hierarchy folder, e.g. \"Area1\\\\Unit1\"")] string path,
        [Description("false (default) = preview; true = create/update the icons (only after explicit user approval)")] bool confirm = false,
        [Description("Read and return the block icons log afterwards (default true)")] bool readLog = true)
        => RunAsync(() => pcs7.InvokeAsync("ph_update_block_icons", Args(new { project, path, confirm, readLog })));

    [McpServerTool(Name = "ph_check_consistency", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false),
     Description("Runs Plant Hierarchy > Check Consistency on a folder (or the whole project) and returns the check log, one list per log tab (e.g. names with parentheses, folders without AS/OS assignment). " +
                 "It changes only the stored check log, not the project. confirm=false only resolves the folder. " + PhTools.Preconditions)]
    public Task<string> CheckConsistency(
        [Description("Project name as shown in SIMATIC Manager")] string project,
        [Description("Hierarchy folder (default: whole project)")] string? path = null,
        [Description("false (default) = preview; true = run the check")] bool confirm = false)
        => RunAsync(() => pcs7.InvokeAsync("ph_check_consistency", Args(new { project, path, confirm })));

    [McpServerTool(Name = "os_compile", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Compiles an OS of the project (component view, OS object, Edit > Compile, 'Wizard: Compile OS'): transfers tags, messages and the picture hierarchy from the AS/PH to the WinCC project. " +
                 "Goes through the wizard with the settings it shows (PCS 7 default: entire OS with memory reset, tags and messages, SFC visualization, picture tree, block icons, server data; the pages are returned) and never downloads to the OS. " +
                 "Returns the final message and the compile log (TRANSFER.LOG: options, lines with errors/warnings, summary). confirm=false only finds the OS object. " +
                 "The wizard needs real mouse clicks: the console session of the PCS 7 machine must be connected and unlocked, and the mouse pointer moves. " +
                 "Refused by SIMATIC Manager when the WinCC project is registered as open on another computer (a copied project: open it once in WinCC Explorer with 'Start server locally'). " + PhTools.Preconditions)]
    public Task<string> CompileOs(
        [Description("Project name as shown in SIMATIC Manager")] string project,
        [Description("OS object name, e.g. \"OS(1)\", or its component view path")] string os,
        [Description("false (default) = preview; true = compile (only after explicit user approval)")] bool confirm = false)
        => RunAsync(() => pcs7.InvokeAsync("os_compile", Args(new { project, os, confirm })));
}
