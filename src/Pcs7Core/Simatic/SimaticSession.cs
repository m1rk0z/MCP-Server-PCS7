using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Pcs7Core.Com;
using static Pcs7Core.Com.ComObj;

namespace Pcs7Core.Simatic;

/// <summary>
/// Wraps the SIMATIC Manager command interface ("Simatic.Simatic", STEP 7 V5.x / PCS 7 V8 ... V10).
/// Every public method marshals its work onto the STA thread.
/// </summary>
public sealed class SimaticSession
{
    private readonly StaDispatcher _sta;
    private readonly CoreOptions _options;
    private object? _simatic;

#if NET
    // STEP 7 writes some exports in Windows-1252: .NET 8 needs the code page provider for it.
    static SimaticSession() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif

    public SimaticSession(StaDispatcher sta, CoreOptions options)
    {
        _sta = sta;
        _options = options;
    }

    public string WorkDir => _options.WorkDir;
    private string LogDir => Path.Combine(_options.WorkDir, "_logs");
    private string VerbLogPath => Path.Combine(LogDir, "simatic_verb.log");

    public Task<T> RunAsync<T>(Func<T> func, CancellationToken ct = default) => _sta.InvokeAsync(func, ct);

    // ------------------------------------------------------------------ core objects

    private object Simatic
    {
        get
        {
            if (_simatic is not null) return _simatic;
            var type = Type.GetTypeFromProgID("Simatic.Simatic")
                       ?? throw new InvalidOperationException("COM class 'Simatic.Simatic' not registered: is STEP 7 V5.x / PCS 7 installed on this machine?");
            var obj = Activator.CreateInstance(type)!;
            Directory.CreateDirectory(LogDir);
            // No message boxes may ever be shown: nobody could acknowledge them.
            try { Set(obj, "UnattendedServerMode", true); } catch { }
            // Silent mode: compile and batch messages go to a log file instead of dialogs.
            try { Set(obj, "VerbLogFile", VerbLogPath); } catch { }
            _simatic = obj;
            return obj;
        }
    }

    public string Save()
    {
        Call(Simatic, "Save");
        return "Changes saved.";
    }

    // ------------------------------------------------------------------ resolution

    private sealed record ProjectEntry(object Obj, string? Name, string? Path, int Type);
    private List<ProjectEntry>? _projectCache;
    private DateTime _projectCacheTime;

    private List<ProjectEntry> ProjectEntries(bool refresh = false)
    {
        if (!refresh && _projectCache is not null && DateTime.UtcNow - _projectCacheTime < TimeSpan.FromMinutes(10))
            return _projectCache;
        _projectCache = Items(Get(Simatic, "Projects"))
            .Select(p => new ProjectEntry(p, Str(p, "Name"), Str(p, "LogPath"), TryGet<int>(p, "Type")))
            .ToList();
        _projectCacheTime = DateTime.UtcNow;
        return _projectCache;
    }

    public object FindProject(string project)
    {
        var key = project.Trim().TrimEnd('\\');
        foreach (var refresh in new[] { false, true })
        {
            var all = ProjectEntries(refresh);
            var byPath = all.Where(p => string.Equals(p.Path?.TrimEnd('\\'), key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byPath.Count == 1) return byPath[0].Obj;
            var byName = all.Where(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byName.Count == 1) return byName[0].Obj;
            if (byName.Count > 1)
                throw new ArgumentException($"Project name '{project}' is ambiguous. Use the project path instead: " +
                                            string.Join("; ", byName.Select(p => p.Path)));
        }
        throw new ArgumentException($"Project '{project}' not found. Use s7_list_projects to see available projects.");
    }

    public List<object> Programs(object project) => Items(Get(project, "Programs")).ToList();

