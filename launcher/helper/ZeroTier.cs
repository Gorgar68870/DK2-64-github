using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;

static class ZeroTier
{
    const string MsiUrl = "https://download.zerotier.com/dist/ZeroTier%20One.msi";
    const string Signer = "ZeroTier, Inc.";
    const string ServiceName = "ZeroTierOneService";
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ZeroTier", "One");

    public static string OwnNetwork(string gameDir) { return Setting(gameDir, "zt_own"); }

    public static string JoinCode(string gameDir) { return Setting(gameDir, "zt_join") ?? Setting(gameDir, "zt_network"); }

    public static void SaveJoinCode(string gameDir, string nwid) { SaveSetting(gameDir, "zt_join", nwid); }

    static string Ini(string gameDir) { return Path.Combine(gameDir, "DK2Launcher.ini"); }

    static string Setting(string gameDir, string key)
    {
        try
        {
            if (!File.Exists(Ini(gameDir))) return null;
            foreach (string raw in File.ReadAllLines(Ini(gameDir)))
            {
                string line = raw.Trim();
                if (!line.StartsWith(key + "=")) continue;
                string id = line.Substring(key.Length + 1).Trim().ToLowerInvariant();
                return id.Length == 16 ? id : null;
            }
        }
        catch (Exception e) { Launcher.Log("zt config: " + e.Message); }
        return null;
    }

    static void SaveSetting(string gameDir, string key, string value)
    {
        var lines = new List<string>();
        if (File.Exists(Ini(gameDir)))
            foreach (string raw in File.ReadAllLines(Ini(gameDir)))
                if (!raw.Trim().StartsWith(key + "=")) lines.Add(raw);
        lines.Add(key + "=" + value);
        File.WriteAllLines(Ini(gameDir), lines);
    }

    const string Rules = "["
        + "{\"type\":\"MATCH_ETHERTYPE\",\"not\":true,\"or\":false,\"etherType\":2048},"
        + "{\"type\":\"MATCH_ETHERTYPE\",\"not\":true,\"or\":false,\"etherType\":2054},"
        + "{\"type\":\"ACTION_DROP\"},"
        + "{\"type\":\"MATCH_ETHERTYPE\",\"not\":false,\"or\":false,\"etherType\":2054},"
        + "{\"type\":\"ACTION_ACCEPT\"},"
        + "{\"type\":\"MATCH_IP_PROTOCOL\",\"not\":false,\"or\":false,\"ipProtocol\":17},"
        + "{\"type\":\"MATCH_IP_DEST_PORT_RANGE\",\"not\":false,\"or\":false,\"start\":7575,\"end\":7576},"
        + "{\"type\":\"ACTION_ACCEPT\"},"
        + "{\"type\":\"MATCH_IP_PROTOCOL\",\"not\":false,\"or\":false,\"ipProtocol\":17},"
        + "{\"type\":\"MATCH_IP_SOURCE_PORT_RANGE\",\"not\":false,\"or\":false,\"start\":7575,\"end\":7576},"
        + "{\"type\":\"ACTION_ACCEPT\"},"
        + "{\"type\":\"ACTION_DROP\"}]";

