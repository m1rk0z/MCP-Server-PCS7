// Windows XP / .NET 2.0 versions of the Pcs7Core pieces that use .NET 4+ APIs (Task, BlockingCollection, OPC UA).
// Same behaviour and same HTTP contract as Pcs7Agent, synchronous, without the OPC UA runtime tools.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pcs7Core.Com;
using Pcs7Core.Simatic;

namespace Pcs7Core
{
    public static class Compat
    {
        public static bool ContainsCI(this string? s, string? value) =>
            s != null && value != null && s.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

        public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
    }

    public enum AccessMode { ReadOnly, ReadWrite }

    public sealed class CoreOptions
    {
        public AccessMode AccessMode { get; set; } = AccessMode.ReadOnly;
        public string WorkDir { get; set; } = "";
        public int MaxInlineChars { get; set; } = 150_000;

        public static AccessMode ParseAccessMode(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "read-only" or "readonly" => AccessMode.ReadOnly,
            "read-write" or "readwrite" => AccessMode.ReadWrite,
            _ => throw new ArgumentException($"Invalid access mode '{mode}' (use read-only or read-write)")
        };

        public static string AccessModeName(AccessMode mode) => mode == AccessMode.ReadWrite ? "read-write" : "read-only";
    }

    public static class StationInfo
    {
        public static object Collect(CoreOptions options, string component)
        {
            var cfcReader = Fx.Path(AppDomain.CurrentDomain.BaseDirectory, "cfcreader", "Pcs7CfcReader.exe");
            return new
            {
                component,
                version = typeof(StationInfo).Assembly.GetName().Version?.ToString(),
                machine = Environment.MachineName,
                user = Environment.UserDomainName + "\\" + Environment.UserName,
                os = OsName(),
                os64Bit = false,
                process64Bit = IntPtr.Size == 8,
                runtime = ".NET Framework " + Environment.Version,
                accessMode = CoreOptions.AccessModeName(options.AccessMode),
                workDir = options.WorkDir,
                opcUaEndpoint = "(not available on Windows XP)",
                simaticCommandInterface = Type.GetTypeFromProgID("Simatic.Simatic") != null,
                step7Bin = FindS7Bin(),
                step7Version = Step7Version(),
                cfcReader = File.Exists(cfcReader),
                time = DateTime.Now,
            };
        }

        public static string? FindS7Bin()
        {
            var env = Environment.GetEnvironmentVariable("PCS7_S7BIN");
            if (!Fx.Blank(env) && Directory.Exists(env)) return env;
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"C:\Programmi", @"C:\Program Files" })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var dir = Fx.Path(root, "SIEMENS", "STEP7", "S7BIN");
                if (Directory.Exists(dir)) return dir;
            }
            return null;
        }

        private static string? Step7Version()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Siemens\STEP7"))
                    return key?.GetValue("STEP7_Version") as string;
            }
            catch { return null; }
        }

        private static string OsName()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    var name = key?.GetValue("ProductName") as string;
                    var build = key?.GetValue("CurrentBuildNumber") as string;
                    var sp = key?.GetValue("CSDVersion") as string;
                    return $"{name} {sp} (build {build})".Replace("  ", " ");
                }
            }
            catch { return Environment.OSVersion.VersionString; }
        }
    }
}

namespace Pcs7Core.Com
{
    /// <summary>Runs every COM call on one dedicated STA thread (the SIMATIC command interface is apartment-threaded).</summary>
    public sealed class StaDispatcher : IDisposable
    {
        private readonly Queue<Action> _queue = new Queue<Action>();
        private readonly Thread _thread;
        private bool _closed;

        public StaDispatcher()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "SIMATIC-COM-STA" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private void Run()
        {
            while (true)
            {
                Action a;
                lock (_queue)
                {
                    while (_queue.Count == 0 && !_closed) Monitor.Wait(_queue);
                    if (_queue.Count == 0) return;
                    a = _queue.Dequeue();
                }
                a();
            }
        }

