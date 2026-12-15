// Pcs7XpSetup.exe: one file that installs, on the Windows XP PCS 7 station,
//   1. Bitvise SSH Server (silent) + login for the current Windows account with the PC's public key
//   2. Pcs7AgentXp (PCS7 MCP agent for .NET 2.0) + CFC reader, started at logon, read-only by default
// Usage: Pcs7XpSetup.exe [--silent] [--no-ssh] [--no-agent] [--allow <PC IP>] [--access-mode read-only|read-write]
//                        [--port 8765] [--ssh-account NAME] [--uninstall]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pcs7XpSetup
{
    internal static class Program
    {
        internal static string[] Args = new string[0];

        /// <summary>True when build.ps1 embedded the Bitvise SSH Server installer (-BitviseInstaller).</summary>
        internal static bool SshIncluded
        {
            get
            {
                foreach (var n in System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceNames())
                    if (n.EndsWith("BvSshServer-Inst.exe", StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Args = args;
            Application.EnableVisualStyles();
            if (Has("--silent"))
            {
                var job = new SetupJob(Console.WriteLine);
                return job.Run();
            }
            Application.Run(new SetupForm());
            return 0;
        }

        internal static bool Has(string name)
        {
            foreach (var a in Args) if (a.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static string Opt(string name, string def)
        {
            for (int i = 0; i < Args.Length - 1; i++)
                if (Args[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return Args[i + 1];
            return def;
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly TextBox _log;
        private readonly Button _go, _close;
        private readonly CheckBox _ssh, _agent, _rw;
        private readonly TextBox _allow;

        public SetupForm()
        {
            Text = "PCS7 MCP per Windows XP - installazione";
            Width = 820; Height = 600; StartPosition = FormStartPosition.CenterScreen;
            var top = new Panel { Dock = DockStyle.Top, Height = 118 };
            var info = new Label
            {
                Left = 10, Top = 8, Width = 790, Height = 34,
                Text = "Installa il server SSH (Bitvise) con accesso a chiave per l'utente " + Environment.UserName +
                       " e l'agente PCS7 MCP (porta 8765, avvio al logon). Snapshot della VM consigliato prima di procedere.",
            };
            _ssh = new CheckBox { Left = 10, Top = 46, Width = 380, Text = "Server SSH (Bitvise, porta 22)", Checked = !Program.Has("--no-ssh") && Program.SshIncluded };
            _agent = new CheckBox { Left = 10, Top = 68, Width = 380, Text = "Agente PCS7 MCP (porta 8765)", Checked = !Program.Has("--no-agent") };
            _rw = new CheckBox { Left = 400, Top = 68, Width = 400, Text = "Modalita' read-write (sconsigliato: default sola lettura)", Checked = Program.Opt("--access-mode", "read-only") == "read-write" };
            var lbl = new Label { Left = 400, Top = 48, Width = 190, Text = "IP del PC client (vuoto = tutti):" };
            _allow = new TextBox { Left = 590, Top = 45, Width = 200, Text = Program.Opt("--allow", "") };
            _go = new Button { Left = 10, Top = 90, Width = 140, Text = "Installa" };
            _close = new Button { Left = 160, Top = 90, Width = 100, Text = "Chiudi" };
            _go.Click += (s, e) => Start();
            _close.Click += (s, e) => Close();
            top.Controls.AddRange(new Control[] { info, _ssh, _agent, _rw, lbl, _allow, _go, _close });
            _log = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Courier New", 9) };
            Controls.Add(_log);
            Controls.Add(top);
        }

        private void Append(string s)
        {
            if (InvokeRequired) { BeginInvoke(new MethodInvoker(() => Append(s))); return; }
            _log.AppendText(s + "\r\n");
        }

        private void Start()
        {
            _go.Enabled = false; _ssh.Enabled = false; _agent.Enabled = false; _rw.Enabled = false; _allow.Enabled = false;
            var job = new SetupJob(Append)
            {
                DoSsh = _ssh.Checked,
                DoAgent = _agent.Checked,
                AccessMode = _rw.Checked ? "read-write" : "read-only",
                Allow = _allow.Text.Trim(),
            };
            var t = new Thread(() =>
            {
                var rc = job.Run();
                Append(rc == 0 ? "\r\n=== COMPLETATO ===" : "\r\n=== TERMINATO CON ERRORI (vedi sopra) ===");
            }) { IsBackground = true };
            t.Start();
        }
    }

    internal sealed class SetupJob
    {
        private readonly Action<string> _out;
        private readonly StringBuilder _logText = new StringBuilder();
        public bool DoSsh = !Program.Has("--no-ssh") && Program.SshIncluded;
        public bool DoAgent = !Program.Has("--no-agent");
        public string AccessMode = Program.Opt("--access-mode", "read-only");
        public string Allow = Program.Opt("--allow", "");
        public string Port = Program.Opt("--port", "8765");
        public string SshAccount = Program.Opt("--ssh-account", Environment.UserName);

        private readonly string _exeDir = Path.GetDirectoryName(Application.ExecutablePath);
        private readonly string _tmp = Path.Combine(Path.GetTempPath(), "Pcs7XpSetup");
        private readonly string _installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Pcs7AgentXp");

        public SetupJob(Action<string> output) { _out = output; }

        private void Log(string s)
        {
            var line = DateTime.Now.ToString("HH:mm:ss") + "  " + s;
            _logText.Append(line).Append("\r\n");
            try { _out(line); } catch { }
        }

        public int Run()
        {
            int errors = 0;
            try
            {
                Log("Pcs7XpSetup " + Assembly.GetExecutingAssembly().GetName().Version + " su " + Environment.MachineName + " (" + Environment.OSVersion.VersionString + "), CLR " + Environment.Version);
                Log("utente: " + Environment.UserDomainName + "\\" + Environment.UserName);
                if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    Log("ERRORE: serve un account amministratore.");
                    return 1;
                }
                if (Program.Has("--uninstall")) return Uninstall();

                Extract();
                if (DoSsh) errors += InstallSsh();
                if (DoAgent) errors += InstallAgent();
                Log(errors == 0 ? "Fatto." : $"Fatto con {errors} errori.");
                return errors == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Log("ERRORE: " + ex);
                return 1;
            }
            finally
            {
                SaveLog();
                try { Directory.Delete(_tmp, true); } catch { }
            }
        }

        private void Extract()
        {
            if (Directory.Exists(_tmp)) Directory.Delete(_tmp, true);
            Directory.CreateDirectory(_tmp);
            var asm = Assembly.GetExecutingAssembly();
            foreach (var name in asm.GetManifestResourceNames())
            {
                if (!name.StartsWith("payload/")) continue;
                var rel = name.Substring("payload/".Length).Replace('/', '\\');
                var target = Path.Combine(_tmp, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                using (var src = asm.GetManifestResourceStream(name))
                using (var dst = File.Create(target))
                {
                    var buf = new byte[1 << 16];
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0) dst.Write(buf, 0, n);
                }
            }
            Log("file estratti in " + _tmp);
        }

        // ---------------------------------------------------------------- SSH

        private int InstallSsh()
        {
            Log("--- Server SSH (Bitvise)");
            if (ServiceExists("BvSshServer")) Log("Bitvise SSH Server gia' installato: salto l'installazione, applico solo la configurazione.");
            else if (!File.Exists(Path.Combine(_tmp, "BvSshServer-Inst.exe")))
            {
                Log("ERRORE: questo setup non contiene l'installer di Bitvise SSH Server (si aggiunge con build.ps1 -BitviseInstaller). " +
                    "Installa un server SSH a mano oppure usa l'agente senza SSH.");
                return 1;
            }
            else
            {
                Log("installazione silenziosa di Bitvise SSH Server (1-2 minuti)...");
                var rc = Exec(Path.Combine(_tmp, "BvSshServer-Inst.exe"), "-acceptEULA -defaultSite", 15 * 60);
                // 16 = installed, Windows restart recommended (BvLsa: public key logins work only after the restart)
                if ((rc != 0 && rc != 16) || !ServiceExists("BvSshServer"))
                {
                    Log($"ERRORE: installazione Bitvise fallita (codice {rc}). Su XP SP2 il produttore dichiara supporto solo da SP3.");
                    return 1;
                }
                Log(rc == 16 ? "Bitvise installato: RIAVVIARE Windows per l'accesso a chiave pubblica." : "Bitvise installato.");
            }
            var pub = Path.Combine(_tmp, "ssh\\authorized_key.pub");
            if (!File.Exists(pub))
            {
                Log("ATTENZIONE: nessuna chiave pubblica nel setup (build.ps1 -SshPublicKey): aggiungi la chiave a mano in Bitvise SSH Server Control Panel.");
                return 0;
            }
            var rcCfg = Exec(Path.Combine(Environment.SystemDirectory, "cscript.exe"),
                "//nologo \"" + Path.Combine(_tmp, "bv_config.js") + "\" \"" + SshAccount + "\" \"" + pub + "\"", 120);
            if (rcCfg != 0)
                Log("ATTENZIONE: configurazione automatica non riuscita. Da fare a mano: Bitvise SSH Server Control Panel > Open easy settings > " +
                    "Windows accounts > Add: account " + SshAccount + ", login allowed, Public keys > Import del file " +
                    Path.Combine(_installDir, "authorized_key.pub") + " > Save changes.");
            Exec("netsh", "firewall add portopening protocol=TCP port=22 name=SSH mode=ENABLE scope=ALL", 60);
            Exec("net", "start BvSshServer", 120);
            Exec("sc", "query BvSshServer", 30);
            return rcCfg == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- agent

        private int InstallAgent()
        {
            Log("--- Agente PCS7 MCP");
            Exec(Path.Combine(_installDir, "Pcs7AgentXp.exe"), "uninstall --silent", 60, ignoreMissing: true);
            CopyDir(Path.Combine(_tmp, "agent"), _installDir);
            var key = Path.Combine(_tmp, "ssh\\authorized_key.pub");
            if (File.Exists(key)) File.Copy(key, Path.Combine(_installDir, "authorized_key.pub"), true);
            Log("file copiati in " + _installDir);
            var tokenFile = Path.Combine(_exeDir, "pcs7-agent-client.txt");
            var args = $"install --silent --port {Port} --access-mode {AccessMode}" +
                       (Allow.Length > 0 ? " --allow " + Allow : "") + " --token-file \"" + tokenFile + "\"";
            var rc = Exec(Path.Combine(_installDir, "Pcs7AgentXp.exe"), args, 120);
            if (rc != 0) { Log("ERRORE: installazione agente fallita: vedi " + AgentLogDir()); return 1; }
            Log("agente installato e avviato (icona nell'area di notifica), avvio automatico al logon.");
            if (File.Exists(tokenFile)) Log("configurazione per Claude Code (con token) scritta in " + tokenFile);
            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(1000);
                var o = Capture("netstat", "-an");
                if (o.Contains(":" + Port + " ") && o.Contains("LISTENING")) { Log($"porta {Port} in ascolto."); return 0; }
            }
            Log($"ATTENZIONE: porta {Port} non ancora in ascolto: vedi log in " + AgentLogDir());
            return 1;
        }

        private int Uninstall()
        {
            Log("--- Disinstallazione agente (Bitvise resta: si rimuove da Installazione applicazioni)");
            Exec(Path.Combine(_installDir, "Pcs7AgentXp.exe"), "uninstall --silent", 60, ignoreMissing: true);
            try { Directory.Delete(_installDir, true); Log("rimossa " + _installDir); } catch (Exception ex) { Log("non rimossa: " + ex.Message); }
            return 0;
        }

        // ---------------------------------------------------------------- helpers

        private static string AgentLogDir() =>
            Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Pcs7Agent"), "logs");

        private static bool ServiceExists(string name)
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name)) return k != null;
        }

        private static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
            foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }

        private int Exec(string exe, string args, int timeoutSec, bool ignoreMissing = false)
        {
            if (ignoreMissing && exe.Contains("\\") && !File.Exists(exe)) return 0;
            Log("> " + Path.GetFileName(exe) + " " + args);
            try
            {
                var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = Process.Start(psi))
                {
                    string so = "", se = "";
                    var t1 = new Thread(() => so = p.StandardOutput.ReadToEnd()) { IsBackground = true };
                    var t2 = new Thread(() => se = p.StandardError.ReadToEnd()) { IsBackground = true };
                    t1.Start(); t2.Start();
                    if (!p.WaitForExit(timeoutSec * 1000)) { Log("  timeout dopo " + timeoutSec + " s"); return -1; }
                    t1.Join(5000); t2.Join(5000);
                    foreach (var l in (so + se).Split('\n')) if (l.Trim().Length > 0) Log("  " + l.TrimEnd());
                    Log("  codice uscita " + p.ExitCode);
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Log("  non avviato: " + ex.Message); return -1; }
        }

        private static string Capture(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (var p = Process.Start(psi)) { var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return o; }
            }
            catch { return ""; }
        }

        private void SaveLog()
        {
            foreach (var dir in new[] { _exeDir, Path.GetTempPath() })
            {
                try { File.WriteAllText(Path.Combine(dir, "Pcs7XpSetup_log.txt"), _logText.ToString(), Encoding.UTF8); return; } catch { }
            }
        }
    }
}