    static string ApiToken()
    {
        foreach (string f in new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZeroTier", "authtoken.secret"),
            Path.Combine(Home, "authtoken.secret") })
        {
            try { if (File.Exists(f)) return File.ReadAllText(f).Trim(); } catch { }
        }
        return null;
    }

    sealed class LocalApiClient : WebClient
    {
        protected override WebRequest GetWebRequest(Uri address)
        {
            var request = base.GetWebRequest(address);
            request.Timeout = 10000;
            var http = request as HttpWebRequest;
            if (http != null) http.ReadWriteTimeout = 10000;
            return request;
        }
    }

    static string Api(string method, string path, string body)
    {
        string port = File.ReadAllText(Path.Combine(Home, "zerotier-one.port")).Trim();
        using (var wc = new LocalApiClient())
        {
            wc.Headers["X-ZT1-Auth"] = ApiToken();
            wc.Headers[HttpRequestHeader.ContentType] = "application/json";
            string url = "http://127.0.0.1:" + port + path;
            if (method == "DELETE")
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "DELETE";
                request.Timeout = 30000;
                request.Headers["X-ZT1-Auth"] = ApiToken();
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                    return reader.ReadToEnd();
            }
            return method == "GET" ? wc.DownloadString(url) : wc.UploadString(url, method, body ?? "{}");
        }
    }

    public static string EnsureOwnNetwork(string gameDir)
    {
        string nwid = null;
        if (Installed() && ApiToken() != null)
        {
            try { nwid = CreateOwnNetwork(gameDir); }
            catch (Exception e) { Launcher.Log("create network: " + e.Message); }
        }
        if (nwid == null)
        {
            if (!Installed())
                Launcher.Message("Hosting for the first time.\n\nWindows will ask once for permission to install ZeroTier, "
                    + "create your private network and allow the game through the firewall.");
            if (!RunSetupElevated(gameDir, "host")) return null;
            nwid = OwnNetwork(gameDir);
            if (nwid == null) return null;
        }

        WaitAddress(nwid, 60);
        return nwid;
    }

    static string CreateOwnNetwork(string gameDir)
    {
        string status = Api("GET", "/status", null);
        var m = System.Text.RegularExpressions.Regex.Match(status, "\"address\"\\s*:\\s*\"([0-9a-f]{10})\"");
        if (!m.Success || !System.Text.RegularExpressions.Regex.IsMatch(Api("GET", "/controller", null), "\"controller\"\\s*:\\s*true"))
            throw new Exception("controller unavailable");
        string nwid = null;
        foreach (System.Text.RegularExpressions.Match id in System.Text.RegularExpressions.Regex.Matches(Api("GET", "/controller/network", null), "\"([0-9a-f]{16})\""))
            if (System.Text.RegularExpressions.Regex.IsMatch(Api("GET", "/controller/network/" + id.Groups[1].Value, null), "\"name\"\\s*:\\s*\"DK2\""))
                nwid = id.Groups[1].Value;
        if (nwid == null)
        {
            string body = "{\"name\":\"DK2\",\"private\":false,\"enableBroadcast\":true,\"multicastLimit\":32,"
                + "\"v4AssignMode\":{\"zt\":true},\"v6AssignMode\":{\"zt\":false,\"6plane\":false,\"rfc4193\":false},"
                + "\"ipAssignmentPools\":[{\"ipRangeStart\":\"10.77.0.1\",\"ipRangeEnd\":\"10.77.0.254\"}],"
                + "\"routes\":[{\"target\":\"10.77.0.0/24\",\"via\":null}],\"rules\":" + Rules + "}";
            string created = Api("POST", "/controller/network/" + m.Groups[1].Value + "______", body);
            var id = System.Text.RegularExpressions.Regex.Match(created, "\"id\"\\s*:\\s*\"([0-9a-f]{16})\"");
            if (!id.Success) throw new Exception("no network id in " + created);
            nwid = id.Groups[1].Value;
        }
        Api("POST", "/network/" + nwid, "{}");
        SaveSetting(gameDir, "zt_own", nwid);
        Launcher.Log("own network " + nwid + " joined");
        return nwid;
    }

    static bool JoinWithoutPrompt(string nwid)
    {
        if (!Installed() || ApiToken() == null) return false;
        try { Api("POST", "/network/" + nwid, "{}"); Launcher.Log("joined " + nwid + " through the API"); return true; }
        catch (Exception e) { Launcher.Log("api join: " + e.Message); return false; }
    }

    static void ShareToken()
    {
        try
        {
            string dst = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZeroTier", "authtoken.secret");
            if (File.Exists(dst)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.Copy(Path.Combine(Home, "authtoken.secret"), dst);
        }
        catch (Exception e) { Launcher.Log("share token: " + e.Message); }
    }

    static bool Installed()
    {
        try { using (var sc = new System.ServiceProcess.ServiceController(ServiceName)) { var s = sc.Status; return true; } }
        catch { return false; }
    }

    static bool UsableAddress(IPAddress address, DuplicateAddressDetectionState state)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) return false;
        if (state == DuplicateAddressDetectionState.Invalid || state == DuplicateAddressDetectionState.Duplicate ||
            state == DuplicateAddressDetectionState.Tentative) return false;
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] != 0 && !(bytes[0] == 169 && bytes[1] == 254) && bytes[0] < 224;
    }

    public static string AdapterAddress(string nwid, out int prefix)
    {
        prefix = 24;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if ((nic.Name + nic.Description).IndexOf(nwid, StringComparison.OrdinalIgnoreCase) < 0) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (!UsableAddress(a.Address, a.DuplicateAddressDetectionState)) continue;
                try { prefix = a.PrefixLength; } catch { }
                return a.Address.ToString();
            }
        }
        return null;
    }

    static List<string> Ipv4Of(string networkJson)
    {
        var list = new List<string>();
        var block = System.Text.RegularExpressions.Regex.Match(networkJson, "\"assignedAddresses\"\\s*:\\s*\\[([^\\]]*)\\]");
        if (block.Success)
            foreach (System.Text.RegularExpressions.Match a in System.Text.RegularExpressions.Regex.Matches(block.Groups[1].Value, "\"(\\d+\\.\\d+\\.\\d+\\.\\d+)/\\d+\""))
                list.Add(a.Groups[1].Value);
        return list;
    }

    static bool LeaveConflicting(string nwid)
    {
        bool left = false;
        try
        {
            if (!Installed() || ApiToken() == null) return false;
            List<string> mine = Ipv4Of(Api("GET", "/network/" + nwid, null));
            if (mine.Count == 0) return false;
            var seen = new List<string>();
            foreach (System.Text.RegularExpressions.Match id in System.Text.RegularExpressions.Regex.Matches(Api("GET", "/network", null), "\"(?:nwid|id)\"\\s*:\\s*\"([0-9a-f]{16})\""))
            {
                string other = id.Groups[1].Value;
                if (other == nwid || seen.Contains(other)) continue;
                seen.Add(other);
                string json = Api("GET", "/network/" + other, null);
                if (!System.Text.RegularExpressions.Regex.IsMatch(json, "\"name\"\\s*:\\s*\"DK2\"")) continue;
                bool clash = false;
                foreach (string a in Ipv4Of(json)) if (mine.Contains(a)) clash = true;
                if (!clash) continue;
                Api("DELETE", "/network/" + other, null);
                Launcher.Log("left the other DK2 network " + other + " (same address as " + nwid + ")");
                left = true;
            }
        }
        catch (Exception e) { Launcher.Log("conflict check: " + e.Message); }
        return left;
    }

    static string WaitAddress(string nwid, int halfSeconds)
    {
        int prefix;
        string ip = null;
        bool freed = false, rejoined = false;
        for (int i = 0; i < halfSeconds && (ip = AdapterAddress(nwid, out prefix)) == null; i++)
        {
            if (i == 6) freed = LeaveConflicting(nwid);
            if (freed && !rejoined && i == 14)
            {
                rejoined = true;
                try { Api("DELETE", "/network/" + nwid, null); Thread.Sleep(1500); }
                catch (Exception e) { Launcher.Log("leave before rejoin: " + e.Message); }
                try { Api("POST", "/network/" + nwid, "{}"); Launcher.Log("rejoined " + nwid); }
                catch (Exception e) { Launcher.Log("rejoin: " + e.Message); }
            }
            Thread.Sleep(500);
        }
        return ip;
    }

    static bool FirewallReady(string gameDir) { return Discovery.FirewallReady(gameDir); }

    public static string Ready(string gameDir, string nwid, bool dryRun)
    {
        int prefix;
        string ip = AdapterAddress(nwid, out prefix);
        if (ip != null && FirewallReady(gameDir)) return ip;
        if (dryRun)
        {
            Launcher.Log("dry run: setup would run (installed " + Installed() + ", ip " + (ip ?? "none") + ", firewall " + FirewallReady(gameDir) + ")");
            return ip;
        }

        bool joined = ip != null || JoinWithoutPrompt(nwid);
        if (!joined || !FirewallReady(gameDir))
        {
            Launcher.Log("zt setup needed (installed " + Installed() + ", ip " + (ip ?? "none") + ")");
            if (!Installed())
                Launcher.Message("Connecting to the private network for the first time.\n\n"
                    + "Windows will ask once for permission to install ZeroTier, "
                    + "join the game and allow the game through the firewall.");
            if (!RunSetupElevated(gameDir, nwid)) return null;
        }

        ip = WaitAddress(nwid, 80);
        if (ip == null)
        {
            Launcher.Message("ZeroTier has not assigned an IPv4 address to this network yet.\n\n"
                + "Check the game code, make sure the host's PC is on, and check that Managed IPs are enabled in ZeroTier.");
            return null;
        }
        return ip;
    }

    static bool RunSetupElevated(string gameDir, string nwid)
    {
        try
        {
            var psi = new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath,
                "--zt-setup " + nwid + " --game-dir \"" + gameDir + "\"");
            psi.Verb = "runas";
            psi.UseShellExecute = true;
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                Launcher.Log("zt setup exited " + p.ExitCode);
                return p.ExitCode == 0;
            }
        }
        catch (Exception e)
        {
            Launcher.Log("zt setup refused: " + e.Message);
            Launcher.Message("This permission is required to join the private network.");
            return false;
        }
    }

    public static int Setup(string gameDir, string what)
    {
        try
        {
            if (!Installed())
            {
                string msi = Path.Combine(Path.GetTempPath(), "ZeroTierOne.msi");
                Launcher.Log("downloading " + MsiUrl);
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                using (var wc = new WebClient()) wc.DownloadFile(MsiUrl, msi);
                if (!SignedBy(msi, Signer)) throw new Exception("ZeroTier installer signature check failed");
                int code = Run("msiexec", "/i \"" + msi + "\" /qn /norestart", true);
                Launcher.Log("msiexec exited " + code);
                if (code != 0 && code != 3010) throw new Exception("ZeroTier install failed: " + code);
            }
            for (int i = 0; i < 60 && !(File.Exists(Path.Combine(Home, "zerotier-one.port")) && File.Exists(Path.Combine(Home, "authtoken.secret"))); i++)
                Thread.Sleep(500);
            ShareToken();
            if (what == "host")
            {

                for (int i = 0; ; i++)
                {
                    try { CreateOwnNetwork(gameDir); break; }
                    catch (Exception e) { if (i == 20) throw; Launcher.Log("create network, retry: " + e.Message); Thread.Sleep(1000); }
                }
            }
            else
            {
                string exe = Path.Combine(Home, Environment.Is64BitOperatingSystem ? "zerotier-one_x64.exe" : "zerotier-one_x86.exe");
                int join = Run(exe, "-q join " + what, true);
                Launcher.Log("zerotier join " + what + " exited " + join);
                if (join != 0) throw new Exception("ZeroTier could not join the network (exit code " + join + ").");
            }
            return Discovery.AddFirewallRules(gameDir);
        }
        catch (Exception e)
        {
            Launcher.Log("zt setup: " + e);
            Launcher.Message("The private network could not be set up:\n" + e.Message);
            return 1;
        }
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WINTRUST_FILE_INFO { public int cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public int cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public int dwUIChoice;
        public int fdwRevocationChecks; public int dwUnionChoice; public IntPtr pFile; public int dwStateAction;
        public IntPtr hWVTStateData; public IntPtr pwszURLReference; public int dwProvFlags; public int dwUIContext;
        public IntPtr pSignatureSettings;
    }

    static bool SignedBy(string file, string organisation)
    {
        var info = new WINTRUST_FILE_INFO { cbStruct = Marshal.SizeOf(typeof(WINTRUST_FILE_INFO)), pcwszFilePath = file };
        IntPtr pInfo = Marshal.AllocHGlobal(info.cbStruct);
        try
        {
            Marshal.StructureToPtr(info, pInfo, false);
            var data = new WINTRUST_DATA { cbStruct = Marshal.SizeOf(typeof(WINTRUST_DATA)), dwUIChoice = 2, dwUnionChoice = 1, pFile = pInfo };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(IntPtr.Zero, ref action, ref data) != 0) return false;
            var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
            return cert.Subject.IndexOf("O=\"" + organisation + "\"", StringComparison.OrdinalIgnoreCase) >= 0
                || cert.Subject.IndexOf("O=" + organisation, StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(pInfo); }
    }

    static int Run(string file, string args, bool log)
    {
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (var p = Process.Start(psi))
        {
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (log) Launcher.Log(file + " " + args + " -> " + p.ExitCode + " " + output.Trim());
            return p.ExitCode;
        }
    }

}
