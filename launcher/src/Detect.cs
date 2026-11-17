using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Dk264
{
    sealed class GameCandidate
    {
        public string Folder;
        public string Source;
        public string Hash = "";
        public bool Accepted;
        public bool AlreadyDk264;
        public int Lcid;
        public string LanguageName = "";
        public string LanguageSource = "";

        public override string ToString()
        {
            return Folder + " [" + Source + "] " + (AlreadyDk264 ? "DK2-64 install, skipped" : Accepted ? "accepted" : "version not supported")
                + ", sha256 " + Hash + ", language " + (Lcid == 0 ? "unknown" : LanguageName + " (" + Lcid + ", " + LanguageSource + ")");
        }
    }

    sealed class DetectionResult
    {
        public GameCandidate Found;
        public readonly List<GameCandidate> Rejected = new List<GameCandidate>();
        public readonly List<string> Steps = new List<string>();
        public bool DriveScanUsed;
    }

    sealed class GameDetector
    {

        public static readonly string[] AcceptedHashes = {
            "A5957E8C52B6DEE80DDF6CC1D3EA5079AAAAD4D11B40E0F067D34FF4157CE9BB",
            "D6406780E67D962269D0D63EFFC26419F41EF3F934021107C63F5AEBD0D5FDEF"
        };
        const string GogId = "1207658959";
        const string SteamAppId = "2616460";

        readonly string regRoot;
        readonly string[] scanRoots;
        readonly string[] commonRoots;
        readonly bool driveScan;
        readonly int scanSeconds;
        readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DetectionResult result;

        public GameDetector(Options o)
        {
            regRoot = o.Get("reg-root");
            string s = o.Get("scan-roots");
            scanRoots = String.IsNullOrEmpty(s) ? null : s.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            string c = o.Get("common-roots");
            commonRoots = c == null ? null : c.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            driveScan = !o.Has("no-drive-scan");
            scanSeconds = o.GetInt("scan-seconds", 45);
        }

        string RegValue(RegistryHive hive, string key, string name)
        {
            try
            {
                if (regRoot != null)
                {
                    string sub = regRoot.TrimEnd('\\') + "\\" + (hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU") + "\\" + key;
                    using (var k = Registry.CurrentUser.OpenSubKey(sub))
                        return k == null ? null : Convert.ToString(k.GetValue(name), CultureInfo.InvariantCulture);
                }
                foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                {
                    using (var b = RegistryKey.OpenBaseKey(hive, view))
                    using (var k = b.OpenSubKey(key))
                    {
                        if (k == null) continue;
                        object v = k.GetValue(name);
                        if (v != null) return Convert.ToString(v, CultureInfo.InvariantCulture);
                    }
                }
            }
            catch (Exception e) { Log.Write("registry " + key + "\\" + name + ": " + e.Message); }
            return null;
        }

        public static int LcidFromName(string text)
        {
            if (String.IsNullOrEmpty(text)) return 0;
            text = text.Trim();
            int n;
            if (Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) return n;
            try { var ci = CultureInfo.GetCultureInfo(text); if (ci.LCID != 4096 && ci.LCID != 127) return ci.LCID; }
            catch (CultureNotFoundException) { }

            string t = text.ToLowerInvariant();
            switch (t)
            {
                case "english": return 1033;
                case "french": return 1036;
                case "german": return 1031;
                case "italian": return 1040;
                case "spanish": return 1034;
                case "polish": return 1045;
                case "russian": return 1049;
                case "swedish": return 1053;
                case "dutch": return 1043;
                case "czech": return 1029;
                case "korean": return 1042;
                case "japanese": return 1041;
                case "portuguese": return 2070;
                case "brazilian": return 1046;
                case "chinese": return 2052;
            }
            foreach (var ci in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
                if (String.Equals(ci.Parent.EnglishName, text, StringComparison.OrdinalIgnoreCase)) return ci.LCID;
            return 0;
        }

        public static string LanguageDisplay(int lcid)
        {
            if (lcid == 0) return "";
            try
            {
                var ci = CultureInfo.GetCultureInfo(lcid);
                return ci.IsNeutralCulture ? ci.EnglishName : ci.Parent.EnglishName;
            }
            catch { return "LCID " + lcid; }
        }

        static void SetLanguage(GameCandidate c, string text, string source)
        {
            if (c.Lcid != 0) return;
            int lcid = LcidFromName(text);
            if (lcid == 0) return;
            c.Lcid = lcid;
            c.LanguageName = LanguageDisplay(lcid);
            c.LanguageSource = source;
        }

        static void LanguageFromGogInfo(GameCandidate c)
        {
            string info = Path.Combine(c.Folder, "goggame-" + GogId + ".info");
            if (!File.Exists(info)) return;
            try
            {
                var json = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(File.ReadAllText(info))
                    as Dictionary<string, object>;
                if (json == null) return;
                object v;
                if (json.TryGetValue("languages", out v))
                {
                    var list = v as object[];
                    if (list != null && list.Length > 0) SetLanguage(c, Convert.ToString(list[0]), "goggame-" + GogId + ".info languages");
                }
                if (json.TryGetValue("language", out v)) SetLanguage(c, Convert.ToString(v), "goggame-" + GogId + ".info language");
            }
            catch (Exception e) { Log.Write("gog info: " + e.Message); }
        }

        GameCandidate Consider(string folder, string source)
        {
            if (String.IsNullOrEmpty(folder)) return null;
            string full;
            try { full = Path.GetFullPath(folder.Trim().Trim('"')).TrimEnd('\\', '/'); }
            catch { return null; }
            if (full.Length == 2 && full[1] == ':') full += "\\";
            string exe = Path.Combine(full, "DKII-DX.exe");
            if (!File.Exists(exe)) { result.Steps.Add(source + ": " + full + " (no DKII-DX.exe)"); return null; }
            if (!seen.Add(full)) return null;
            var c = new GameCandidate { Folder = full, Source = source };
            if (Util.IsDk264Install(full) || File.Exists(Path.Combine(full, Util.LauncherExe)))
            {
                c.AlreadyDk264 = true;
                result.Steps.Add(source + ": " + full + " is a DK2-64 install, skipped");
                return null;
            }
            try { c.Hash = Util.Sha256(exe); }
            catch (Exception e) { result.Steps.Add(source + ": " + full + " unreadable (" + e.Message + ")"); return null; }
            c.Accepted = Array.IndexOf(AcceptedHashes, c.Hash) >= 0;
            result.Steps.Add(source + ": " + full + (c.Accepted ? " accepted" : " has another version (" + c.Hash + ")"));
            if (!c.Accepted) { result.Rejected.Add(c); return null; }
            return c;
        }

        void FillLanguage(GameCandidate c)
        {

            string gogPath = RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\Games\" + GogId, "path");
            if (gogPath != null && SamePath(gogPath, c.Folder))
            {
                SetLanguage(c, RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\Games\" + GogId, "lang_code"), "GOG registry lang_code");
                SetLanguage(c, RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\Games\" + GogId, "language"), "GOG registry language");
            }
            LanguageFromGogInfo(c);
            if (c.Lcid == 0 && c.Source.StartsWith("Steam", StringComparison.Ordinal))
                SetLanguage(c, SteamLanguage(c.Folder), "Steam app manifest");
            SetLanguage(c, RegValue(RegistryHive.LocalMachine, @"SOFTWARE\Bullfrog Productions Ltd\Dungeon Keeper II", "language"), "Bullfrog registry language");
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return String.Equals(Path.GetFullPath(a.Trim()).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        readonly Dictionary<string, string> steamLanguages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        string SteamLanguage(string folder)
        {
            string v;
            return steamLanguages.TryGetValue(folder.TrimEnd('\\'), out v) ? v : null;
        }

        IEnumerable<string> SteamFolders()
        {
            var roots = new List<string>();
            foreach (string r in new[] {
                RegValue(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                RegValue(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath") })
                if (!String.IsNullOrEmpty(r)) roots.Add(r.Replace('/', '\\'));
            var libraries = new List<string>();
            foreach (string root in roots)
            {
                libraries.Add(root);
                string vdf = Path.Combine(root, @"steamapps\libraryfolders.vdf");
                try
                {
                    if (!File.Exists(vdf)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libraries.Add(m.Groups[1].Value.Replace("\\\\", "\\").Replace('/', '\\'));
                }
                catch (Exception e) { Log.Write("steam libraries: " + e.Message); }
            }
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string lib in libraries)
            {
                if (!done.Add(lib.TrimEnd('\\'))) continue;
                string apps = Path.Combine(lib, "steamapps");
                string manifest = Path.Combine(apps, "appmanifest_" + SteamAppId + ".acf");
                string installDir = "Dungeon Keeper 2";
                string language = null;
                try
                {
                    if (File.Exists(manifest))
                    {
                        string text = File.ReadAllText(manifest);
                        var m = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"");
                        if (m.Success) installDir = m.Groups[1].Value;
                        m = Regex.Match(text, "\"language\"\\s+\"([^\"]+)\"");
                        if (m.Success) language = m.Groups[1].Value;
                    }
                }
                catch (Exception e) { Log.Write("steam manifest: " + e.Message); }
                string folder = Path.Combine(Path.Combine(apps, "common"), installDir);
                if (language != null) steamLanguages[folder.TrimEnd('\\')] = language;
                result.Steps.Add("Steam library " + lib + (File.Exists(manifest) ? " has app " + SteamAppId : " (no app manifest)"));
                yield return folder;
            }
        }

        IEnumerable<string> CommonFolders()
        {
            if (commonRoots != null)
            {
                foreach (string r in commonRoots) yield return r;
                yield break;
            }
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string b in new[] { pf86, pf })
            {
                if (String.IsNullOrEmpty(b)) continue;
                yield return Path.Combine(b, @"GOG Galaxy\Games\Dungeon Keeper 2");
                yield return Path.Combine(b, @"GOG.com\Dungeon Keeper 2");
                yield return Path.Combine(b, @"Steam\steamapps\common\Dungeon Keeper 2");
                yield return Path.Combine(b, @"Bullfrog\Dungeon Keeper II");
                yield return Path.Combine(b, "Dungeon Keeper 2");
                yield return Path.Combine(b, "Dungeon Keeper II");
            }
            foreach (var d in FixedDrives())
            {
                yield return Path.Combine(d, @"GOG Games\Dungeon Keeper 2");
                yield return Path.Combine(d, @"GOG Galaxy\Games\Dungeon Keeper 2");
                yield return Path.Combine(d, @"Games\Dungeon Keeper 2");
                yield return Path.Combine(d, @"Games\GOG\Dungeon Keeper 2");
                yield return Path.Combine(d, @"SteamLibrary\steamapps\common\Dungeon Keeper 2");
                yield return Path.Combine(d, "Dungeon Keeper 2");
            }
        }

        static List<string> FixedDrives()
        {
            var list = new List<string>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                    if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add(d.RootDirectory.FullName);
            }
            catch { }
            return list;
        }

        static readonly HashSet<string> SkipNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Windows", "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs", "WinSxS", "node_modules",
            ".git", "Config.Msi", "MSOCache", "$WINDOWS.~BT", "$WinREAgent", "AppData", "Microsoft", "Temp", "__pycache__",
            "site-packages", "WindowsApps"
        };

        IEnumerable<string> ScanDrives()
        {
            var roots = scanRoots != null ? new List<string>(scanRoots) : FixedDrives();
            var clock = Stopwatch.StartNew();
            var queue = new Queue<KeyValuePair<string, int>>();
            foreach (string r in roots) queue.Enqueue(new KeyValuePair<string, int>(r, 0));
            int visited = 0;
            while (queue.Count > 0)
            {
                if (clock.Elapsed.TotalSeconds > scanSeconds) { result.Steps.Add("drive scan stopped after " + scanSeconds + " s"); yield break; }
                var item = queue.Dequeue();
                visited++;
                if (File.Exists(Path.Combine(item.Key, "DKII-DX.exe"))) yield return item.Key;
                if (item.Value >= 4) continue;
                string[] subs;
                try { subs = Directory.GetDirectories(item.Key); }
                catch { continue; }
                foreach (string s in subs)
                {
                    string name = Path.GetFileName(s);
                    if (SkipNames.Contains(name) || name.StartsWith("$", StringComparison.Ordinal)) continue;
                    try { if ((File.GetAttributes(s) & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                    queue.Enqueue(new KeyValuePair<string, int>(s, item.Value + 1));
                }
            }
            result.Steps.Add("drive scan: " + visited + " folders in " + clock.ElapsedMilliseconds + " ms");
        }

        public DetectionResult Detect()
        {
            result = new DetectionResult();
            GameCandidate c;

            c = Consider(RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\Games\" + GogId, "path"), "GOG registry");
            if (c == null)
            {
                string exe = RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\Games\" + GogId, "exe");
                if (!String.IsNullOrEmpty(exe)) c = Consider(Path.GetDirectoryName(exe), "GOG registry exe");
            }

            if (c == null) c = Consider(RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client") == null ? null :
                                        Path.Combine(Path.Combine(RegValue(RegistryHive.LocalMachine, @"SOFTWARE\GOG.com\GalaxyClient\paths", "client"), "Games"), "Dungeon Keeper 2"),
                                        "GOG Galaxy library");

            if (c == null) foreach (string f in SteamFolders()) { c = Consider(f, "Steam library"); if (c != null) break; }

            if (c == null)
                foreach (string name in new[] { "Path", "InstallPath", "Install Path", "Installation Directory", "InstallDir" })
                {
                    c = Consider(RegValue(RegistryHive.LocalMachine, @"SOFTWARE\Bullfrog Productions Ltd\Dungeon Keeper II", name), "Bullfrog registry");
                    if (c != null) break;
                }

            if (c == null) foreach (string f in CommonFolders()) { c = Consider(f, "common folder"); if (c != null) break; }

            if (c == null && driveScan)
            {
                result.DriveScanUsed = true;
                foreach (string f in ScanDrives()) { c = Consider(f, "drive scan"); if (c != null) break; }
            }
            if (c != null) FillLanguage(c);
            result.Found = c;
            foreach (string s in result.Steps) Log.Write("detect: " + s);
            Log.Write("detect: result " + (c == null ? "none" : c.ToString()));
            return result;
        }

        public DetectionResult Check(string folder)
        {
            result = new DetectionResult();
            var c = Consider(folder, "chosen folder");
            if (c != null) FillLanguage(c);
            result.Found = c;
            foreach (string s in result.Steps) Log.Write("check: " + s);
            return result;
        }
    }
}
