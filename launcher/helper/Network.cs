using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

static class Network
{
    public const int GamePort = 7575;

    const int Records = 8, RecordSize = 161;
    const int NameOff = 0x01, AddrOff = 0x47, PortOff = 0x8D, FieldBytes = 70, PortBytes = 20;

    public static string Configure(string gameDir, Dictionary<string, string> opt)
    {
        string join;
        opt.TryGetValue("join", out join);
        bool dryRun = opt.ContainsKey("dry-run");
        if (opt.ContainsKey("private") && (join != null || opt.ContainsKey("host")))
            return Private(gameDir, join, dryRun, opt.ContainsKey("dk2-64"));
        if (join == "ask")
        {

            var games = Discovery.FindGames();
            Launcher.Log("games found: " + games.Count);
            if (dryRun) PlayerName.Current = PlayerName.Last(gameDir);
            string address = dryRun ? (games.Count > 0 ? games[0].Key : null) : JoinDialog.Ask(gameDir, games);
            return address == null ? null : Join(gameDir, address);
        }
        if (join != null && join.Length > 0)
            return Named(gameDir, false, dryRun) ? Join(gameDir, join) : null;
        if (opt.ContainsKey("host"))
            return Host(gameDir, opt, dryRun);
        return "";
    }

    static string Private(string gameDir, string join, bool dryRun, bool native64)
    {
        string nwid = join == null ? ZeroTier.OwnNetwork(gameDir) : ZeroTier.JoinCode(gameDir);
        if (nwid == null && join == null && !dryRun)
        {
            nwid = ZeroTier.EnsureOwnNetwork(gameDir);
            if (nwid != null && !native64) Hub.ShowCode(nwid);
        }
        if (nwid == null)
        {
            if (join != null)
                Launcher.Message("No game code found.\n\nAsk the host for the code and paste it into Join.");
            return null;
        }
        string ip = ZeroTier.Ready(gameDir, nwid, dryRun);
        if (ip == null) return null;
        if (join == null)
        {
            if (!Named(gameDir, true, dryRun)) return null;
            if (native64 && !dryRun && !Hub.ShowInvitation(nwid, ip)) return null;
            Discovery.AnswerProbes(PlayerName.Current);
            Launcher.Log("private host " + ip + ":" + GamePort);
            return "\"-auto-network=tcpip:srv\" -myip=" + ip;
        }
        if (join.Length > 0 && join != "auto") return Named(gameDir, false, dryRun) ? Join(gameDir, join) : null;

        var games = Discovery.FindGames(ip);
        if (games.Count == 0 && !dryRun) games = Discovery.FindGames(ip);
        Launcher.Log("private join " + nwid + " from " + ip + ", games found: " + games.Count);
        foreach (var g in games) Launcher.Log("game of " + g.Value + " at " + g.Key);
        if (games.Count == 1) return Named(gameDir, false, dryRun) ? Join(gameDir, games[0].Key) : null;
        string address = dryRun ? null : JoinDialog.Ask(gameDir, games, true);
        return address == null ? null : Join(gameDir, address);
    }

    static bool Named(string gameDir, bool host, bool dryRun)
    {
        if (!string.IsNullOrEmpty(PlayerName.Current)) return true;
        PlayerName.Current = dryRun ? PlayerName.Last(gameDir) : PlayerName.Ask(gameDir, host);
        return PlayerName.Current != null;
    }

    static string Join(string gameDir, string address)
    {
        string host = address;
        int port = GamePort;
        int colon = address.LastIndexOf(':');
        if (colon > 0 && address.IndexOf(':') == colon)
        {
            host = address.Substring(0, colon);
            int p;
            if (int.TryParse(address.Substring(colon + 1), out p) && p > 0 && p < 65536) port = p;
        }
        WriteAddressBook(Path.Combine(gameDir, "Data", "Settings", "AddressBookWinsock.dat"), host, port);
        Launcher.Log("join " + host + ":" + port);
        return "-auto-network=tcpip:cli";
    }