    public object FindProgram(object project, string program)
    {
        var key = program.Trim();
        var matches = Programs(project)
            .Where(p => string.Equals(Str(p, "Name"), key, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(Str(p, "LogPath"), key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var distinct = matches.GroupBy(p => Str(p, "LogPath") ?? "").Select(g => g.First()).ToList();
        if (distinct.Count == 1) return distinct[0];
        if (distinct.Count > 1)
            throw new ArgumentException($"Program '{program}' is ambiguous. Use its LogPath: " +
                                        string.Join("; ", distinct.Select(p => Str(p, "LogPath"))));
        throw new ArgumentException($"Program '{program}' not found. Use s7_project_structure to see programs.");
    }

    public object? FindContainer(object program, int concreteType) =>
        Items(Get(program, "Next")).FirstOrDefault(c => TryGet<int>(c, "ConcreteType") == concreteType);

    public object RequireContainer(object program, string kind)
    {
        var type = S7Constants.ContainerTypeFromKind(kind);
        return FindContainer(program, type)
               ?? throw new ArgumentException($"Program '{Str(program, "Name")}' has no {S7Constants.ContainerKind(type)} folder.");
    }

    public object FindItem(object container, string name)
    {
        try
        {
            var item = Get(Get(container, "Next")!, "Item", name);
            if (item is not null) return item;
        }
        catch { }
        var match = Items(Get(container, "Next")).FirstOrDefault(i =>
            string.Equals(Str(i, "Name"), name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(TryGet<string>(i, "SymbolicName"), name, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new ArgumentException($"Object '{name}' not found in folder '{Str(container, "Name")}'.");
    }

    public object FindStation(object project, string station)
    {
        var stations = Items(Get(project, "Stations")).ToList();
        return stations.FirstOrDefault(s => string.Equals(Str(s, "Name"), station, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException($"Station '{station}' not found. Available: " +
                                              string.Join(", ", stations.Select(s => Str(s, "Name"))));
    }

    // ------------------------------------------------------------------ descriptions

    public static Dictionary<string, object?> DescribeProject(object p) => new()
    {
        ["name"] = Str(p, "Name"),
        ["type"] = S7Constants.ProjectType(TryGet<int>(p, "Type")),
        ["path"] = Str(p, "LogPath"),
        ["pcs7"] = (TryGet<int>(p, "CategoryFlag") & 1) == 1,
        ["author"] = Str(p, "Creator"),
        ["comment"] = Str(p, "Comment"),
        ["modified"] = TryGet<DateTime>(p, "Modified"),
    };

    public static Dictionary<string, object?> DescribeItem(object item)
    {
        var d = new Dictionary<string, object?>
        {
            ["name"] = Str(item, "Name"),
            ["path"] = Str(item, "LogPath"),
        };
        var swType = TryGet<int>(item, "Type");
        var concrete = TryGet<int>(item, "ConcreteType");
        switch (swType)
        {
            case S7Constants.SwBlock:
                d["kind"] = "block";
                d["blockType"] = S7Constants.BlockType(concrete);
                d["symbol"] = TryGet<string>(item, "SymbolicName");
                d["language"] = TryGet<string>(item, "Language");
                d["family"] = TryGet<string>(item, "Family");
                d["headerName"] = TryGet<string>(item, "HeaderName");
                d["headerVersion"] = TryGet<string>(item, "HeaderVersion");
                d["size"] = TryGet<int>(item, "Size");
                d["knowHowProtected"] = TryGet<bool>(item, "KnowHowProtection");
                break;
            case S7Constants.SwSource:
                d["kind"] = "source";
                d["sourceType"] = S7Constants.SourceType(concrete);
                d["size"] = TryGet<int>(item, "Size");
                break;
            case S7Constants.SwPlan:
                d["kind"] = "chart";
                d["chartType"] = S7Constants.PlanType(concrete);
                break;
            case S7Constants.SwContainer:
                d["kind"] = S7Constants.ContainerKind(concrete);
                break;
            default:
                d["kind"] = $"type({swType})";
                break;
        }
        d["author"] = Str(item, "Creator");
        d["comment"] = Str(item, "Comment");
        d["modified"] = TryGet<DateTime>(item, "Modified");
        return d;
    }

    // ------------------------------------------------------------------ read operations

    public object ListProjects(string? filter, bool includeLibraries, bool details)
    {
        // Name/Type/LogPath are cheap; the other properties open each project and are slow.
        var list = ProjectEntries(refresh: true)
            .Select(p => (obj: p.Obj, name: p.Name, path: p.Path, type: S7Constants.ProjectType(p.Type)))
            .Where(p => includeLibraries || p.type != "Library")
            .Where(p => string.IsNullOrWhiteSpace(filter)
                        || p.name.ContainsCI(filter)
                        || p.path.ContainsCI(filter))
            .Select(p => details
                ? DescribeProject(p.obj)
                : new Dictionary<string, object?> { ["name"] = p.name, ["type"] = p.type, ["path"] = p.path })
            .ToList();
        return new { count = list.Count, projects = list };
    }

    public object ProjectStructure(string project)
    {
        var p = FindProject(project);
        var stations = Items(Get(p, "Stations")).Select(s => new
        {
            name = Str(s, "Name"),
            type = TryGet<int>(s, "Type"),
        }).ToList();

        var programs = Programs(p)
            .GroupBy(pr => Str(pr, "LogPath") ?? "")
            .Select(g => g.First())
            .Select(pr => new
            {
                name = Str(pr, "Name"),
                path = Str(pr, "LogPath"),
                folders = Items(Get(pr, "Next")).Select(c => new
                {
                    name = Str(c, "Name"),
                    kind = S7Constants.ContainerKind(TryGet<int>(c, "ConcreteType")),
                    count = TryGet<int>(Get(c, "Next")!, "Count"),
                }).ToList(),
            })
            .ToList();

        return new { project = DescribeProject(p), stations, programs };
    }

    public object ListItems(string project, string program, string kind, string? filter, int offset, int limit)
    {
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        var container = RequireContainer(pr, kind);
        IEnumerable<object> all = Items(Get(container, "Next"));
        if (!string.IsNullOrWhiteSpace(filter))
            all = all.Where(i => Str(i, "Name").ContainsCI(filter)
                              || TryGet<string>(i, "SymbolicName").ContainsCI(filter));
        var total = TryGet<int>(Get(container, "Next")!, "Count");
        var page = all.Skip(Math.Max(0, offset)).Take(Compat.Clamp(limit, 1, 500)).Select(DescribeItem).ToList();
        return new { folder = Str(container, "Name"), totalInFolder = total, offset, returned = page.Count, items = page };
    }

    public object ItemDetails(string project, string program, string kind, string name)
    {
        var item = FindItem(RequireContainer(FindProgram(FindProject(project), program), kind), name);
        return DescribeItem(item);
    }

    public object StationHardware(string project, string station, int maxDepth)
    {
        var st = FindStation(FindProject(project), station);
        var racks = Items(Get(st, "Racks")).Select(r => new
        {
            name = Str(r, "Name"),
            index = TryGet<object>(r, "Index")?.ToString(),
            mlfb = Str(r, "MLFB"),
            version = Str(r, "Version"),
            modules = Modules(r, 1, Compat.Clamp(maxDepth, 1, 4)),
        }).ToList();
        return new { station = Str(st, "Name"), type = TryGet<int>(st, "Type"), racks };
    }

    private static List<object> Modules(object parent, int depth, int maxDepth)
    {
        return Items(TryGet<object>(parent, "Modules")).Select(m => (object)new
        {
            name = Str(m, "Name"),
            slot = TryGet<object>(m, "Index")?.ToString(),
            mlfb = Str(m, "MLFB"),
            version = Str(m, "Version"),
            inputs = Addresses(m, "LocalInAddresses"),
            outputs = Addresses(m, "LocalOutAddresses"),
            submodules = depth < maxDepth ? Modules(m, depth + 1, maxDepth) : null,
        }).ToList();
    }

    private static List<object>? Addresses(object module, string prop)
    {
        var list = Items(TryGet<object>(module, prop)).Select(a => (object)new
        {
            address = TryGet<int>(a, "LogicalAddress"),
            length = TryGet<int>(a, "Length"),
            processImagePartition = TryGet<int>(a, "PartProcessImage"),
        }).ToList();
        return list.Count == 0 ? null : list;
    }

    public object CpuState(string project, string program)
    {
        var pr = FindProgram(FindProject(project), program);
        var state = Convert.ToInt32(Get(pr, "ModuleState"));
        return new { program = Str(pr, "LogPath"), state = S7Constants.ModuleState(state) };
    }

    // ------------------------------------------------------------------ exports (write files only, project unchanged)

    /// <summary>Project folder (contains ES_LOC with the CFC databases) and the export folder for CFC reads.</summary>
    public (string ProjectDir, string ExportDir, string Name) CfcLocation(string project)
    {
        var p = FindProject(project);
        var dir = Str(p, "LogPath") ?? throw new InvalidOperationException("Project has no LogPath");
        var name = Str(p, "Name") ?? "project";
        var export = Path.Combine(_options.WorkDir, Sanitize(name), "cfc");
        Directory.CreateDirectory(export);
        return (dir, export, name);
    }

    public static string SanitizeFileName(string name) => Sanitize(name);

    private string ExportPath(object project, string sub, string fileName)
    {
        var dir = Path.Combine(_options.WorkDir, Sanitize(Str(project, "Name") ?? "project"), sub);
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, Sanitize(fileName));
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    public object ExportSymbols(string project, string program, string format)
    {
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        var ext = format.Trim().TrimStart('.').ToLowerInvariant();
        if (ext is not ("sdf" or "asc" or "dif" or "seq"))
            throw new ArgumentException("format must be sdf, asc, dif or seq");
        var file = ExportPath(p, "symbols", $"{Str(pr, "Name")}.{ext}");
        if (File.Exists(file)) File.Delete(file);
        Call(Get(pr, "SymbolTable")!, "Export", file);
        return FileResult(file);
    }

    /// <summary>
    /// Multilingual text export (IS7Project3.S7LSTExport, the command-interface form of "Options > Manage
    /// Multilingual Text > Export"): display texts with their locations, CSV, into a work folder. The project is
    /// only read. Returns the texts of S7UserTexts.csv (message texts of block instances and types) grouped by user.
    /// </summary>
    public object ExportTexts(string project, string? filter, int limit, int language, int subLanguage)
    {
        var p = FindProject(project);
        var dir = Path.Combine(Path.Combine(_options.WorkDir, Sanitize(Str(p, "Name") ?? "project")), "texts");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir)) File.Delete(old);
        // Path, Format (1 = xls, 2 = csv), source language/sublanguage, target language/sublanguage (same: the
        // command interface needs one), TextType (1 = titles and comments, 2 = display texts), WithLocation, Overwrite.
        Call(p, "S7LSTExport", dir, 2, language, subLanguage, language, subLanguage, 2, 1, 1);
        var file = Path.Combine(dir, "S7UserTexts.csv");
        var log = Path.Combine(dir, "export.txt");
        if (!File.Exists(file))
            return new { file, error = "The export did not produce S7UserTexts.csv: check the language (default 9/1 = English US).",
                         log = File.Exists(log) ? ReadText(log) : null };
        var summary = S7TextExport.Summarize(Encoding.GetEncoding(1252).GetString(File.ReadAllBytes(file)), filter,
                                             limit <= 0 ? 200 : limit);
        summary["file"] = file;
        return summary;
    }

    /// <summary>Runs the multilingual text export into a fresh folder and returns the S7UserTexts.csv text (or null).</summary>
    private string? ExportUserTexts(object p, string folder, int language, int subLanguage)
    {
        var dir = Path.Combine(Path.Combine(_options.WorkDir, Sanitize(Str(p, "Name") ?? "project")), folder);
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir)) File.Delete(old);
        Call(p, "S7LSTExport", dir, 2, language, subLanguage, language, subLanguage, 2, 1, 1);
        var file = Path.Combine(dir, "S7UserTexts.csv");
        return File.Exists(file) ? Encoding.GetEncoding(1252).GetString(File.ReadAllBytes(file)) : null;
    }

    /// <summary>
    /// Replaces display texts (message texts of instances and block types) through the multilingual text import
    /// (IS7Project3.S7LSTImport). The import is a GLOBAL replace by text: every block that uses the old text gets the
    /// new one, block types included. confirm=false: export and report who uses each old text. confirm=true: import a
    /// file with only the replacements, export again and check.
    /// </summary>
    public object ImportTexts(string project, IList<string> from, IList<string> to, int language, int subLanguage, bool confirm)
    {
        if (from.Count == 0 || from.Count != to.Count) throw new ArgumentException("replacements: give one {from, to} pair per text");
        var p = FindProject(project);
        var before = ExportUserTexts(p, "texts", language, subLanguage)
                     ?? throw new InvalidOperationException("The text export produced no S7UserTexts.csv: check the language (default 9/1 = English US).");
        var users = S7TextExport.Users(before);
        var plan = new List<Dictionary<string, object?>>();
        var refusals = new List<string>();
        for (int i = 0; i < from.Count; i++)
        {
            List<string>? u;
            bool found = users.TryGetValue(from[i], out u);
            int types = 0;
            if (found) foreach (var x in u!) if (x.StartsWith("type ")) types++;
            plan.Add(new Dictionary<string, object?>
            {
                ["from"] = from[i], ["to"] = to[i], ["found"] = found,
                ["users"] = found ? u!.Count : 0, ["blockTypes"] = types,
                ["usedBy"] = found ? (u!.Count > 30 ? u.GetRange(0, 30) : u) : null,
                ["toAlreadyExists"] = users.ContainsKey(to[i]),
            });
            if (!found) refusals.Add($"'{from[i]}' is not a text of this project (exact text, placeholders such as $$BlockComment$$ included)");
            else if (to[i].Length == 0 || to[i] == from[i]) refusals.Add($"'{from[i]}': the new text is empty or the same");
        }
        var result = new Dictionary<string, object?>
        {
            ["project"] = Str(p, "Name"),
            ["replacements"] = plan,
            ["note"] = "The import replaces each text everywhere it is used, block types (FB) included: there is no per-instance import.",
            ["refusal"] = refusals.Count > 0 ? string.Join("; ", refusals.ToArray()) + ". Nothing was imported." : null,
        };
        if (!confirm || refusals.Count > 0) { result["preview"] = !confirm; return result; }

        var dir = Path.Combine(Path.Combine(_options.WorkDir, Sanitize(Str(p, "Name") ?? "project")), "texts_import");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir)) File.Delete(old);
        File.WriteAllBytes(Path.Combine(dir, "S7UserTexts.csv"),
                           Encoding.GetEncoding(1252).GetBytes(S7TextExport.BuildImportCsv(before, from, to)));
        // Path, Format (2 = csv), target language/sublanguage used when the file names none
        Call(p, "S7LSTImport", dir, 2, language, subLanguage);
        var log = Path.Combine(dir, "import.txt");
        if (File.Exists(log))
        {
            // the log lists every object; keep the errors, the warnings about something else than missing files, the summary
            var keep = new List<string>();
            foreach (var line in ReadText(log).Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0) continue;
                if ((t.StartsWith("WARNING") && t.IndexOf("Unable to find the file", StringComparison.OrdinalIgnoreCase) < 0) ||
                    t.StartsWith("ERROR") || t.StartsWith("Import completed") || t.StartsWith("Read:")) keep.Add(t);
            }
            result["importLog"] = keep;
            result["importLogFile"] = log;
        }

        var after = ExportUserTexts(p, "texts", language, subLanguage);
        var check = new List<object>();
        if (after != null)
        {
            var now = S7TextExport.Users(after);
            for (int i = 0; i < from.Count; i++)
            {
                List<string>? u;
                check.Add(new { from = from[i], fromStillUsedBy = now.ContainsKey(from[i]) ? now[from[i]].Count : 0,
                                to = to[i], toUsedBy = now.TryGetValue(to[i], out u) ? u!.Count : 0 });
            }
        }
        result["verified"] = check;
        result.Remove("refusal");
        return result;
    }

