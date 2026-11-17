using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

enum StartOutcome { Running, Exited, Crashed, Frozen }

static class GameRun
{
    const int SettleSeconds = 40;
    const int FreezeWindowSeconds = 20;
    const double FreezeCpuSeconds = 0.5;
    const int AliveAfterEngineSeconds = 15;
    const int GiveUpSeconds = 150;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcess(string application, System.Text.StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref STARTUPINFO startup, out PROCESS_INFORMATION info);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern UIntPtr SetThreadAffinityMask(IntPtr thread, UIntPtr mask);

    public static long MainThreadAffinity;

    public static long ProcessAffinity;
    static bool movedLogged;

    public static void KeepProcessOnCore(Process p)
    {
        if (ProcessAffinity == 0) return;
        try
        {
            p.Refresh();
            if (p.HasExited || (long)p.ProcessorAffinity == ProcessAffinity) return;
            p.ProcessorAffinity = new IntPtr(ProcessAffinity);
            if (!movedLogged) { movedLogged = true; Launcher.Log("game moved to its CPU (mask 0x" + ProcessAffinity.ToString("X") + ")"); }
        }
        catch (Exception e) { Launcher.Log("process affinity: " + e.Message); }
    }

    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, int tid);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationThread(IntPtr thread, int cls, out IntPtr info, int size, IntPtr ret);
    static readonly System.Collections.Generic.HashSet<int> pinned = new System.Collections.Generic.HashSet<int>();

    public static void PinGameThreads(Process p)
    {
        if (MainThreadAffinity == 0) return;
        try
        {
            var mods = new System.Collections.Generic.List<long[]>();
            p.Refresh();
            foreach (ProcessModule m in p.Modules)
            {
                string n = m.ModuleName.ToLowerInvariant();
                if (n == "dkii-dx.exe" || n == "qmixer.dll" || n == "weanetr.dll" || n == "flame.dll" || n == "dkii.dll"
                    || n == "patch.dll" || n == "dinput.dll" || n == "sfman32.dll" || n == "aweman32.dll")
                    mods.Add(new[] { (long)m.BaseAddress, (long)m.BaseAddress + m.ModuleMemorySize });
            }
            foreach (ProcessThread t in p.Threads)
            {
                if (pinned.Contains(t.Id)) continue;
                IntPtr h = OpenThread(0x0060 , false, t.Id);
                if (h == IntPtr.Zero) continue;
                IntPtr start;
                if (NtQueryInformationThread(h, 9 , out start, IntPtr.Size, IntPtr.Zero) == 0)
                {
                    long s = (long)start;
                    foreach (var r in mods)
                        if (s >= r[0] && s < r[1])
                        {
                            SetThreadAffinityMask(h, new UIntPtr((ulong)MainThreadAffinity));
                            break;
                        }
                    pinned.Add(t.Id);
                }
                CloseHandle(h);
            }
        }
        catch (Exception e) { Launcher.Log("pin threads: " + e.Message); }
    }
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    const uint CREATE_SUSPENDED = 0x4;

    public static Process Start(string gameDir, string arguments, Func<Process, bool> beforeRun, Action<IntPtr, IntPtr> inject = null)
    {
        string exe = Path.Combine(gameDir, "DKII-DX.exe");

        Environment.SetEnvironmentVariable("__COMPAT_LAYER", "RunAsInvoker HighDpiAware");
        var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
        PROCESS_INFORMATION pi;
        var cmd = new System.Text.StringBuilder("\"" + exe + "\" " + arguments);
        if (!CreateProcess(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_SUSPENDED, IntPtr.Zero, gameDir, ref si, out pi))
            throw new Exception("DKII-DX.exe could not start: error " + Marshal.GetLastWin32Error());
        bool resumed = false;
        try
        {
            var p = Process.GetProcessById(pi.dwProcessId);

            IntPtr keep = p.Handle;
            bool go = true;
            if (beforeRun != null)
            {
                try { go = beforeRun(p); }
                catch (Exception e) { Launcher.Log("before start: " + e.Message); go = false; }
            }
            if (!go)
            {
                p.Dispose();
                return null;
            }

            try { p.PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch (Exception e) { Launcher.Log("priority: " + e.Message); }
            if (MainThreadAffinity != 0 && SetThreadAffinityMask(pi.hThread, new UIntPtr((ulong)MainThreadAffinity)) == UIntPtr.Zero)
                Launcher.Log("main thread affinity: error " + Marshal.GetLastWin32Error());
            if (inject != null) inject(pi.hProcess, pi.hThread);
            else ResumeThread(pi.hThread);
            resumed = true;
            return p;
        }
        finally
        {

            if (!resumed) TerminateProcess(pi.hProcess, 1);
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
    }

    public static StartOutcome Watch(Process p, string dumpPath, string messageLog)
    {
        var started = DateTime.Now;
        var cpu = new System.Collections.Generic.List<double>();
        bool focused = false;
        int engineAt = -1, lastAway = -1;
        while (true)
        {
            if (p.WaitForExit(1000))
            {

                double s = (DateTime.Now - started).TotalSeconds;
                return s < 60 ? StartOutcome.Crashed : StartOutcome.Exited;
            }
            p.Refresh();
            if (!focused && p.MainWindowHandle != IntPtr.Zero) focused = BringToFront(p.MainWindowHandle);
            try { cpu.Add(p.TotalProcessorTime.TotalSeconds); } catch { cpu.Add(0); }
            int t = cpu.Count;
            if (engineAt < 0 && EngineStarted(messageLog))
            {
                engineAt = t;
                Launcher.Log("engine started after " + t + " s");
            }
            if (engineAt >= 0 && t - engineAt >= AliveAfterEngineSeconds) return StartOutcome.Running;
            if (t < SettleSeconds || engineAt >= 0) { if (t >= GiveUpSeconds) return StartOutcome.Running; continue; }

            if (!InFront(p)) lastAway = t;
            if (lastAway >= 0 && t - lastAway < FreezeWindowSeconds) { if (t >= GiveUpSeconds) return StartOutcome.Running; continue; }
            double lastWindow = cpu[t - 1] - cpu[t - 1 - FreezeWindowSeconds];
            if (lastWindow < FreezeCpuSeconds)
            {
                Launcher.Log("frozen: " + lastWindow.ToString("0.00") + " s of CPU in the last " + FreezeWindowSeconds + " s");
                WriteDump(p, dumpPath);
                try { p.Kill(); p.WaitForExit(5000); } catch (Exception e) { Launcher.Log("kill: " + e.Message); }
                return StartOutcome.Frozen;
            }
            if (t >= GiveUpSeconds) return StartOutcome.Running;
        }
    }

    static bool EngineStarted(string messageLog)
    {
        try
        {
            using (var fs = new FileStream(messageLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs))
                return r.ReadToEnd().Contains("Engine Heap Size");
        }
        catch { return false; }
    }

    public static void Focus(Process p)
    {
        for (int i = 0; i < 40 && !p.HasExited; i++)
        {
            p.Refresh();
            if (p.MainWindowHandle != IntPtr.Zero) { BringToFront(p.MainWindowHandle); return; }
            Thread.Sleep(500);
        }
    }

    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    static bool InFront(Process p)
    {
        uint pid;
        GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        return pid == (uint)p.Id;
    }
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    const byte VK_MENU = 0x12;
    const uint KEYEVENTF_KEYUP = 0x2;

    static bool BringToFront(IntPtr hwnd)
    {

        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        bool ok = SetForegroundWindow(hwnd);
        keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        Launcher.Log("foreground: " + ok);
        return true;
    }

    [DllImport("dbghelp.dll", SetLastError = true)]
    static extern bool MiniDumpWriteDump(IntPtr hProcess, int processId, IntPtr hFile, int dumpType,
        IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);
    const int MiniDumpWithIndirectlyReferencedMemory = 0x40;
    const int MiniDumpWithThreadInfo = 0x1000;

    static void WriteDump(Process p, string path)
    {
        try
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                bool ok = MiniDumpWriteDump(p.Handle, p.Id, fs.SafeFileHandle.DangerousGetHandle(),
                    MiniDumpWithIndirectlyReferencedMemory | MiniDumpWithThreadInfo, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                Launcher.Log("freeze dump " + (ok ? "written: " + path : "failed: " + Marshal.GetLastWin32Error()));
            }
        }
        catch (Exception e) { Launcher.Log("freeze dump: " + e.Message); }
    }
}