    static string Host(string gameDir, Dictionary<string, string> opt, bool dryRun)
    {
        string map;
        string auto = "tcpip:srv";
        if (opt.TryGetValue("map", out map) && map.Length > 0) auto += ":" + map;

        string lanIp;
        if (opt.TryGetValue("lan", out lanIp))
        {
            if (!Named(gameDir, true, dryRun)) return null;
            if (!dryRun && !opt.ContainsKey("no-firewall") && !Discovery.EnsureFirewall(gameDir))
                Launcher.Message("Without a firewall rule, other players may not find your game.");
            Discovery.AnswerProbes(PlayerName.Current);
            string shown = lanIp.Length > 0 ? lanIp : VirtualLanAddress();
            Launcher.Log("lan host " + (shown == null ? "?" : shown + ":" + GamePort));
            return "\"-auto-network=" + auto + "\"" + (lanIp.Length > 0 ? " -myip=" + lanIp : "");
        }

        string lan = LocalLanAddress();
        bool mapped = lan != null && Upnp.MapUdp(GamePort, lan, "Dungeon Keeper 2");
        string pub = mapped ? Upnp.ExternalAddress(GamePort) : null;
        Launcher.Log("lan " + (lan ?? "?") + ", upnp " + (mapped ? "ok" : "no") + ", public " + (pub ?? "?"));

        string advertised = pub ?? lan ?? "127.0.0.1";
        Launcher.Log("host " + advertised + ":" + GamePort);

        string extra = "\"-auto-network=" + auto + "\"";
        if (pub != null) extra += " -myip=" + pub;
        return extra;
    }

    public static void WriteAddressBook(string path, string host, int port)
    {
        var data = new byte[Records * RecordSize];
        for (int i = 0; i < Records; i++)
        {
            int rec = i * RecordSize;
            data[rec] = (byte)(i == 0 ? 1 : 0);
            PutWide(data, rec + PortOff, PortBytes, (i == 0 ? port : GamePort).ToString());
            if (i == 0)
            {
                PutWide(data, rec + NameOff, FieldBytes, "Melty");
                PutWide(data, rec + AddrOff, FieldBytes, host);
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, data);
    }

    static void PutWide(byte[] buf, int offset, int size, string text)
    {
        byte[] w = Encoding.Unicode.GetBytes(text);
        Array.Copy(w, 0, buf, offset, Math.Min(w.Length, size - 2));
    }

    static string VirtualLanAddress()
    {
        foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            string id = (nic.Name + " " + nic.Description).ToLowerInvariant();
            if (!(id.Contains("zerotier") || id.Contains("radmin") || id.Contains("tailscale") || id.Contains("hamachi"))) continue;
            foreach (var a in nic.GetIPProperties().UnicastAddresses)
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) return a.Address.ToString();
        }
        return null;
    }

    static string LocalLanAddress()
    {
        try
        {
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
            {
                s.Connect("8.8.8.8", 53);
                return ((IPEndPoint)s.LocalEndPoint).Address.ToString();
            }
        }
        catch (Exception e) { Launcher.Log("lan address: " + e.Message); return null; }
    }

}

static class Upnp
{
    public static bool MapUdp(int port, string lanAddress, string description)
    {
        try
        {
            Type t = Type.GetTypeFromProgID("HNetCfg.NATUPnP");
            if (t == null) return false;
            dynamic nat = Activator.CreateInstance(t);
            dynamic maps = nat.StaticPortMappingCollection;
            if (maps == null) return false;
            try { maps.Remove(port, "UDP"); } catch { }
            maps.Add(port, "UDP", port, lanAddress, true, description);
            AppDomain.CurrentDomain.ProcessExit += delegate { Remove(port); };
            return true;
        }
        catch (Exception e) { Launcher.Log("upnp: " + e.Message); return false; }
    }

    public static string ExternalAddress(int port)
    {
        try
        {
            dynamic nat = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.NATUPnP"));
            dynamic m = nat.StaticPortMappingCollection[port, "UDP"];
            string ip = m == null ? null : (string)m.ExternalIPAddress;
            IPAddress parsed;
            return ip != null && IPAddress.TryParse(ip, out parsed) && parsed.AddressFamily == AddressFamily.InterNetwork ? ip : null;
        }
        catch (Exception e) { Launcher.Log("upnp address: " + e.Message); return null; }
    }

    public static void Remove(int port)
    {
        try
        {
            dynamic nat = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.NATUPnP"));
            nat.StaticPortMappingCollection.Remove(port, "UDP");
            Launcher.Log("upnp: port " + port + " closed");
        }
        catch { }
    }
}