    public object BlockSource(string project, string program, IReadOnlyList<string> blocks, bool includeUsedBlocks)
    {
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        var container = RequireContainer(pr, "blocks");
        var results = new List<object>();
        foreach (var name in blocks)
        {
            try
            {
                var blk = FindItem(container, name);
                var file = ExportPath(p, "block_sources", $"{Str(blk, "Name")}.awl");
                if (File.Exists(file)) File.Delete(file);
                int flags = S7Constants.GsfDoOverwrite | (includeUsedBlocks ? S7Constants.GsfIncludeUsedBlocks : 0);
                Call(blk, "GenerateSource", file, flags);
                results.Add(FileResult(file, name));
            }
            catch (Exception ex)
            {
                results.Add(new { block = name, error = Describe(ex) });
            }
        }
        return new { results };
    }

    public object ExportSource(string project, string program, string source)
    {
        var p = FindProject(project);
        var src = FindItem(RequireContainer(FindProgram(p, program), "sources"), source);
        return FileResult(ExportSourceFile(p, src));
    }

    private string ExportSourceFile(object project, object src)
    {
        var ext = S7Constants.SourceType(TryGet<int>(src, "ConcreteType")) switch
        {
            "SCL" or "SCL-Encrypted" => "scl",
            "SCL-Make" => "inp",
            "GRAPH" => "gr7",
            _ => "awl"
        };
        var file = ExportPath(project, "sources", $"{Str(src, "Name")}.{ext}");
        if (File.Exists(file)) File.Delete(file);
        Call(src, "Export", file);
        return file;
    }

