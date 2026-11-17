using System;
using System.IO;

static class Faction
{
    public const string DllName = "DK2Humans.dll";

    public static readonly string[] AiPolicies = { "Gardiens", "Humains", "Un sur deux" };

    public static bool Humans;
    public static int AiPolicy;

    public static string DllPath(string gameDir) { return Path.Combine(gameDir, DllName); }

#if HUMANS
    public static bool Available(string gameDir) { return File.Exists(DllPath(gameDir)); }
#else

    public static bool Available(string gameDir) { return false; }
#endif

    static string File_(string gameDir) { return Path.Combine(gameDir, "flame", "dk2launcher-faction.txt"); }

    public static void Load(string gameDir)
    {
        try
        {
            if (!File.Exists(File_(gameDir))) return;
            foreach (string line in File.ReadAllLines(File_(gameDir)))
            {
                int n;
                if (line.StartsWith("humans=")) Humans = line.Substring(7).Trim() == "1";
                else if (line.StartsWith("ai=") && int.TryParse(line.Substring(3), out n) && n >= 0 && n < AiPolicies.Length) AiPolicy = n;
            }
        }
        catch (Exception e) { Launcher.Log("faction: " + e.Message); }
    }

    public static void Inject(string gameDir, IntPtr process, IntPtr mainThread)
    {
#if !HUMANS
        throw new NotSupportedException("Ce lanceur est compile sans le module Humains.");
#else
        string log = Path.Combine(gameDir, "flame", "dk2humans.log");
        try { File.WriteAllText(log, ""); } catch (Exception e) { Launcher.Log("faction: " + e.Message); }
        uint code, detail;
        if (DK2Humans.HumansModule.Inject(process, mainThread, DllPath(gameDir), (byte)(Humans ? 1 : 0), (byte)AiPolicy, 0, log,
            out code, out detail))
        {
            Launcher.Log("Humans module loaded");
            return;
        }
        string why = DK2Humans.HumansModule.Describe(code, detail);
        Launcher.Log("Humans module failed: 0x" + code.ToString("X8") + " " + why);
        throw new Exception("Le module Humains (DK2Humans.dll) n'a pas pu se charger : " + why
            + " (code 0x" + code.ToString("X8") + "). Details : flame\\dk2humans.log");
#endif
    }

    public static void Save(string gameDir)
    {
        try { File.WriteAllText(File_(gameDir), "humans=" + (Humans ? 1 : 0) + Environment.NewLine + "ai=" + AiPolicy + Environment.NewLine); }
        catch (Exception e) { Launcher.Log("faction: " + e.Message); }
    }
}
