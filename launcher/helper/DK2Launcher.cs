using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;

static class Launcher
{
    const string FlameUrl = "https://github.com/DiaLight/Flame/releases/download/v260206/Flame-1.7.0-260228.zip";
    const string FlameZipSha256 = "93b39c2e1714545b2696262cee35d74987024563731233644d1599f758ddee5c";
    const string FlameBuild = "260228";
    const string FlameDllSha256 = "0904d53c1332632ed66a205bb92151ab5992c671ba10d604cec0872a52ee3322";

    const string FlameHdDllSha256 = "7f818d4fe51df61df0ad3a362c1c7f71f910bcd8246d6100f0b6bc79840e0b6f";
    const int KeptLogSets = 30;

    static string gameDir;
    static string logPath;

    static bool focusFix, bumpFix, moviesFix;

    static Action<IntPtr, IntPtr> humansModule;
    static string rendererArg;
    const int EngineHeapMb = 128;

    [STAThread]
    static int Main(string[] args)
    {
        var opt = ParseArgs(args);
        string dirArg;
        gameDir = (opt.TryGetValue("game-dir", out dirArg) && dirArg.Length > 0 ? dirArg : AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\', '/');

        string nwid;
        bool ztSetup = opt.TryGetValue("zt-setup", out nwid);
        Directory.CreateDirectory(Path.Combine(gameDir, "flame"));
        logPath = Path.Combine(gameDir, "flame", ztSetup || opt.ContainsKey("firewall") ? "dk2launcher-setup.log" : "dk2launcher.log");
        File.WriteAllText(logPath, "");
        try
        {
            Log("DK2Launcher " + string.Join(" ", args) + " in " + gameDir);
            if (ztSetup) return ZeroTier.Setup(gameDir, nwid);
            if (opt.ContainsKey("firewall")) return Discovery.AddFirewallRules(gameDir);
            if (!File.Exists(Path.Combine(gameDir, "DKII-DX.exe")))
                throw new Exception("DKII-DX.exe not found in " + gameDir);
            if (!(opt.ContainsKey("host") || opt.ContainsKey("join") || opt.ContainsKey("prepare") || opt.ContainsKey("diagnose")
                || opt.ContainsKey("level") || opt.ContainsKey("solo") || opt.ContainsKey("dry-run") || opt.ContainsKey("dk2-64")))
            {

                opt["dk2-64"] = "";
                Log("no action given: DK2-64 solo");
            }

            if (opt.ContainsKey("dk2-64")) return Dk264.Run(gameDir, opt);

            EnsureFlame();
            CheckDirectX9();
            EnsureSingleCore();
            int safeLevel = Variants.LoadSafeLevel(gameDir);
            if (opt.ContainsKey("prepare"))
            {
                SetLargeAddressAware(Variants.Ladder[safeLevel].LargeAddressAware);
                Log("prepared");
                return 0;
            }

            string preset;
            opt.TryGetValue("smooth", out preset);
            opt.TryGetValue("renderer", out rendererArg);
            string nameArg;
            if (opt.TryGetValue("name", out nameArg) && PlayerName.Clean(nameArg).Length > 0) PlayerName.Remember(gameDir, nameArg);
            string networkArgs = Network.Configure(gameDir, opt);
            if (networkArgs == null) return 2;
            if ((opt.ContainsKey("host") || opt.ContainsKey("join")) && Faction.Available(gameDir))
            {
                Faction.Load(gameDir);
                Log("Humans module: " + (Faction.Humans ? "Humans" : "Keeper") + ", computers " + Faction.AiPolicies[Faction.AiPolicy]);
                humansModule = (process, mainThread) => Faction.Inject(gameDir, process, mainThread);
            }
            string level;
            if (opt.TryGetValue("level", out level) && level.Length > 0) networkArgs += " -level \"" + level + "\" -q";
            bool dryRun = opt.ContainsKey("dry-run");
            if (!opt.ContainsKey("diagnose"))
            {
                string gameArgs = Prepare(safeLevel, preset, networkArgs, false);
                if (dryRun) { Log("dry run: DKII-DX.exe " + gameArgs); return 0; }
                KeepLastLogs();
                ForgetMessageLog();
                using (var p = StartPatched(safeLevel, preset, networkArgs, gameArgs, false))
                {
                    PlayerName.Apply(p, gameDir);
                    if (!opt.ContainsKey("no-overlay")) StartOverlay(p);
                    GameRun.Focus(p);
                    do { GameRun.PinGameThreads(p); GameRun.KeepProcessOnCore(p); } while (!p.WaitForExit(2000));
                    Log("game exited 0x" + p.ExitCode.ToString("X8"));
                    return p.ExitCode;
                }
            }
            return Diagnose(preset, networkArgs, dryRun);
        }
        catch (Exception e)
        {
            Log("ERROR " + e);
            if (!ztSetup && !opt.ContainsKey("dry-run"))
                Message("The launcher stopped because of an error:\n" + e.Message + "\n\nDetails: flame\\dk2launcher.log");
            return 1;
        }
    }

    internal static void StartOverlay(System.Diagnostics.Process game)
    {
        string exe = Path.Combine(gameDir, "overlay", "DK2Overlay.exe");
        if (!File.Exists(exe)) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--pid " + game.Id) { UseShellExecute = false });
            Log("overlay started");
        }
        catch (Exception e) { Log("overlay: " + e.Message); }
    }

