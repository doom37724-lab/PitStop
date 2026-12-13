using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

/// Runs a program on its own invisible desktop, so it can't show a window or take the keyboard from whoever is using
/// the PC, and answers its message boxes there.
public static class HiddenDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO { public int cb; public string r, desktop, title; public int x, y, w, h, cx, cy, fill, flags; public short show, cbR; public IntPtr r2, i, o, e; }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCINFO { public IntPtr process, thread; public int pid, tid; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr d, IntPtr m, int f, uint access, IntPtr sa);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr d, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCINFO pi);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr sa, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(IntPtr job, int kind, out ACCOUNTING info, int size, IntPtr ret);
    [StructLayout(LayoutKind.Sequential)]
    struct ACCOUNTING { public long a, b, c, d; public uint faults, total, active, terminated; }

    /// Every message box seen in the last run: "text | the button that was already picked".
    public static List<string> Seen = new List<string>();

    /// Runs the program and answers each message box whose text contains answers[i] with the button named answers[i + 1]
    /// ("default" = whichever button is already picked). Returns the exit code; -1 when it didn't finish in time.
    public static int Run(string exe, string args, string[] answers, int seconds)
    {
        Seen.Clear();
        string name = "PitStopInstallerTest" + Process.GetCurrentProcess().Id;
        IntPtr desk = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desk == IntPtr.Zero) throw new Win32Exception();
        try
        {
            var si = new STARTUPINFO { desktop = name }; si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
            PROCINFO pi;
            if (!CreateProcess(null, new StringBuilder("\"" + exe + "\" " + args), IntPtr.Zero, IntPtr.Zero, false, 4, IntPtr.Zero, null, ref si, out pi)) throw new Win32Exception(); // 4 = start paused
            // an Inno uninstaller does its work in a second copy of itself, and the first one can finish earlier:
            // the job keeps them together, so we wait for (or stop) both
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (!AssignProcessToJobObject(job, pi.process)) { var ex = new Win32Exception(); TerminateProcess(pi.process, 1); throw ex; }
            ResumeThread(pi.thread); CloseHandle(pi.thread);
            var done = new HashSet<IntPtr>(); var watch = Stopwatch.StartNew(); int code = -1;
            while (watch.Elapsed.TotalSeconds < seconds)
            {
                Thread.Sleep(100);
                ACCOUNTING info;
                if (!QueryInformationJobObject(job, 1, out info, Marshal.SizeOf(typeof(ACCOUNTING)), IntPtr.Zero)) throw new Win32Exception();
                if (info.active == 0) { GetExitCodeProcess(pi.process, out code); break; }
                var boxes = new List<IntPtr>();
                EnumDesktopWindows(desk, (h, l) => { if (IsWindowVisible(h) && (Text(h, true) == "#32770" || Text(h, true) == "TTaskDialogForm") && !done.Contains(h)) boxes.Add(h); return true; }, IntPtr.Zero);
                foreach (var box in boxes)
                {
                    string text = "", picked = ""; var buttons = new Dictionary<string, IntPtr>();
                    EnumChildWindows(box, (h, l) =>
                    {
                        string t = Text(h, false).Replace("&", "");
                        if (Text(h, true).EndsWith("Button", StringComparison.OrdinalIgnoreCase) && t != "")
                        {
                            buttons[t] = h;
                            if ((GetWindowLong(h, -16) & 0xF) == 1) picked = t; // BS_DEFPUSHBUTTON
                        }
                        else text += t + " ";
                        return true;
                    }, IntPtr.Zero);
                    for (int i = 0; i < answers.Length; i += 2)
                    {
                        string want = answers[i + 1] == "default" ? picked : answers[i + 1];
                        if (!text.Contains(answers[i]) || !buttons.ContainsKey(want)) continue;
                        Seen.Add(text.Trim() + " | " + picked); done.Add(box);
                        PostMessage(buttons[want], 0xF5, IntPtr.Zero, IntPtr.Zero); // BM_CLICK
                        break;
                    }
                }
            }
            if (code == -1)
            {
                EnumDesktopWindows(desk, (h, l) => { if (IsWindowVisible(h)) { string t = Text(h, true) + ": " + Text(h, false); EnumChildWindows(h, (c, m) => { t += " / " + Text(c, false); return true; }, IntPtr.Zero); Seen.Add("STUCK " + t); } return true; }, IntPtr.Zero);
                TerminateJobObject(job, 1);
            }
            CloseHandle(pi.process); CloseHandle(job);
            return code;
        }
        finally { CloseDesktop(desk); }
    }

    static string Text(IntPtr h, bool cls) { var s = new StringBuilder(600); if (cls) GetClassName(h, s, 600); else GetWindowText(h, s, 600); return s.ToString(); }
}