    public object ExportStation(string project, string station)
    {
        var p = FindProject(project);
        var st = FindStation(p, station);
        var file = ExportPath(p, "hardware", $"{Str(st, "Name")}.cfg");
        if (File.Exists(file)) File.Delete(file);
        Call(st, "Export", file);
        return FileResult(file);
    }

    public object ExportProgramStructure(string project, string program)
    {
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        var file = ExportPath(p, "structure", $"{Str(pr, "Name")}_structure.dif");
        if (File.Exists(file)) File.Delete(file);
        // symbols | symbol comments | language | details
        Call(pr, "ExportProgramStructure", file, false, 1 | 2 | 4 | 8);
        return FileResult(file);
    }

    // ------------------------------------------------------------------ write operations

    // A write must know what it is about to overwrite. The plans below are computed the same way for the
    // preview (confirm=false) and again right before the write: the preview informs, it does not authorize.

    /// <summary>What importing a source would do: whether one with that name exists and what the file declares.</summary>
    private Dictionary<string, object?> ImportSourcePlan(object container, string name, string? filePath, bool overwrite, IReadOnlyList<string> keepSafe)
    {
        object? existing = null;
        try { existing = FindItem(container, name); } catch (ArgumentException) { }

        string? refusal = null;
        if (existing is not null)
        {
            if (SourceDeclarations.Listed(keepSafe, name)) refusal = $"Source '{name}' is listed in keepSafe: it is never replaced.";
            else if (!overwrite) refusal = $"Source '{name}' already exists. Set overwrite=true to replace it.";
        }

        List<DeclaredBlock>? declares = null;
        if (filePath is not null && File.Exists(filePath))
            try { declares = SourceDeclarations.Parse(ReadText(filePath)); } catch { }

        return new Dictionary<string, object?>
        {
            ["source"] = name,
            ["exists"] = existing is not null,
            ["declares"] = declares?.Select(d => new { keyword = d.Keyword, name = d.Name }).ToList(),
            ["refusal"] = refusal,
            ["_existing"] = existing,
        };
    }

