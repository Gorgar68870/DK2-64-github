using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

static class Renderer
{
    public const string DgVoodoo = "dgvoodoo", DDrawCompat = "ddrawcompat", Remaster64 = "remaster64";
    const int DgVoodooVramMb = 1024;

    static string Folder(string gameDir, string name) { return Path.Combine(gameDir, "renderers", name); }

    public static string Choose(string requested, string gameDir)
    {
        if (requested == DDrawCompat || requested == DgVoodoo || requested == Remaster64)
            if (Directory.Exists(Folder(gameDir, requested))) return requested;
        if (File.Exists(Path.Combine(Folder(gameDir, Remaster64), "ddraw.dll"))) return Remaster64;
        return File.Exists(Path.Combine(Folder(gameDir, DgVoodoo), "DDraw.dll")) ? DgVoodoo : DDrawCompat;
    }

    public static void Prepare(string gameDir, string name, Smoothness.Plan plan, bool diagnostics, bool resolutionScale)
    {
        string dir = Folder(gameDir, name);
        if (Directory.Exists(dir))
        {
            string[] files = name == DgVoodoo ? new[] { "DDraw.dll", "D3DImm.dll" }
                           : name == Remaster64 ? new[] { "ddraw.dll", "DK2Remaster64.exe" } : new[] { "ddraw.dll" };
            foreach (string file in files)
                CopyIfDifferent(Path.Combine(dir, file), Path.Combine(gameDir, file));

            if (name != DgVoodoo) DeleteIfFrom(Path.Combine(gameDir, "D3DImm.dll"), Path.Combine(Folder(gameDir, DgVoodoo), "D3DImm.dll"));
        }
        if (name == DgVoodoo) WriteDgVoodooConf(gameDir, plan, resolutionScale);
        else if (name == Remaster64) WriteRemasterIni(gameDir, plan);
        else Smoothness.WriteDDrawCompatIni(gameDir, plan, diagnostics, resolutionScale);
    }

    static void WriteDgVoodooConf(string gameDir, Smoothness.Plan plan, bool resolutionScale)
    {
        bool vsync;
        int limit;
        DgVoodooPacing(plan, out vsync, out limit);
        var set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "General.OutputAPI", "d3d11_fl11_0" },
            { "General.FullScreenMode", "true" },
            { "General.ScalingMode", "stretched_ar" },
            { "General.CaptureMouse", "true" },
            { "General.KeepWindowAspectRatio", "true" },
            { "GeneralExt.FullscreenAttributes", "fake" },

            { "GeneralExt.FreeMouse", "true" },
            { "GeneralExt.PresentationModel", "flip_discard" },
            { "GeneralExt.FPSLimit", limit.ToString() },
            { "GeneralExt.WatermarkDisplayDuration", "0" },
            { "DirectX.VRAM", DgVoodooVramMb.ToString() },

            { "DirectX.Resolution", resolutionScale ? "desktop" : "unforced" },
            { "DirectXExt.AlternativeScaling", "false" },
            { "DirectXExt.RTTexturesForceScaleAndMSAA", "true" },
            { "DirectX.ForceVerticalSync", vsync ? "true" : "false" },
            { "DirectX.dgVoodooWatermark", "false" },
        };
        string template = Path.Combine(Folder(gameDir, DgVoodoo), "dgVoodoo.conf");
        var lines = new List<string>(File.ReadAllLines(template, Encoding.Default));
        string section = "";
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Count; i++)
        {
            var sec = Regex.Match(lines[i], @"^\s*\[(\w+)\]");
            if (sec.Success) { section = sec.Groups[1].Value; continue; }
            var kv = Regex.Match(lines[i], @"^(\s*)(\w+)(\s*=\s*)");
            string key = section + "." + (kv.Success ? kv.Groups[2].Value : "");
            if (kv.Success && set.ContainsKey(key))
            {
                lines[i] = kv.Groups[1].Value + kv.Groups[2].Value + kv.Groups[3].Value + set[key];
                done.Add(key);
            }
        }
        foreach (string key in set.Keys)
            if (!done.Contains(key)) Launcher.Log("dgVoodoo.conf: no " + key + " in the template");
        File.WriteAllLines(Path.Combine(gameDir, "dgVoodoo.conf"), lines.ToArray(), Encoding.Default);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool WritePrivateProfileString(string section, string key, string value, string file);

    static void WriteRemasterIni(string gameDir, Smoothness.Plan plan)
    {
        bool vsync;
        int limit;
        DgVoodooPacing(plan, out vsync, out limit);
        string ini = Path.Combine(gameDir, "DK2Remaster64.ini");
        WritePrivateProfileString("Remaster", "VSync", vsync ? "1" : "0", ini);
        WritePrivateProfileString("Remaster", "MaxFps", limit.ToString(), ini);
    }

    public static void Pacing(Smoothness.Plan plan, out bool vsync, out int limit) { DgVoodooPacing(plan, out vsync, out limit); }

    static void DgVoodooPacing(Smoothness.Plan plan, out bool vsync, out int limit)
    {
        switch (plan.Preset)
        {
            case "max": vsync = true; limit = 0; break;
            case "gsync": vsync = false; limit = plan.Fps; break;
            case "classic": vsync = true; limit = 60; break;
            default: vsync = true; limit = plan.Refresh <= 166 ? 0 : plan.Fps; break;
        }
    }

    public static string Describe(string name, Smoothness.Plan plan)
    {
        if (name == DDrawCompat) return "DDrawCompat, " + plan.FullscreenMode + ", VSync " + plan.VSync + ", limiter " + plan.FpsLimiter;
        bool vsync;
        int limit;
        DgVoodooPacing(plan, out vsync, out limit);
        return (name == Remaster64 ? "DK2 Remaster 64 (64-bit renderer)" : "dgVoodoo2") + ", borderless, VSync " + (vsync ? "on" : "off")
            + ", limit " + (limit == 0 ? "none" : limit + " fps");
    }

    static void CopyIfDifferent(string src, string dst)
    {
        if (!File.Exists(src)) return;
        var a = new FileInfo(src);
        var b = new FileInfo(dst);
        if (b.Exists && a.Length == b.Length && Same(src, dst)) return;
        File.Copy(src, dst, true);
    }

    static void DeleteIfFrom(string path, string original)
    {
        if (File.Exists(path) && File.Exists(original) && Same(path, original)) File.Delete(path);
    }

    static bool Same(string x, string y)
    {
        byte[] a = File.ReadAllBytes(x), b = File.ReadAllBytes(y);
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }
}
