using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Pcs7Core.Simatic;

/// <summary>
/// SIMATIC components show information boxes even through the command interface, e.g. "The data originate from a
/// program created with CFC version V8.0 SP1 ... Please install version V8.0 SP1 or higher!" when a project of a newer
/// CFC is read. Nobody sits at the agent's desktop, so the operation would wait forever. While an operation runs, this
/// watcher presses the button of message boxes that have exactly ONE button (pure notices, no choice to make) shown by
/// the agent itself or by a SIMATIC process, and keeps their text for the result. Only standard message boxes count
/// (text control id 0xFFFF, no progress bar, no input): boxes with a choice and progress dialogs are left alone.
/// Shared with pcs7-mcp (src/Pcs7Core/Simatic/InfoBoxWatcher.cs): keep both copies equal (.NET 2.0 compatible).
/// </summary>
public sealed class InfoBoxWatcher : IDisposable
{
    private const uint BmClick = 0x00F5;
    private static readonly string[] SimaticProcesses = { "s7tgtopx", "s7sclapx", "s7ladapx", "s7graphx", "s7jcfcax", "s7jsfcax", "pcs7cfcreader" };

    private readonly int _self = Process.GetCurrentProcess().Id;
    private readonly Thread _thread;
    private volatile bool _stop;
    private readonly List<Dictionary<string, object?>> _pressed = new List<Dictionary<string, object?>>();
    private readonly Dictionary<IntPtr, bool> _seen = new Dictionary<IntPtr, bool>();
    private readonly Dictionary<string, int> _repeats = new Dictionary<string, int>();
    private const int MaxRepeats = 100;
    private volatile bool _runaway;
    private bool _cancelReported;

    /// <summary>True when the same notice came back more than 100 times: the progress dialog was cancelled.</summary>
    public bool Runaway => _runaway;

    public InfoBoxWatcher()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "InfoBoxWatcher" };
        _thread.Start();
    }

    /// <summary>The notices acknowledged while the operation ran (title, text, button).</summary>
    public List<Dictionary<string, object?>> Acknowledged
    {
        get
        {
            lock (_pressed)
            {
                var list = new List<Dictionary<string, object?>>();
                foreach (var e in _pressed) { var c = new Dictionary<string, object?>(e); c.Remove("key"); list.Add(c); }
                return list;
            }
        }
    }

    private void Run()
    {
        while (!_stop)
        {
            try { EnumWindows(Visit, IntPtr.Zero); } catch { }
            Thread.Sleep(300);
        }
    }

    private bool Visit(IntPtr hwnd, IntPtr lParam)
    {
        if (_seen.ContainsKey(hwnd) || !IsWindowVisible(hwnd) || ClassOf(hwnd) != "#32770") return true;
        uint pid;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid != _self && !IsSimatic((int)pid)) return true;

        var buttons = new List<IntPtr>();
        var texts = new List<string>();
        bool hasInput = false, messageText = false, progress = false;
        EnumChildWindows(hwnd, (child, _) =>
        {
            var cls = ClassOf(child);
            if (cls == "Button")
            {
                // only push buttons count: check boxes and radio buttons mean a choice
                int style = GetWindowLong(child, -16) & 0x0F;
                if (style == 0 || style == 1) { if (IsWindowVisible(child)) buttons.Add(child); }
                else hasInput = true;
            }
            else if (cls == "Static")
            {
                var t = ControlText(child);
                if (t.Trim().Length > 0) texts.Add(t.Trim());
                if (GetDlgCtrlID(child) == 0xFFFF && t.Trim().Length > 0) messageText = true;   // MessageBox text control
            }
            else if (cls.StartsWith("msctls_progress")) { hasInput = true; progress = true; }   // progress dialog: its button is Cancel
            else if (cls == "Edit" || cls == "ComboBox" || cls == "ListBox" || cls.StartsWith("SysListView") || cls.StartsWith("SysTreeView")) hasInput = true;
            return true;
        }, IntPtr.Zero);
        // A notice that keeps coming back (one per object of a long loop that never ends): cancel the progress dialog.
        if (_runaway && progress && buttons.Count == 1)
        {
            // the button is disabled while a notice is open: keep trying (not marked as seen), report once
            PostMessage(buttons[0], BmClick, IntPtr.Zero, IntPtr.Zero);
            if (_cancelReported) return true;
            _cancelReported = true;
            lock (_pressed) _pressed.Add(new Dictionary<string, object?> { ["title"] = WindowText(hwnd), ["text"] = "progress dialog cancelled: the same notice came back more than " + MaxRepeats + " times", ["pressed"] = ControlText(buttons[0]).Replace("&", "") });
            return true;
        }
        // a standard MessageBox (text control id 0xFFFF) with one push button and nothing else to choose
        if (buttons.Count != 1 || hasInput || !messageText) return true;

        _seen[hwnd] = true;
        PostMessage(buttons[0], BmClick, IntPtr.Zero, IntPtr.Zero);
        var key = string.Join(" ", texts.ToArray());
        int n;
        _repeats.TryGetValue(key, out n);
        _repeats[key] = ++n;
        if (n > 1)
        {
            if (n > MaxRepeats) _runaway = true;
            lock (_pressed) foreach (var e in _pressed) if ((string?)e["key"] == key) { e["count"] = n; break; }
            return true;   // already reported: only counted
        }
        lock (_pressed)
            _pressed.Add(new Dictionary<string, object?>
            {
                ["title"] = WindowText(hwnd),
                ["text"] = string.Join(" ", texts.ToArray()).Replace("\r", " ").Replace("\n", " "),
                ["pressed"] = ControlText(buttons[0]).Replace("&", ""),
                ["count"] = 1,
                ["key"] = key,
            });
        return true;
    }

    private static bool IsSimatic(int pid)
    {
        try
        {
            var name = Process.GetProcessById(pid).ProcessName.ToLowerInvariant();
            foreach (var s in SimaticProcesses) if (name == s) return true;
        }
        catch { }
        return false;
    }

    public void Dispose()
    {
        _stop = true;
        try { _thread.Join(2000); } catch { }
    }

    private static string ClassOf(IntPtr h) { var sb = new StringBuilder(64); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }
    private static string WindowText(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }

    private static string ControlText(IntPtr h)
    {
        var sb = new StringBuilder(2048);
        IntPtr result;
        SendMessageTimeout(h, 0x000D /* WM_GETTEXT */, new IntPtr(sb.Capacity), sb, 2 /* SMTO_ABORTIFHUNG */, 2000, out result);
        return sb.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr w, StringBuilder l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
}