    static string Prepare(int level, string preset, string networkArgs, bool diagnose, bool allowFixes = true)
    {
        var v = Variants.Ladder[level];
        var plan = Smoothness.Choose(v.Preset ?? preset, gameDir);
        string renderer = Renderer.Choose(rendererArg, gameDir);
        Renderer.Prepare(gameDir, renderer, plan, diagnose, v.ResolutionScale);

        GameRun.MainThreadAffinity = renderer == Renderer.DgVoodoo || renderer == Renderer.Remaster64 ? 1L << (int.Parse(plan.CpuAffinity) - 1) : 0;
        GameRun.ProcessAffinity = renderer == Renderer.Remaster64 ? GameRun.MainThreadAffinity : 0;
        SetLargeAddressAware(v.LargeAddressAware);
        focusFix = !v.GogRenderer && !plan.FullscreenMode.StartsWith("exclusive");
        bumpFix = allowFixes && v.Fixed && GamePatches.InFile(gameDir, GamePatches.Bump);
        moviesFix = allowFixes && v.Fixed && GamePatches.InFile(gameDir, GamePatches.Movies);
        Log("step " + level + " (" + v.Name + "): " + plan.Preset + ", " + plan.Refresh + " Hz, " + plan.Fps + " fps, "
            + Renderer.Describe(renderer, plan) + ", CpuAffinity " + plan.CpuAffinity + ", ScrollSpeed " + plan.ScrollSpeed
            + ", bump " + bumpFix + ", movies " + moviesFix);

        return Variants.GameArgs(v, bumpFix, moviesFix) + " " + Smoothness.FlameArgs(plan) + " -EHEAP " + EngineHeapMb
            + " -skip-launcher " + networkArgs;
    }

    static System.Diagnostics.Process StartPatched(int level, string preset, string networkArgs, string gameArgs, bool diagnose)
    {
        var p = GameRun.Start(gameDir, gameArgs, g => GamePatches.Apply(g, focusFix, bumpFix, moviesFix), humansModule);
        if (p != null) return p;
        Log("bump mapping / movies fix not applied: starting without them");
        string plain = Prepare(level, preset, networkArgs, diagnose, false);
        p = GameRun.Start(gameDir, plain, g =>
        {
            try { GamePatches.Apply(g, focusFix, false, false); }
            catch (Exception e) { Log("focus fix: " + e.Message); }
            return true;
        }, humansModule);
        if (p == null) throw new Exception("DKII-DX.exe could not be prepared");
        return p;
    }

    static int Diagnose(string preset, string networkArgs, bool dryRun)
    {
        string report = dryRun ? null : DiagnosticFolder();
        for (int level = 0; level < Variants.Ladder.Length; level++)
        {
            string gameArgs = Prepare(level, preset, networkArgs, true);
            if (dryRun) { Log("dry run: DKII-DX.exe " + gameArgs); continue; }

            string stepDir = Path.Combine(report, level + " " + Variants.Ladder[level].Name);
            Directory.CreateDirectory(stepDir);
            Log("start DKII-DX.exe " + gameArgs);
            ForgetMessageLog();
            using (var p = StartPatched(level, preset, networkArgs, gameArgs, true))
            {
                PlayerName.Apply(p, gameDir);
                var outcome = GameRun.Watch(p, Path.Combine(stepDir, "freeze.dmp"), Path.Combine(gameDir, "MESSAGE.LOG"));
                string line = "etape " + level + " (" + Variants.Ladder[level].Name + "): ";
                if (outcome == StartOutcome.Running)
                {
                    Variants.SaveSafeLevel(gameDir, level);
                    Report(report, line + "OK, le jeu tourne. Reglage garde pour les prochains lancements.");
                    p.WaitForExit();
                    CollectLogs(stepDir);
                    return 0;
                }
                if (outcome == StartOutcome.Exited)
                {
                    Report(report, line + "quitte normalement (code 0x" + p.ExitCode.ToString("X8") + ")");
                    CollectLogs(stepDir);
                    return 0;
                }
                Report(report, line + (outcome == StartOutcome.Crashed ? "CRASH code 0x" + p.ExitCode.ToString("X8") : "BLOQUE au chargement"));
                CollectLogs(stepDir);
            }
        }
        if (report != null) Report(report, "Aucune etape n'a demarre.");
        return 1;
    }