        /// <summary>Runs <paramref name="func"/> on the STA thread and waits for it (requests are serialized).</summary>
        public T Invoke<T>(Func<T> func)
        {
            T result = default!;
            Exception? error = null;
            using (var done = new ManualResetEvent(false))
            {
                lock (_queue)
                {
                    if (_closed) throw new ObjectDisposedException("StaDispatcher");
                    _queue.Enqueue(() =>
                    {
                        try { result = func(); }
                        catch (Exception ex) { error = ex; }
                        finally { done.Set(); }
                    });
                    Monitor.Pulse(_queue);
                }
                done.WaitOne(Timeout.Infinite, false);
            }
            if (error != null) throw new TargetInvocationException(error.Message, error);
            return result;
        }

        public void Dispose()
        {
            lock (_queue) { _closed = true; Monitor.PulseAll(_queue); }
        }
    }
}

namespace Pcs7Core.Cfc
{
    /// <summary>Read-only CFC chart contents through Pcs7CfcReader.exe (child process, s7jdbmox.dll).</summary>
    public sealed class CfcRunner
    {
        private static readonly string ReaderExe = Fx.Path(AppDomain.CurrentDomain.BaseDirectory, "cfcreader", "Pcs7CfcReader.exe");
        private const int TimeoutMs = 20 * 60 * 1000;

        private readonly SimaticSession _s7;
        private readonly CoreOptions _options;

        public CfcRunner(SimaticSession s7, CoreOptions options) { _s7 = s7; _options = options; }

        public object ListCharts(string project, string? filter)
        {
            var loc = _s7.Run(() => _s7.CfcLocation(project));
            var file = Path.Combine(loc.ExportDir, "cfc_list.json");
            var args = new List<string> { "list", "--project-dir", loc.ProjectDir, "--out", file };
            if (!Fx.Blank(filter)) { args.Add("--filter"); args.Add(filter!); }
            RunReader(args);
            return Inline(file);
        }

        public object ReadCharts(string project, string[] charts, bool changedOnly)
        {
            if (charts == null || charts.Length == 0) throw new ArgumentException("At least one chart name is required");
            var loc = _s7.Run(() => _s7.CfcLocation(project));
            var name = charts.Length == 1 ? SimaticSession.SanitizeFileName(charts[0]) : $"{charts.Length}_charts";
            var file = Path.Combine(loc.ExportDir, $"cfc_{name}.json");
            var args = new List<string> { "export", "--project-dir", loc.ProjectDir, "--charts", string.Join(",", charts), "--out", file };
            if (changedOnly) args.Add("--changed-only");
            RunReader(args);
            return Inline(file);
        }

        /// <summary>SFC charts: sequences, steps, transitions, actions and conditions (all SFCs if no chart is named).</summary>
        public object ReadSfc(string project, string[] charts)
        {
            var loc = _s7.Run(() => _s7.CfcLocation(project));
            var name = charts.Length == 1 ? SimaticSession.SanitizeFileName(charts[0]) : charts.Length > 1 ? $"{charts.Length}_charts" : "all";
            var file = Path.Combine(loc.ExportDir, $"sfc_{name}.json");
            var args = new List<string> { "sfc", "--project-dir", loc.ProjectDir, "--out", file };
            if (charts.Length > 0) { args.Add("--charts"); args.Add(Fx.Join(",", charts)); }
            RunReader(args);
            return Inline(file);
        }

        public object ExportCharts(string project, string? filter, bool changedOnly)
        {
            var loc = _s7.Run(() => _s7.CfcLocation(project));
            var file = Path.Combine(loc.ExportDir, Fx.Blank(filter) ? "cfc_all.json" : $"cfc_filter_{SimaticSession.SanitizeFileName(filter!)}.json");
            var args = new List<string> { "export", "--project-dir", loc.ProjectDir, "--out", file };
            if (!Fx.Blank(filter)) { args.Add("--filter"); args.Add(filter!); }
            if (changedOnly) args.Add("--changed-only");
            var summary = RunReader(args);
            return new { file, bytes = new FileInfo(file).Length, summary = JsonUtil.Parse(summary) };
        }

