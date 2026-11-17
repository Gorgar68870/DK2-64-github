#if HUMANS
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DK2Humans
{
    public static class HumansModule
    {

        public const uint OepVa = 0x00638440;
        static readonly byte[] OepOriginal = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF };
        static readonly byte[] OepGate = { 0xEB, 0xFE };
        public const int ParkTimeoutMs = 120000;
        public const int PollIntervalMs = 5;
        public const int RemoteThreadTimeoutMs = 60000;
        public const int CrashSettleMs = 3000;
        public const int ConfigSize = 532;
        public const string InitExport = "DK2H_Init";

        public const uint DLL_E_BASE = 0x001, DLL_E_FLAME = 0x002, DLL_E_REWIRE = 0x004, DLL_E_SITE = 0x008,
                          DLL_E_ARENA = 0x010, DLL_E_PROTECT = 0x020, DLL_E_CONFIG = 0x040, DLL_E_READBACK = 0x080,
                          DLL_E_FLAME_BUILD = 0x100, DLL_E_SELFHASH = 0x200;
        public const uint DLL_E_ALL = 0x3FF;

        public const uint E_LAUNCHER         = 0x10000000;
        public const uint E_NOT_X86          = 0x10000001;
        public const uint E_BAD_ARGS         = 0x10000002;
        public const uint E_DLL_EXPORT       = 0x10000003;
        public const uint E_OEP_READ         = 0x10000004;
        public const uint E_OEP_MISMATCH     = 0x10000005;
        public const uint E_OEP_PROTECT      = 0x10000006;
        public const uint E_OEP_WRITE        = 0x10000007;
        public const uint E_RESUME           = 0x10000008;
        public const uint E_PROCESS_EXITED   = 0x10000009;
        public const uint E_PARK_TIMEOUT     = 0x1000000A;
        public const uint E_SUSPEND          = 0x1000000B;
        public const uint E_CONTEXT          = 0x1000000C;
        public const uint E_REMOTE_ALLOC     = 0x1000000D;
        public const uint E_REMOTE_WRITE     = 0x1000000E;
        public const uint E_REMOTE_THREAD    = 0x1000000F;
        public const uint E_LOADLIB_TIMEOUT  = 0x10000010;
        public const uint E_LOADLIB_FAILED   = 0x10000011;
        public const uint E_INIT_TIMEOUT     = 0x10000012;
        public const uint E_EXIT_CODE        = 0x10000013;
        public const uint E_OEP_RESTORE      = 0x10000014;
        public const uint E_REMOTE_CRASH     = 0x10000015;
        public const uint E_EXCEPTION        = 0x10000016;
        public const uint E_JOB              = 0x10000017;

        public static bool IsDllCode(uint code) { return code != 0 && code <= DLL_E_ALL; }

        public static string Describe(uint code) { return Describe(code, 0); }

        public static string Describe(uint code, uint detail)
        {
            if (code == 0) return "OK";
            if (IsDllCode(code)) {
                var sb = new StringBuilder("DK2H_Init failed:");
                if ((code & DLL_E_BASE) != 0) sb.Append(" exe-base");
                if ((code & DLL_E_FLAME) != 0) sb.Append(" Flame-not-loaded");
                if ((code & DLL_E_REWIRE) != 0) sb.Append(" WinMain-not-rewired");
                if ((code & DLL_E_SITE) != 0) sb.Append(" site-bytes-mismatch");
                if ((code & DLL_E_ARENA) != 0) sb.Append(" arena-alloc");
                if ((code & DLL_E_PROTECT) != 0) sb.Append(" VirtualProtect");
                if ((code & DLL_E_CONFIG) != 0) sb.Append(" config");
                if ((code & DLL_E_READBACK) != 0) sb.Append(" READBACK(half-applied)");
                if ((code & DLL_E_FLAME_BUILD) != 0) sb.Append(" Flame-build-not-1.7-260228-f6e2a3d");
                if ((code & DLL_E_SELFHASH) != 0) sb.Append(" self-hash");
                return sb.ToString();
            }
            string d = string.Format(" (0x{0:X8})", detail);
            switch (code) {
                case E_NOT_X86: return "launcher is not a 32-bit process";
                case E_BAD_ARGS: return "invalid argument";
                case E_DLL_EXPORT: return "cannot resolve DK2H_Init in the DLL file";
                case E_OEP_READ: return "cannot read the game's entry point";
                case E_OEP_MISMATCH: return "entry point bytes are not 55 8B EC 6A FF (not GOG 1.7 DKII-DX.exe?)";
                case E_OEP_PROTECT: return "VirtualProtectEx on the entry point failed";
                case E_OEP_WRITE: return "writing the entry-point gate failed";
                case E_RESUME: return "ResumeThread failed";
                case E_PROCESS_EXITED: return "the game process exited during injection, exit code" + d;
                case E_PARK_TIMEOUT: return "the game did not reach its entry point within 120 s";
                case E_SUSPEND: return "SuspendThread failed";
                case E_CONTEXT: return "GetThreadContext failed";
                case E_REMOTE_ALLOC: return "VirtualAllocEx failed";
                case E_REMOTE_WRITE: return "WriteProcessMemory failed";
                case E_REMOTE_THREAD: return "CreateRemoteThread failed";
                case E_LOADLIB_TIMEOUT: return "remote LoadLibraryW timed out";
                case E_LOADLIB_FAILED: return "remote LoadLibraryW returned NULL";
                case E_INIT_TIMEOUT: return "remote DK2H_Init timed out";
                case E_EXIT_CODE: return "GetExitCodeThread failed";
                case E_OEP_RESTORE: return "restoring the entry point failed";
                case E_REMOTE_CRASH: return "the remote thread died without returning, exit/exception code" + d;
                case E_EXCEPTION: return "the launcher failed with an exception during injection";
                case E_JOB: return "could not release the kill-on-close job";
            }
            return "unknown error" + d;
        }

        public static bool Inject(IntPtr hProcess, IntPtr hMainThread, string dllPath, byte myHumans, byte aiPolicy,
                                  uint protoVersion, string logPath, out uint code)
        {
            uint detail;
            return Inject(hProcess, hMainThread, dllPath, myHumans, aiPolicy, protoVersion, logPath, out code,
                          out detail);
        }

        public static bool Inject(IntPtr hProcess, IntPtr hMainThread, string dllPath, byte myHumans, byte aiPolicy,
                                  uint protoVersion, string logPath, out uint code, out uint detail)
        {
            code = 0;
            detail = 0;
            if (IntPtr.Size != 4) { code = E_NOT_X86; return false; }
            if (hProcess == IntPtr.Zero || hMainThread == IntPtr.Zero || string.IsNullOrEmpty(dllPath) ||
                myHumans > 1 || aiPolicy > 3) { code = E_BAD_ARGS; return false; }
            string fullDll;
            try { fullDll = Path.GetFullPath(dllPath); } catch { code = E_BAD_ARGS; return false; }
            if (!File.Exists(fullDll)) { code = E_BAD_ARGS; return false; }
            if (logPath == null) logPath = "";
            if (logPath.Length > 259) { code = E_BAD_ARGS; return false; }

            uint initRva;
            if (!GetExportRva(fullDll, InitExport, out initRva)) { code = E_DLL_EXPORT; return false; }

            byte[] cfg = BuildConfig(myHumans, aiPolicy, protoVersion, logPath);

            IntPtr oep = new IntPtr(unchecked((int)OepVa));
            byte[] cur = new byte[OepOriginal.Length];
            IntPtr n;
            if (!ReadProcessMemory(hProcess, oep, cur, cur.Length, out n) || n.ToInt32() != cur.Length) {
                code = E_OEP_READ; return false;
            }
            if (!SameBytes(cur, OepOriginal)) { code = E_OEP_MISMATCH; return false; }
            uint oldProt;
            if (!VirtualProtectEx(hProcess, oep, (UIntPtr)2, PAGE_EXECUTE_READWRITE, out oldProt)) {
                code = E_OEP_PROTECT; return false;
            }
            if (!WriteProcessMemory(hProcess, oep, OepGate, OepGate.Length, out n) || n.ToInt32() != OepGate.Length) {
                code = E_OEP_WRITE; return false;
            }
            FlushInstructionCache(hProcess, oep, (UIntPtr)2);

            if (ResumeThread(hMainThread) == 0xFFFFFFFF) { code = E_RESUME; return false; }

            if (!ParkAtOep(hProcess, hMainThread, out code, out detail)) return false;

            IntPtr loadLibraryW = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            byte[] pathBytes = Encoding.Unicode.GetBytes(fullDll + "\0");
            uint hmod;
            if (!RunRemote(hProcess, loadLibraryW, pathBytes, E_LOADLIB_TIMEOUT, out hmod, out code, out detail))
                return false;
            if (hmod == 0) { code = E_LOADLIB_FAILED; return false; }

            if ((hmod & 0xFFFF) != 0) { RemoteCrashed(hProcess, hmod, out code, out detail); return false; }

            IntPtr init = new IntPtr(unchecked((int)(hmod + initRva)));
            uint initCode;
            if (!RunRemote(hProcess, init, cfg, E_INIT_TIMEOUT, out initCode, out code, out detail)) return false;
            if (initCode > DLL_E_ALL) { RemoteCrashed(hProcess, initCode, out code, out detail); return false; }
            if (initCode != 0) { code = initCode; return false; }

            uint dummy;
            if (!WriteProcessMemory(hProcess, oep, new byte[] { 0x55, 0x8B }, 2, out n) || n.ToInt32() != 2) {
                code = E_OEP_RESTORE; return false;
            }
            VirtualProtectEx(hProcess, oep, (UIntPtr)2, oldProt, out dummy);
            FlushInstructionCache(hProcess, oep, (UIntPtr)2);
            if (!ReadProcessMemory(hProcess, oep, cur, cur.Length, out n) || !SameBytes(cur, OepOriginal)) {
                code = E_OEP_RESTORE; return false;
            }
            if (ResumeThread(hMainThread) == 0xFFFFFFFF) { code = E_RESUME; return false; }
            code = 0;
            return true;
        }

        static void RemoteCrashed(IntPtr hProcess, uint threadExit, out uint code, out uint detail)
        {
            uint pcode;
            if (WaitForSingleObject(hProcess, CrashSettleMs) == WAIT_OBJECT_0 && GetExitCodeProcess(hProcess, out pcode)) {
                code = E_PROCESS_EXITED; detail = pcode;
            } else {
                code = E_REMOTE_CRASH; detail = threadExit;
            }
        }

        static bool Exited(IntPtr hProcess, out uint exitCode)
        {
            exitCode = 0;
            if (WaitForSingleObject(hProcess, 0) != WAIT_OBJECT_0) return false;
            GetExitCodeProcess(hProcess, out exitCode);
            return true;
        }

        static bool Resume(IntPtr hProcess, IntPtr hThread, out uint code, out uint detail)
        {
            code = 0; detail = 0;
            if (ResumeThread(hThread) != 0xFFFFFFFF) return true;
            uint ec;
            if (Exited(hProcess, out ec)) { code = E_PROCESS_EXITED; detail = ec; }
            else { code = E_RESUME; detail = (uint)Marshal.GetLastWin32Error(); }
            return false;
        }

        static bool ParkAtOep(IntPtr hProcess, IntPtr hThread, out uint code, out uint detail)
        {
            code = 0;
            detail = 0;
            IntPtr ctx = Marshal.AllocHGlobal(CONTEXT_X86_SIZE + 16);
            try {
                IntPtr aligned = new IntPtr((ctx.ToInt64() + 15) & ~15L);
                var sw = Stopwatch.StartNew();
                while (true) {
                    uint ec;
                    if (Exited(hProcess, out ec)) { code = E_PROCESS_EXITED; detail = ec; return false; }
                    if (SuspendThread(hThread) == 0xFFFFFFFF) {
                        if (Exited(hProcess, out ec)) { code = E_PROCESS_EXITED; detail = ec; }
                        else { code = E_SUSPEND; detail = (uint)Marshal.GetLastWin32Error(); }
                        return false;
                    }
                    for (int i = 0; i < CONTEXT_X86_SIZE; i += 4) Marshal.WriteInt32(aligned, i, 0);
                    Marshal.WriteInt32(aligned, 0, CONTEXT_i386_CONTROL);
                    if (!GetThreadContext(hThread, aligned)) {
                        uint err = (uint)Marshal.GetLastWin32Error();
                        uint rc, rd;
                        if (!Resume(hProcess, hThread, out rc, out rd)) { code = rc; detail = rd; return false; }
                        if (Exited(hProcess, out ec)) { code = E_PROCESS_EXITED; detail = ec; }
                        else { code = E_CONTEXT; detail = err; }
                        return false;
                    }
                    uint eip = unchecked((uint)Marshal.ReadInt32(aligned, CONTEXT_X86_EIP));
                    if (eip == OepVa) return true;

                    if (!Resume(hProcess, hThread, out code, out detail)) return false;
                    if (sw.ElapsedMilliseconds > ParkTimeoutMs) { code = E_PARK_TIMEOUT; return false; }
                    Thread.Sleep(PollIntervalMs);
                }
            } finally {
                Marshal.FreeHGlobal(ctx);
            }
        }

        static bool RunRemote(IntPtr hProcess, IntPtr start, byte[] arg, uint timeoutCode, out uint exitCode,
                              out uint code, out uint detail)
        {
            exitCode = 0;
            code = 0;
            detail = 0;
            IntPtr mem = VirtualAllocEx(hProcess, IntPtr.Zero, (UIntPtr)(uint)arg.Length, MEM_COMMIT | MEM_RESERVE,
                                        PAGE_READWRITE);
            if (mem == IntPtr.Zero) { code = E_REMOTE_ALLOC; return false; }
            bool freeMem = true;
            try {
                IntPtr n;
                if (!WriteProcessMemory(hProcess, mem, arg, arg.Length, out n) || n.ToInt32() != arg.Length) {
                    code = E_REMOTE_WRITE; return false;
                }
                uint tid;
                IntPtr th = CreateRemoteThread(hProcess, IntPtr.Zero, UIntPtr.Zero, start, mem, 0, out tid);
                if (th == IntPtr.Zero) {
                    uint ec;
                    if (Exited(hProcess, out ec)) { code = E_PROCESS_EXITED; detail = ec; }
                    else { code = E_REMOTE_THREAD; detail = (uint)Marshal.GetLastWin32Error(); }
                    return false;
                }
                try {
                    if (WaitForSingleObject(th, (uint)RemoteThreadTimeoutMs) != WAIT_OBJECT_0) {
                        freeMem = false;
                        code = timeoutCode; return false;
                    }
                    if (!GetExitCodeThread(th, out exitCode)) { code = E_EXIT_CODE; return false; }
                    uint pec;
                    if (Exited(hProcess, out pec)) {
                        freeMem = false;
                        code = E_PROCESS_EXITED; detail = pec; return false;
                    }
                    return true;
                } finally {
                    CloseHandle(th);
                }
            } finally {
                if (freeMem) VirtualFreeEx(hProcess, mem, UIntPtr.Zero, MEM_RELEASE);
            }
        }

        static byte[] BuildConfig(byte myHumans, byte aiPolicy, uint protoVersion, string logPath)
        {
            byte[] b = new byte[ConfigSize];
            BitConverter.GetBytes((uint)ConfigSize).CopyTo(b, 0);
            BitConverter.GetBytes(protoVersion).CopyTo(b, 4);
            b[8] = myHumans;
            b[9] = aiPolicy;
            Encoding.Unicode.GetBytes(logPath).CopyTo(b, 12);
            return b;
        }

        static bool GetExportRva(string dll, string name, out uint rva)
        {
            rva = 0;
            IntPtr h = LoadLibraryExW(dll, IntPtr.Zero, DONT_RESOLVE_DLL_REFERENCES);
            if (h == IntPtr.Zero) return false;
            try {
                IntPtr p = GetProcAddress(h, name);
                if (p == IntPtr.Zero) return false;
                long d = p.ToInt64() - h.ToInt64();
                if (d <= 0 || d > 0x10000000) return false;
                rva = (uint)d;
                return true;
            } finally {
                FreeLibrary(h);
            }
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        const int CONTEXT_X86_SIZE = 716;
        const int CONTEXT_X86_EIP = 0xB8;
        const int CONTEXT_i386_CONTROL = 0x00010001;
        const uint WAIT_OBJECT_0 = 0;
        const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000;
        const uint PAGE_READWRITE = 0x04, PAGE_EXECUTE_READWRITE = 0x40;
        const uint DONT_RESOLVE_DLL_REFERENCES = 0x00000001;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr addr, byte[] buf, int size, out IntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr addr, byte[] buf, int size, out IntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualProtectEx(IntPtr hProcess, IntPtr addr, UIntPtr size, uint prot, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr addr, UIntPtr size, uint type, uint prot);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr addr, UIntPtr size, uint type);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FlushInstructionCache(IntPtr hProcess, IntPtr addr, UIntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint ResumeThread(IntPtr hThread);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint SuspendThread(IntPtr hThread);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetThreadContext(IntPtr hThread, IntPtr ctx);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr attr, UIntPtr stack, IntPtr start, IntPtr arg,
                                                uint flags, out uint tid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeThread(IntPtr hThread, out uint code);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr hProcess, out uint code);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
        static extern IntPtr GetProcAddress(IntPtr h, string name);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FreeLibrary(IntPtr h);
    }
}
#endif
