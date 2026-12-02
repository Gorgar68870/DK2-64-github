using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

static class Dk264
{
    static readonly string[] ExeNames = { "DK2-64-direct.exe", "DK2-64.exe" };

    static string LauncherDir() { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'); }

    public static string Find(string gameDir, string requested)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrEmpty(requested))
        {
            if (File.Exists(requested)) return Path.GetFullPath(requested);
            dirs.Add(requested);
        }
        string here = LauncherDir();
        dirs.Add(here);
        dirs.Add(Path.Combine(here, "DK2-64"));
        dirs.Add(Path.Combine(gameDir, "DK2-64"));
        foreach (string d in dirs)
            foreach (string n in ExeNames)
            {
                string p;
                try { p = Path.GetFullPath(Path.Combine(d, n)); } catch { continue; }
                if (File.Exists(p)) return p;
            }
        return null;
    }

    static string FlameMissing()
    {
        return "Flame.dll was not found, so the game would run in 4:3 without many sounds and fixes.\n\nRun DK2-64 Setup again to repair the installation.";
    }

    static string WaitForFlame(Process p, string log, long start)
    {
        DateTime until = DateTime.Now.AddSeconds(30);
        while (DateTime.Now < until)
        {
            string text = "";
            try
            {
                using (var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(f)) text = r.ReadToEnd();
                int run = text.LastIndexOf("DK2-64 : demarrage", StringComparison.Ordinal);
                if (run < 0) text = "";
                else text = text.Substring(run);
            }
            catch { }
            foreach (string raw in text.Split('\n'))
            {
                string l = raw.Trim();
                if (!l.StartsWith("flame : ")) continue;
                if (l.StartsWith("flame : ACTIF")) { Launcher.Log("Flame loaded"); return null; }
                if (!(l.Contains(" absent") || l.Contains("REFUS") || l.Contains("desactive"))) continue;
                Launcher.Log("Flame NOT loaded: " + l);
                string why;
                if (l.Contains(" absent")) why = "Flame.dll is missing.";
                else if (l.Contains("illisible")) why = "Flame.dll cannot be read, your antivirus is probably blocking it.";
                else if (l.Contains("zone ")) why = "another program loaded into the game takes the memory Flame needs (an overlay, a recording tool or an antivirus).";
                else if (l.Contains("desactive")) why = "Flame is turned off ([Flame] Active=0 in DK2-64\\DK2-64.ini).";
                else if (l.Contains("build")) why = "Flame.dll is not the right version.";
                else why = l;
                return "Dungeon Keeper 2 - 64 bits was stopped because its Flame module did not load: " + why
                    + "\n\nWithout it the game runs in 4:3, without many sounds and fixes.\n\n"
                    + "Run DK2-64 Setup again. If this comes back, allow the game folder in your antivirus and close overlays "
                    + "(Discord, MSI Afterburner / RivaTuner, ReShade...).\n\nDetails: DK2-64.log in the game folder.";
            }
            if (p.HasExited) return null;
            System.Threading.Thread.Sleep(200);
        }
        Launcher.Log("Flame check: no Flame line in DK2-64.log after 30 s");
        return null;
    }

    static string FlameDll(string exe, string requested)
    {
        if (!string.IsNullOrEmpty(requested)) return File.Exists(requested) ? Path.GetFullPath(requested) : null;
        string bin = Path.GetDirectoryName(exe);
        foreach (string p in new[] { Path.Combine(bin, "flame", "Flame.dll") })
        {
            try { if (File.Exists(p)) return Path.GetFullPath(p); } catch { }
        }
        return null;
    }

    static string ChoiceFile(string gameDir) { return Path.Combine(gameDir, "flame", "dk2launcher-64.txt"); }
    public static bool Chosen(string gameDir)
    {
        try { return File.Exists(ChoiceFile(gameDir)) && File.ReadAllText(ChoiceFile(gameDir)).Trim() == "1"; } catch { return false; }
    }
    public static void Remember(string gameDir, bool on)
    {
        try { File.WriteAllText(ChoiceFile(gameDir), on ? "1" : "0"); } catch { }
        Launcher.Log("DK2-64 for solo: " + (on ? "yes" : "no"));
    }

    static string Quote(string s) { return "\"" + s + "\""; }

    static void Say(Dictionary<string, string> opt, string text)
    {
        if (opt.ContainsKey("dry-run")) Launcher.Log("message (dry run): " + text.Replace("\n", " "));
        else Launcher.Message(text);
    }

    public static int Run(string gameDir, Dictionary<string, string> opt)
    {
        if (opt.ContainsKey("diagnose"))
        {
            Say(opt, "Step-by-step diagnostics (--diagnose) apply to the 32-bit version. DK2-64 writes DK2-64.log in the game folder.");
            return 2;
        }
        string requested;
        opt.TryGetValue("exe", out requested);
        string exe = Find(gameDir, requested);
        if (exe == null)
        {
            Say(opt, "DK2-64-direct.exe was not found near the launcher.");
            return 1;
        }
        string image;
        if (!opt.TryGetValue("image", out image) || image.Length == 0) image = Path.Combine(gameDir, "DKII-DX.exe");
        if (!File.Exists(image)) throw new Exception("Game executable not found: " + image);

        string preset, flameArg, level;
        opt.TryGetValue("smooth", out preset);
        opt.TryGetValue("flame-dll", out flameArg);
        var plan = Smoothness.Choose(preset, gameDir);
        bool vsync;
        int limit;
        Renderer.Pacing(plan, out vsync, out limit);
        string flame = FlameDll(exe, flameArg);
        bool nukemNet = opt.ContainsKey("nukemnet-legacy") && (opt.ContainsKey("host") || opt.ContainsKey("join"));
        bool legacy = nukemNet || Rules.Legacy(gameDir);
        string textures = null;
        if (nukemNet)
        {
            string fps;
            int requestedFps;
            if (!opt.TryGetValue("nukemnet-fps", out fps) || !Int32.TryParse(fps, out requestedFps) ||
                (requestedFps != 0 && (requestedFps < 30 || requestedFps > 360)))
                requestedFps = 60;
            if (requestedFps > 0)
            {
                limit = Math.Min(requestedFps, plan.Refresh);
                plan.ScrollSpeed = Smoothness.ScrollSpeedAt(gameDir, limit);
            }
            string pack;
            if (opt.TryGetValue("nukemnet-textures", out pack) &&
                (pack == "hd_textures" || pack == "hd_textures_1024" || pack == "hd_textures_2048") &&
                Directory.Exists(Path.Combine(gameDir, "flame", pack)))
                textures = Path.Combine("flame", pack);
            else textures = "0";
        }

        string language;
        bool languageSelected = opt.TryGetValue("game-language", out language);
        if (languageSelected && language != "en" && language != "fr")
        {
            Say(opt, "Game language must be en or fr.");
            return 2;
        }
        if (languageSelected && flame == null)
        {
            Say(opt, "Changing the game language requires the bundled Flame build.");
            return 2;
        }

        bool multi = opt.ContainsKey("host") || opt.ContainsKey("join");
        string networkArgs = "";
        if (multi)
        {
            if (flame == null && !opt.ContainsKey("dry-run"))
            {
                Say(opt, "DK2-64 multiplayer requires Flame (flame\\Flame.dll was not found).");
                return 2;
            }
            string nameArg;
            if (opt.TryGetValue("name", out nameArg) && PlayerName.Clean(nameArg).Length > 0) PlayerName.Remember(gameDir, nameArg);
            networkArgs = Network.Configure(gameDir, opt);
            if (networkArgs == null) return 2;
            Launcher.Log("DK2-64 multiplayer: " + networkArgs);
        }

        string args = "-32biteverything -disablegamma";
        if (!opt.ContainsKey("no-bump")) args += " -enablebumpmapping -enablebumpluminance";
        if (nukemNet || opt.ContainsKey("no-movies")) args += " -nomovies";
        args += " -EHEAP 128";
        if (flame != null) args += " -registry:configuration:player:scrollspeed=" + plan.ScrollSpeed;
        if (languageSelected)
            args += language == "en" ? " -registry:Language=1033 -LANGUAGE English" : " -registry:Language=1036 -LANGUAGE French";
        if (networkArgs.Length > 0) args += " " + networkArgs;
        if (opt.TryGetValue("level", out level) && level.Length > 0) args += " -level " + Quote(level) + " -q";
        string commandLine = Quote(image) + " " + args;

        var psi = new ProcessStartInfo(exe, commandLine) { UseShellExecute = false, WorkingDirectory = gameDir };
        psi.EnvironmentVariables.Remove("__COMPAT_LAYER");
        psi.EnvironmentVariables["DK2_64_VSYNC"] = vsync ? "1" : "0";
        psi.EnvironmentVariables["DK2_64_MAXFPS"] = limit.ToString();
        if (textures != null) psi.EnvironmentVariables["DK2_64_TEXTURES_HD"] = textures;
        if (nukemNet)
        {

            psi.EnvironmentVariables["DK2_64_ECHELLE"] = "200";
            psi.EnvironmentVariables["DK2_64_MSAA"] = "2";
        }

        psi.EnvironmentVariables["DK2_64_COEUR_JEU"] = "0";

        psi.EnvironmentVariables.Remove("DK2_64_COEUR");
        psi.EnvironmentVariables["R64_LEGACY"] = legacy ? "1" : "0";
        if (flame != null) psi.EnvironmentVariables["DK2_64_FLAME"] = flame;
        else psi.EnvironmentVariables.Remove("DK2_64_FLAME");

        Launcher.Log("DK2-64: " + exe + " " + commandLine + " (in " + gameDir + "); " + plan.Preset + ", " + plan.Refresh + " Hz, VSync "
            + (vsync ? "on" : "off") + ", limit " + (limit == 0 ? "none" : limit + " fps") + ", game thread not pinned"
            + ", rules " + (legacy ? "Legacy" : "remaster") + (textures == null ? "" : ", textures " + textures)
            + ", Flame " + (flame ?? "not found (DK2-64 looks for flame\\Flame.dll)"));
        if (opt.ContainsKey("dry-run")) return 0;

        Launcher.PrepareLogs();
        string engineLog = Path.Combine(gameDir, "DK2-64.log");
        long logStart = 0;
        try { File.Delete(engineLog); } catch (Exception e) { Launcher.Log("engine log: " + e.Message); }
        using (var p = Process.Start(psi))
        {
            if (p == null) throw new Exception(exe + " did not start");
            try { p.PriorityClass = ProcessPriorityClass.AboveNormal; }
            catch (Exception e) { Launcher.Log("priority: " + e.Message); }
            if (!nukemNet && !opt.ContainsKey("no-overlay")) Launcher.StartOverlay(p);
            if (multi) PlayerName.Apply(p, gameDir);
            string flameProblem = flame == null ? FlameMissing() : WaitForFlame(p, engineLog, logStart);
            if (flameProblem != null)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
                Launcher.Message(flameProblem);
                return 3;
            }
            GameRun.Focus(p);
            p.WaitForExit();
            Launcher.Log("DK2-64 exited 0x" + p.ExitCode.ToString("X8"));
            return p.ExitCode;
        }
    }
}