        /// <summary>
        /// Applies CFC/SFC changes in one database transaction. confirm=false: every change is resolved and executed,
        /// then rolled back (preview with old/new values). confirm=true: committed only if all changes succeed.
        /// </summary>
        public object ApplyChanges(string project, JArray changes, bool confirm, string? database)
        {
            if (changes == null || changes.Count == 0) throw new ArgumentException("At least one change is required");
            var loc = _s7.Run(() => _s7.CfcLocation(project));
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            var input = Path.Combine(loc.ExportDir, $"cfc_changes_{stamp}.json");
            var output = Path.Combine(loc.ExportDir, $"cfc_changes_{stamp}_{(confirm ? "commit" : "preview")}.json");
            var doc = new JObject { ["changes"] = changes };
            if (!Fx.Blank(database)) doc["database"] = database;
            File.WriteAllText(input, doc.ToString(Formatting.Indented), new UTF8Encoding(false));
            var args = new List<string> { "apply", "--project-dir", loc.ProjectDir, "--changes", input, "--out", output };
            if (confirm) args.Add("--commit");
            RunReader(args, allowExitCodes: new[] { 2 });   // 2 = a change failed (details in the output file)
            var result = (JObject)JsonUtil.Parse(File.ReadAllText(output, Encoding.UTF8));
            result["changesFile"] = input;
            result["resultFile"] = output;
            if (!confirm) result["next"] = "Preview only, nothing written. Call again with confirm=true after the user approved; then compile the charts (s7_compile_charts).";
            return result;
        }

        private object Inline(string file)
        {
            var text = File.ReadAllText(file, Encoding.UTF8);
            if (text.Length > _options.MaxInlineChars)
                return new { file, bytes = new FileInfo(file).Length, truncated = true, note = "Result too large to return inline; read the file or narrow the chart list." };
            return JsonUtil.Parse(text);
        }

        private static string RunReader(IEnumerable<string> args, int[]? allowExitCodes = null)
        {
            if (!File.Exists(ReaderExe)) throw new FileNotFoundException("CFC reader not found", ReaderExe);
            var psi = new ProcessStartInfo(ReaderExe, Fx.Join(" ", args.Select(QuoteArg)))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            {
                string stdout = "", stderr = "";
                var tOut = new Thread(() => stdout = p.StandardOutput.ReadToEnd()) { IsBackground = true };
                var tErr = new Thread(() => stderr = p.StandardError.ReadToEnd()) { IsBackground = true };
                tOut.Start(); tErr.Start();
                if (!p.WaitForExit(TimeoutMs))
                {
                    try { p.Kill(); } catch { }
                    throw new TimeoutException("CFC reader timed out");
                }
                p.WaitForExit();
                tOut.Join(10000); tErr.Join(10000);
                if (p.ExitCode != 0 && (allowExitCodes == null || Array.IndexOf(allowExitCodes, p.ExitCode) < 0))
                    throw new InvalidOperationException($"CFC reader failed (exit {p.ExitCode}): {stderr.Trim()}");
                return stdout.Trim();
            }
        }

        public static string QuoteArg(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', backslashes); sb.Append(c); }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            return sb.Append('"').ToString();
        }
    }
}

namespace Pcs7Core.Cfc
{
    /// <summary>WinCC pictures through Pcs7WinccTool.exe (Graphics Designer automation, same interactive session as the agent).</summary>
    public sealed class WinccRunner
    {
        private static readonly string ToolExe = Fx.Path(AppDomain.CurrentDomain.BaseDirectory, "wincctool", "Pcs7WinccTool.exe");
        private readonly CoreOptions _options;
        public WinccRunner(CoreOptions options) { _options = options; }

        private string Dir()
        {
            var d = Fx.Path(_options.WorkDir, "wincc");
            Directory.CreateDirectory(d);
            return d;
        }

        public object Status() => Run("status");
        public object Pictures(bool all) => all ? Run("pictures", "--all") : Run("pictures");

        public object Read(string picture, string[] objects, bool allProperties)
        {
            var args = new List<string> { "read", "--picture", picture };
            if (objects != null && objects.Length > 0) { args.Add("--objects"); args.Add(string.Join(",", objects)); }
            if (allProperties) args.Add("--all-properties");
            return Run(args.ToArray());
        }