    private static string SourceNameFor(string? filePath, string? sourceName) =>
        !string.IsNullOrWhiteSpace(sourceName) ? sourceName! :
        !string.IsNullOrWhiteSpace(filePath) ? Path.GetFileNameWithoutExtension(filePath) :
        throw new ArgumentException("Argument 'sourceName' or 'filePath' is required");

    public object PreviewImportSource(string project, string program, string? filePath, string? sourceName, bool overwrite, IReadOnlyList<string> keepSafe)
    {
        var container = RequireContainer(FindProgram(FindProject(project), program), "sources");
        var plan = ImportSourcePlan(container, SourceNameFor(filePath, sourceName), filePath, overwrite, keepSafe);
        plan.Remove("_existing");
        return plan;
    }

    public object ImportSource(string project, string program, string filePath, string? sourceName, bool overwrite, IReadOnlyList<string> keepSafe)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Source file not found", filePath);
        var p = FindProject(project);
        var container = RequireContainer(FindProgram(p, program), "sources");
        var name = SourceNameFor(filePath, sourceName);
        var plan = ImportSourcePlan(container, name, filePath, overwrite, keepSafe);
        if (plan["refusal"] is string refusal) throw new InvalidOperationException(refusal);
        var existing = plan["_existing"];
        if (existing is not null) Call(existing, "Remove");
        var added = Call(Get(container, "Next")!, "Add", name, S7Constants.SwSource, filePath)!;
        return new { imported = DescribeItem(added), replacedExisting = existing is not null, declares = plan["declares"] };
    }

