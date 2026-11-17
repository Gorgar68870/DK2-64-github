using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Dk264
{
    static class Firewall
    {
        const string RulePrefix = "DK2-64 multiplayer v2";

        public static string GameExe(string target) { return Path.GetFullPath(Path.Combine(target, @"DK2-64\DK2-64-direct.exe")); }
        public static string HelperExe(string target) { return Path.GetFullPath(Path.Combine(target, @"DK2-64\DK2Launcher.exe")); }

        public static string RuleName(string executable, string role)
        {
            string path = Path.GetFullPath(executable).ToUpperInvariant();
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return RulePrefix + " " + role + " " + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
        }

        static bool RuleExists(string name)
        {
            string output;
            return Util.Run("netsh", "advfirewall firewall show rule name=\"" + name + "\"", 15000, out output) == 0;
        }

        public static string NukemNetExe(string target) { return Path.GetFullPath(Path.Combine(target, @"DK2-64\DK2NukemNet.exe")); }

        static string[] RuleNames(string target)
        {
            return new[] { RuleName(GameExe(target), "game"), RuleName(HelperExe(target), "discovery"), RuleName(NukemNetExe(target), "nukemnet") };
        }

        public static bool Ready(string target)
        {
            foreach (string r in RuleNames(target)) if (!RuleExists(r)) return false;
            return true;
        }

        public static string Ensure(string target)
        {
            if (Ready(target)) return "already";
            int code;
            bool ok = Util.RunElevated(Util.SelfPath(), "--add-firewall --target " + Util.Quote(target)
                                       + (Log.FilePath != null ? " --log " + Util.Quote(Log.FilePath + ".firewall.log") : ""), out code);
            Log.Write("firewall request: exit " + code);
            return ok && Ready(target) ? "ok" : "refused";
        }

        public static int AddElevated(string target)
        {
            string output;
            if (!RuleExists(RuleName(GameExe(target), "game")) || !RuleExists(RuleName(HelperExe(target), "discovery")))
            {
                int code = Util.Run(HelperExe(target), "--firewall --game-dir " + Util.Quote(target), 60000, out output);
                Log.Write("helper --firewall exit " + code);
            }
            string nn = RuleName(NukemNetExe(target), "nukemnet");
            if (File.Exists(NukemNetExe(target)) && !RuleExists(nn))
            {
                int code = Util.Run("netsh", "advfirewall firewall add rule name=\"" + nn + "\" dir=in action=allow protocol=UDP program=\""
                                    + NukemNetExe(target) + "\" profile=any", 15000, out output);
                Log.Write("nukemnet rule: exit " + code + " " + output.Trim());
            }
            return Ready(target) ? 0 : 1;
        }

        public static void Remove(string target)
        {
            bool any = false;
            foreach (string r in RuleNames(target)) if (RuleExists(r)) any = true;
            if (!any) return;
            int code;
            Util.RunElevated(Util.SelfPath(), "--remove-firewall --target " + Util.Quote(target), out code);
            Log.Write("firewall rules removal: exit " + code);
        }

        public static int RemoveElevated(string target)
        {
            int failures = 0;
            foreach (var r in RuleNames(target))
            {
                if (!RuleExists(r)) continue;
                string output;
                if (Util.Run("netsh", "advfirewall firewall delete rule name=\"" + r + "\"", 15000, out output) != 0) failures++;
            }
            return failures == 0 ? 0 : 1;
        }

        public static string RuleList(string target) { return String.Join(" | ", RuleNames(target)); }
    }

    sealed class NetworkHealth
    {
        public bool FirewallMissing;
        public bool FirewallRefusedAtInstall;
        public string ZeroTierProblem;
        public string NetworkId;
        public bool Hosting;

        public bool HasProblem { get { return FirewallMissing || ZeroTierProblem != null; } }

        public string Sentence()
        {
            if (ZeroTierProblem != null) return ZeroTierProblem;
            if (FirewallMissing)
                return FirewallRefusedAtInstall
                    ? "Windows Firewall may block multiplayer because permission was not given; click Fix connection to allow it."
                    : "Windows Firewall may block multiplayer; click Fix connection to allow it.";
            return "";
        }
    }

    static class ZeroTierCheck
    {
        static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZeroTier", "One");

        public static bool Installed()
        {
            try { using (var sc = new System.ServiceProcess.ServiceController("ZeroTierOneService")) { var s = sc.Status; return true; } }
            catch { return false; }
        }

        public static string Setting(string target, string key)
        {
            try
            {
                string f = Path.Combine(target, "DK2Launcher.ini");
                if (!File.Exists(f)) return null;
                foreach (string raw in File.ReadAllLines(f))
                {
                    var m = Regex.Match(raw, @"^\s*" + Regex.Escape(key) + @"\s*=\s*([0-9a-fA-F]{16})\s*$");
                    if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
                }
            }
            catch { }
            return null;
        }

        public static bool Usable(IPAddress address, DuplicateAddressDetectionState state)
        {
            if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) return false;
            if (state == DuplicateAddressDetectionState.Invalid || state == DuplicateAddressDetectionState.Duplicate ||
                state == DuplicateAddressDetectionState.Tentative) return false;
            byte[] b = address.GetAddressBytes();
            return b[0] != 0 && !(b[0] == 169 && b[1] == 254) && b[0] < 224;
        }

        public static bool AdapterPresent(string nwid, out string address)
        {
            address = null;
            bool present = false;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if ((nic.Name + " " + nic.Description).IndexOf(nwid, StringComparison.OrdinalIgnoreCase) < 0) continue;
                present = true;
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                    if (Usable(a.Address, a.DuplicateAddressDetectionState)) { address = a.Address.ToString(); return true; }
            }
            return present;
        }

        public static NetworkHealth Diagnose(string target)
        {
            var h = new NetworkHealth();
            try
            {
                h.FirewallMissing = !Firewall.Ready(target);
                h.FirewallRefusedAtInstall = Ini.Read(Installer.StatePath(target), "Install", "Firewall", "") == "refused";

                string own = Setting(target, "zt_own"), join = Setting(target, "zt_join") ?? Setting(target, "zt_network");
                string last = Ini.Read(Installer.StatePath(target), "Multiplayer", "LastRole", "");
                h.Hosting = last == "host" ? own != null : join == null && own != null;
                h.NetworkId = h.Hosting ? own : join;
                if (h.NetworkId != null && Installed())
                {
                    string address;
                    bool present = AdapterPresent(h.NetworkId, out address);
                    if (address == null)
                        h.ZeroTierProblem = present
                            ? "The private multiplayer network has no address on this PC; click Fix connection to reconnect it."
                            : "This PC is not connected to the private multiplayer network any more; click Fix connection to reconnect it.";
                }
            }
            catch (Exception e) { Log.Write("diagnose: " + e.Message); }
            Log.Write("diagnose: firewall " + (h.FirewallMissing ? "missing" : "ok") + ", zerotier " + (h.ZeroTierProblem ?? "ok") + ", network " + (h.NetworkId ?? "none"));
            return h;
        }
    }

    static class Repair
    {
        internal static Dictionary<string, object> FindNetwork(string json, string code)
        {
            var list = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as object[];
            if (list == null) return null;
            foreach (object item in list)
            {
                var network = item as Dictionary<string, object>;
                object id;
                if (network != null && (network.TryGetValue("id", out id) || network.TryGetValue("nwid", out id)) &&
                    String.Equals(Convert.ToString(id), code, StringComparison.OrdinalIgnoreCase))
                    return network;
            }
            return null;
        }

        static List<string> Addresses(Dictionary<string, object> network)
        {
            var list = new List<string>();
            object raw;
            if (network.TryGetValue("assignedAddresses", out raw) && raw is object[])
                foreach (object a in (object[])raw)
                {
                    string s = Convert.ToString(a);
                    if (s.IndexOf(':') < 0) list.Add(s.Split('/')[0]);
                }
            return list;
        }

        internal static List<string> Conflicting(string json, string code)
        {
            var result = new List<string>();
            var mine = FindNetwork(json, code);
            var list = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(json) as object[];
            if (mine == null || list == null) return result;
            List<string> own = Addresses(mine);
            foreach (object item in list)
            {
                var network = item as Dictionary<string, object>;
                object id, name;
                if (network == null || network == mine) continue;
                if (!(network.TryGetValue("id", out id) || network.TryGetValue("nwid", out id))) continue;
                if (!network.TryGetValue("name", out name) || Convert.ToString(name) != "DK2") continue;
                foreach (string a in Addresses(network))
                    if (own.Contains(a)) { result.Add(Convert.ToString(id).ToLowerInvariant()); break; }
            }
            return result;
        }

        internal static string Execute(string cli, string arguments)
        {
            string output;
            int code = Util.Run(cli, arguments, 10000, out output);
            if (code == -1) throw new TimeoutException();
            if (code != 0) throw new InvalidOperationException("ZeroTier command failed.");
            return output;
        }

        internal static bool? ManagedSetting(string value)
        {
            value = value.Trim();
            if (value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (value == "0" || String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return null;
        }

        internal static string Rejoin(string cli, string code)
        {
            string[] keys = { "allowManaged", "allowGlobal", "allowDefault", "allowDNS" };
            var settings = new Dictionary<string, bool>();
            foreach (string key in keys)
            {
                bool? value = ManagedSetting(Execute(cli, "-q get " + code + " " + key));
                if (!value.HasValue) return "Could not read the network settings.";
                settings.Add(key, value.Value);
            }
            if (!settings["allowManaged"] || settings["allowGlobal"] || settings["allowDefault"] || settings["allowDNS"])
                return "This network has custom settings, so it was left alone.";
            bool rejoined = false;
            try { Execute(cli, "-q leave " + code); }
            finally
            {
                try
                {
                    Execute(cli, "-q join " + code);
                    for (int i = 0; i < 10 && !rejoined; i++)
                    {
                        if (FindNetwork(Execute(cli, "-q -j listnetworks"), code) != null) rejoined = true;
                        else Thread.Sleep(500);
                    }
                }
                catch (Exception) { }
                if (rejoined)
                    foreach (string key in keys)
                    {
                        try
                        {
                            if (ManagedSetting(Execute(cli, "-q get " + code + " " + key)) != settings[key])
                                Execute(cli, "-q set " + code + " " + key + " " + (settings[key] ? "true" : "false"));
                        }
                        catch (Exception) { }
                    }
            }
            return rejoined ? null : "ZeroTier could not reconnect to the network.";
        }

        public static int Run(string target, string resultFile)
        {
            var lines = new List<string>();
            bool ok = true;

            if (!Firewall.Ready(target))
            {
                bool fw = Firewall.AddElevated(target) == 0;
                Log.Write("repair: firewall ready " + fw);
                if (!fw) { ok = false; lines.Add("The firewall rules could not be added."); }
            }

            var h = ZeroTierCheck.Diagnose(target);
            if (h.NetworkId != null && h.ZeroTierProblem != null)
            {
                string cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    @"ZeroTier\One", Environment.Is64BitOperatingSystem ? "zerotier-one_x64.exe" : "zerotier-one_x86.exe");
                try
                {
                    if (!File.Exists(cli)) throw new FileNotFoundException("ZeroTier is not installed correctly.");
                    var network = FindNetwork(Execute(cli, "-q -j listnetworks"), h.NetworkId);
                    if (network == null) Execute(cli, "-q join " + h.NetworkId);
                    bool? managed = ManagedSetting(Execute(cli, "-q get " + h.NetworkId + " allowManaged"));
                    if (managed == false) Execute(cli, "-q set " + h.NetworkId + " allowManaged true");
                    string address;
                    ZeroTierCheck.AdapterPresent(h.NetworkId, out address);
                    if (address == null && network != null)
                    {
                        foreach (string other in Conflicting(Execute(cli, "-q -j listnetworks"), h.NetworkId))
                        {
                            Execute(cli, "-q leave " + other);
                            Log.Write("repair: left the other DK2 network " + other + " (same address)");
                        }
                        string failure = Rejoin(cli, h.NetworkId);
                        if (failure != null) { ok = false; lines.Add(failure); }
                    }
                    for (int i = 0; i < 60 && address == null; i++) { Thread.Sleep(500); ZeroTierCheck.AdapterPresent(h.NetworkId, out address); }
                    if (address == null)
                    {
                        ok = false;
                        lines.Add(h.Hosting ? "ZeroTier is still waiting for an address. Restart the PC, then try again."
                                            : "ZeroTier is still waiting for an address. Make sure the host's PC is on, then try again.");
                    }
                }
                catch (Exception e)
                {
                    ok = false;
                    Log.Write("repair zerotier: " + e);
                    lines.Add("ZeroTier did not answer. Restart the PC, then try again.");
                }
            }
            if (ok) lines.Insert(0, "Connection fixed. You can play online now.");
            try { if (!String.IsNullOrEmpty(resultFile)) File.WriteAllText(resultFile, String.Join(" ", lines.ToArray())); } catch { }
            Log.Write("repair: " + String.Join(" ", lines.ToArray()));
            return ok ? 0 : 1;
        }
    }

    static class Invitation
    {
        public static bool TryParse(string input, out string network, out string address)
        {
            network = null;
            address = "ask";
            string c = Regex.Replace(input ?? "", "\\s", "").ToLowerInvariant();
            if (c.Length == 0) return true;
            var invite = Regex.Match(c, "^([0-9a-f]{16})(?:@(.+))?$");
            if (invite.Success)
            {
                network = invite.Groups[1].Value;
                if (!invite.Groups[2].Success) { address = "auto"; return true; }
                c = invite.Groups[2].Value;
            }
            string[] parts = c.Split(':');
            IPAddress ip;
            int port = 0;
            if (parts.Length > 2 || !Regex.IsMatch(parts[0], @"^\d{1,3}(?:\.\d{1,3}){3}$") ||
                !IPAddress.TryParse(parts[0], out ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
                (parts.Length == 2 && (!Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)))
            {
                network = null; address = null;
                return false;
            }
            address = parts.Length == 2 ? ip + ":" + port.ToString(CultureInfo.InvariantCulture) : ip.ToString();
            return true;
        }
    }
}