        public object Apply(JArray changes, bool confirm)
        {
            if (changes == null || changes.Count == 0) throw new ArgumentException("At least one change is required");
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            var input = Path.Combine(Dir(), $"wincc_changes_{stamp}.json");
            File.WriteAllText(input, new JObject { ["changes"] = changes }.ToString(Formatting.Indented), new UTF8Encoding(false));
            var args = new List<string> { "apply", "--changes", input };
            if (confirm) args.Add("--commit");
            var result = (JObject)Run(args.ToArray(), 2);
            result["changesFile"] = input;
            if (!confirm) result["next"] = "Preview only: every change was applied to the opened picture, which was then closed without saving. Call again with confirm=true after the user approved.";
            return result;
        }

        private object Run(string[] args, int okExitCode = 0) => RunCore(args, okExitCode);
        private object Run(params string[] args) => RunCore(args, 0);

        private object RunCore(string[] args, int okExitCode)
        {
            if (!File.Exists(ToolExe)) throw new FileNotFoundException("WinCC tool not found", ToolExe);
            var output = Path.Combine(Dir(), "wincc_" + args[0] + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
            var all = new List<string>(args) { "--out", output };
            var quoted = new List<string>();
            foreach (var x in all) quoted.Add(CfcRunner.QuoteArg(x));
            var psi = new ProcessStartInfo(ToolExe, string.Join(" ", quoted.ToArray()))
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            {
                string stdout = "", stderr = "";
                var tOut = new Thread(() => stdout = p.StandardOutput.ReadToEnd()) { IsBackground = true };
                var tErr = new Thread(() => stderr = p.StandardError.ReadToEnd()) { IsBackground = true };
                tOut.Start(); tErr.Start();
                if (!p.WaitForExit(10 * 60 * 1000)) { try { p.Kill(); } catch { } throw new TimeoutException("WinCC tool timed out (a Graphics Designer dialog may be waiting on the desktop)"); }
                p.WaitForExit(); tOut.Join(10000); tErr.Join(10000);
                if (p.ExitCode != 0 && p.ExitCode != okExitCode) throw new InvalidOperationException($"WinCC tool failed (exit {p.ExitCode}): {stderr.Trim()}");
            }
            var text = File.ReadAllText(output, Encoding.UTF8);
            if (text.Length > _options.MaxInlineChars) return new JObject { ["file"] = output, ["bytes"] = text.Length, ["truncated"] = true, ["note"] = "Result too large: narrow the object list." };
            return JsonUtil.Parse(text);
        }
    }
}

namespace Pcs7Core.Cfc
{
    /// <summary>
    /// Plant Hierarchy and OS compile through Pcs7PhTool.exe, which drives the SIMATIC Manager window of the interactive
    /// session with its own menu commands (GUI automation: nobody may use the desktop meanwhile).
    /// </summary>
    public sealed class PhRunner
    {
        private static readonly string ToolExe = Fx.Path(AppDomain.CurrentDomain.BaseDirectory, "phtool", "Pcs7PhTool.exe");
        private static readonly object Gate = new object();
        private readonly CoreOptions _options;
        public PhRunner(CoreOptions options) { _options = options; }

        private string Dir()
        {
            var d = Fx.Path(_options.WorkDir, "ph");
            Directory.CreateDirectory(d);
            return d;
        }

        public object Read(string project, string? path, int depth, bool unassigned)
        {
            var args = new List<string> { "read", "--project", project };
            if (!Fx.Blank(path)) { args.Add("--path"); args.Add(path!); }
            if (depth >= 0) { args.Add("--depth"); args.Add(depth.ToString()); }
            if (unassigned) args.Add("--unassigned");
            return Run(args, 600);
        }

        public object Apply(string project, JArray? changes, bool confirm)
        {
            if (changes == null || changes.Count == 0) throw new ArgumentException("At least one change is required");
            var input = Path.Combine(Dir(), "ph_changes_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
            File.WriteAllText(input, new JObject { ["changes"] = changes }.ToString(Formatting.Indented), new UTF8Encoding(false));
            var args = new List<string> { "apply", "--project", project, "--changes", input };
            if (confirm) args.Add("--commit");
            var result = (JObject)Run(args, 900);
            result["changesFile"] = input;
            if (!confirm) result["next"] = "Preview only: nothing was changed. Call again with confirm=true after the user approved; keep the desktop of the PCS 7 station untouched while it runs.";
            return result;
        }

