using System;
using System.IO;

class Variant
{
    public string Name;
    public string Preset;
    public bool LargeAddressAware;
    public bool GogRenderer;
    public int Width = 1920, Height = 1080;
    public int ScreenModeType = -1;
    public bool BumpMapping;
    public bool ResolutionScale = true;
    public bool Movies = false;
    public bool Fixed;
}

static class Variants
{
    public static readonly Variant[] Ladder =
    {
        new Variant { Name = "1920x1080", LargeAddressAware = true, Fixed = true },
        new Variant { Name = "1920x1080 sans relief ni videos", LargeAddressAware = true },
        new Variant { Name = "1600x900", LargeAddressAware = true, Width = 1600, Height = 900 },
        new Variant { Name = "1920x1080 sans mise a l'echelle 4K", LargeAddressAware = true, ResolutionScale = false },
        new Variant { Name = "1920x1080 sans 4 Go", LargeAddressAware = false },
        new Variant { Name = "rendu GOG 1024x768", Preset = "auto", LargeAddressAware = false, GogRenderer = true, Width = 1024, Height = 768, BumpMapping = true },
    };

    static int ModeTypeFor(int w, int h)
    {
        if (w >= 1600 && h >= 1200) return 6;
        if (w >= 1280 && h >= 1024) return 5;
        if (w >= 1024 && h >= 768) return 4;
        if (w >= 800 && h >= 600) return 3;
        if (w >= 640 && h >= 480) return 2;
        if (w >= 512 && h >= 384) return 1;
        return 0;
    }

    public static string GameArgs(Variant v, bool bump, bool movies)
    {
        int mode = v.ScreenModeType >= 0 ? v.ScreenModeType : ModeTypeFor(v.Width, v.Height);
        string args = "-32biteverything -disablegamma -single-core";
        if (v.BumpMapping || bump) args += " -enablebumpmapping -enablebumpluminance";
        if (!v.Movies && !movies) args += " -nomovies";
        args += " -game-res=" + v.Width + "x" + v.Height + " -registry:configuration:video:res_1024_768_enabled";
        if (mode >= 5) args += " -registry:configuration:video:res_1280_1024_enable";
        args += " -registry:configuration:video:screen_mode_type=" + mode;

        return args + (v.GogRenderer ? " -gog:enabled=true -gog:video:realfullscreen=false" : " -gog:enabled=false");
    }

    static string SafeFile(string gameDir) { return Path.Combine(gameDir, "flame", "dk2launcher-safe.txt"); }

    const int LadderVersion = 2;

    public static int LoadSafeLevel(string gameDir)
    {
        try
        {
            string path = SafeFile(gameDir);
            if (!File.Exists(path)) return 0;
            int level = 0, version = 1;
            foreach (string line in File.ReadAllLines(path))
            {
                int n;
                if (line.StartsWith("level=") && int.TryParse(line.Substring(6), out n)) level = n;
                else if (line.StartsWith("ladder=") && int.TryParse(line.Substring(7), out n)) version = n;
            }
            if (version < LadderVersion && level > 0) level++;
            return Math.Max(0, Math.Min(level, Ladder.Length - 1));
        }
        catch (Exception e) { Launcher.Log("safe level: " + e.Message); }
        return 0;
    }

    public static void SaveSafeLevel(string gameDir, int level)
    {
        File.WriteAllText(SafeFile(gameDir), "level=" + level + Environment.NewLine + "ladder=" + LadderVersion + Environment.NewLine
            + "# " + Ladder[level].Name + " (DK2Launcher --diagnose: first step that started)" + Environment.NewLine);
    }
}
