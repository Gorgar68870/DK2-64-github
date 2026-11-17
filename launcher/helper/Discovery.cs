using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

static class Discovery
{
    public const int ProbePort = 7576;
    const string FirewallRule = "DK2-64 multiplayer v2";

    const string AllowedRanges = "10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,25.0.0.0/8,26.0.0.0/8,100.64.0.0/10";

    static string GameExecutable(string gameDir)
    {
        return GameExecutableForLauncher(gameDir, System.Windows.Forms.Application.ExecutablePath);
    }

    static string GameExecutableForLauncher(string gameDir, string launcher)
    {
        string native = Path.GetFullPath(Path.Combine(gameDir, @"DK2-64\DK2-64-direct.exe"));
        string nativeDirectory = Path.GetFullPath(Path.Combine(gameDir, "DK2-64"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string launcherDirectory = Path.GetFullPath(Path.GetDirectoryName(launcher))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        bool nativeLauncher = String.Equals(nativeDirectory, launcherDirectory, StringComparison.OrdinalIgnoreCase);
        return nativeLauncher && File.Exists(native) ? native : Path.GetFullPath(Path.Combine(gameDir, "DKII-DX.exe"));
    }

    static string RuleName(string executable, string role)
    {
        string path = Path.GetFullPath(executable).ToUpperInvariant();
        using (var hash = System.Security.Cryptography.SHA256.Create())
            return FirewallRule + " " + role + " " +
                BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
    }

    static bool RuleReady(string executable, string role)
    {
        return Run("netsh", "advfirewall firewall show rule name=\"" + RuleName(executable, role) + "\"") == 0;
    }

    public static bool FirewallReady(string gameDir)
    {
        return RuleReady(GameExecutable(gameDir), "game") &&
            RuleReady(System.Windows.Forms.Application.ExecutablePath, "discovery");
    }

    public static bool EnsureFirewall(string gameDir)
    {
        if (FirewallReady(gameDir)) return true;
        Launcher.Message("Windows will ask once for permission to allow the game through the firewall on private networks.");
        try
        {
            var psi = new ProcessStartInfo(System.Windows.Forms.Application.ExecutablePath, "--firewall --game-dir \"" + gameDir + "\"");
            psi.Verb = "runas";
            psi.UseShellExecute = true;
            using (var p = Process.Start(psi)) { p.WaitForExit(); }
        }
        catch (Exception e) { Launcher.Log("firewall setup refused: " + e.Message); }
        bool ok = FirewallReady(gameDir);
        Launcher.Log("firewall rule " + (ok ? "ready" : "missing"));
        return ok;
    }

    public static int AddFirewallRules(string gameDir)
    {
        string game = GameExecutable(gameDir);
        string launcher = System.Windows.Forms.Application.ExecutablePath;
        int a = RuleReady(game, "game") ? 0 :
            Run("netsh", "advfirewall firewall add rule name=\"" + RuleName(game, "game") + "\" dir=in action=allow protocol=UDP localport=7575"
                + " remoteip=" + AllowedRanges + " program=\"" + game + "\" profile=any");
        int b = RuleReady(launcher, "discovery") ? 0 :
            Run("netsh", "advfirewall firewall add rule name=\"" + RuleName(launcher, "discovery") + "\" dir=in action=allow protocol=UDP localport=" + ProbePort
                + " remoteip=" + AllowedRanges + " program=\"" + launcher + "\" profile=any");
        Launcher.Log("firewall rules added: " + a + " " + b);
        return a == 0 && b == 0 ? 0 : 1;
    }

    public static void AnswerProbes(string name)
    {
        var t = new Thread(() =>
        {
            try
            {
                using (var u = new UdpClient(new IPEndPoint(IPAddress.Any, ProbePort)))
                {
                    byte[] reply = Encoding.UTF8.GetBytes("DK2!|" + name);
                    while (true)
                    {
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        byte[] q = u.Receive(ref from);
                        if (Encoding.ASCII.GetString(q) == "DK2?") u.Send(reply, reply.Length, from);
                    }
                }
            }
            catch (Exception e) { Launcher.Log("probe answer: " + e.Message); }
        });
        t.IsBackground = true;
        t.Start();
    }

    struct Lan { public IPAddress Ip; public int Prefix; public string Name; }

    static List<Lan> Lans()
    {
        var list = new List<Lan>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            string id = (nic.Name + " " + nic.Description).ToLowerInvariant();
            if (id.Contains("nordlynx") || id.Contains("vmware") || id.Contains("virtualbox") || id.Contains("hyper-v")
                || id.Contains("vethernet") || id.Contains("wireguard") || id.Contains("openvpn")) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
            {
                if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                byte[] b = a.Address.GetAddressBytes();
                bool ok = b[0] == 10 || b[0] == 25 || b[0] == 26 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                    || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
                if (!ok) continue;
                int prefix = 24;
                try { prefix = a.PrefixLength; } catch { }
                list.Add(new Lan { Ip = a.Address, Prefix = prefix, Name = nic.Name });
            }
        }
        return list;
    }

    public static List<KeyValuePair<string, string>> FindGames()
    {
        return FindGames(null);
    }

    public static List<KeyValuePair<string, string>> FindGames(string localAddress)
    {
        var found = new List<KeyValuePair<string, string>>();
        var sockets = new List<UdpClient>();
        byte[] q = Encoding.ASCII.GetBytes("DK2?");
        try
        {
            foreach (var lan in Lans())
            {
                if (localAddress != null && !String.Equals(lan.Ip.ToString(), localAddress, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var u = new UdpClient(new IPEndPoint(lan.Ip, 0)) { EnableBroadcast = true };
                    sockets.Add(u);
                    uint me = ToUint(lan.Ip);
                    uint mask = lan.Prefix >= 32 ? 0xFFFFFFFF : lan.Prefix <= 0 ? 0 : ~((1u << (32 - lan.Prefix)) - 1);
                    if (lan.Prefix >= 22)
                    {
                        for (uint host = 1; host < ~mask; host++)
                            try { u.Send(q, q.Length, new IPEndPoint(FromUint((me & mask) | host), ProbePort)); } catch { }
                    }
                    for (int i = 0; i < 3; i++)
                        try { u.Send(q, q.Length, new IPEndPoint(FromUint(me | ~mask), ProbePort)); } catch { }
                }
                catch (Exception e) { Launcher.Log("search on " + lan.Name + ": " + e.Message); }
            }
            var until = DateTime.Now.AddMilliseconds(1500);
            while (DateTime.Now < until)
            {
                bool any = false;
                foreach (var u in sockets)
                {
                    try
                    {
                        if (u.Available == 0) continue;
                        any = true;
                        var from = new IPEndPoint(IPAddress.Any, 0);
                        string a = Encoding.UTF8.GetString(u.Receive(ref from));
                        if (!a.StartsWith("DK2!|")) continue;
                        string name = a.Substring(5);
                        if (!found.Exists(f => f.Value == name))
                            found.Add(new KeyValuePair<string, string>(from.Address.ToString(), name));
                    }
                    catch (SocketException) { }
                }
                if (!any) Thread.Sleep(20);
            }
        }
        finally { foreach (var u in sockets) u.Close(); }
        return found;
    }

    static uint ToUint(IPAddress a) { byte[] b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
    static IPAddress FromUint(uint v) { return new IPAddress(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }); }

    static int Run(string file, string args)
    {
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (var p = Process.Start(psi)) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(); return p.ExitCode; }
    }
}