        public object BlockIcons(string project, string path, bool confirm, bool readLog)
        {
            var args = new List<string> { "blockicons", "--project", project, "--path", path };
            if (confirm) args.Add("--commit");
            if (!readLog) args.Add("--no-log");
            return Run(args, 1500);
        }

        public object CheckConsistency(string project, string? path, bool confirm)
        {
            var args = new List<string> { "consistency", "--project", project };
            if (!Fx.Blank(path)) { args.Add("--path"); args.Add(path!); }
            if (confirm) args.Add("--commit");
            return Run(args, 900);
        }

        public object CompileOs(string project, string os, bool confirm)
        {
            var args = new List<string> { "compile", "--project", project, "--os", os };
            if (confirm) args.Add("--commit");
            return Run(args, 1500);
        }

        private object Run(List<string> args, int timeoutSeconds)
        {
            if (!File.Exists(ToolExe)) throw new FileNotFoundException("Plant hierarchy tool not found", ToolExe);
            var output = Path.Combine(Dir(), "ph_" + args[0] + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + ".json");
            args.AddRange(new[] { "--out", output, "--timeout", timeoutSeconds.ToString() });
            var quoted = new List<string>();
            foreach (var x in args) quoted.Add(CfcRunner.QuoteArg(x));
            // one GUI automation at a time: two runs would fight over the same SIMATIC Manager window
            if (!Monitor.TryEnter(Gate, TimeSpan.FromSeconds(30))) throw new InvalidOperationException("Another plant hierarchy operation is running on this station.");
            try
            {
                var psi = new ProcessStartInfo(ToolExe, string.Join(" ", quoted.ToArray()))
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                };
                using (var p = Process.Start(psi))
                {
                    string stdout = "", stderr = "";
                    var tOut = new Thread(() => stdout = p.StandardOutput.ReadToEnd()) { IsBackground = true };
                    var tErr = new Thread(() => stderr = p.StandardError.ReadToEnd()) { IsBackground = true };
                    tOut.Start(); tErr.Start();
                    if (!p.WaitForExit((timeoutSeconds + 60) * 1000))
                    {
                        try { p.Kill(); } catch { }
                        throw new TimeoutException("Plant hierarchy tool timed out: look for a dialog on the desktop of the PCS 7 station.");
                    }
                    p.WaitForExit(); tOut.Join(10000); tErr.Join(10000);
                    if (!File.Exists(output)) throw new InvalidOperationException($"Plant hierarchy tool failed (exit {p.ExitCode}): {stderr.Trim()}");
                }
            }
            finally { Monitor.Exit(Gate); }
            var text = File.ReadAllText(output, Encoding.UTF8);
            if (text.Length > _options.MaxInlineChars) return new JObject { ["file"] = output, ["bytes"] = text.Length, ["truncated"] = true, ["note"] = "Result too large: give a path to narrow it." };
            return JsonUtil.Parse(text);
        }
    }
}

namespace Pcs7Core.Operations
{
    using Pcs7Core.Cfc;
    using Pcs7Xp;

    /// <summary>Executes a PCS 7 operation by name with JSON arguments (same names and arguments as Pcs7Agent).</summary>
    public sealed class Pcs7Operations : IDisposable
    {
        public static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            DateFormatHandling = DateFormatHandling.IsoDateFormat,
        });

        private static readonly Set<string> WriteOperations = new Set<string>(new[]
        {
            "s7_import_source", "s7_compile_source", "s7_compile_charts", "s7_compile_station",
            "s7_import_symbols", "s7_import_station", "s7_set_object_properties", "s7_save", "opc_write",
            "cfc_apply_changes", "wincc_apply_changes", "s7_import_texts",
            "ph_apply_changes", "ph_update_block_icons", "ph_check_consistency", "os_compile",
        }, StringComparer.Ordinal);

        private static readonly Set<string> ReadOperations = new Set<string>(new[]
        {
            "s7_list_projects", "s7_project_structure", "s7_list_objects", "s7_object_details", "s7_read_block_code",
            "s7_export_source", "s7_export_symbols", "s7_station_hardware", "s7_export_station",
            "s7_export_program_structure", "s7_cpu_state", "s7_export_texts",
            "cfc_list_charts", "cfc_read_charts", "cfc_export_charts", "sfc_read_charts",
            "opc_status", "opc_browse", "opc_read",
            "wincc_status", "wincc_list_pictures", "wincc_read_picture",
            "ph_read",
        }, StringComparer.Ordinal);

