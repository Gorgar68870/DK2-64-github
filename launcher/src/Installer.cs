using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace Dk264
{
    sealed class InstallOptions
    {
        public string Source;
        public string Target;
        public int Lcid;
        public string LanguageName = "";
        public string Pack;
        public long GpuMemoryMb = -1;
        public bool Shortcuts = true, Firewall = true, UninstallEntry = true, NukemNet = true;
    }

    sealed class InstallReport
    {
        public bool Updated;
        public string TextureSet = "0";
        public string FirewallState = "";
        public string NukemNetLine = "";
        public readonly List<string> Notes = new List<string>();
    }

    static class Installer
    {

        static readonly string[] GameFiles = { "DKII-DX.exe" };
        static readonly string[] OptionalGameFiles = { "DKII.EXE", "Aweman32.dll", "QMIXER.DLL", "SFMAN32.DLL", "WEANETR.dll" };
        public static readonly string[] SettingsFiles = { @"DK2-64\DK2-64.ini", "DK2Remaster64.ini", @"flame\config.toml" };
        public static readonly string[] TextureSets = { "hd_textures", "hd_textures_1024", "hd_textures_2048" };
        public const string StateFile = @"DK2-64\install.ini";

        public static string StatePath(string target) { return Path.Combine(target, StateFile); }

        public static void ValidateSource(string source)
        {
            if (!Directory.Exists(source)) throw new UserError("The Dungeon Keeper 2 folder could not be found.");
            string exe = Path.Combine(source, "DKII-DX.exe");
            if (!File.Exists(exe)) throw new UserError("This folder does not contain Dungeon Keeper 2 (DKII-DX.exe is missing).");
            if (Array.IndexOf(GameDetector.AcceptedHashes, Util.Sha256(exe)) < 0)
                throw new UserError("This copy of Dungeon Keeper 2 is a different version. For now DK2-64 only supports the GOG version 1.7 of the game.");
            foreach (string f in new[] { @"Data\editor\Creatures.kwd", @"DK2TextureCache\EngineTextures.dat", @"DK2TextureCache\EngineTextures.dir" })
                if (!File.Exists(Path.Combine(source, f)))
                    throw new UserError("Some game files are missing (" + f + "). Repair Dungeon Keeper 2 in GOG or Steam, then try again.");
            foreach (string d in new[] { @"Data\editor\maps", @"Data\EngineTextures" })
                if (!Directory.Exists(Path.Combine(source, d)))
                    throw new UserError("Some game files are missing (" + d + "). Repair Dungeon Keeper 2 in GOG or Steam, then try again.");
        }

        public static List<string> RunningIn(string target)
        {
            var found = new List<string>();
            int self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id == self) continue;
                    string n = p.ProcessName;
                    if (!(n.StartsWith("DK2-64", StringComparison.OrdinalIgnoreCase) || n.Equals("DK2Launcher", StringComparison.OrdinalIgnoreCase)
                          || n.Equals("DK2Overlay", StringComparison.OrdinalIgnoreCase) || n.StartsWith("Dungeon Keeper 2", StringComparison.OrdinalIgnoreCase)
                          || n.Equals("DKII-DX", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    string path = p.MainModule.FileName;
                    if (Util.IsSameOrInside(path, target)) found.Add(path);
                }
                catch { }
                finally { p.Dispose(); }
            }
            return found;
        }

        static void CheckTarget(InstallOptions o, out bool update)
        {
            string target = o.Target;
            if (Util.IsSameOrInside(target, o.Source) || Util.IsSameOrInside(o.Source, target))
                throw new UserError("DK2-64 must be installed in its own folder, not inside the Dungeon Keeper 2 folder.");
            string root = Path.GetPathRoot(target);
            if (String.Equals(root.TrimEnd('\\'), target.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new UserError("Choose a folder, not a whole drive.");
            update = Util.IsDk264Install(target);
            if (!update && Directory.Exists(target) && Directory.GetFileSystemEntries(target).Length > 0)
                throw new UserError("The folder " + target + " already has other files in it. Choose an empty folder.");
            if (update)
            {
                var running = RunningIn(target);
                if (running.Count > 0)
                    throw new UserError("Dungeon Keeper 2 - 64 bits is still running. Close the game and its window, then try again.");
            }
        }

        public static InstallReport Install(InstallOptions o, Action<int, string> progress)
        {
            o.Source = Path.GetFullPath(o.Source).TrimEnd('\\');
            o.Target = Path.GetFullPath(o.Target).TrimEnd('\\');
            var report = new InstallReport();
            Log.Write("install: source " + o.Source + ", target " + o.Target + ", language " + o.Lcid + ", pack " + (o.Pack ?? "none"));
            progress(1, "Checking your copy of Dungeon Keeper 2…");
            ValidateSource(o.Source);
            bool update;
            CheckTarget(o, out update);
            report.Updated = update;
            bool created = !Directory.Exists(o.Target);
            string previousTextures = update ? Ini.Read(Path.Combine(o.Target, @"DK2-64\DK2-64.ini"), "Remaster", "TexturesHD", "0") : null;
            try
            {
                Directory.CreateDirectory(o.Target);
                progress(3, "Copying the game files…");
                CopyGameFiles(o.Source, o.Target, (pc) => progress(3 + pc * 47 / 100, "Copying the game files…"));
                progress(50, "Installing DK2-64…");
                ExtractPayload(o.Target);
                progress(58, "Installing DK2-64…");
                InstallSelf(o.Target);
                ApplySettings(o, update, report);
                Directory.CreateDirectory(Path.Combine(o.Target, @"Data\Save"));
                Directory.CreateDirectory(Path.Combine(o.Target, @"Data\Settings"));

                string set = null;
                if (!String.IsNullOrEmpty(o.Pack))
                {
                    long mb = o.GpuMemoryMb >= 0 ? o.GpuMemoryMb : Gpu.DedicatedMemoryMb();
                    string wanted = mb >= 8 * 1024 ? "hd_textures_2048" : "hd_textures_1024";
                    Log.Write("gpu dedicated memory " + mb + " MB -> " + wanted);
                    progress(60, "Installing the HD textures…");
                    List<string> packs;
                    set = PickTextureSet(PacksBeside(o.Pack), wanted, out packs);
                    int files = ExtractTextures(packs, o.Target, set, (pc) => progress(60 + pc * 35 / 100, "Installing the HD textures…"));
                    Ini.Write(StatePath(o.Target), "Textures", "Set", set);
                    Ini.Write(StatePath(o.Target), "Textures", "Files", files.ToString(CultureInfo.InvariantCulture));
                    Ini.Write(StatePath(o.Target), "Textures", "GpuMemoryMb", mb.ToString(CultureInfo.InvariantCulture));
                }
                ChooseTextures(o, update, previousTextures, set, report);

                progress(96, "Finishing…");

                foreach (string f in new[] { @"DK2-64\flame\Flame.dll", @"DK2-64\DK2-64-direct.exe" })
                    if (!File.Exists(Path.Combine(o.Target, f)))
                        throw new UserError(Path.GetFileName(f) + " was removed just after it was installed, probably by your antivirus. Look in its quarantine, restore the file, then run this setup again.");
                WriteState(o, report);
                if (o.Shortcuts) { Shortcuts.Create(o.Target); Shortcuts.CreateInGame(o.Target, o.Source); report.Notes.Add("shortcuts created"); }
                if (o.UninstallEntry) { UninstallEntry.Write(o.Target); report.Notes.Add("uninstall entry written"); }
                if (o.NukemNet) report.NukemNetLine = NukemNetRegistration.Register(o.Target);
                else report.NukemNetLine = "NukemNet: skipped (--no-nukemnet)";
                Log.Write("nukemnet: " + report.NukemNetLine);
            }
            catch
            {
                if (created && !update)
                {
                    try { DeleteTree(o.Target, null); } catch (Exception e) { Log.Write("cleanup after failure: " + e.Message); }
                }
                throw;
            }

            if (o.Firewall)
            {
                progress(98, "Allowing multiplayer through Windows Firewall…");
                report.FirewallState = Firewall.Ensure(o.Target);
            }
            else report.FirewallState = "skipped";
            Ini.Write(StatePath(o.Target), "Install", "Firewall", report.FirewallState);
            progress(100, update ? "Update complete." : "Installation complete.");
            Log.Write("install done: updated " + update + ", textures " + report.TextureSet + ", firewall " + report.FirewallState);
            return report;
        }

        static bool SameFile(string a, string b)
        {
            if (!File.Exists(b)) return false;
            var fa = new FileInfo(a); var fb = new FileInfo(b);
            return fa.Length == fb.Length && fa.LastWriteTimeUtc == fb.LastWriteTimeUtc;
        }

        static void CopyOne(string from, string to)
        {
            if (SameFile(from, to)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (File.Exists(to)) File.SetAttributes(to, FileAttributes.Normal);
            File.Copy(from, to, true);
            File.SetAttributes(to, FileAttributes.Normal);
        }

        static void CopyGameFiles(string source, string target, Action<int> percent)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (string f in GameFiles) list.Add(new KeyValuePair<string, string>(Path.Combine(source, f), Path.Combine(target, f)));
            foreach (string f in OptionalGameFiles)
                if (File.Exists(Path.Combine(source, f))) list.Add(new KeyValuePair<string, string>(Path.Combine(source, f), Path.Combine(target, f)));
            foreach (string f in new[] { "EngineTextures.dat", "EngineTextures.dir" })
                list.Add(new KeyValuePair<string, string>(Path.Combine(source, @"DK2TextureCache\" + f), Path.Combine(target, @"DK2TextureCache\" + f)));

            string data = Path.Combine(source, "Data");
            foreach (string file in Directory.GetFiles(data, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(data.Length + 1);
                if (rel.StartsWith(@"Save\", StringComparison.OrdinalIgnoreCase) || rel.StartsWith(@"Settings\", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new KeyValuePair<string, string>(file, Path.Combine(target, @"Data\" + rel)));
            }
            long total = 0, done = 0;
            foreach (var kv in list) total += new FileInfo(kv.Key).Length;
            int last = -1;
            foreach (var kv in list)
            {
                CopyOne(kv.Key, kv.Value);
                done += new FileInfo(kv.Key).Length;
                int pc = total == 0 ? 100 : (int)(done * 100 / total);
                if (pc != last) { last = pc; percent(pc); }
            }
            Log.Write("game files: " + list.Count + " files, " + (total / (1024 * 1024)) + " MB");
        }

        public static Stream OpenPayload()
        {
            var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
            if (s == null) throw new UserError("This setup file is damaged (its DK2-64 files are missing). Download it again.");
            return s;
        }

        public static string EnsureFlame(string target)
        {
            string rel = @"DK2-64\flame\Flame.dll", path = Path.Combine(target, rel);
            byte[] good = null;
            try
            {
                using (var zip = new ZipArchive(OpenPayload(), ZipArchiveMode.Read))
                    foreach (var e in zip.Entries)
                        if (String.Equals(e.FullName.Replace('/', '\\'), @"program\" + rel, StringComparison.OrdinalIgnoreCase))
                            using (var s = e.Open()) using (var m = new MemoryStream()) { s.CopyTo(m); good = m.ToArray(); }
            }
            catch (Exception e) { Log.Write("flame check: " + e.Message); return null; }
            if (good == null) { Log.Write("flame check: Flame.dll not in the payload"); return null; }
            string why = null;
            try
            {
                if (!File.Exists(path)) why = "missing";
                else if (!Same(File.ReadAllBytes(path), good)) why = "different";
            }
            catch (Exception e) { why = "unreadable (" + e.Message + ")"; }
            if (why == null) return null;
            Log.Write("flame check: Flame.dll " + why + ", putting it back");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
                File.WriteAllBytes(path, good);
                if (Same(File.ReadAllBytes(path), good)) { Log.Write("flame check: Flame.dll put back"); return null; }
            }
            catch (Exception e) { Log.Write("flame check: " + e.Message); }
            return "The file Flame.dll of DK2-64 is " + why + " and could not be put back. Without it the game runs in 4:3, without many sounds and fixes."
                + Environment.NewLine + Environment.NewLine + "Your antivirus is probably blocking it: allow this folder in your antivirus, then try again:"
                + Environment.NewLine + target;
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static void ExtractPayload(string target)
        {
            string root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
            int files = 0;
            using (var stream = OpenPayload())
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    string name = e.FullName.Replace('/', '\\');
                    if (name.EndsWith("\\")) continue;
                    bool program = name.StartsWith(@"program\", StringComparison.OrdinalIgnoreCase);
                    bool defaults = name.StartsWith(@"defaults\", StringComparison.OrdinalIgnoreCase);
                    if (!program && !defaults) continue;
                    string rel = name.Substring(name.IndexOf('\\') + 1);
                    string path = Path.GetFullPath(Path.Combine(target, rel));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new UserError("This setup file is damaged. Download it again.");
                    if (defaults && File.Exists(path)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
                    using (var input = e.Open())
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                    File.SetLastWriteTimeUtc(path, e.LastWriteTime.UtcDateTime);
                    files++;
                }

                string templates = Path.Combine(target, @"DK2-64\defaults");
                foreach (var e in zip.Entries)
                {
                    string name = e.FullName.Replace('/', '\\');
                    if (!name.StartsWith(@"defaults\", StringComparison.OrdinalIgnoreCase) || name.EndsWith("\\")) continue;
                    string path = Path.Combine(templates, name.Substring(9));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var input = e.Open())
                    using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                }
            }
            Log.Write("payload: " + files + " files written");
        }

        static void InstallSelf(string target)
        {
            string self = Util.SelfPath();
            string dest = Path.Combine(target, Util.LauncherExe);
            if (String.Equals(Path.GetFullPath(self), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(dest)) File.SetAttributes(dest, FileAttributes.Normal);
            File.Copy(self, dest, true);
            Log.Write("launcher copied to " + dest);
        }

        static void ApplySettings(InstallOptions o, bool update, InstallReport report)
        {
            string ini64 = Path.Combine(o.Target, @"DK2-64\DK2-64.ini");
            string iniR64 = Path.Combine(o.Target, "DK2Remaster64.ini");
            string toml = Path.Combine(o.Target, @"flame\config.toml");
            string templates = Path.Combine(o.Target, @"DK2-64\defaults");
            if (update)
            {
                int a = Ini.AddMissing(ini64, Path.Combine(templates, @"DK2-64\DK2-64.ini"));
                int b = Ini.AddMissing(iniR64, Path.Combine(templates, "DK2Remaster64.ini"));
                Log.Write("update: settings kept, " + a + " + " + b + " missing keys added");
                if (o.Lcid != 0 && !TomlHasLanguage(toml)) SetTomlLanguage(toml, o.Lcid);
                return;
            }

            Ini.Write(iniR64, "Gameplay", "Legacy", "1");
            Ini.Write(ini64, "Gameplay", "Legacy", "1");
            Ini.Write(ini64, "Sorts", "Enable", "1");
            if (o.Lcid != 0) SetTomlLanguage(toml, o.Lcid);
        }

        public static bool TomlHasLanguage(string toml)
        {
            if (!File.Exists(toml)) return false;
            bool registry = false;
            foreach (string raw in File.ReadAllLines(toml))
            {
                string line = raw.Trim();
                if (line.StartsWith("[")) { registry = String.Equals(line, "[registry]", StringComparison.OrdinalIgnoreCase); continue; }
                if (registry && System.Text.RegularExpressions.Regex.IsMatch(line, @"^Language\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
            }
            return false;
        }

        public static void SetTomlLanguage(string toml, int lcid)
        {
            var lines = new List<string>(File.Exists(toml) ? File.ReadAllLines(toml) : new string[0]);
            string value = "Language = " + lcid.ToString(CultureInfo.InvariantCulture);
            int section = lines.FindIndex(l => String.Equals(l.Trim(), "[registry]", StringComparison.OrdinalIgnoreCase));
            if (section >= 0)
            {
                int i = section + 1;
                for (; i < lines.Count && !lines[i].Trim().StartsWith("["); i++)
                    if (System.Text.RegularExpressions.Regex.IsMatch(lines[i].Trim(), @"^Language\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        lines[i] = value;
                        File.WriteAllLines(toml, lines.ToArray());
                        return;
                    }
                lines.Insert(section + 1, value);
            }
            else
            {

                int sub = lines.FindIndex(l => l.Trim().StartsWith("[registry.", StringComparison.OrdinalIgnoreCase));
                var block = new[] { "[registry]", value, "" };
                if (sub >= 0) lines.InsertRange(sub, block);
                else { if (lines.Count > 0 && lines[lines.Count - 1].Trim().Length > 0) lines.Add(""); lines.AddRange(block); }
            }
            File.WriteAllLines(toml, lines.ToArray());
        }

        static void ChooseTextures(InstallOptions o, bool update, string previous, string extracted, InstallReport report)
        {
            string ini64 = Path.Combine(o.Target, @"DK2-64\DK2-64.ini");
            string value;
            if (update && previous != null && previous != "0" && previous != "auto" && Directory.Exists(Path.Combine(o.Target, previous)))
                value = previous;
            else if (update && previous == "0" && extracted == null)
                value = "0";
            else if (extracted != null)
                value = @"flame\" + extracted;
            else
            {
                value = "0";
                foreach (string s in new[] { "hd_textures_2048", "hd_textures_1024" })
                    if (Directory.Exists(Path.Combine(o.Target, @"flame\" + s))) { value = @"flame\" + s; break; }
            }
            Ini.Write(ini64, "Remaster", "TexturesHD", value);
            report.TextureSet = value;
        }

        static void WriteState(InstallOptions o, InstallReport report)
        {
            string f = StatePath(o.Target);
            Ini.Write(f, "Install", "Version", Program.Version);
            Ini.Write(f, "Install", "Date", DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            Ini.Write(f, "Install", "Source", o.Source);
            Ini.Write(f, "Install", "Lcid", o.Lcid.ToString(CultureInfo.InvariantCulture));
            Ini.Write(f, "Install", "Language", o.LanguageName);
            Ini.Write(f, "Install", "Shortcuts", o.Shortcuts ? "1" : "0");
            Ini.Write(f, "Install", "UninstallEntry", o.UninstallEntry ? "1" : "0");
            Ini.Write(f, "Install", "NukemNet", o.NukemNet ? "1" : "0");
        }

        public static List<string> PacksBeside(string pack)
        {
            var list = new List<string>();
            if (String.IsNullOrEmpty(pack) || !File.Exists(pack)) return list;
            list.Add(Path.GetFullPath(pack));
            try
            {
                var others = Directory.GetFiles(Path.GetDirectoryName(list[0]), "Textures-HD*.dk2pack");
                Array.Sort(others, StringComparer.OrdinalIgnoreCase);
                foreach (string f in others)
                    if (!list.Exists(x => String.Equals(x, Path.GetFullPath(f), StringComparison.OrdinalIgnoreCase))) list.Add(Path.GetFullPath(f));
            }
            catch (Exception e) { Log.Write("texture files: " + e.Message); }
            return list;
        }

        sealed class SetInfo { public List<string> Packs = new List<string>(); public int Parts = 1; public long Bytes; }

        static Dictionary<string, SetInfo> ScanPacks(List<string> packs)
        {
            var sets = new Dictionary<string, SetInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (string pack in packs)
            {
                try
                {
                    using (var stream = File.OpenRead(pack))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                    {
                        foreach (var e in zip.Entries)
                        {
                            string n = e.FullName.Replace('\\', '/');
                            if (!n.StartsWith("flame/", StringComparison.OrdinalIgnoreCase)) continue;
                            string rest = n.Substring(6);
                            int slash = rest.IndexOf('/');
                            if (slash < 0 && rest.EndsWith(".parts", StringComparison.OrdinalIgnoreCase))
                            {
                                var info = Get(sets, rest.Substring(0, rest.Length - 6));
                                using (var r = new StreamReader(e.Open()))
                                {
                                    int parts;
                                    if (Int32.TryParse(r.ReadToEnd().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parts) && parts > info.Parts) info.Parts = parts;
                                }
                                continue;
                            }
                            if (slash <= 0 || n.EndsWith("/")) continue;
                            var s = Get(sets, rest.Substring(0, slash));
                            if (!s.Packs.Contains(pack)) s.Packs.Add(pack);
                            s.Bytes += e.Length;
                        }
                    }
                }
                catch (InvalidDataException) { throw new UserError(Path.GetFileName(pack) + " is damaged. Download it again."); }
            }
            return sets;
        }

        static SetInfo Get(Dictionary<string, SetInfo> d, string k)
        {
            SetInfo v;
            if (!d.TryGetValue(k, out v)) { v = new SetInfo(); d[k] = v; }
            return v;
        }

        public static string PickTextureSet(List<string> packs, string wanted, out List<string> use)
        {
            use = null;
            var sets = ScanPacks(packs);
            string other = wanted == "hd_textures_2048" ? "hd_textures_1024" : "hd_textures_2048";
            string missing = null;
            foreach (string set in new[] { wanted, other })
            {
                SetInfo s;
                if (!sets.TryGetValue(set, out s) || s.Packs.Count == 0) continue;
                if (s.Packs.Count < s.Parts)
                {
                    Log.Write("textures: " + set + " has " + s.Packs.Count + " of " + s.Parts + " parts");
                    if (missing == null) missing = set.Replace("hd_textures_", "") + " (" + s.Packs.Count + " of " + s.Parts + " parts found)";
                    continue;
                }
                Log.Write("textures: " + set + " in " + s.Packs.Count + " file(s), " + (s.Bytes >> 20) + " MB" + (set == wanted ? "" : " (" + wanted + " not complete)"));
                use = s.Packs;
                return set;
            }
            if (missing != null)
                throw new UserError("The HD texture files are incomplete: " + missing + ". Download the missing part, or move the texture files away to install without HD textures.");
            throw new UserError("The texture files next to this setup do not contain HD textures. Download them again.");
        }

        public static int ExtractTextures(List<string> packs, string target, string set, Action<int> percent)
        {
            string prefix = "flame/" + set + "/";
            string root = Path.GetFullPath(Path.Combine(target, @"flame\" + set)).TrimEnd('\\') + "\\";
            int files = 0, last = -1;
            long total = 0, done = 0;
            foreach (string pack in packs)
            {
                try
                {
                    using (var stream = File.OpenRead(pack))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                        foreach (var e in zip.Entries)
                        {
                            string n = e.FullName.Replace('\\', '/');
                            if (n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !n.EndsWith("/")) total += e.Length;
                        }
                }
                catch (InvalidDataException) { throw new UserError(Path.GetFileName(pack) + " is damaged. Download it again."); }
            }
            foreach (string pack in packs)
            {
                string name = Path.GetFileName(pack);
                try
                {
                    using (var stream = File.OpenRead(pack))
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                    {
                        foreach (var e in zip.Entries)
                        {
                            string n = e.FullName.Replace('\\', '/');
                            if (!n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || n.EndsWith("/")) continue;
                            string rel = n.Substring(prefix.Length).Replace('/', '\\');
                            string path = Path.GetFullPath(Path.Combine(root, rel));
                            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || rel.IndexOf(':') >= 0)
                                throw new UserError(name + " is damaged. Download it again.");
                            if (!(File.Exists(path) && new FileInfo(path).Length == e.Length))
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(path));
                                using (var input = e.Open())
                                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                                    input.CopyTo(output);
                            }
                            files++;
                            done += e.Length;
                            int pc = total == 0 ? 100 : (int)(done * 100 / total);
                            if (pc != last) { last = pc; percent(pc); }
                        }
                    }
                }
                catch (InvalidDataException) { throw new UserError(name + " is damaged. Download it again."); }
            }
            if (files == 0) throw new UserError("The texture files do not contain the " + set + " textures. Download them again.");
            Log.Write("textures: " + files + " files of " + set + " from " + packs.Count + " file(s)");
            return files;
        }

        public static void Uninstall(string target, bool deleteSaves, bool shortcuts, bool entry, bool firewall, bool nukemNet, Action<int, string> progress)
        {
            target = Path.GetFullPath(target).TrimEnd('\\');
            if (!Util.IsDk264Install(target) || !File.Exists(StatePath(target)))
                throw new UserError("No DK2-64 installation was found in " + target + ".");
            string root = Path.GetPathRoot(target).TrimEnd('\\');
            if (String.Equals(root, target, StringComparison.OrdinalIgnoreCase)) throw new UserError("Refusing to remove a whole drive.");
            if (RunningIn(target).Count > 0)
                throw new UserError("Dungeon Keeper 2 - 64 bits is still running. Close the game and its window, then try again.");
            Log.Write("uninstall " + target + ", delete saves " + deleteSaves);
            progress(5, "Removing DK2-64…");
            if (nukemNet)
            {
                try { NukemNetRegistration.Unregister(target); Log.Write("nukemnet unregistered"); }
                catch (Exception e) { Log.Write("nukemnet unregister: " + e.Message); }
            }
            if (firewall) Firewall.Remove(target);
            if (shortcuts) { Shortcuts.Remove(target); Shortcuts.RemoveFromGame(target, Ini.Read(StatePath(target), "Install", "Source", "")); }
            if (entry) UninstallEntry.Remove(target);
            progress(20, "Removing DK2-64…");
            string keep = deleteSaves ? null : Path.Combine(target, @"Data\Save");
            if (keep != null && (!Directory.Exists(keep) || Directory.GetFileSystemEntries(keep).Length == 0)) keep = null;
            DeleteTree(target, keep);
            progress(100, "DK2-64 was removed.");
        }

        public static void DeleteTree(string dir, string keep)
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                catch (Exception e) { Log.Write("delete " + f + ": " + e.Message); if (!f.Equals(Util.SelfPath(), StringComparison.OrdinalIgnoreCase)) throw; }
            }
            foreach (string d in Directory.GetDirectories(dir))
            {
                if (keep != null && Util.IsSameOrInside(d, keep)) continue;
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(d); continue; }
                if (keep != null && Util.IsSameOrInside(keep, d)) { DeleteTree(d, keep); continue; }
                DeleteTree(d, null);
            }
            if (keep == null || !Util.IsSameOrInside(keep, dir))
            {
                try { Directory.Delete(dir); } catch (Exception e) { Log.Write("rmdir " + dir + ": " + e.Message); }
            }
        }
    }

    sealed class UserError : Exception
    {
        public UserError(string message) : base(message) { }
    }

    static class Gpu
    {

        public static long DedicatedMemoryMb()
        {
            long best = 0;
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return 0;
                    foreach (string name in cls.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = cls.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                object v = k.GetValue("HardwareInformation.qwMemorySize");
                                long bytes = 0;
                                if (v is long) bytes = (long)v;
                                else if (v is byte[] && ((byte[])v).Length >= 8) bytes = BitConverter.ToInt64((byte[])v, 0);
                                else if (v == null)
                                {
                                    object w = k.GetValue("HardwareInformation.MemorySize");
                                    if (w is int) bytes = (uint)(int)w;
                                    else if (w is byte[] && ((byte[])w).Length >= 4) bytes = BitConverter.ToUInt32((byte[])w, 0);
                                }
                                best = Math.Max(best, bytes / (1024 * 1024));
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception e) { Log.Write("gpu memory: " + e.Message); }
            return best;
        }
    }

    static class Shortcuts
    {
        const string Name = Util.ProductName + ".lnk";

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, uint flags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        static IEnumerable<string> Places()
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name);
        }

        public static void Create(string target)
        {
            string exe = Path.Combine(target, Util.LauncherExe);
            foreach (string lnk in Places()) Write(lnk, exe, target);
        }

        public static void CreateInGame(string target, string game)
        {
            try { Write(Path.Combine(game, Name), Path.Combine(target, Util.LauncherExe), target); }
            catch (Exception e) { Log.Write("shortcut in the game folder: " + e.Message); }
        }

        public static void RemoveFromGame(string target, string game)
        {
            try
            {
                if (String.IsNullOrEmpty(game)) return;
                string lnk = Path.Combine(game, Name);
                if (File.Exists(lnk) && String.Equals(TargetOf(lnk), Path.Combine(target, Util.LauncherExe), StringComparison.OrdinalIgnoreCase))
                { File.Delete(lnk); Log.Write("shortcut removed " + lnk); }
            }
            catch (Exception e) { Log.Write("shortcut in the game folder: " + e.Message); }
        }

        static void Write(string lnk, string exe, string target)
        {
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lnk));
                var link = (IShellLinkW)new ShellLink();
                try
                {
                    link.SetPath(exe);
                    link.SetWorkingDirectory(target);
                    link.SetIconLocation(exe, 0);
                    link.SetDescription("Play Dungeon Keeper 2 - 64 bits");
                    ((IPersistFile)link).Save(lnk, true);
                }
                finally { Marshal.ReleaseComObject(link); }
                Log.Write("shortcut " + lnk);
            }
        }

        static string TargetOf(string lnk)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(lnk, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                return sb.ToString();
            }
            catch { return ""; }
            finally { Marshal.ReleaseComObject(link); }
        }

        public static void Remove(string target)
        {
            string exe = Path.Combine(target, Util.LauncherExe);
            foreach (string lnk in Places())
            {
                if (!File.Exists(lnk)) continue;
                if (String.Equals(TargetOf(lnk), exe, StringComparison.OrdinalIgnoreCase)) { File.Delete(lnk); Log.Write("shortcut removed " + lnk); }
            }
        }
    }

    static class UninstallEntry
    {
        public static void Write(string target)
        {
            string exe = Path.Combine(target, Util.LauncherExe);
            using (var k = Registry.CurrentUser.CreateSubKey(Util.UninstallKey))
            {
                k.SetValue("DisplayName", Util.ProductName);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("DisplayVersion", Program.Version);
                k.SetValue("Publisher", "DK2-64 community port");
                k.SetValue("InstallLocation", target);
                k.SetValue("UninstallString", Util.Quote(exe) + " --uninstall");
                k.SetValue("QuietUninstallString", Util.Quote(exe) + " --uninstall --silent");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                long kb = 0;
                try { foreach (var f in new DirectoryInfo(target).GetFiles("*", SearchOption.AllDirectories)) kb += f.Length / 1024; } catch { }
                k.SetValue("EstimatedSize", (int)Math.Min(kb, Int32.MaxValue), RegistryValueKind.DWord);
            }
            Log.Write("uninstall entry HKCU\\" + Util.UninstallKey);
        }

        public static string InstalledLocation()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Util.UninstallKey))
                    return k == null ? null : k.GetValue("InstallLocation") as string;
            }
            catch { return null; }
        }

        public static void Remove(string target)
        {
            string at = InstalledLocation();
            if (at == null) return;
            if (!String.Equals(Path.GetFullPath(at).TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)) { Log.Write("uninstall entry points elsewhere, kept"); return; }
            Registry.CurrentUser.DeleteSubKeyTree(Util.UninstallKey, false);
            Log.Write("uninstall entry removed");
        }
    }
}
