using System.ComponentModel;
using ModelContextProtocol.Server;
using Pcs7Mcp.Backend;
using static Pcs7Mcp.Tools.ToolRunner;

namespace Pcs7Mcp.Tools;

/// <summary>Registered only in read-write mode. Every tool previews first and acts only with confirm=true.</summary>
[McpServerToolType]
public sealed class S7WriteTools(IPcs7Backend pcs7)
{
    private const string FileHelp = "Absolute path of the file on this PC (sent to the PCS 7 machine automatically; a path that does not exist here is used as a path on the PCS 7 machine):";
    private const string ConfirmHelp = "false (default) = preview only, with what would be replaced; true = execute (only after explicit user approval)";
    private const string KeepSafeHelp = "Names that must never be replaced, whatever the other arguments say";

    [McpServerTool(Name = "s7_import_source", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Imports an STL/SCL source file from disk into the Sources folder of a program. Does not compile it. The preview tells whether a source with that name exists and which blocks the file declares.")]
    public Task<string> ImportSource(
        [Description("Project name or path")] string project,
        [Description("Program name or LogPath")] string program,
        [Description(FileHelp + " .awl/.scl/.inp source file")] string filePath,
        [Description("Source name in the project (default: file name)")] string? sourceName = null,
        [Description("Replace an existing source with the same name")] bool overwrite = false,
        [Description(KeepSafeHelp + " (source names)")] string[]? keepSafe = null,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        var args = Args(new { project, program, filePath, sourceName, overwrite, keepSafe });
        if (!confirm) return PreviewAsync("Import source into project", new { project, program, filePath, sourceName, overwrite, keepSafe },
            () => pcs7.InvokeAsync("s7_preview_import_source", args));
        return RunAsync(() => pcs7.InvokeAsync("s7_import_source", args));
    }

    [McpServerTool(Name = "s7_compile_source", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Compiles an STL/SCL source of the program: creates the blocks defined in it. A block that already exists is replaced only with overwrite=true, and never when it is know-how protected or listed in keepSafe: the server reads the declarations in the source first and refuses otherwise. Returns the compiler log and what was created or replaced.")]
    public Task<string> CompileSource(
        [Description("Project name or path")] string project,
        [Description("Program name or LogPath")] string program,
        [Description("Source name")] string source,
        [Description("Replace blocks that already exist in the program (default false: refused)")] bool overwrite = false,
        [Description(KeepSafeHelp + " (blocks, absolute like FC990 or symbolic)")] string[]? keepSafe = null,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        var args = Args(new { project, program, source, overwrite, keepSafe });
        if (!confirm) return PreviewAsync("Compile source (the blocks it declares are created or replaced)", new { project, program, source, overwrite, keepSafe },
            () => pcs7.InvokeAsync("s7_preview_compile_source", args));
        return RunAsync(() => pcs7.InvokeAsync("s7_compile_source", args));
    }

    [McpServerTool(Name = "s7_compile_charts", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Compiles all CFC/SFC charts of a program (chart folder compile, generates the program blocks). Returns the result and the CFC protocols written by this compile: compileLog (GS7PROT.OUT, with error and warning counts) and moduleDriverLog (S7MODLOG.OUT); current=false means the file was not rewritten by this run. Does not download to the PLC.")]
    public Task<string> CompileCharts(
        [Description("Project name or path")] string project,
        [Description("Program name or LogPath")] string program,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        if (!confirm) return Task.FromResult(Preview("Compile all CFC/SFC charts of the program", new { project, program }));
        return RunAsync(() => pcs7.InvokeAsync("s7_compile_charts", Args(new { project, program })));
    }

    [McpServerTool(Name = "s7_compile_station", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Compiles the hardware configuration of a station (generates system data) or only runs the consistency check.")]
    public Task<string> CompileStation(
        [Description("Project name or path")] string project,
        [Description("Station name")] string station,
        [Description("true = consistency check only, nothing generated")] bool consistencyCheckOnly = true,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        if (!confirm) return Task.FromResult(Preview(consistencyCheckOnly ? "Hardware consistency check" : "Compile hardware configuration (system data regenerated)", new { project, station }));
        return RunAsync(() => pcs7.InvokeAsync("s7_compile_station", Args(new { project, station, consistencyCheckOnly })));
    }

    [McpServerTool(Name = "s7_import_symbols", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Imports symbols from an sdf/asc/dif/seq file into the symbol table of a program. For .sdf files the preview compares the file with the current table (new symbols, conflicts by name or operand) and the current table is exported first as a backup.")]
    public Task<string> ImportSymbols(
        [Description("Project name or path")] string project,
        [Description("Program name or LogPath")] string program,
        [Description(FileHelp + " symbol file")] string filePath,
        [Description("insert (only new symbols), overwrite-name or overwrite-operand")] string mode = "insert",
        [Description(KeepSafeHelp + " (symbol names or operands like 'FC 990'; .sdf files only)")] string[]? keepSafe = null,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        var args = Args(new { project, program, filePath, mode, keepSafe });
        if (!confirm) return PreviewAsync("Import symbols into symbol table", new { project, program, filePath, mode, keepSafe },
            () => pcs7.InvokeAsync("s7_preview_import_symbols", args));
        return RunAsync(() => pcs7.InvokeAsync("s7_import_symbols", args));
    }

    [McpServerTool(Name = "s7_import_station", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false),
     Description("Imports a station (racks, modules, parameters) from a .cfg file into a project.")]
    public Task<string> ImportStation(
        [Description("Project name or path")] string project,
        [Description(FileHelp + " .cfg file")] string filePath,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        if (!confirm) return Task.FromResult(Preview("Import station from .cfg", new { project, filePath }));
        return RunAsync(() => pcs7.InvokeAsync("s7_import_station", Args(new { project, filePath })));
    }

    [McpServerTool(Name = "s7_set_object_properties", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false),
     Description("Changes comment, author or family (blocks only) of a block, source or chart. Omitted values are left unchanged.")]
    public Task<string> SetObjectProperties(
        [Description("Project name or path")] string project,
        [Description("Program name or LogPath")] string program,
        [Description("Folder kind: blocks, sources or charts")] string kind,
        [Description("Object name")] string name,
        [Description("New comment")] string? comment = null,
        [Description("New author")] string? author = null,
        [Description("New family (blocks only)")] string? family = null,
        [Description(ConfirmHelp)] bool confirm = false)
    {
        if (!confirm) return Task.FromResult(Preview("Change object properties", new { project, program, kind, name, comment, author, family }));
        return RunAsync(() => pcs7.InvokeAsync("s7_set_object_properties", Args(new { project, program, kind, name, comment, author, family })));
    }

    [McpServerTool(Name = "s7_save", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false),
     Description("Saves all pending changes made through the command interface.")]
    public Task<string> Save()
        => RunAsync(() => pcs7.InvokeAsync("s7_save", Args(new { })));
}