        /// <summary>Read-only previews of the S7 writes (what would be overwritten), called by the MCP server before asking.</summary>
        private static readonly Set<string> PreviewOperations = new Set<string>(new[]
        {
            "s7_preview_import_source", "s7_preview_compile_source", "s7_preview_import_symbols",
        }, StringComparer.Ordinal);

        private static readonly Set<string> UploadOperations = new Set<string>(new[]
        {
            "s7_import_source", "s7_import_symbols", "s7_import_station",
            "s7_preview_import_source", "s7_preview_import_symbols",
        }, StringComparer.Ordinal);

        public const string UploadContentSuffix = "__content";
        private static readonly string[] FileArguments = { "filePath" };
        private static readonly TimeSpan UploadRetention = TimeSpan.FromDays(7);

        private readonly CoreOptions _options;
        private readonly StaDispatcher _sta;
        private readonly SimaticSession _s7;
        private readonly CfcRunner _cfc;
        private readonly WinccRunner _wincc;
        private readonly PhRunner _ph;

        public Pcs7Operations(CoreOptions options)
        {
            options.WorkDir = Path.GetFullPath(options.WorkDir);
            _options = options;
            Directory.CreateDirectory(options.WorkDir);
            _sta = new StaDispatcher();
            _s7 = new SimaticSession(_sta, options);
            _cfc = new CfcRunner(_s7, options);
            _wincc = new WinccRunner(options);
            _ph = new PhRunner(options);
        }

        public CoreOptions Options => _options;

        public JToken Invoke(string op, JObject? args)
        {
            var a = new Args(args ?? new JObject());
            if (!ReadOperations.Contains(op) && !WriteOperations.Contains(op) && !PreviewOperations.Contains(op))
                throw new ArgumentException($"Unknown operation '{op}'");
            if (WriteOperations.Contains(op) && _options.AccessMode != AccessMode.ReadWrite)
                throw new UnauthorizedAccessException(
                    $"'{op}' is a write operation and this PCS 7 station runs in read-only mode. " +
                    "Enable read-write mode on the PCS 7 machine to allow it.");

            if (UploadOperations.Contains(op)) MaterializeUploads(a);
            if (!WatchInfoBoxes(op))
            {
                object plain = Dispatch(op, a);
                return plain as JToken ?? JToken.FromObject(plain, Serializer);
            }
            using (var notices = new Pcs7Core.Simatic.InfoBoxWatcher())
            {
                object result = Dispatch(op, a);
                notices.Dispose();
                return WithNotices(result as JToken ?? JToken.FromObject(result, Serializer), notices.Acknowledged, notices.Runaway);
            }
        }

        /// <summary>
        /// Operations whose SIMATIC components may show a pure notice box (one OK button): an InfoBoxWatcher acknowledges
        /// it so the call does not hang. Not for the GUI-driven tools (ph_*, os_compile, wincc_*), which read their boxes.
        /// </summary>
        private static bool WatchInfoBoxes(string op) => op.StartsWith("s7_") || op.StartsWith("cfc_");

        private static JToken WithNotices(JToken token, List<Dictionary<string, object?>>? notices, bool runaway)
        {
            if (notices == null || notices.Count == 0 || token is not JObject o) return token;
            o["acknowledgedNotices"] = JToken.FromObject(notices);
            if (runaway) o["warning"] = "SIMATIC showed the same notice over and over (a loop that never ends, e.g. data of a newer CFC version): the operation was cancelled and its result is incomplete.";
            return o;
        }

        private object S7(Func<object> f) => _s7.Run(f);