    /// <summary>
    /// What compiling a source would create or overwrite. The source is exported and its declarations are matched
    /// against the blocks folder, by absolute name (FC990) or by symbol.
    /// </summary>
    private Dictionary<string, object?> CompileSourcePlan(object project, object program, object src, bool overwrite, IReadOnlyList<string> keepSafe)
    {
        var declared = new List<DeclaredBlock>();
        string? unreadable = null;
        try { declared = SourceDeclarations.Parse(ReadText(ExportSourceFile(project, src))); }
        catch (Exception ex) { unreadable = Describe(ex); }

        var blocks = new List<(string Name, string? Symbol, bool Protected)>();
        var container = FindContainer(program, S7Constants.ContainerTypeFromKind("blocks"));
        if (container is not null && declared.Count > 0)
            blocks = Items(Get(container, "Next"))
                .Select(b => (Str(b, "Name") ?? "", TryGet<string>(b, "SymbolicName"), TryGet<bool>(b, "KnowHowProtection")))
                .ToList();

        var entries = new List<Dictionary<string, object?>>();
        var reasons = new List<string>();
        foreach (var d in declared)
        {
            var hit = blocks.FirstOrDefault(b => SourceDeclarations.SameName(b.Name, d.Name) || SourceDeclarations.SameName(b.Symbol, d.Name));
            bool exists = hit.Name is not null;
            bool safe = SourceDeclarations.Listed(keepSafe, d.Name, hit.Name, hit.Symbol);
            entries.Add(new Dictionary<string, object?>
            {
                ["keyword"] = d.Keyword,
                ["name"] = d.Name,
                ["exists"] = exists,
                ["block"] = exists ? hit.Name : null,
                ["symbol"] = exists ? hit.Symbol : null,
                ["knowHowProtected"] = exists && hit.Protected,
                ["keepSafe"] = safe,
            });
            if (safe) reasons.Add($"'{d.Name}' is listed in keepSafe");
            else if (exists && hit.Protected) reasons.Add($"'{d.Name}' ({hit.Name}) is know-how protected in the project");
            else if (exists && !overwrite) reasons.Add($"'{d.Name}' ({hit.Name}) already exists");
        }

        string? refusal = null;
        if (declared.Count == 0 && !overwrite)
            refusal = "No block declaration could be read from this source" + (unreadable is null ? "" : $" ({unreadable})") +
                      ", so the server cannot tell what compiling it would overwrite. Set overwrite=true to compile it anyway.";
        else if (declared.Count == 0 && keepSafe.Count > 0)
            refusal = "No block declaration could be read from this source, so keepSafe cannot be honoured: compile it from SIMATIC Manager.";
        else if (reasons.Count > 0)
            refusal = "Compiling this source would overwrite: " + string.Join("; ", reasons) +
                      ". Nothing was compiled." + (reasons.Any(r => r.EndsWith("already exists")) ? " Set overwrite=true to replace existing blocks." : "");

        return new Dictionary<string, object?>
        {
            ["source"] = Str(src, "Name"),
            ["declares"] = entries,
            ["replaces"] = entries.Where(e => (bool)e["exists"]!).Select(e => e["block"]).ToList(),
            ["creates"] = entries.Where(e => !(bool)e["exists"]!).Select(e => e["name"]).ToList(),
            ["refusal"] = refusal,
        };
    }

    public object PreviewCompileSource(string project, string program, string source, bool overwrite, IReadOnlyList<string> keepSafe)
    {
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        return CompileSourcePlan(p, pr, FindItem(RequireContainer(pr, "sources"), source), overwrite, keepSafe);
    }

