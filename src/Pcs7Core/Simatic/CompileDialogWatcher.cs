using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Pcs7Core.Simatic;

/// <summary>
/// Compiling an STL/SCL source through the command interface opens the language editor, and that editor asks
/// "Block X exists already in the offline block folder. Overwrite block?" (Yes / All / No / Cancel) even in
/// UnattendedServerMode: without an answer the call never returns. While a compile runs, this watcher answers the
/// question: Yes only for the blocks the compile plan allows to replace, Cancel for any other. The dialog is
/// recognised by its control ids (Yes 1054, No 1055, All 1056, Cancel 1057, text 1058), so the STEP 7 language
/// does not matter. The editors started by the compile are closed afterwards.
/// Shared with pcs7-mcp (src/Pcs7Core/Simatic/CompileDialogWatcher.cs): keep both copies equal (.NET 2.0 compatible).
/// </summary>
public sealed class CompileDialogWatcher : IDisposable
{
    private const int IdYes = 1054, IdNo = 1055, IdAll = 1056, IdCancel = 1057, IdText = 1058;
    private const uint BmClick = 0x00F5, WmClose = 0x0010;
    private static readonly string[] EditorProcesses = { "s7sclapx", "s7ladapx", "s7graphx" };

    private readonly List<string> _allowed = new List<string>();
    private readonly List<int> _editorsBefore;
    private readonly Thread _thread;
    private volatile bool _stop;
    private readonly List<Dictionary<string, object?>> _answers = new List<Dictionary<string, object?>>();
    private readonly Dictionary<IntPtr, bool> _seen = new Dictionary<IntPtr, bool>();

    /// <param name="allowed">Block names and symbols that may be overwritten (absolute "DB11" or symbolic).</param>
    public CompileDialogWatcher(IEnumerable<string?> allowed)
    {
        foreach (var a in allowed)
            if (a != null && a.Trim().Length > 0) _allowed.Add(SourceDeclarations.Normalize(a));
        _editorsBefore = EditorPids();
        _thread = new Thread(Run) { IsBackground = true, Name = "CompileDialogWatcher" };
        _thread.Start();
    }

    /// <summary>What was answered: one entry per dialog (text, answer).</summary>
    public List<Dictionary<string, object?>> Answers { get { lock (_answers) return new List<Dictionary<string, object?>>(_answers); } }

    private void Run()
    {
        while (!_stop)
        {
            try { EnumWindows(Visit, IntPtr.Zero); } catch { }
            Thread.Sleep(250);
        }
    }

    private bool Visit(IntPtr hwnd, IntPtr lParam)
    {
        if (!IsWindowVisible(hwnd)) return true;
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() != "#32770") return true;
        IntPtr yes = GetDlgItem(hwnd, IdYes), cancel = GetDlgItem(hwnd, IdCancel), text = GetDlgItem(hwnd, IdText);
        if (yes == IntPtr.Zero || cancel == IntPtr.Zero || text == IntPtr.Zero ||
            GetDlgItem(hwnd, IdNo) == IntPtr.Zero || GetDlgItem(hwnd, IdAll) == IntPtr.Zero) return true;
        if (_seen.ContainsKey(hwnd)) return true;
        _seen[hwnd] = true;

        var message = ControlText(text);
        bool allow = Mentions(message);
        PostMessage(allow ? yes : cancel, BmClick, IntPtr.Zero, IntPtr.Zero);
        lock (_answers)
            _answers.Add(new Dictionary<string, object?>
            {
                ["dialog"] = WindowText(hwnd),
                ["text"] = message.Replace("\r", " ").Replace("\n", " ").Trim(),
                ["answer"] = allow ? "Yes (block in the compile plan)" : "Cancel (block not allowed to be overwritten)",
            });
        return true;
    }

    /// <summary>True when the dialog text names one of the allowed blocks ("DB11", "DB 11" or a symbol).</summary>
    private bool Mentions(string message)
    {
        // "DB 11" -> "DB11", then look for each allowed name as a whole word (or as a quoted symbol).
        var text = System.Text.RegularExpressions.Regex.Replace(message.ToUpperInvariant(), @"\b(SFB|SFC|UDT|FB|FC|DB|OB)\s+(\d+)\b", "$1$2");
        foreach (var a in _allowed)
        {
            if (a.Length == 0) continue;
            if (text.Contains("\"" + a + "\"")) return true;
            int i = text.IndexOf(a, StringComparison.Ordinal);
            while (i >= 0)
            {
                int end = i + a.Length;
                bool startOk = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
                bool endOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
                if (startOk && endOk) return true;
                i = text.IndexOf(a, i + 1, StringComparison.Ordinal);
            }
        }
        return false;
    }

    /// <summary>True when an overwrite question was answered Cancel: that block was not compiled.</summary>
    public bool AnyCancelled { get { lock (_answers) { foreach (var a in _answers) if (((string)a["answer"]!).StartsWith("Cancel")) return true; return false; } } }

    public void Dispose()
    {
        _stop = true;
        try { _thread.Join(2000); } catch { }
    }

    /// <summary>Closes the language editors started while the watcher was running (not those already open).</summary>
    public List<string> CloseEditorsStartedSince()
    {
        var closed = new List<string>();
        foreach (var pid in EditorPids())
        {
            if (_editorsBefore.Contains(pid)) continue;
            try
            {
                var p = Process.GetProcessById(pid);
                if (p.MainWindowHandle != IntPtr.Zero)
                {
                    PostMessage(p.MainWindowHandle, WmClose, IntPtr.Zero, IntPtr.Zero);
                    closed.Add(p.ProcessName + " " + pid);
                }
            }
            catch { }
        }
        return closed;
    }

    private static List<int> EditorPids()
    {
        var pids = new List<int>();
        foreach (var name in EditorProcesses)
            try { foreach (var p in Process.GetProcessesByName(name)) pids.Add(p.Id); } catch { }
        return pids;
    }

    /// <summary>Text of a control of another process (WM_GETTEXT is marshalled across processes).</summary>
    private static string ControlText(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        IntPtr result;
        SendMessageTimeout(h, 0x000D /* WM_GETTEXT */, new IntPtr(sb.Capacity), sb, 2 /* SMTO_ABORTIFHUNG */, 2000, out result);
        return sb.ToString();
    }

    private static string WindowText(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        GetWindowText(h, sb, sb.Capacity);
        return sb.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr hwnd, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, StringBuilder l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