        private object Dispatch(string op, Args a) => op switch
        {
            "s7_list_projects" => S7(() => _s7.ListProjects(a.OptStr("filter"), a.Bool("includeLibraries"), a.Bool("details"))),
            "s7_project_structure" => S7(() => _s7.ProjectStructure(a.Str("project"))),
            "s7_list_objects" => S7(() => _s7.ListItems(a.Str("project"), a.Str("program"), a.Str("kind"), a.OptStr("filter"), a.Int("offset", 0), a.Int("limit", 100))),
            "s7_object_details" => S7(() => _s7.ItemDetails(a.Str("project"), a.Str("program"), a.Str("kind"), a.Str("name"))),
            "s7_read_block_code" => S7(() => _s7.BlockSource(a.Str("project"), a.Str("program"), a.StrArray("blocks"), a.Bool("includeUsedBlocks"))),
            "s7_export_source" => S7(() => _s7.ExportSource(a.Str("project"), a.Str("program"), a.Str("source"))),
            "s7_export_symbols" => S7(() => _s7.ExportSymbols(a.Str("project"), a.Str("program"), a.OptStr("format") ?? "sdf")),
            "s7_station_hardware" => S7(() => _s7.StationHardware(a.Str("project"), a.Str("station"), a.Int("maxDepth", 2))),
            "s7_export_station" => S7(() => _s7.ExportStation(a.Str("project"), a.Str("station"))),
            "s7_export_program_structure" => S7(() => _s7.ExportProgramStructure(a.Str("project"), a.Str("program"))),
            "s7_cpu_state" => S7(() => _s7.CpuState(a.Str("project"), a.Str("program"))),
            "s7_export_texts" => S7(() => _s7.ExportTexts(a.Str("project"), a.OptStr("filter"), a.Int("limit", 200), a.Int("language", 9), a.Int("subLanguage", 1))),

            "cfc_list_charts" => _cfc.ListCharts(a.Str("project"), a.OptStr("filter")),
            "cfc_read_charts" => _cfc.ReadCharts(a.Str("project"), a.StrArray("charts"), a.Bool("changedOnly", true)),
            "sfc_read_charts" => _cfc.ReadSfc(a.Str("project"), a.StrArray("charts")),
            "cfc_export_charts" => _cfc.ExportCharts(a.Str("project"), a.OptStr("filter"), a.Bool("changedOnly", true)),

            "opc_status" or "opc_browse" or "opc_read" or "opc_write" =>
                throw new NotSupportedException("OPC UA is not available on this station (Windows XP agent, PCS 7 V7): use the engineering tools."),

            "s7_preview_import_source" => S7(() => _s7.PreviewImportSource(a.Str("project"), a.Str("program"), a.OptStr("filePath"), a.OptStr("sourceName"), a.Bool("overwrite"), a.StrArray("keepSafe"))),
            "s7_preview_compile_source" => S7(() => _s7.PreviewCompileSource(a.Str("project"), a.Str("program"), a.Str("source"), a.Bool("overwrite"), a.StrArray("keepSafe"))),
            "s7_preview_import_symbols" => S7(() => _s7.PreviewImportSymbols(a.Str("project"), a.Str("program"), a.Str("filePath"), a.OptStr("mode") ?? "insert", a.StrArray("keepSafe"))),