    public object CompileSource(string project, string program, string source, bool overwrite, IReadOnlyList<string> keepSafe)
    {
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        var src = FindItem(RequireContainer(pr, "sources"), source);
        var plan = CompileSourcePlan(p, pr, src, overwrite, keepSafe);
        if (plan["refusal"] is string refusal) throw new InvalidOperationException(refusal);
        // The language editor asks before overwriting an existing block, even in unattended mode: answer Yes only for
        // the blocks of the plan (overwrite=true), Cancel for any other, then close the editor the compile opened.
        var allowed = new List<string?>();
        foreach (Dictionary<string, object?> d in (List<Dictionary<string, object?>>)plan["declares"]!)
            if ((bool)d["exists"]!) { allowed.Add(d["block"] as string); allowed.Add(d["symbol"] as string); }
        Dictionary<string, object?> result;
        using (var watcher = new CompileDialogWatcher(allowed))
        {
            result = WithVerbLog(() => Call(src, "Compile"));
            watcher.Dispose();
            result["dialogs"] = watcher.Answers;
            result["editorsClosed"] = watcher.CloseEditorsStartedSince();
            if (watcher.AnyCancelled)
            {
                result["success"] = false;
                result["error"] = "The editor asked to overwrite a block that is not in the compile plan: answered Cancel, see 'dialogs'.";
            }
        }
        result["declares"] = plan["declares"];
        result["replaced"] = plan["replaces"];
        result["created"] = plan["creates"];
        return result;
    }

    public object CompileCharts(string project, string program)
    {
        var proj = FindProject(project);
        var charts = RequireContainer(FindProgram(proj, program), "charts");
        var started = DateTime.Now.AddSeconds(-5);
        var verb = WithVerbLog(() => Call(charts, "Compile", 1));
        // The command interface writes no verb log for charts: the CFC code generator keeps its own protocols in
        // <project>\ES_LOC\<n>\GEN (GS7PROT.OUT = compile, S7MODLOG.OUT = module drivers), records with binary headers.
        var lp = Str(proj, "LogPath") ?? "";
        var dir = Directory.Exists(lp) ? lp : (Path.GetDirectoryName(lp) ?? "");
        return new { result = verb, compileLog = CfcProtocol(dir, "GS7PROT.OUT", started), moduleDriverLog = CfcProtocol(dir, "S7MODLOG.OUT", started) };
    }

    /// <summary>Text lines of the newest CFC protocol file written since <paramref name="since"/> (errors/warnings counted).</summary>
    private static object? CfcProtocol(string projectDir, string fileName, DateTime since)
    {
        try
        {
            var esLoc = Path.Combine(projectDir, "ES_LOC");
            if (!Directory.Exists(esLoc)) return null;
            FileInfo? best = null;
            foreach (var d in Directory.GetDirectories(esLoc))
            {
                var f = new FileInfo(Path.Combine(Path.Combine(d, "GEN"), fileName));
                if (f.Exists && (best is null || f.LastWriteTime > best.LastWriteTime)) best = f;
            }
            if (best is null) return null;
            var bytes = File.ReadAllBytes(best.FullName);
            var lines = new List<string>();
            var sb = new StringBuilder();
            foreach (var b in bytes)
            {
                if (b >= 0x20 && b != 0x7F || b == 0x09) sb.Append(b == 0x09 ? ' ' : (char)b);
                else { var t = sb.ToString().Trim(); if (t.Length >= 6) lines.Add(t); sb.Length = 0; }
            }
            var last = sb.ToString().Trim(); if (last.Length >= 6) lines.Add(last);
            int errors = -1, warnings = -1;
            foreach (var l in lines)
            {
                var m = System.Text.RegularExpressions.Regex.Match(l, @"(\d+) error\(s\)(?: and|,) (\d+) warning\(s\)");
                if (m.Success) { errors = int.Parse(m.Groups[1].Value); warnings = int.Parse(m.Groups[2].Value); }
            }
            return new
            {
                file = best.FullName, written = best.LastWriteTime.ToString("s"),
                current = best.LastWriteTime >= since, errors, warnings, lines,
            };
        }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    public object CompileStation(string project, string station, bool consistencyCheckOnly)
    {
        var st = FindStation(FindProject(project), station);
        return WithVerbLog(() => Call(st, "Compile", consistencyCheckOnly ? 1 : 0));
    }

