// Pcs7Agent for Windows XP (.NET Framework 2.0): same HTTP contract as Pcs7Agent (see AgentProtocol),
// so the normal Pcs7McpServer.exe on the Claude Code PC works unchanged with "--agent http://<xp>:8765".
//
//   Pcs7AgentXp.exe                      start the agent (tray icon + HTTP endpoint)
//   Pcs7AgentXp.exe install [--port N] [--access-mode read-only|read-write] [--allow ip,ip] [--new-token] [--token-file path]
//   Pcs7AgentXp.exe uninstall [--purge]
//   Pcs7AgentXp.exe config               show the client configuration
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Pcs7Core;
using Pcs7Core.Com;
using Pcs7Core.Operations;

namespace Pcs7Agent
{
    public sealed class AgentConfig
    {
        public static readonly string DataDir =
            Environment.GetEnvironmentVariable("PCS7_AGENT_DATA") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Pcs7Agent");

        public static string ConfigPath => Path.Combine(DataDir, "agent.json");
        public static string LogDir => Path.Combine(DataDir, "logs");

        public int Port { get; set; } = AgentProtocol.DefaultPort;
        public string ListenHost { get; set; } = "+";
        public string Token { get; set; } = "";
        public string AccessMode { get; set; } = "read-only";
        public List<string> AllowedClients { get; set; } = new List<string>();
        /// <summary>Short path without spaces: STEP 7 V5.3/5.4 GenerateSource fails (E_FAIL) under "Documents and Settings".</summary>
        public const string DefaultWorkDir = @"C:\Pcs7Agent\export";
        public string WorkDir { get; set; } = DefaultWorkDir;

        public static bool Exists => File.Exists(ConfigPath);

        public static AgentConfig Load()
        {
            if (!Exists) throw new FileNotFoundException("Agent not configured: run the setup again.", ConfigPath);
            var cfg = JsonConvert.DeserializeObject<AgentConfig>(File.ReadAllText(ConfigPath, Encoding.UTF8)) ?? new AgentConfig();
            if (Fx.Blank(cfg.Token)) throw new InvalidOperationException("No token in " + ConfigPath + ": run the setup again.");
            return cfg;
        }

        public static AgentConfig LoadOrDefault()
        {
            try { return Exists ? JsonConvert.DeserializeObject<AgentConfig>(File.ReadAllText(ConfigPath, Encoding.UTF8)) ?? new AgentConfig() : new AgentConfig(); }
            catch { return new AgentConfig(); }
        }

        public void Save()
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(ConfigPath, JsonConvert.SerializeObject(this, Formatting.Indented), new UTF8Encoding(false));
        }

        public CoreOptions ToCoreOptions() => new CoreOptions { AccessMode = CoreOptions.ParseAccessMode(AccessMode), WorkDir = WorkDir };

