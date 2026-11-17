using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Dk264
{

    sealed class Options
    {
        readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "silent", "no-shortcuts", "no-firewall", "no-uninstall-entry", "no-nukemnet", "no-drive-scan", "uninstall",
            "delete-saves", "detect", "launcher", "setup", "repair-network", "remove-firewall", "uninstall-run",
            "no-pack", "help", "diagnose-network", "self-test", "auto", "add-firewall"
        };
        public readonly List<string> Raw = new List<string>();

        public Options(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                Raw.Add(a);
                if (!a.StartsWith("--", StringComparison.Ordinal)) continue;
                string key = a.Substring(2);
                if (!Flags.Contains(key) && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    values[key] = args[++i];
                else values[key] = "";
            }
        }

        public bool Has(string key) { return values.ContainsKey(key); }
        public string Get(string key) { string v; return values.TryGetValue(key, out v) ? v : null; }
        public string Get(string key, string fallback) { string v = Get(key); return String.IsNullOrEmpty(v) ? fallback : v; }
        public int GetInt(string key, int fallback)
        {
            int v; return Int32.TryParse(Get(key), out v) ? v : fallback;
        }
        public IEnumerable<string> Keys { get { return values.Keys; } }
    }

    static class Log
    {
        static string path;
        static readonly object gate = new object();

        public static void Open(string file)
        {
            if (String.IsNullOrEmpty(file)) return;
            try
            {
                path = Path.GetFullPath(file);
                string dir = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            }
            catch { path = null; }
        }

        public static string FilePath { get { return path; } }

        public static void Write(string line)
        {
            if (path == null) return;
            lock (gate)
            {
                try { File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff ") + line + Environment.NewLine, Encoding.UTF8); }
                catch { }
            }
        }
    }

    static class Ini
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern int GetPrivateProfileString(string s, string k, string d, StringBuilder r, int n, string f);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool WritePrivateProfileString(string s, string k, string v, string f);

        public static string Read(string file, string section, string key, string fallback)
        {
            var b = new StringBuilder(512);
            GetPrivateProfileString(section, key, fallback, b, b.Capacity, file);
            string v = b.ToString();
            int c = v.IndexOf(';');
            if (c >= 0) v = v.Substring(0, c);
            return v.Trim();
        }

        public static bool Has(string file, string section, string key)
        {
            const string marker = "\u0001missing\u0001";
            return Read(file, section, key, marker) != marker;
        }

        public static bool Write(string file, string section, string key, string value)
        {
            return WritePrivateProfileString(section, key, value, file);
        }

        public static List<KeyValuePair<string, KeyValuePair<string, string>>> Entries(string file)
        {
            var list = new List<KeyValuePair<string, KeyValuePair<string, string>>>();
            if (!File.Exists(file)) return list;
            string section = "";
            foreach (string raw in File.ReadAllLines(file))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string value = line.Substring(eq + 1);
                int c = value.IndexOf(';');
                if (c >= 0) value = value.Substring(0, c);
                list.Add(new KeyValuePair<string, KeyValuePair<string, string>>(section, new KeyValuePair<string, string>(key, value.Trim())));
            }
            return list;
        }

        public static int AddMissing(string target, string template)
        {
            int added = 0;
            foreach (var e in Entries(template))
            {
                if (Has(target, e.Key, e.Value.Key)) continue;
                Write(target, e.Key, e.Value.Key, e.Value.Value);
                added++;
            }
            return added;
        }
    }

    static class Util
    {
        public const string ProductName = "Dungeon Keeper 2 - 64 bits";
        public const string LauncherExe = "Dungeon Keeper 2 - 64 bits.exe";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DK2-64";

        public static string DefaultTarget()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", ProductName);
        }

        public static string SelfPath()
        {
            return Process.GetCurrentProcess().MainModule.FileName;
        }

        public static string SelfDir()
        {
            return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        }

        public static string Sha256(string file)
        {
            using (var s = File.OpenRead(file))
            using (var h = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "");
        }

        public static bool IsSameOrInside(string candidate, string parent)
        {
            string c = Path.GetFullPath(candidate).TrimEnd('\\', '/');
            string p = Path.GetFullPath(parent).TrimEnd('\\', '/');
            return String.Equals(c, p, StringComparison.OrdinalIgnoreCase)
                || c.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsDk264Install(string dir)
        {
            try
            {
                return File.Exists(Path.Combine(dir, @"DK2-64\DK2-64-direct.exe")) && File.Exists(Path.Combine(dir, "DKII-DX.exe"));
            }
            catch { return false; }
        }

        public static string Quote(string s) { return "\"" + s + "\""; }

        public static int Run(string file, string args, int timeoutMs, out string output)
        {
            var psi = new ProcessStartInfo(file, args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var p = new Process { StartInfo = psi })
            {
                var sb = new StringBuilder();
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    lock (sb) output = sb.ToString();
                    return -1;
                }
                p.WaitForExit();
                lock (sb) output = sb.ToString();
                return p.ExitCode;
            }
        }

        public static bool RunElevated(string file, string args, out int exitCode)
        {
            exitCode = -1;
            try
            {
                var psi = new ProcessStartInfo(file, args) { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    exitCode = p.ExitCode;
                    return exitCode == 0;
                }
            }
            catch (Exception e)
            {
                Log.Write("elevation refused or failed: " + e.Message);
                return false;
            }
        }
    }
}