    /// <summary>
    /// What importing a symbol file would change. Only .sdf files can be compared: the current table is exported
    /// (that file is also the way back) and matched against the file by name and by operand.
    /// </summary>
    private Dictionary<string, object?> ImportSymbolsPlan(object project, object program, string filePath, string mode, IReadOnlyList<string> keepSafe)
    {
        S7Constants.SymbolImportFlag(mode); // validates the mode
        bool overwrites = !string.Equals(mode.Trim(), "insert", StringComparison.OrdinalIgnoreCase);
        var plan = new Dictionary<string, object?> { ["program"] = Str(program, "LogPath"), ["mode"] = mode };

        if (!string.Equals(Path.GetExtension(filePath), ".sdf", StringComparison.OrdinalIgnoreCase))
        {
            plan["compared"] = false;
            plan["note"] = "Only .sdf files can be compared with the symbol table: what this import changes is not known beforehand.";
            plan["refusal"] = overwrites && keepSafe.Count > 0
                ? "keepSafe cannot be honoured for this file format: import an .sdf file, or use mode insert."
                : null;
            return plan;
        }

        var before = ExportPath(project, "symbols", $"{Str(program, "Name")}_before_import.sdf");
        if (File.Exists(before)) File.Delete(before);
        Call(Get(program, "SymbolTable")!, "Export", before);
        var current = File.Exists(before) ? SourceDeclarations.ParseSdf(ReadText(before)) : new List<SymbolRow>();
        var diff = SourceDeclarations.Diff(current, SourceDeclarations.ParseSdf(ReadText(filePath)));

        var blocked = diff.Conflicts
            .Where(c => SourceDeclarations.Listed(keepSafe, c.Current.Name, c.Incoming.Name) ||
                        keepSafe.Any(k => SourceDeclarations.Operand(k) == c.Current.Operand || SourceDeclarations.Operand(k) == c.Incoming.Operand))
            .ToList();

        plan["compared"] = true;
        plan["currentTableBackup"] = before;
        plan["added"] = diff.Added.Count;
        plan["unchanged"] = diff.Unchanged;
        plan["conflicts"] = diff.Conflicts.Select(c => new
        {
            kind = c.Kind,
            current = new { name = c.Current.Name, operand = c.Current.Operand, dataType = c.Current.DataType },
            incoming = new { name = c.Incoming.Name, operand = c.Incoming.Operand, dataType = c.Incoming.DataType },
        }).ToList();
        plan["conflictsAre"] = overwrites ? "overwritten according to the mode" : "left as they are (mode insert only adds new symbols)";
        plan["refusal"] = overwrites && blocked.Count > 0
            ? "This import would change symbols listed in keepSafe: " +
              string.Join("; ", blocked.Select(c => $"{c.Current.Name} ({c.Current.Operand})")) + ". Nothing was imported."
            : null;
        return plan;
    }

    public object PreviewImportSymbols(string project, string program, string filePath, string mode, IReadOnlyList<string> keepSafe)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Symbol file not found", filePath);
        var p = FindProject(project);
        return ImportSymbolsPlan(p, FindProgram(p, program), filePath, mode, keepSafe);
    }

    public object ImportSymbols(string project, string program, string filePath, string mode, IReadOnlyList<string> keepSafe)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Symbol file not found", filePath);
        var p = FindProject(project);
        var pr = FindProgram(p, program);
        var plan = ImportSymbolsPlan(p, pr, filePath, mode, keepSafe);
        if (plan["refusal"] is string refusal) throw new InvalidOperationException(refusal);
        plan["result"] = Call(Get(pr, "SymbolTable")!, "Import", filePath, S7Constants.SymbolImportFlag(mode));
        plan.Remove("refusal");
        return plan;
    }

    public object ImportStation(string project, string filePath)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Station .cfg file not found", filePath);
        var p = FindProject(project);
        var st = Call(Get(p, "Stations")!, "Import", filePath);
        return new { imported = st is null ? null : Str(st, "Name") };
    }

    public object SetItemProperties(string project, string program, string kind, string name, string? comment, string? author, string? family)
    {
        var item = FindItem(RequireContainer(FindProgram(FindProject(project), program), kind), name);
        if (comment is not null) Set(item, "Comment", comment);
        if (author is not null) Set(item, "Creator", author);
        if (family is not null) Set(item, "Family", family);
        return DescribeItem(item);
    }

    private Dictionary<string, object?> WithVerbLog(Action action)
    {
        Directory.CreateDirectory(LogDir);
        try { if (File.Exists(VerbLogPath)) File.Delete(VerbLogPath); } catch { }
        Set(Simatic, "VerbLogFile", VerbLogPath);
        string? error = null;
        try { action(); }
        catch (Exception ex) { error = Describe(ex); }
        var log = File.Exists(VerbLogPath) ? ReadText(VerbLogPath) : "";
        return new Dictionary<string, object?> { ["success"] = error is null, ["error"] = error, ["log"] = log, ["logFile"] = VerbLogPath };
    }

    // ------------------------------------------------------------------ files

    public object FileResult(string file, string? label = null)
    {
        if (!File.Exists(file)) return new { label, file, error = "The export did not produce a file." };
        var text = ReadText(file);
        var truncated = text.Length > _options.MaxInlineChars;
        return new
        {
            label,
            file,
            bytes = new FileInfo(file).Length,
            truncated,
            content = truncated ? text.Substring(0, _options.MaxInlineChars) : text,
        };
    }

    public static string ReadText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        // STEP 7 V5.7 writes some exports as UTF-8 without BOM, others as ANSI (Windows-1252).
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(bytes); }
    }
}