        public static string NewToken()
        {
            var bytes = new byte[32];
            new RNGCryptoServiceProvider().GetBytes(bytes);
            var sb = new StringBuilder();
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        public static List<string> LocalAddresses()
        {
            var list = new List<string>();
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var a in n.GetIPProperties().UnicastAddresses)
                    {
                        if (a.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a.Address)) continue;
                        var s = a.Address.ToString();
                        if (!s.StartsWith("169.254.") && !list.Contains(s)) list.Add(s);
                    }
                }
            }
            catch { }
            return list;
        }

        public string ClientSnippet(string? address = null)
        {
            var host = address ?? LocalAddresses().FirstOrDefault() ?? Environment.MachineName;
            return
$@"""pcs7-xp"": {{
  ""type"": ""stdio"",
  ""command"": ""C:\\percorso\\pcs7-mcp\\release\\Pcs7McpServer.exe"",
  ""args"": [""--access-mode"", ""{AccessMode}"", ""--agent"", ""http://{host}:{Port}""],
  ""env"": {{ ""PCS7_MCP_AGENT_TOKEN"": ""{Token}"" }}
}}";
        }
    }

    /// <summary>Tray icon: status, client configuration, log folder, exit.</summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly NotifyIcon _icon;
        private readonly AgentServer? _server;

        public TrayApp(AgentConfig config)
        {
            var menu = new ContextMenu();
            menu.MenuItems.Add("Configurazione client...", (s, e) => ShowText("Configurazione client", ClientText(config)));
            menu.MenuItems.Add("Apri cartella log", (s, e) => { try { Process.Start(AgentConfig.LogDir); } catch { } });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Esci", (s, e) => ExitThread());
            _icon = new NotifyIcon { Icon = SystemIcons.Application, ContextMenu = menu, Visible = true, Text = "PCS7 MCP Agent (XP)" };
            try
            {
                _server = new AgentServer(config);
                _server.Start();
                _icon.Text = Trim($"PCS7 MCP Agent - porta {config.Port} - {config.AccessMode}");
            }
            catch (Exception ex)
            {
                AgentLog.Write("start failed: " + ex);
                _icon.Text = "PCS7 MCP Agent - ERRORE";
                _icon.ShowBalloonTip(10000, "PCS7 MCP Agent", ex.Message, ToolTipIcon.Error);
            }
        }

        private static string Trim(string s) => s.Length > 63 ? s.Substring(0, 63) : s;

        internal static string ClientText(AgentConfig c) =>
            "Indirizzi di questa macchina: " + Fx.Join(", ", AgentConfig.LocalAddresses()) + "\r\n" +
            "Client ammessi: " + (c.AllowedClients.Count == 0 ? "tutti (serve comunque il token)" : Fx.Join(", ", c.AllowedClients)) + "\r\n\r\n" +
            "Blocco per %USERPROFILE%\\.claude.json sul PC con Claude Code:\r\n\r\n" + c.ClientSnippet().Replace("\n", "\r\n");

        internal static void ShowText(string title, string text)
        {
            using (var f = new Form { Text = title, Width = 760, Height = 420, StartPosition = FormStartPosition.CenterScreen })
            {
                var box = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, Font = new Font("Courier New", 9), Text = text, WordWrap = false };
                f.Controls.Add(box);
                f.ShowDialog();
            }
        }

        protected override void ExitThreadCore()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _server?.Dispose();
            AgentLog.Write("agent stopped");
            base.ExitThreadCore();
        }
    }

    internal static class Installer
    {
        public const string AppName = "PCS7 MCP Agent (XP)";
        private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "Pcs7AgentXp";

        public static AgentConfig Install(string[] args)
        {
            var cfg = AgentConfig.LoadOrDefault();
            if (Program.Opt(args, "--port") is { } p) cfg.Port = int.Parse(p);
            if (Program.Opt(args, "--access-mode") is { } m) cfg.AccessMode = CoreOptions.AccessModeName(CoreOptions.ParseAccessMode(m));
            if (Program.Opt(args, "--allow") is { } allow)
            {
                cfg.AllowedClients = new List<string>();
                foreach (var a in allow.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!IPAddress.TryParse(a.Trim(), out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                        throw new ArgumentException("Indirizzo IPv4 non valido: " + a);
                    cfg.AllowedClients.Add(ip.ToString());
                }
            }
            if (Fx.Blank(cfg.Token) || Program.Has(args, "--new-token")) cfg.Token = AgentConfig.NewToken();
            if (Program.Opt(args, "--work-dir") is { } wd) cfg.WorkDir = wd;
            else if (cfg.WorkDir.IndexOf(' ') >= 0) cfg.WorkDir = AgentConfig.DefaultWorkDir; // old default under Documents and Settings
            cfg.Save();
            Directory.CreateDirectory(cfg.WorkDir);
            Directory.CreateDirectory(AgentConfig.LogDir);

            using (var key = Registry.LocalMachine.CreateSubKey(RunKey))
                key.SetValue(RunValue, "\"" + Application.ExecutablePath + "\"");

            // Windows XP firewall: exception for the agent port (harmless when the firewall is off).
            Run("netsh", $"firewall add portopening protocol=TCP port={cfg.Port} name=Pcs7AgentXp mode=ENABLE scope=ALL");
            AgentLog.Write($"installed: port {cfg.Port}, {cfg.AccessMode}, allowed [{Fx.Join(",", cfg.AllowedClients)}]");

            if (Program.Opt(args, "--token-file") is { } tf)
            {
                try { File.WriteAllText(tf, cfg.ClientSnippet() + "\r\n", new UTF8Encoding(false)); }
                catch (Exception ex) { AgentLog.Write("cannot write token file: " + ex.Message); }
            }
            return cfg;
        }

        public static void Uninstall(bool purge)
        {
            StopRunning();
            try { using (var key = Registry.LocalMachine.OpenSubKey(RunKey, true)) key?.DeleteValue(RunValue, false); } catch { }
            var cfg = AgentConfig.LoadOrDefault();
            Run("netsh", $"firewall delete portopening protocol=TCP port={cfg.Port}");
            if (purge) try { Directory.Delete(AgentConfig.DataDir, true); } catch { }
        }

        public static void StopRunning()
        {
            var me = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName(me.ProcessName))
            {
                if (p.Id == me.Id) continue;
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }
        }

        public static string Run(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    AgentLog.Write($"{exe} {args} -> {p.ExitCode} {o.Trim()}");
                    return o;
                }
            }
            catch (Exception ex) { AgentLog.Write($"{exe} {args} failed: {ex.Message}"); return ""; }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            CoreLog.Sink = msg => AgentLog.Write("[core] " + msg);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => AgentLog.Write("UNHANDLED (terminating=" + e.IsTerminating + "): " + e.ExceptionObject);
            Application.ThreadException += (s, e) => AgentLog.Write("UI thread exception: " + e.Exception);
            var command = args.Length > 0 ? args[0].ToLowerInvariant() : "run";
            var silent = Has(args, "--silent");
            try
            {
                switch (command)
                {
                    case "run":
                        return RunAgent();
                    case "install":
                        Installer.StopRunning();
                        var cfg = Installer.Install(args);
                        if (!Has(args, "--no-start")) Process.Start(Application.ExecutablePath);
                        if (!silent) TrayApp.ShowText("Installazione completata", TrayApp.ClientText(cfg));
                        return 0;
                    case "uninstall":
                        Installer.Uninstall(Has(args, "--purge"));
                        if (!silent) MessageBox.Show(Installer.AppName + " disinstallato.", Installer.AppName);
                        return 0;
                    case "config":
                        TrayApp.ShowText("Configurazione client", TrayApp.ClientText(AgentConfig.Load()));
                        return 0;
                    default:
                        if (!silent) MessageBox.Show("Comando sconosciuto: " + command + "\n\nUso: Pcs7AgentXp.exe [install|uninstall|config]", Installer.AppName);
                        return 2;
                }
            }
            catch (Exception ex)
            {
                AgentLog.Write($"{command} failed: {ex}");
                if (!silent) MessageBox.Show(ex.Message, Installer.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static int RunAgent()
        {
            bool first;
            using (var mutex = new Mutex(true, @"Global\Pcs7AgentXp", out first))
            {
                if (!first) return 0;
                AgentLog.Cleanup();
                var config = AgentConfig.Load();
                AgentLog.Write($"agent {typeof(Program).Assembly.GetName().Version} starting as {Environment.UserDomainName}\\{Environment.UserName}, CLR {Environment.Version}");
                Application.Run(new TrayApp(config));
                GC.KeepAlive(mutex);
                return 0;
            }
        }

        internal static bool Has(string[] args, string name)
        {
            foreach (var a in args) if (a.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static string? Opt(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }
}
