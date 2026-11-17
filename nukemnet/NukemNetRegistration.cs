using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Dk264
{
    public static class NukemNetRegistration
    {
        internal const string GameId = "dk2-remaster-64";
        internal const string ExecId = "native";
        internal const string GamedefFileName = GameId + ".js";
        internal const string Marker = "DK2-64-NUKEMNET-GAMEDEF";
        internal const string StateDirName = "dk2-64-nukemnet";

        public static bool IsNukemNetPresent()
        {
            try { return FindUserFolders(false).Count > 0; }
            catch { return false; }
        }

        public static string Register(string gameRoot)
        {
            try
            {
                if (string.IsNullOrEmpty(gameRoot)) return "NukemNet: not registered (no game folder).";
                gameRoot = Path.GetFullPath(gameRoot).TrimEnd('\\');
                if (!File.Exists(Path.Combine(gameRoot, "DK2-64", "DK2-64-direct.exe")))
                    return "NukemNet: not registered (DK2-64 is not installed in " + gameRoot + ").";
                List<string> users = FindUserFolders(true);
                if (users.Count == 0) return "NukemNet not found: nothing to register.";
                int ok = 0, changed = 0;
                var problems = new List<string>();
                foreach (string user in users)
                {
                    bool c;
                    string err = RegisterInto(user, gameRoot, out c);
                    if (err == null) { ok++; if (c) changed++; }
                    else problems.Add(err);
                }
                string s;
                if (ok == 0) s = "NukemNet: registration failed (" + string.Join("; ", problems.ToArray()) + ").";
                else if (changed == 0) s = "NukemNet: DK2-64 already registered.";
                else s = "NukemNet: DK2-64 registered" + (ok > 1 ? " in " + ok + " NukemNet folders" : "") + ".";
                if (ok > 0 && problems.Count > 0) s += " Some folders failed: " + string.Join("; ", problems.ToArray()) + ".";
                if (changed > 0 && IsNukemNetRunning()) s += " Restart NukemNet to see it.";
                return s;
            }
            catch (Exception e)
            {
                return "NukemNet: registration failed (" + e.Message + ").";
            }
        }

        internal const string HostShortcutId = "d264d264d264d264d264d264d264d264";

        public static string OpenHost(string gameRoot, out bool found)
        {
            found = false;
            try
            {
                List<string> exes = FindNukemNetExes();
                if (exes.Count == 0) return "NukemNet was not found on this PC. Download it from nukemnet.com, start it once, then click NUKEMNET again.";
                found = true;
                bool wasRunning = IsNukemNetRunning();
                string status = Register(gameRoot);
                if (wasRunning && status.IndexOf("Restart NukemNet", StringComparison.Ordinal) >= 0)
                    return "DK2-64 was just added to NukemNet. Close NukemNet, then click NUKEMNET again.";
                if (status.IndexOf("failed", StringComparison.Ordinal) >= 0 || status.IndexOf("not registered", StringComparison.Ordinal) >= 0) return status;
                string exe = exes[0];
                string dir = Path.GetDirectoryName(exe);
                string user = Path.Combine(dir, "user");
                if (!Directory.Exists(user) && !CanWrite(dir))
                    user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NukemNet", "user");
                string shortcuts = Path.Combine(user, "host-shortcuts");
                Directory.CreateDirectory(shortcuts);
                File.WriteAllText(Path.Combine(shortcuts, HostShortcutId + ".json"),
                    "{ \"game\": \"" + GameId + "\", \"exec\": \"" + ExecId + "\", \"mode\": \"multiplayer\", \"args\": [], \"hideRoom\": false, \"ipv6Only\": false }",
                    new System.Text.UTF8Encoding(false));
                var psi = new ProcessStartInfo(exe, "\"nukemnet://host/" + HostShortcutId + "\"") { UseShellExecute = false, WorkingDirectory = dir };
                using (Process.Start(psi)) { }
                return "NukemNet is opening on Host Game with DK2-64 selected. Create the room, wait for your friends, then press Start Game.";
            }
            catch (Exception e)
            {
                return "NukemNet could not be opened (" + e.Message + ").";
            }
        }

        public static void Unregister(string gameRoot)
        {
            try
            {
                string root = string.IsNullOrEmpty(gameRoot) ? null : Path.GetFullPath(gameRoot).TrimEnd('\\');
                foreach (string user in FindUserFolders(false))
                {
                    try { UnregisterFrom(user, root); }
                    catch { }
                }
            }
            catch { }
        }

        internal static string RegisterInto(string userDir, string gameRoot, out bool changed)
        {
            changed = false;
            try
            {
                string stateDir = Path.Combine(userDir, StateDirName);
                string gamedefs = Path.Combine(userDir, "gamedefs");
                string defPath = Path.Combine(gamedefs, GamedefFileName);
                string settingsPath = Path.Combine(userDir, "Settings.json");
                string statePath = Path.Combine(stateDir, "state.txt");

                if (!File.Exists(statePath))
                {
                    Directory.CreateDirectory(stateDir);
                    var st = new Dictionary<string, string>();
                    st["version"] = "1";
                    st["firstRoot"] = gameRoot;
                    bool hadDef = File.Exists(defPath);
                    st["hadGamedef"] = hadDef && !FileHasMarker(defPath) ? "1" : "0";
                    if (st["hadGamedef"] == "1") File.Copy(defPath, Path.Combine(stateDir, "previous-" + GamedefFileName), true);
                    st["hadGamedefsDir"] = Directory.Exists(gamedefs) ? "1" : "0";
                    bool hadSettings = File.Exists(settingsPath);
                    st["hadSettings"] = hadSettings ? "1" : "0";
                    if (hadSettings)
                    {
                        File.Copy(settingsPath, Path.Combine(stateDir, "Settings.json.before-dk2-64"), true);
                        string text = ReadText(settingsPath);
                        Json.Node rootNode = TryParse(text);
                        if (rootNode != null && rootNode.Kind == Json.Kind.Object)
                        {
                            Json.Node games = rootNode.Get("games");
                            Json.Node game = games != null && games.Kind == Json.Kind.Object ? games.Get(GameId) : null;
                            Json.Node exec = game != null && game.Kind == Json.Kind.Object ? game.Get(ExecId) : null;
                            Json.Node path = exec != null && exec.Kind == Json.Kind.Object ? exec.Get("path") : null;
                            st["hadGames"] = games != null ? "1" : "0";
                            st["hadGame"] = game != null ? "1" : "0";
                            st["hadExec"] = exec != null ? "1" : "0";
                            st["previousPath"] = path != null ? text.Substring(path.Start, path.End - path.Start) : "";
                        }
                    }
                    WriteState(statePath, st);
                    changed = true;
                }

                string def = GamedefSource();
                Directory.CreateDirectory(gamedefs);
                if (!File.Exists(defPath) || ReadText(defPath) != def)
                {
                    WriteAtomic(defPath, def, false);
                    changed = true;
                }

                string original = File.Exists(settingsPath) ? ReadText(settingsPath) : null;
                bool bom = File.Exists(settingsPath) && HasBom(settingsPath);
                string updated;
                string err = SetGamePath(original, gameRoot, out updated);
                if (err != null) return userDir + ": " + err;
                if (updated != original)
                {
                    WriteAtomic(settingsPath, updated, bom);
                    changed = true;
                }
                return null;
            }
            catch (Exception e)
            {
                return userDir + ": " + e.Message;
            }
        }

        internal static void UnregisterFrom(string userDir, string gameRoot)
        {
            string stateDir = Path.Combine(userDir, StateDirName);
            string statePath = Path.Combine(stateDir, "state.txt");
            string defPath = Path.Combine(userDir, "gamedefs", GamedefFileName);
            string settingsPath = Path.Combine(userDir, "Settings.json");
            bool ours = File.Exists(statePath) || FileHasMarker(defPath);
            if (!ours) return;

            Dictionary<string, string> st = File.Exists(statePath) ? ReadState(statePath) : new Dictionary<string, string>();

            if (File.Exists(settingsPath))
            {
                bool bom = HasBom(settingsPath);
                string text = ReadText(settingsPath);
                Json.Node root = TryParse(text);
                if (root != null && root.Kind == Json.Kind.Object)
                {
                    string current = CurrentPath(root);
                    if (gameRoot != null && current != null && !SamePath(current, gameRoot)) return;
                    string updated = text;
                    string prev = Get(st, "previousPath");
                    if (Get(st, "hadExec") == "1")
                        updated = prev.Length > 0 ? SetRawPathValue(text, prev)
                                                  : RemoveMember(text, new[] { "games", GameId, ExecId }, "path");
                    else if (Get(st, "hadGame") == "1")
                        updated = RemoveMember(text, new[] { "games", GameId }, ExecId);
                    else
                    {
                        updated = RemoveMember(text, new[] { "games" }, GameId);
                        if (Get(st, "hadGames") != "1")
                        {
                            Json.Node r2 = TryParse(updated);
                            Json.Node g2 = r2 == null ? null : r2.Get("games");
                            if (g2 != null && g2.Kind == Json.Kind.Object && g2.Members.Count == 0)
                                updated = RemoveMember(updated, new string[0], "games");
                        }
                    }
                    Json.Node check = TryParse(updated);
                    if (check != null)
                    {
                        if (Get(st, "hadSettings") == "0" && check.Kind == Json.Kind.Object && check.Members.Count == 0)
                            DeleteQuiet(settingsPath);
                        else if (updated != text)
                            WriteAtomic(settingsPath, updated, bom);
                    }
                }
            }

            string prevDef = Path.Combine(stateDir, "previous-" + GamedefFileName);
            if (File.Exists(prevDef)) File.Copy(prevDef, defPath, true);
            else if (FileHasMarker(defPath)) DeleteQuiet(defPath);
            string gamedefsDir = Path.Combine(userDir, "gamedefs");
            if (Get(st, "hadGamedefsDir") == "0" && Directory.Exists(gamedefsDir) &&
                Directory.GetFileSystemEntries(gamedefsDir).Length == 0)
            {
                try { Directory.Delete(gamedefsDir); } catch { }
            }
            try { Directory.Delete(stateDir, true); } catch { }
        }

        internal static string SetGamePath(string text, string gameRoot, out string updated)
        {
            updated = text;
            string value = Json.Quote(gameRoot);
            if (text == null || text.Trim().Length == 0)
            {

                updated = "{\n  \"games\": {\n    \"" + GameId + "\": {\n      \"" + ExecId + "\": {\n        \"path\": " + value +
                          "\n      }\n    }\n  }\n}";
                return null;
            }
            Json.Node root = TryParse(text);
            if (root == null) return "Settings.json is not valid JSON, left unchanged";
            if (root.Kind != Json.Kind.Object) return "Settings.json is not a JSON object, left unchanged";

            string[] keys = { "games", GameId, ExecId, "path" };
            Json.Node node = root;
            for (int depth = 0; depth < keys.Length; depth++)
            {
                Json.Node child = node.Get(keys[depth]);
                if (child == null)
                {

                    var sub = new List<string>();
                    for (int k = depth + 1; k < keys.Length; k++) sub.Add(keys[k]);
                    updated = InsertMember(text, node, keys[depth], sub, value);
                    return TryParse(updated) == null ? Fail(text, out updated) : null;
                }
                if (depth < keys.Length - 1 && child.Kind != Json.Kind.Object)
                    return "Settings.json: \"" + keys[depth] + "\" is not an object, left unchanged";
                node = child;
            }

            if (text.Substring(node.Start, node.End - node.Start) == value) return null;
            updated = text.Substring(0, node.Start) + value + text.Substring(node.End);
            return TryParse(updated) == null ? Fail(text, out updated) : null;
        }

        static string Fail(string text, out string updated)
        {
            updated = text;
            return "internal edit error, Settings.json left unchanged";
        }

        static string SetRawPathValue(string text, string rawValue)
        {
            Json.Node root = TryParse(text);
            Json.Node n = root;
            foreach (string k in new[] { "games", GameId, ExecId, "path" })
            {
                n = n != null && n.Kind == Json.Kind.Object ? n.Get(k) : null;
            }
            if (n == null) return text;
            return text.Substring(0, n.Start) + rawValue + text.Substring(n.End);
        }

        static string CurrentPath(Json.Node root)
        {
            Json.Node n = root;
            foreach (string k in new[] { "games", GameId, ExecId, "path" })
                n = n != null && n.Kind == Json.Kind.Object ? n.Get(k) : null;
            return n != null && n.Kind == Json.Kind.String ? n.StringValue : null;
        }

        static string InsertMember(string text, Json.Node obj, string key, List<string> sub, string leafValue)
        {
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            bool multiLine;
            string memberIndent, closeIndent;
            Layout(text, obj, out multiLine, out memberIndent, out closeIndent);
            string unit = IndentUnit(text);

            var sb = new StringBuilder();
            sb.Append(Json.Quote(key)).Append(multiLine ? ": " : ":");
            AppendNested(sb, sub, 0, leafValue, multiLine, memberIndent, unit, nl);
            string member = sb.ToString();

            if (obj.Members.Count > 0)
            {
                int at = obj.Members[obj.Members.Count - 1].Value.End;
                string ins = "," + (multiLine ? nl + memberIndent : "") + member;
                return text.Substring(0, at) + ins + text.Substring(at);
            }

            int open = obj.Start + 1, close = obj.End - 1;
            string inner = multiLine ? nl + memberIndent + member + nl + closeIndent : member;
            return text.Substring(0, open) + inner + text.Substring(close);
        }

        static void AppendNested(StringBuilder sb, List<string> keys, int i, string leaf, bool ml, string indent, string unit, string nl)
        {
            if (i >= keys.Count) { sb.Append(leaf); return; }
            string inner = indent + unit;
            sb.Append('{');
            if (ml) sb.Append(nl).Append(inner);
            sb.Append(Json.Quote(keys[i])).Append(ml ? ": " : ":");
            AppendNested(sb, keys, i + 1, leaf, ml, inner, unit, nl);
            if (ml) sb.Append(nl).Append(indent);
            sb.Append('}');
        }

        static void Layout(string text, Json.Node obj, out bool multiLine, out string memberIndent, out string closeIndent)
        {
            closeIndent = LineIndent(text, obj.Start);
            if (obj.Members.Count > 0)
            {
                int keyStart = obj.Members[obj.Members.Count - 1].KeyStart;
                multiLine = text.IndexOf('\n', obj.Start, keyStart - obj.Start) >= 0;
                memberIndent = multiLine ? LineIndent(text, keyStart) : "";
                return;
            }

            multiLine = text.IndexOf('\n') >= 0;
            memberIndent = closeIndent + IndentUnit(text);
        }

        static string LineIndent(string text, int pos)
        {
            int ls = text.LastIndexOf('\n', Math.Max(0, pos - 1));
            ls = ls < 0 ? 0 : ls + 1;
            int e = ls;
            while (e < text.Length && (text[e] == ' ' || text[e] == '\t')) e++;
            return text.Substring(ls, e - ls);
        }

        static string IndentUnit(string text)
        {
            Json.Node root = TryParse(text);
            if (root != null && root.Kind == Json.Kind.Object && root.Members.Count > 0)
            {
                string ind = LineIndent(text, root.Members[0].KeyStart);
                if (ind.Length > 0 && text.IndexOf('\n', root.Start, root.Members[0].KeyStart - root.Start) >= 0) return ind;
            }
            return "  ";
        }

        internal static string RemoveMember(string text, string[] path, string key)
        {
            Json.Node obj = TryParse(text);
            foreach (string k in path)
                obj = obj != null && obj.Kind == Json.Kind.Object ? obj.Get(k) : null;
            if (obj == null || obj.Kind != Json.Kind.Object) return text;
            int idx = -1;
            for (int i = 0; i < obj.Members.Count; i++) if (obj.Members[i].Key == key) idx = i;
            if (idx < 0) return text;
            int from, to;
            if (obj.Members.Count == 1) { from = obj.Start + 1; to = obj.End - 1; }
            else if (idx > 0) { from = obj.Members[idx - 1].Value.End; to = obj.Members[idx].Value.End; }
            else { from = obj.Members[0].KeyStart; to = obj.Members[1].KeyStart; }
            return text.Substring(0, from) + text.Substring(to);
        }

        internal static List<string> FindUserFolders(bool create)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string appdataUser = null;
            try
            {
                string appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (!string.IsNullOrEmpty(appdata)) appdataUser = Path.Combine(appdata, "NukemNet", "user");
            }
            catch { }
            if (appdataUser != null && Directory.Exists(appdataUser) && seen.Add(appdataUser)) result.Add(appdataUser);

            foreach (string exe in FindNukemNetExes())
            {
                string dir = Path.GetDirectoryName(exe);
                string user = Path.Combine(dir, "user");
                if (Directory.Exists(user)) { if (seen.Add(user)) result.Add(user); continue; }

                if (!create) { if (seen.Add(exe)) result.Add(user); continue; }
                string target = CanWrite(dir) ? user : appdataUser;
                if (target == null || !seen.Add(target)) continue;
                try { Directory.CreateDirectory(target); result.Add(target); } catch { }
            }

            if (!create) result.RemoveAll(u => !Directory.Exists(u) && !File.Exists(Path.Combine(Path.GetDirectoryName(u), "NukemNet.exe")));
            return result;
        }

        internal static List<string> FindNukemNetExes()
        {
            var found = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = delegate(string p)
            {
                try
                {
                    if (string.IsNullOrEmpty(p)) return;
                    p = p.Trim().Trim('"');
                    if (Directory.Exists(p)) p = Path.Combine(p, "NukemNet.exe");
                    if (!string.Equals(Path.GetFileName(p), "NukemNet.exe", StringComparison.OrdinalIgnoreCase)) return;
                    if (!File.Exists(p) || !Directory.Exists(Path.Combine(Path.GetDirectoryName(p), "resources"))) return;
                    p = Path.GetFullPath(p);
                    if (seen.Add(p)) found.Add(p);
                }
                catch { }
            };

            try
            {
                foreach (Process pr in Process.GetProcessesByName("NukemNet"))
                {
                    try { add(ProcessPath(pr.Id)); } catch { }
                    pr.Dispose();
                }
            }
            catch { }

            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                add(FirstToken(RegValue(hive, @"Software\Classes\nukemnet\shell\open\command", "")));

            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, view))
                        using (RegistryKey un = bk.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        {
                            if (un == null) continue;
                            foreach (string name in un.GetSubKeyNames())
                            {
                                using (RegistryKey k = un.OpenSubKey(name))
                                {
                                    if (k == null) continue;
                                    string dn = k.GetValue("DisplayName") as string;
                                    if (dn == null || dn.IndexOf("NukemNet", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                    add(k.GetValue("InstallLocation") as string);
                                    string icon = k.GetValue("DisplayIcon") as string;
                                    if (icon != null) add(icon.Split(',')[0]);
                                    string us = FirstToken(k.GetValue("UninstallString") as string);
                                    if (us != null) { try { add(Path.GetDirectoryName(us)); } catch { } }
                                }
                            }
                        }
                    }
                    catch { }
                }

            foreach (Environment.SpecialFolder sf in new[] {
                Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu,
                Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
            {
                string dir;
                try { dir = Environment.GetFolderPath(sf); } catch { continue; }
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                foreach (string lnk in SafeFiles(dir, "*.lnk", sf == Environment.SpecialFolder.StartMenu || sf == Environment.SpecialFolder.CommonStartMenu ? 4 : 1))
                    if (Path.GetFileName(lnk).IndexOf("nukem", StringComparison.OrdinalIgnoreCase) >= 0) add(ShortcutTarget(lnk));
            }

            var sw = Stopwatch.StartNew();
            var roots = new List<KeyValuePair<string, int>>();
            string profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (!string.IsNullOrEmpty(profile))
                foreach (string sub in new[] { "Downloads", "Desktop", "Documents", "Games" })
                    roots.Add(new KeyValuePair<string, int>(Path.Combine(profile, sub), 4));
            string local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (!string.IsNullOrEmpty(local))
            {
                roots.Add(new KeyValuePair<string, int>(Path.Combine(local, "Programs"), 3));
                roots.Add(new KeyValuePair<string, int>(local, 1));
            }
            foreach (string pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramFiles(x86)") })
                if (!string.IsNullOrEmpty(pf)) roots.Add(new KeyValuePair<string, int>(pf, 2));
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                    if (d.DriveType == DriveType.Fixed && d.IsReady) roots.Add(new KeyValuePair<string, int>(d.RootDirectory.FullName, 3));
            }
            catch { }
            foreach (var r in roots)
            {
                if (sw.ElapsedMilliseconds > 4000) break;
                foreach (string f in SafeFiles(r.Key, "NukemNet.exe", r.Value, sw, 4000)) add(f);
            }
            return found;
        }

        static IEnumerable<string> SafeFiles(string dir, string pattern, int depth)
        {
            return SafeFiles(dir, pattern, depth, null, 0);
        }

        static readonly string[] SkipDirs = { "Windows", "$Recycle.Bin", "System Volume Information", "node_modules", "WinSxS",
                                              "ProgramData", "Recovery", "PerfLogs", ".git", "steamapps" };

        static IEnumerable<string> SafeFiles(string dir, string pattern, int depth, Stopwatch sw, long budgetMs)
        {
            var list = new List<string>();
            var stack = new Stack<KeyValuePair<string, int>>();
            stack.Push(new KeyValuePair<string, int>(dir, depth));
            while (stack.Count > 0)
            {
                if (sw != null && sw.ElapsedMilliseconds > budgetMs) break;
                var cur = stack.Pop();
                try
                {
                    if (!Directory.Exists(cur.Key)) continue;
                    list.AddRange(Directory.GetFiles(cur.Key, pattern));
                    if (cur.Value <= 0) continue;
                    foreach (string sub in Directory.GetDirectories(cur.Key))
                    {
                        try
                        {
                            var di = new DirectoryInfo(sub);
                            if ((di.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                            if (Array.IndexOf(SkipDirs, di.Name) >= 0) continue;
                            stack.Push(new KeyValuePair<string, int>(sub, cur.Value - 1));
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return list;
        }

        static string ShortcutTarget(string lnk)
        {
            object shell = null, sc = null;
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return null;
                shell = Activator.CreateInstance(t);
                sc = t.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                return sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null) as string;
            }
            catch { return null; }
            finally
            {
                if (sc != null && Marshal.IsComObject(sc)) Marshal.ReleaseComObject(sc);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
            }
        }

        static string RegValue(RegistryHive hive, string key, string name)
        {
            try
            {
                using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Default))
                using (RegistryKey k = bk.OpenSubKey(key))
                    return k == null ? null : k.GetValue(name) as string;
            }
            catch { return null; }
        }

        static string FirstToken(string cmd)
        {
            if (string.IsNullOrEmpty(cmd)) return null;
            cmd = cmd.Trim();
            if (cmd.StartsWith("\""))
            {
                int e = cmd.IndexOf('"', 1);
                return e > 1 ? cmd.Substring(1, e - 1) : null;
            }
            int sp = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return sp > 0 ? cmd.Substring(0, sp + 4) : cmd;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        static string ProcessPath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 , false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        internal static bool IsNukemNetRunning()
        {
            try
            {
                Process[] p = Process.GetProcessesByName("NukemNet");
                bool any = p.Length > 0;
                foreach (Process x in p) x.Dispose();
                return any;
            }
            catch { return false; }
        }

        static bool CanWrite(string dir)
        {
            string chk = Path.Combine(dir, "__chkWriteAccessDir__");
            try
            {
                Directory.CreateDirectory(chk);
                Directory.Delete(chk);
                return true;
            }
            catch
            {
                try { Directory.Delete(chk); } catch { }
                return false;
            }
        }

        static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        static string ReadText(string path)
        {
            byte[] b = File.ReadAllBytes(path);
            int off = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;
            return Utf8NoBom.GetString(b, off, b.Length - off);
        }

        static bool HasBom(string path)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var b = new byte[3];
                return f.Read(b, 0, 3) == 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
            }
        }

        static void WriteAtomic(string path, string text, bool bom)
        {
            string tmp = path + ".dk2-64.tmp";
            byte[] body = Utf8NoBom.GetBytes(text);
            Exception last = null;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        if (bom) f.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
                        f.Write(body, 0, body.Length);
                        f.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(tmp, path, null, true);
                    else File.Move(tmp, path);
                    return;
                }
                catch (IOException e) { last = e; System.Threading.Thread.Sleep(150); }
                catch (UnauthorizedAccessException e) { last = e; System.Threading.Thread.Sleep(150); }
            }
            DeleteQuiet(tmp);
            throw new IOException("could not write " + Path.GetFileName(path) + " (" + (last == null ? "busy" : last.Message) + ")");
        }

        static void DeleteQuiet(string p)
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }

        static bool FileHasMarker(string path)
        {
            try { return File.Exists(path) && ReadText(path).Contains(Marker); }
            catch { return false; }
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static void WriteState(string path, Dictionary<string, string> st)
        {
            var sb = new StringBuilder();
            foreach (var kv in st) sb.Append(kv.Key).Append('=').Append(Json.Quote(kv.Value)).Append('\n');
            File.WriteAllText(path, sb.ToString(), Utf8NoBom);
        }

        static Dictionary<string, string> ReadState(string path)
        {
            var d = new Dictionary<string, string>();
            foreach (string line in File.ReadAllLines(path, Utf8NoBom))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                Json.Node n = TryParse(line.Substring(eq + 1));
                if (n != null && n.Kind == Json.Kind.String) d[line.Substring(0, eq)] = n.StringValue;
            }
            return d;
        }

        static string Get(Dictionary<string, string> d, string k)
        {
            string v;
            return d.TryGetValue(k, out v) ? v : "";
        }

        static Json.Node TryParse(string text)
        {
            try { return Json.Parse(text); }
            catch { return null; }
        }

        internal static class Json
        {
            internal enum Kind { Object, Array, String, Number, Literal }

            internal sealed class Member
            {
                public string Key;
                public int KeyStart;
                public Node Value;
            }

            internal sealed class Node
            {
                public Kind Kind;
                public int Start, End;
                public string StringValue;
                public List<Member> Members = new List<Member>();
                public Node Get(string key)
                {
                    Node found = null;
                    foreach (Member m in Members) if (m.Key == key) found = m.Value;
                    return found;
                }
            }

            internal static Node Parse(string s)
            {
                int i = 0;
                Ws(s, ref i);
                Node n = Value(s, ref i, 0);
                Ws(s, ref i);
                if (i != s.Length) throw new FormatException("trailing data at " + i);
                return n;
            }

            static void Ws(string s, ref int i)
            {
                while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
            }

            static Node Value(string s, ref int i, int depth)
            {
                if (depth > 200) throw new FormatException("too deep");
                if (i >= s.Length) throw new FormatException("unexpected end");
                char c = s[i];
                var n = new Node { Start = i };
                if (c == '{')
                {
                    n.Kind = Kind.Object;
                    i++;
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == '}') { i++; n.End = i; return n; }
                    while (true)
                    {
                        Ws(s, ref i);
                        if (i >= s.Length || s[i] != '"') throw new FormatException("key expected at " + i);
                        var m = new Member { KeyStart = i };
                        m.Key = Str(s, ref i);
                        Ws(s, ref i);
                        if (i >= s.Length || s[i] != ':') throw new FormatException(": expected at " + i);
                        i++;
                        Ws(s, ref i);
                        m.Value = Value(s, ref i, depth + 1);
                        n.Members.Add(m);
                        Ws(s, ref i);
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        if (i < s.Length && s[i] == '}') { i++; break; }
                        throw new FormatException(", or } expected at " + i);
                    }
                }
                else if (c == '[')
                {
                    n.Kind = Kind.Array;
                    i++;
                    Ws(s, ref i);
                    if (i < s.Length && s[i] == ']') { i++; n.End = i; return n; }
                    while (true)
                    {
                        Ws(s, ref i);
                        Value(s, ref i, depth + 1);
                        Ws(s, ref i);
                        if (i < s.Length && s[i] == ',') { i++; continue; }
                        if (i < s.Length && s[i] == ']') { i++; break; }
                        throw new FormatException(", or ] expected at " + i);
                    }
                }
                else if (c == '"') { n.Kind = Kind.String; n.StringValue = Str(s, ref i); }
                else if (c == '-' || (c >= '0' && c <= '9'))
                {
                    n.Kind = Kind.Number;
                    int st = i;
                    if (s[i] == '-') i++;
                    if (i < s.Length && s[i] == '0') i++;
                    else { int d0 = i; while (i < s.Length && char.IsDigit(s[i])) i++; if (i == d0) throw new FormatException("number"); }
                    if (i < s.Length && s[i] == '.') { i++; int d1 = i; while (i < s.Length && char.IsDigit(s[i])) i++; if (i == d1) throw new FormatException("number"); }
                    if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                    {
                        i++;
                        if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                        int d2 = i; while (i < s.Length && char.IsDigit(s[i])) i++; if (i == d2) throw new FormatException("number");
                    }
                    if (i == st) throw new FormatException("number");
                }
                else
                {
                    n.Kind = Kind.Literal;
                    foreach (string lit in new[] { "true", "false", "null" })
                        if (string.CompareOrdinal(s, i, lit, 0, lit.Length) == 0) { i += lit.Length; n.End = i; return n; }
                    throw new FormatException("unexpected '" + c + "' at " + i);
                }
                n.End = i;
                return n;
            }

            static string Str(string s, ref int i)
            {
                var sb = new StringBuilder();
                i++;
                while (true)
                {
                    if (i >= s.Length) throw new FormatException("unterminated string");
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new FormatException("control character in string");
                    if (c != '\\') { sb.Append(c); continue; }
                    if (i >= s.Length) throw new FormatException("bad escape");
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new FormatException("bad \\u");
                            sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                            i += 4;
                            break;
                        default: throw new FormatException("bad escape");
                    }
                }
            }

            internal static string Quote(string v)
            {
                var sb = new StringBuilder("\"");
                foreach (char c in v)
                {
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                            else sb.Append(c);
                            break;
                    }
                }
                return sb.Append('"').ToString();
            }
        }

        internal static string GamedefSource()
        {
            return
@"// " + Marker + @" v1 - written by the DK2-64 setup; removed by its uninstaller. Do not edit (it is rewritten).
'use strict';
const fs = require('fs');
const path = require('path');
const ENGINE_PORT = 7575;   // DK2-64 (Flame BullfrogNET) host port, inside the host PC only
const PACKS = [['0', 'Original'], ['hd_textures', 'HD 512'], ['hd_textures_1024', 'HD 1024'], ['hd_textures_2048', 'HD 2048']];

function isGame(dir) {
    try {
        return fs.existsSync(path.join(dir, 'DKII-DX.exe')) && fs.existsSync(path.join(dir, 'DK2-64', 'DK2-64-direct.exe'));
    } catch (e) { return false; }
}

// The folder picked in NukemNet may be the game folder, its DK2-64 subfolder, or a parent holding one install.
function gameDir(dir) {
    try {
        if (typeof dir !== 'string' || !dir) return null;
        const selected = path.resolve(dir);
        if (isGame(selected)) return selected;
        const parent = path.dirname(selected);
        if (path.basename(selected).toLowerCase() === 'dk2-64' && isGame(parent)) return parent;
        const subs = fs.readdirSync(selected, {withFileTypes: true})
            .filter(e => e.isDirectory() && isGame(path.join(selected, e.name)));
        return subs.length === 1 ? path.join(selected, subs[0].name) : null;
    } catch (e) { return null; }
}

function gameFile(relative) {
    return ctx => {
        const dir = gameDir(ctx && ctx.GameDir);
        return dir ? path.relative(ctx.GameDir, path.join(dir, relative)) : relative;
    };
}

function packChoices(dir) {
    const root = gameDir(dir);
    return PACKS.filter(p => p[0] === '0' || (root && fs.existsSync(path.join(root, 'flame', p[0]))))
        .map(p => ({value: p[0], label: p[1]}));
}

function playerName(ctx) {
    return String((ctx && ctx.MyName) || 'Keeper').replace(/[^A-Za-z0-9_.-]/g, '').slice(0, 9) || 'Keeper';
}

// host[:port] for the client side; IPv6 literals are bracketed (DK2NukemNet.exe reports them as unsupported).
// Public addresses of the room's players (host side): the bridge lets only them reach the game.
function roomPeers(ctx) {
    const list = ((ctx && ctx.GameRoom && ctx.GameRoom.PlayersIpAndPorts) || {});
    const ips = Object.keys(list).map(k => list[k] && list[k].ip).filter(ip => typeof ip === 'string' && ip.length > 0);
    return ips.length ? ips.join(',') : 'none';
}

function hostRoute(ctx) {
    const room = (ctx && ctx.GameRoom) || {};
    let ip = String(room.DestIp || '').replace(/^::ffff:/i, '');
    if (ip.indexOf(':') >= 0) ip = '[' + ip + ']';
    return ip + ':' + (room.DestPort || 23513);
}

module.exports = function () {
    return {
        name: 'Dungeon Keeper 2 - 64 bits',
        executables: {
            native: {
                name: 'DK2-64 (native 64-bit)',
                maxPlayers: 4,
                midGameJoin: false,
                tips: {
                    html: 'Every player needs DK2-64. The game starts by itself: the host creates the DK2 game, ' +
                        'the others join it automatically.<br/>Works on LAN and over the internet through ' +
                        'NukemNet (direct, STUN or relay): only NukemNet\'s Game Port has to be reachable on the host, ' +
                        'like any other NukemNet game.'
                },
                files: {
                    main: { path: gameFile('DK2-64/DK2NukemNet.exe') },
                    helper: { path: gameFile('DK2-64/DK2Launcher.exe') },
                    engine: { path: gameFile('DK2-64/DK2-64-direct.exe') },
                    image: { path: gameFile('DKII-DX.exe') }
                },
                runnables: {
                    multiplayer: {
                        file: 'main',
                        files: ['helper', 'engine', 'image'],
                        // NukemNet first waits for its Game Port (bound at once by DK2NukemNet.exe), then for this:
                        // the DK2 game exists when the engine listens on UDP 7575 (HD textures can take a while).
                        waitForListenPortOnProto: 'udp',
                        waitForFunc: async ctx => {
                            const { execFile } = require('child_process');
                            const deadline = Date.now() + 30000;
                            while (Date.now() < deadline && !(ctx && ctx.proc && ctx.proc.exitCode != null)) {
                                const ready = await new Promise(resolve => {
                                    execFile('netstat.exe', ['-an', '-p', 'udp'], {windowsHide: true, timeout: 2500},
                                        (error, output) => resolve(!error && /^\s*UDP\s+\S+:7575\s/m.test(String(output))));
                                });
                                if (ready) return;
                                await new Promise(resolve => setTimeout(resolve, 250));
                            }
                        }
                    }
                },
                networking: { modes: ['cs'] },
                parameters: {
                    refresh: {
                        type: 'choice', modeSupport: ['multiplayer'], for: 'participant', syncOnly: true,
                        label: 'Display refresh / FPS limit',
                        value: ctx => ctx.value,
                        choices: [{label: '60 FPS (default)', value: '60'},
                            ...[75, 120, 144, 165, 240].map(r => ({label: r + ' FPS', value: String(r)})),
                            {label: 'Match display refresh', value: '0'}]
                    },
                    textures: {
                        type: 'choice', modeSupport: ['multiplayer'], for: 'participant', syncOnly: true,
                        label: 'Textures',
                        value: ctx => ctx.value,
                        choices: ctx => {
                            try {
                                const s = ctx && ctx.Settings && ctx.Settings.games && ctx.Settings.games['" + GameId + @"'];
                                return packChoices((ctx && ctx.GameDir) || (s && s.native && s.native.path));
                            } catch (e) { return [{value: '0', label: 'Original'}]; }
                        }
                    },
                    start: {
                        type: 'static', modeSupport: ['multiplayer'],
                        value: ['--dk2-64', '--game-dir', ctx => gameDir(ctx.GameDir) || ctx.GameDir, '--no-movies', '--no-overlay',
                            '--smooth', 'max', '--nukemnet-legacy',
                            '--nukemnet-fps', ctx => (ctx.GameRoom.Params && ctx.GameRoom.Params.refresh && ctx.GameRoom.Params.refresh[0]) || '60',
                            '--nukemnet-textures', ctx => (ctx.GameRoom.Params && ctx.GameRoom.Params.textures && ctx.GameRoom.Params.textures[0]) || '0',
                            '--name', ctx => playerName(ctx)]
                    },
                    host: {
                        type: 'static', modeSupport: ['multiplayer'], for: 'host-only-private',
                        value: ['--nn-host', ctx => String(ctx.GameRoom.MyPort || 23513), '--nn-peers', ctx => roomPeers(ctx), '--host', '--lan', '--no-firewall']
                    },
                    join: {
                        type: 'static', modeSupport: ['multiplayer'], for: 'client-only-private',
                        value: ['--nn-join', ctx => hostRoute(ctx)]
                    }
                },
                hostInfoOnLaunch: 'Wait in the DK2 lobby until every player appears, then start the match.',
                clientInfoOnLaunch: 'DK2-64 joins the host\'s game by itself.'
            }
        }
    };
};
";
        }
    }
}