            "s7_import_source" => S7(() => _s7.ImportSource(a.Str("project"), a.Str("program"), a.Str("filePath"), a.OptStr("sourceName"), a.Bool("overwrite"), a.StrArray("keepSafe"))),
            "s7_compile_source" => S7(() => _s7.CompileSource(a.Str("project"), a.Str("program"), a.Str("source"), a.Bool("overwrite"), a.StrArray("keepSafe"))),
            "s7_compile_charts" => S7(() => _s7.CompileCharts(a.Str("project"), a.Str("program"))),
            "s7_compile_station" => S7(() => _s7.CompileStation(a.Str("project"), a.Str("station"), a.Bool("consistencyCheckOnly", true))),
            "s7_import_symbols" => S7(() => _s7.ImportSymbols(a.Str("project"), a.Str("program"), a.Str("filePath"), a.OptStr("mode") ?? "insert", a.StrArray("keepSafe"))),
            "s7_import_station" => S7(() => _s7.ImportStation(a.Str("project"), a.Str("filePath"))),
            "s7_set_object_properties" => S7(() => _s7.SetItemProperties(a.Str("project"), a.Str("program"), a.Str("kind"), a.Str("name"), a.OptStr("comment"), a.OptStr("author"), a.OptStr("family"))),
            "s7_save" => S7(() => _s7.Save()),
            "s7_import_texts" => S7(() => ImportTexts(a)),
            "cfc_apply_changes" => _cfc.ApplyChanges(a.Str("project"), a.Raw("changes") as JArray, a.Bool("confirm"), a.OptStr("database")),
            "wincc_status" => _wincc.Status(),
            "wincc_list_pictures" => _wincc.Pictures(a.Bool("all")),
            "wincc_read_picture" => _wincc.Read(a.Str("picture"), a.StrArray("objects"), a.Bool("allProperties")),
            "wincc_apply_changes" => _wincc.Apply(a.Raw("changes") as JArray, a.Bool("confirm")),
            "ph_read" => _ph.Read(a.Str("project"), a.OptStr("path"), a.Int("depth", -1), a.Bool("includeUnassigned")),
            "ph_apply_changes" => _ph.Apply(a.Str("project"), a.Raw("changes") as JArray, a.Bool("confirm")),
            "ph_update_block_icons" => _ph.BlockIcons(a.Str("project"), a.Str("path"), a.Bool("confirm"), a.Bool("readLog", true)),
            "ph_check_consistency" => _ph.CheckConsistency(a.Str("project"), a.OptStr("path"), a.Bool("confirm")),
            "os_compile" => _ph.CompileOs(a.Str("project"), a.Str("os"), a.Bool("confirm")),

            _ => throw new ArgumentException($"Unknown operation '{op}'"),
        };

        private object ImportTexts(Args a)
        {
            var from = new List<string>();
            var to = new List<string>();
            if (a.Raw("replacements") is JArray list)
                foreach (var r in list)
                {
                    from.Add((string?)r["from"] ?? throw new ArgumentException("replacements: every item needs 'from'"));
                    to.Add((string?)r["to"] ?? throw new ArgumentException("replacements: every item needs 'to'"));
                }
            return _s7.ImportTexts(a.Str("project"), from, to, a.Int("language", 9), a.Int("subLanguage", 1), a.Bool("confirm"));
        }

        private void MaterializeUploads(Args a)
        {
            foreach (var name in FileArguments)
            {
                var content = a.OptStr(name + UploadContentSuffix);
                if (content == null) continue;
                var original = a.OptStr(name) ?? "upload.dat";
                var fileName = SimaticSession.SanitizeFileName(Path.GetFileName(original.Replace('/', '\\').Split('\\').Last()));
                if (Fx.Blank(fileName)) fileName = "upload.dat";
                PruneUploads();
                var dir = Fx.Path(_options.WorkDir, "_uploads", DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, fileName);
                File.WriteAllBytes(path, Convert.FromBase64String(content));
                a.Set(name, path);
                a.Remove(name + UploadContentSuffix);
            }
        }

        private void PruneUploads()
        {
            try
            {
                var root = new DirectoryInfo(Path.Combine(_options.WorkDir, "_uploads"));
                if (!root.Exists) return;
                foreach (var d in root.GetDirectories())
                    if (d.CreationTime < DateTime.Now - UploadRetention) d.Delete(true);
            }
            catch (Exception ex) { CoreLog.Write("cannot prune uploads: " + ex.Message); }
        }

        public List<string> ProducedFiles(JToken result)
        {
            var root = Path.GetFullPath(_options.WorkDir).TrimEnd('\\') + "\\";
            var list = new List<string>();
            IEnumerable<JToken> tokens = result is JContainer c ? c.DescendantsAndSelf() : new[] { result };
            foreach (var t in tokens)
            {
                if (!(t is JValue v) || v.Type != JTokenType.String) continue;
                var s = (string?)v.Value;
                if (s == null || s.Length > 400 || !s.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (!File.Exists(s)) continue;
                    var rel = s.Substring(root.Length);
                    if (!list.Contains(rel, StringComparer.OrdinalIgnoreCase)) list.Add(rel);
                }
                catch { }
            }
            return list;
        }

        public string ResolveWorkFile(string relative)
        {
            var root = Path.GetFullPath(_options.WorkDir).TrimEnd('\\') + "\\";
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Path outside the work folder");
            return full;
        }

        public void Dispose() => _sta.Dispose();
    }
}
