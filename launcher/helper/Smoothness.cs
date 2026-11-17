using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

static class Smoothness
{
    const int DefaultScrollSpeed = 10;
    const int LimiterMin = 10, LimiterMax = 200;
    const int MaxVSyncInterval = 16;

    public class Plan
    {
        public string Preset;
        public int Refresh;
        public int Fps;
        public string FullscreenMode = "borderless";
        public string VSync;
        public string FpsLimiter;
        public string CpuAffinity;
        public int ScrollSpeed;
    }

    public static Plan Choose(string preset, string gameDir)
    {
        var plan = new Plan();
        plan.Preset = string.IsNullOrEmpty(preset) ? "auto" : preset.ToLowerInvariant();
        plan.Refresh = PrimaryRefreshRate();
        int r = plan.Refresh;

        switch (plan.Preset)
        {
            case "max":
                VSyncAt(plan, r, 1);
                break;
            case "gsync":
                plan.FullscreenMode = "exclusive(0)";
                plan.VSync = "off";
                plan.Fps = Clamp(r - Math.Max(3, (int)Math.Ceiling(0.03 * r)), LimiterMin, LimiterMax);
                plan.FpsLimiter = "flipend(" + plan.Fps + ")";
                break;
            case "classic":
                if (r % 60 == 0 && r <= 60) VSyncAt(plan, r, 1);
                else Limit(plan, 60);
                break;
            default:
                plan.Preset = "auto";

                if (r <= 166) VSyncAt(plan, r, 1);
                else Limit(plan, (int)Math.Round(r / 2.0));
                break;
        }

        plan.CpuAffinity = BestCore();
        plan.ScrollSpeed = ScaledScrollSpeed(PlayerScrollSpeed(gameDir), plan.Fps);
        return plan;
    }

    static void VSyncAt(Plan plan, int refresh, int interval)
    {
        interval = Clamp(interval, 1, MaxVSyncInterval);
        plan.Fps = (int)Math.Round(refresh / (double)interval);
        plan.VSync = "wait(" + interval + ")";
        plan.FpsLimiter = "off";
    }

    static void Limit(Plan plan, int fps)
    {
        plan.Fps = Clamp(fps, LimiterMin, LimiterMax);
        plan.VSync = "off";
        plan.FpsLimiter = "flipstart(" + plan.Fps + ")";
    }

    public static int ScaledScrollSpeed(int baseSpeed, int fps)
    {
        double factor = 0.92 * fps / 60.0 + 0.08;
        return Clamp((int)Math.Round(baseSpeed / factor, MidpointRounding.AwayFromZero), 1, 10);
    }

    public static int ScrollSpeedAt(string gameDir, int fps)
    {
        return ScaledScrollSpeed(PlayerScrollSpeed(gameDir), fps);
    }

    public static void WriteDDrawCompatIni(string gameDir, Plan plan, bool diagnostics, bool resolutionScale)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; Written by DK2Launcher at every start (preset " + plan.Preset + ", " + plan.Refresh + " Hz).");
        if (diagnostics)
        {
            sb.AppendLine("LogLevel=info");
            sb.AppendLine("CrashDump=mini");
        }
        if (!resolutionScale) sb.AppendLine("ResolutionScale=app(1)");
        sb.AppendLine("FullscreenMode=" + plan.FullscreenMode);
        sb.AppendLine("VSync=" + plan.VSync);
        sb.AppendLine("FpsLimiter=" + plan.FpsLimiter);
        sb.AppendLine("PresentDelay=off");
        sb.AppendLine("CpuAffinity=" + plan.CpuAffinity);
        sb.AppendLine("CpuAffinityRotation=off");
        sb.AppendLine("DisplayRefreshRate=desktop");
        File.WriteAllText(Path.Combine(gameDir, "DDrawCompat-DKII-DX.ini"), sb.ToString(), Encoding.ASCII);
    }

    public static string FlameArgs(Plan plan)
    {
        return "-limit-tps=0 -registry:configuration:player:scrollspeed=" + plan.ScrollSpeed;
    }

    static int PlayerScrollSpeed(string gameDir)
    {
        try
        {
            string cfg = Path.Combine(gameDir, "flame", "config.toml");
            if (!File.Exists(cfg)) return DefaultScrollSpeed;
            bool inPlayer = false;
            foreach (string raw in File.ReadAllLines(cfg))
            {
                string line = raw.Trim();
                if (line.StartsWith("[")) { inPlayer = line == "[registry.configuration.player]"; continue; }
                if (!inPlayer) continue;
                var m = Regex.Match(line, @"^ScrollSpeed\s*=\s*(\d+)");
                if (m.Success) return Clamp(int.Parse(m.Groups[1].Value), 1, 10);
            }
        }
        catch (Exception e) { Launcher.Log("scroll speed: " + e.Message); }
        return DefaultScrollSpeed;
    }

    static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);
    const int ENUM_CURRENT_SETTINGS = -1;

    static int PrimaryRefreshRate()
    {
        var dm = new DEVMODE();
        dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
        if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1)
            return dm.dmDisplayFrequency;
        return 60;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemCpuSetInformation(IntPtr information, int bufferLength, out int returnedLength, IntPtr process, int flags);

    class CpuSet { public int Logical, Core, Llc, Efficiency, Scheduling; }

    static string BestCore()
    {
        try
        {
            int len;
            GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
            if (len <= 0) return "1";
            IntPtr buf = Marshal.AllocHGlobal(len);
            var sets = new List<CpuSet>();
            try
            {
                if (!GetSystemCpuSetInformation(buf, len, out len, IntPtr.Zero, 0)) return "1";
                for (int off = 0; off + 24 <= len;)
                {
                    int size = Marshal.ReadInt32(buf, off);
                    if (size <= 0) break;

                    if (Marshal.ReadInt32(buf, off + 4) == 0 && Marshal.ReadInt16(buf, off + 12) == 0)
                    {
                        sets.Add(new CpuSet
                        {
                            Logical = Marshal.ReadByte(buf, off + 14),
                            Core = Marshal.ReadByte(buf, off + 15),
                            Llc = Marshal.ReadByte(buf, off + 16),
                            Efficiency = Marshal.ReadByte(buf, off + 18),
                            Scheduling = Marshal.ReadByte(buf, off + 20),
                        });
                    }
                    off += size;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }

            sets.RemoveAll(s => s.Logical >= 32);
            if (sets.Count <= 2) return "1";
            int topEfficiency = 0;
            foreach (var s in sets) topEfficiency = Math.Max(topEfficiency, s.Efficiency);
            var fast = sets.FindAll(s => s.Efficiency == topEfficiency);

            var cpu0 = sets.Find(s => s.Logical == 0);
            if (cpu0 != null)
            {

                var sameCache = fast.FindAll(s => s.Llc == cpu0.Llc);
                if (sameCache.Count > 0) fast = sameCache;
                var notCore0 = fast.FindAll(s => s.Core != cpu0.Core);
                if (notCore0.Count > 0) fast = notCore0;
            }

            CpuSet best = null;
            foreach (var s in fast)
            {
                if (best == null || s.Scheduling > best.Scheduling
                    || (s.Scheduling == best.Scheduling && s.Logical < best.Logical))
                    best = s;
            }
            return best == null ? "1" : (best.Logical + 1).ToString();
        }
        catch (Exception e)
        {
            Launcher.Log("cpu sets: " + e.Message);
            return "1";
        }
    }
}
