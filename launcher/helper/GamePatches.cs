using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

static class GamePatches
{
    public class Patch
    {
        public readonly string Name; public readonly int Address; public readonly byte[] Original, Replacement;
        public Patch(string name, int address, byte[] original, byte[] replacement)
        { Name = name; Address = address; Original = original; Replacement = replacement; }
    }

    public static readonly Patch KeepEngine = new Patch("3D engine kept while the game is not in front", 0x59D797,
        new byte[] { 0x85, 0xC0, 0x75, 0x0A, 0x8B, 0x16, 0x8B, 0xCE, 0xFF, 0x92, 0x8C, 0x00, 0x00, 0x00 },
        new byte[] { 0x85, 0xC0, 0x75, 0x0A, 0xEB, 0x43, 0x8B, 0xCE, 0xFF, 0x92, 0x8C, 0x00, 0x00, 0x00 });

    public static readonly Patch Bump = new Patch("bump mapping overflow fixed", 0x591A4F,
        new byte[] { 0x8B, 0x54, 0x24, 0x5C, 0x8B, 0x74, 0x24, 0x58, 0x8B, 0x7C, 0x24, 0x10 },
        new byte[] { 0x8B, 0x44, 0x24, 0x24, 0xE9, 0x97, 0x00, 0x00, 0x00, 0x90, 0x90, 0x90 });

    public static readonly Patch Movies = new Patch("movies pause and resume with the window", 0x53C2E0,
        new byte[] { 0x8B, 0x44, 0x24, 0x04, 0x83, 0xE8, 0x00, 0x74, 0x1B, 0x48, 0x75, 0x30, 0xA1, 0x94, 0xF5, 0x73,
                     0x00, 0x85, 0xC0, 0x74, 0x27, 0xA1, 0x94, 0xF5, 0x73, 0x00, 0x50, 0xE8, 0xF0, 0xCC, 0x06, 0x00,
                     0x83, 0xC4, 0x04, 0xC3, 0xA1, 0x94, 0xF5, 0x73, 0x00, 0x85, 0xC0, 0x74, 0x0F, 0x8B, 0x0D, 0x94 },
        new byte[] { 0x8B, 0x0D, 0x94, 0xF5, 0x73, 0x00, 0x85, 0xC9, 0x74, 0x25, 0x8B, 0x81, 0x9C, 0x00, 0x00, 0x00,
                     0x8B, 0x54, 0x24, 0x04, 0x85, 0xD2, 0x75, 0x06, 0x83, 0xF8, 0x04, 0x74, 0x09, 0xC3, 0x4A, 0x75,
                     0x0E, 0x83, 0xF8, 0x03, 0x75, 0x09, 0x51, 0xE8, 0xE4, 0xCC, 0x06, 0x00, 0x83, 0xC4, 0x04, 0xC3 });

    const int CursorAt = 0x5DBB10;
    static readonly byte[] CursorPrologue = { 0x51, 0x56, 0x57, 0x8B, 0xF1, 0x6A, 0x01 };

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, int size, out IntPtr read);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, int size, out IntPtr written);
    [DllImport("kernel32.dll")]
    static extern bool VirtualProtectEx(IntPtr process, IntPtr address, UIntPtr size, uint protect, out uint old);
    [DllImport("kernel32.dll")]
    static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint type, uint protect);

    public static bool InFile(string gameDir, Patch p)
    {
        try
        {
            byte[] d = File.ReadAllBytes(Path.Combine(gameDir, "DKII-DX.exe"));
            int pe = BitConverter.ToInt32(d, 0x3C);
            int sections = BitConverter.ToUInt16(d, pe + 6), optional = BitConverter.ToUInt16(d, pe + 20);
            int imageBase = BitConverter.ToInt32(d, pe + 24 + 28);
            for (int i = 0; i < sections; i++)
            {
                int s = pe + 24 + optional + i * 40;
                int va = BitConverter.ToInt32(d, s + 12), size = BitConverter.ToInt32(d, s + 8), raw = BitConverter.ToInt32(d, s + 20);
                int rva = p.Address - imageBase;
                if (rva < va || rva + p.Original.Length > va + size) continue;
                int at = raw + rva - va;
                for (int k = 0; k < p.Original.Length; k++) if (d[at + k] != p.Original[k]) return false;
                return true;
            }
        }
        catch (Exception e) { Launcher.Log("patch check: " + e.Message); }
        return false;
    }

    public static bool Apply(Process game, bool focus, bool bump, bool movies)
    {
        bool ok = true;
        if (focus) { Write(game, KeepEngine); CursorGuard(game); }
        if (bump) ok &= Write(game, Bump);
        if (movies) ok &= Write(game, Movies);
        return ok;
    }

    static bool Write(Process game, Patch p)
    {
        if (!Matches(game, p.Address, p.Original)) { Launcher.Log(p.Name + ": unexpected code, skipped"); return false; }
        if (!WriteCode(game, p.Address, p.Replacement) || !Matches(game, p.Address, p.Replacement))
        {
            Launcher.Log(p.Name + ": write failed");
            return false;
        }
        Launcher.Log(p.Name);
        return true;
    }

    public static bool Matches(Process game, int address, byte[] expected)
    {
        var b = new byte[expected.Length];
        IntPtr n;
        if (!ReadProcessMemory(game.Handle, new IntPtr(address), b, b.Length, out n)) return false;
        for (int i = 0; i < b.Length; i++) if (b[i] != expected[i]) return false;
        return true;
    }

    static bool WriteCode(Process game, int address, byte[] bytes)
    {
        var at = new IntPtr(address);
        var size = (UIntPtr)bytes.Length;
        uint old;
        IntPtr n;
        if (!VirtualProtectEx(game.Handle, at, size, 0x40, out old)) return false;
        bool ok = WriteProcessMemory(game.Handle, at, bytes, bytes.Length, out n) && n.ToInt32() == bytes.Length;
        VirtualProtectEx(game.Handle, at, size, old, out old);
        FlushInstructionCache(game.Handle, at, size);
        return ok;
    }

    static void CursorGuard(Process game)
    {
        if (!Matches(game, CursorAt, CursorPrologue)) { Launcher.Log("cursor guard: unexpected code, skipped"); return; }
        IntPtr mem = VirtualAllocEx(game.Handle, IntPtr.Zero, (UIntPtr)64, 0x3000, 0x40);
        if (mem == IntPtr.Zero) { Launcher.Log("cursor guard: no memory in the game"); return; }
        int c = mem.ToInt32();
        var code = new List<byte> { 0x83, 0x79, 0x1C, 0x00 };
        code.AddRange(new byte[] { 0x75, 0x01, 0xC3 });
        code.AddRange(CursorPrologue);
        code.Add(0xE9);
        code.AddRange(BitConverter.GetBytes(CursorAt + 7 - (c + code.Count + 4)));
        IntPtr n;
        if (!WriteProcessMemory(game.Handle, mem, code.ToArray(), code.Count, out n) || !Matches(game, c, code.ToArray()))
        {
            Launcher.Log("cursor guard: block not written");
            return;
        }
        var jmp = new List<byte> { 0xE9 };
        jmp.AddRange(BitConverter.GetBytes(c - (CursorAt + 5)));
        jmp.AddRange(new byte[] { 0x90, 0x90 });
        if (WriteCode(game, CursorAt, jmp.ToArray()) && Matches(game, CursorAt, jmp.ToArray())) Launcher.Log("cursor guard applied");
        else Launcher.Log("cursor guard: write failed");
    }
}