    static readonly object logLock = new object();

    public static void Log(string line)
    {
        lock (logLock)
        {
            try { File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss ") + line + Environment.NewLine); }
            catch (IOException) { }
        }
    }

    static Dictionary<string, string> ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            string key = args[i].Substring(2);
            string val = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : "";
            d[key] = val;
        }
        return d;
    }

    static string Sha256(string path)
    {
        using (var s = File.OpenRead(path))
        using (var h = SHA256.Create())
            return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
    }

    static string Backup(string name)
    {
        string dir = Path.Combine(gameDir, "_backup_avant_flame");
        Directory.CreateDirectory(dir);
        string src = Path.Combine(gameDir, name), dst = Path.Combine(dir, name);
        if (File.Exists(src) && !File.Exists(dst)) File.Copy(src, dst);
        return dst;
    }

    static void EnsureFlame()
    {
        string marker = Path.Combine(gameDir, "flame", "melty-flame-build.txt");
        string dll = Path.Combine(gameDir, "flame", "Flame.dll");
        string have = File.Exists(dll) ? Sha256(dll) : "";

        string hdFile = Path.Combine(gameDir, "flame", "hd-flame.sha256");
        string hdRecorded = File.Exists(hdFile) ? File.ReadAllText(hdFile).Trim().ToLowerInvariant() : "";
        bool hd = have == FlameHdDllSha256 || (hdRecorded.Length == 64 && have == hdRecorded);
        if ((have == FlameDllSha256 || hd) && File.Exists(Path.Combine(gameDir, "flame", "DKII.dll")))
        {
            Log("Flame " + FlameBuild + (hd ? " with HD textures" : "") + " present");
            return;
        }
        string zip = Path.Combine(Path.GetTempPath(), "Flame-1.7.0-" + FlameBuild + ".zip");
        if (!File.Exists(zip) || Sha256(zip) != FlameZipSha256)
        {
            Log("downloading " + FlameUrl);
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            using (var wc = new WebClient()) wc.DownloadFile(FlameUrl, zip);
        }
        string sum = Sha256(zip);
        if (sum != FlameZipSha256) throw new Exception("Flame download checksum mismatch: " + sum);

        Backup("patch.dll");
        using (var archive = ZipFile.OpenRead(zip))
        {
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string rel = entry.FullName.Replace('/', '\\');
                if (rel.Equals("PATCH.dll", StringComparison.OrdinalIgnoreCase)) rel = "patch.dll";
                if (rel.Equals("readme.txt", StringComparison.OrdinalIgnoreCase)) rel = "flame\\readme-flame.txt";
                string dst = Path.Combine(gameDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                entry.ExtractToFile(dst, true);
            }
        }
        File.WriteAllText(marker, FlameBuild);
        Log("Flame " + FlameBuild + " installed");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    public static bool Confirm(string text)
    {
        Log("confirm: " + text.Replace("\n", " "));
        bool yes = MessageBox(IntPtr.Zero, text, "Dungeon Keeper 2", 0x24) == 6;
        Log("answer: " + (yes ? "yes" : "no"));
        return yes;
    }

    public static void Message(string text)
    {
        Log("message: " + text.Replace("\n", " "));
        MessageBox(IntPtr.Zero, text, "Dungeon Keeper 2", 0x40);
    }

    static void CheckDirectX9()
    {
        string sys = Environment.Is64BitOperatingSystem
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64")
            : Environment.SystemDirectory;
        if (File.Exists(Path.Combine(sys, "d3dx9_43.dll")) || File.Exists(Path.Combine(gameDir, "d3dx9_43.dll"))) return;
        Log("d3dx9_43.dll missing");
        MessageBox(IntPtr.Zero,
            "DirectX 9 (d3dx9_43.dll) is missing; Flame needs it.\n\n"
            + "Install Microsoft's \"DirectX End-User Runtime\":\n"
            + "https://www.microsoft.com/download/details.aspx?id=35\n\nthen start the game again.",
            "Dungeon Keeper 2", 0x30);
    }

    static void EnsureSingleCore()
    {
        string ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GOG", "DungeonKeeper2", "Config.ini");
        if (!File.Exists(ini)) return;
        string text = File.ReadAllText(ini);
        if (text.Contains("SingleCore=0")) File.WriteAllText(ini, text.Replace("SingleCore=0", "SingleCore=1"), Encoding.ASCII);
    }

    static void SetLargeAddressAware(bool on)
    {
        string exe = Path.Combine(gameDir, "DKII-DX.exe");
        byte[] b = File.ReadAllBytes(exe);
        int pe = BitConverter.ToInt32(b, 0x3C);
        if (BitConverter.ToUInt32(b, pe) != 0x4550 || BitConverter.ToUInt16(b, pe + 4) != 0x14C) return;
        ushort flags = BitConverter.ToUInt16(b, pe + 0x16);
        if (((flags & 0x20) != 0) == on) return;
        Backup("DKII-DX.exe");
        flags = (ushort)(on ? flags | 0x20 : flags & ~0x20);
        b[pe + 0x16] = (byte)(flags & 0xFF);
        b[pe + 0x17] = (byte)(flags >> 8);
        File.WriteAllBytes(exe, b);
        Log("Large Address Aware " + (on ? "set" : "cleared"));
    }

    static string LogsRoot()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DK2-journaux");
    }

    static void KeepLastLogs()
    {
        try
        {
            string message = Path.Combine(gameDir, "MESSAGE.LOG");
            if (!File.Exists(message)) return;
            string root = LogsRoot();
            string dir = Path.Combine(root, File.GetLastWriteTime(message).ToString("yyyyMMdd-HHmmss"));
            if (Directory.Exists(dir)) return;
            CollectLogs(dir);
            var sets = new List<string>(Directory.GetDirectories(root));
            sets.RemoveAll(s => Path.GetFileName(s).StartsWith("diagnostic"));
            sets.Sort(StringComparer.Ordinal);
            for (int i = 0; i < sets.Count - KeptLogSets; i++) Directory.Delete(sets[i], true);
        }
        catch (Exception e) { Log("keep logs: " + e.Message); }
    }

    internal static void PrepareLogs()
    {
        KeepLastLogs();
        ForgetMessageLog();
    }

    static void ForgetMessageLog()
    {
        try { File.Delete(Path.Combine(gameDir, "MESSAGE.LOG")); } catch (Exception e) { Log("message log: " + e.Message); }
    }

    static void CollectLogs(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            foreach (string name in new[] { "MESSAGE.LOG", "flame\\latest.log", "flame\\dk2launcher.log", "flame\\dk2humans.log",
                                            "DK2-64.log", "DK2-64-affichage.log" })
            {
                string src = Path.Combine(gameDir, name);
                if (File.Exists(src)) File.Copy(src, Path.Combine(dir, Path.GetFileName(name)), true);
            }
            string crashes = Path.Combine(gameDir, "flame", "CrashInfo");
            if (Directory.Exists(crashes))
            {
                Directory.CreateDirectory(Path.Combine(dir, "CrashInfo"));
                foreach (string f in Directory.GetFiles(crashes))
                    File.Copy(f, Path.Combine(dir, "CrashInfo", Path.GetFileName(f)), true);
            }
            foreach (string name in new[] { "DDrawCompat-DKII-DX.dmp", "DDrawCompat-DKII-DX.log" })
            {
                string src = Path.Combine(gameDir, name), dst = Path.Combine(dir, name);
                if (!File.Exists(src)) continue;
                if (File.Exists(dst)) File.Delete(dst);
                File.Move(src, dst);
            }
        }
        catch (Exception e) { Log("collect logs: " + e.Message); }
    }

    static string DiagnosticFolder()
    {
        string dir = Path.Combine(LogsRoot(), "diagnostic-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void Report(string dir, string line)
    {
        File.AppendAllText(Path.Combine(dir, "rapport.txt"), DateTime.Now.ToString("HH:mm:ss ") + line + Environment.NewLine);
    }
}
