using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Dk264
{
    static class NukemNetWrapper
    {
        static string logPath;

        [STAThread]
        static int Main(string[] args)
        {
            string here = AppDomain.CurrentDomain.BaseDirectory;
            logPath = Path.Combine(here, "DK2NukemNet.log");
            try { if (File.Exists(logPath) && new FileInfo(logPath).Length > 1000000) File.Delete(logPath); } catch { }
            Log("---- start: " + string.Join(" ", args));
            try
            {
                return Run(args, here);
            }
            catch (Exception e)
            {
                Log("fatal: " + e);
                return 3;
            }
        }

        internal static int Run(string[] args, string here)
        {
            int roomPort = -1, enginePort = 7575;
            string join = null;
            bool dry = false;
            var helperArgs = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--nn-host" && i + 1 < args.Length) { int.TryParse(args[++i], out roomPort); }
                else if (a == "--nn-join" && i + 1 < args.Length) join = args[++i];
                else if (a == "--nn-engine-port" && i + 1 < args.Length) int.TryParse(args[++i], out enginePort);
                else if (a == "--nn-dry-run") dry = true;
                else if (a == "--nn-peers" && i + 1 < args.Length) HostRelay.SetAllowed(args[++i]);
                else helperArgs.Add(a);
            }

            HostRelay relay = null;
            ClientProxy proxy = null;
            if (join != null)
            {
                IPEndPoint remote;
                string err = ResolveRoute(join, out remote);
                if (err != null)
                {
                    Log("join: " + err);
                    Message("DK2-64 could not reach the host: " + err);
                    return 2;
                }
                proxy = new ClientProxy(remote);
                proxy.Start();
                helperArgs.Add("--join");
                helperArgs.Add("127.0.0.1:" + proxy.Port);
                Log("client proxy 127.0.0.1:" + proxy.Port + " -> " + remote);
            }
            else if (roomPort > 0 && roomPort < 65536 && roomPort != enginePort)
            {
                try
                {
                    relay = new HostRelay(roomPort, new IPEndPoint(IPAddress.Loopback, enginePort));
                    relay.Start();
                    Log("host relay 0.0.0.0:" + roomPort + " -> 127.0.0.1:" + enginePort);
                }
                catch (Exception e)
                {

                    Log("host relay on port " + roomPort + " failed: " + e.Message);
                    relay = null;
                }
            }
            else if (roomPort == enginePort) Log("room port = engine port " + enginePort + ": no relay needed");

            string helper = Path.Combine(here, "DK2Launcher.exe");
            string cmd = JoinArgs(helperArgs);
            Log("helper: \"" + helper + "\" " + cmd);
            if (dry)
            {
                Console.WriteLine("helper=" + helper);
                Console.WriteLine("args=" + cmd);
                if (relay != null) Console.WriteLine("relay=" + roomPort + "->" + enginePort);
                if (proxy != null) Console.WriteLine("proxy=" + proxy.Port + "->" + proxy.Remote);
                if (relay != null) relay.Stop();
                if (proxy != null) proxy.Stop();
                return 0;
            }
            if (!File.Exists(helper))
            {
                Message("DK2Launcher.exe is missing beside DK2NukemNet.exe. Repair DK2-64 with its setup.");
                return 2;
            }
            int code;
            var psi = new ProcessStartInfo(helper, cmd) { UseShellExecute = false, WorkingDirectory = here };
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit();
                code = p.ExitCode;
            }
            Log("helper exit " + code);

            WaitForEngine(Path.Combine(here, "DK2-64-direct.exe"));
            if (relay != null) { Log(relay.Stats()); relay.Stop(); }
            if (proxy != null) { Log(proxy.Stats()); proxy.Stop(); }
            return code;
        }

        static void WaitForEngine(string exe)
        {
            for (int guard = 0; guard < 6 * 60 * 60 * 2; guard++)
            {
                bool running = false;
                foreach (Process p in Process.GetProcessesByName("DK2-64-direct"))
                {
                    try { running |= string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                    catch { }
                    p.Dispose();
                }
                if (!running) return;
                Thread.Sleep(500);
            }
        }

        internal static string ResolveRoute(string route, out IPEndPoint ep)
        {
            ep = null;
            if (string.IsNullOrEmpty(route)) return "no host address";
            if (route.StartsWith("[")) return "the host is reachable only over IPv6, which DK2-64 does not support";
            int colon = route.LastIndexOf(':');
            if (colon <= 0) return "bad host address " + route;
            int port;
            if (!int.TryParse(route.Substring(colon + 1), out port) || port <= 0 || port > 65535) return "bad port in " + route;
            string host = route.Substring(0, colon);
            IPAddress ip;
            if (!IPAddress.TryParse(host, out ip))
            {
                try
                {
                    foreach (IPAddress a in Dns.GetHostAddresses(host))
                        if (a.AddressFamily == AddressFamily.InterNetwork) { ip = a; break; }
                }
                catch (Exception e) { return "cannot resolve " + host + " (" + e.Message + ")"; }
            }
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return "no IPv4 address for " + host;
            ep = new IPEndPoint(ip, port);
            return null;
        }

        static string JoinArgs(List<string> args)
        {
            var sb = new StringBuilder();
            foreach (string a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) { sb.Append(a); continue; }
                sb.Append('"');
                int slashes = 0;
                foreach (char c in a)
                {
                    if (c == '\\') { slashes++; continue; }
                    sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                    slashes = 0;
                    sb.Append(c);
                }
                sb.Append('\\', slashes * 2).Append('"');
            }
            return sb.ToString();
        }

        internal static void Log(string s)
        {
            try { if (logPath != null) File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\r\n"); }
            catch { }
        }

        static void Message(string s)
        {
            try { System.Windows.Forms.MessageBox.Show(s, "Dungeon Keeper 2 - 64 bits"); } catch { }
        }

        internal static Socket NewUdp(IPEndPoint bind)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

            const int SIO_UDP_CONNRESET = -1744830452;
            try { s.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null); } catch { }
            s.Bind(bind);
            return s;
        }

        internal static bool IsReset(SocketException e)
        {
            return e.SocketErrorCode == SocketError.ConnectionReset || e.SocketErrorCode == SocketError.MessageSize;
        }
    }

    sealed class HostRelay
    {
        static readonly HashSet<string> allowed = new HashSet<string>();
        static bool filtering;

        public static void SetAllowed(string list)
        {
            foreach (string raw in (list ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string ip = raw.Trim().Trim('[', ']');
                if (ip.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)) ip = ip.Substring(7);
                IPAddress a;
                if (!IPAddress.TryParse(ip, out a)) continue;
                if (IPAddress.IsLoopback(a)) { allowed.Clear(); filtering = false; NukemNetWrapper.Log("host relay: relay/loopback peer, filter off"); return; }
                allowed.Add(a.ToString());
            }
            filtering = allowed.Count > 0;
            NukemNetWrapper.Log("host relay: " + (filtering ? allowed.Count + " room player address(es) allowed" : "no player list, filter off"));
        }

        static bool Accepted(IPEndPoint remote)
        {
            if (!filtering) return true;
            IPAddress a = remote.Address;
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            return IPAddress.IsLoopback(a) || allowed.Contains(a.ToString());
        }

        readonly Socket room;
        readonly IPEndPoint engine;
        readonly Dictionary<string, Peer> peers = new Dictionary<string, Peer>();
        volatile bool stopping;
        long fromPeers, toPeers, refused;

        sealed class Peer
        {
            public IPEndPoint Remote;
            public Socket Local;
            public DateTime Last;
        }

        public HostRelay(int roomPort, IPEndPoint engine)
        {
            this.engine = engine;

            for (int attempt = 0; ; attempt++)
            {
                try { room = NukemNetWrapper.NewUdp(new IPEndPoint(IPAddress.Any, roomPort)); break; }
                catch (SocketException) { if (attempt >= 20) throw; Thread.Sleep(250); }
            }
        }

        public int Port { get { return ((IPEndPoint)room.LocalEndPoint).Port; } }

        public void Start()
        {
            var t = new Thread(RoomLoop) { IsBackground = true, Name = "room" };
            t.Start();
        }

        void RoomLoop()
        {
            var buf = new byte[65536];
            while (!stopping)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = room.ReceiveFrom(buf, ref from); }
                catch (SocketException e) { if (NukemNetWrapper.IsReset(e)) continue; if (stopping) return; Thread.Sleep(10); continue; }
                catch (ObjectDisposedException) { return; }
                var remote = (IPEndPoint)from;
                if (!Accepted(remote)) { Interlocked.Increment(ref refused); continue; }
                Peer p = GetPeer(remote);
                if (p == null) continue;
                try { p.Local.SendTo(buf, 0, n, SocketFlags.None, engine); Interlocked.Increment(ref fromPeers); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }
        }

        Peer GetPeer(IPEndPoint remote)
        {
            string key = remote.ToString();
            lock (peers)
            {
                Peer p;
                if (peers.TryGetValue(key, out p)) { p.Last = DateTime.UtcNow; return p; }

                var stale = new List<string>();
                foreach (var kv in peers) if ((DateTime.UtcNow - kv.Value.Last).TotalMinutes > 10) stale.Add(kv.Key);
                foreach (string k in stale) { try { peers[k].Local.Close(); } catch { } peers.Remove(k); }
                if (peers.Count >= 64) return null;
                p = new Peer { Remote = remote, Last = DateTime.UtcNow, Local = NukemNetWrapper.NewUdp(new IPEndPoint(IPAddress.Loopback, 0)) };
                peers[key] = p;
                NukemNetWrapper.Log("host relay: new peer " + key + " as 127.0.0.1:" + ((IPEndPoint)p.Local.LocalEndPoint).Port);
                Peer captured = p;
                var t = new Thread(() => PeerLoop(captured)) { IsBackground = true, Name = "peer " + key };
                t.Start();
                return p;
            }
        }

        void PeerLoop(Peer p)
        {
            var buf = new byte[65536];
            while (!stopping)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = p.Local.ReceiveFrom(buf, ref from); }
                catch (SocketException e) { if (NukemNetWrapper.IsReset(e)) continue; return; }
                catch (ObjectDisposedException) { return; }
                if (!IPAddress.IsLoopback(((IPEndPoint)from).Address)) continue;
                try { room.SendTo(buf, 0, n, SocketFlags.None, p.Remote); Interlocked.Increment(ref toPeers); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { return; }
            }
        }

        public string Stats()
        {
            lock (peers) return "host relay: " + peers.Count + " peers, " + fromPeers + " packets in, " + toPeers + " out, " + refused + " refused (not in the room)";
        }

        public void Stop()
        {
            stopping = true;
            try { room.Close(); } catch { }
            lock (peers) { foreach (var p in peers.Values) { try { p.Local.Close(); } catch { } } peers.Clear(); }
        }
    }

    sealed class ClientProxy
    {
        internal const int SessionDescPacketSize = 0xB0;
        internal const int SessionSockOffset = 0x0C + 0x50;

        readonly Socket game, upstream;
        public readonly IPEndPoint Remote;
        readonly Dictionary<string, Endpoint> engine = new Dictionary<string, Endpoint>();
        volatile bool stopping;
        long up, down, rewritten, foreign;

        sealed class Endpoint
        {
            public IPEndPoint Ep;
            public DateTime LastAny, LastEnum, LastOther;
        }

        public ClientProxy(IPEndPoint remote)
        {
            Remote = remote;
            game = NukemNetWrapper.NewUdp(new IPEndPoint(IPAddress.Loopback, 0));
            upstream = NukemNetWrapper.NewUdp(new IPEndPoint(IPAddress.Any, 0));
        }

        public int Port { get { return ((IPEndPoint)game.LocalEndPoint).Port; } }

        public void Start()
        {
            new Thread(GameLoop) { IsBackground = true, Name = "engine side" }.Start();
            new Thread(UpLoop) { IsBackground = true, Name = "host side" }.Start();
        }

        void GameLoop()
        {
            var buf = new byte[65536];
            while (!stopping)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = game.ReceiveFrom(buf, ref from); }
                catch (SocketException e) { if (NukemNetWrapper.IsReset(e)) continue; if (stopping) return; Thread.Sleep(10); continue; }
                catch (ObjectDisposedException) { return; }
                var ep = (IPEndPoint)from;
                bool isEnum = n >= 2 && buf[0] == 0xBF && buf[1] == 5;
                lock (engine)
                {
                    Endpoint e;
                    string key = ep.ToString();
                    if (!engine.TryGetValue(key, out e)) { e = new Endpoint { Ep = ep }; engine[key] = e; }
                    e.LastAny = DateTime.UtcNow;
                    if (isEnum) e.LastEnum = e.LastAny; else e.LastOther = e.LastAny;
                }
                try { upstream.SendTo(buf, 0, n, SocketFlags.None, Remote); Interlocked.Increment(ref up); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { return; }
            }
        }

        void UpLoop()
        {
            var buf = new byte[65536];
            while (!stopping)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = upstream.ReceiveFrom(buf, ref from); }
                catch (SocketException e) { if (NukemNetWrapper.IsReset(e)) continue; if (stopping) return; Thread.Sleep(10); continue; }
                catch (ObjectDisposedException) { return; }
                if (!from.Equals(Remote)) { Interlocked.Increment(ref foreign); continue; }
                bool session = n >= SessionDescPacketSize && buf[0] == 0xBF && buf[1] == 6;
                if (session)
                {
                    int port = Port;
                    buf[SessionSockOffset] = (byte)(port >> 8);
                    buf[SessionSockOffset + 1] = (byte)port;
                    buf[SessionSockOffset + 6] = 127;
                    buf[SessionSockOffset + 7] = 0;
                    buf[SessionSockOffset + 8] = 0;
                    buf[SessionSockOffset + 9] = 1;
                    Interlocked.Increment(ref rewritten);
                }
                foreach (IPEndPoint to in Targets(session))
                {
                    try { game.SendTo(buf, 0, n, SocketFlags.None, to); Interlocked.Increment(ref down); }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { return; }
                }
            }
        }

        List<IPEndPoint> Targets(bool session)
        {
            var now = DateTime.UtcNow;
            var pick = new List<IPEndPoint>();
            var all = new List<IPEndPoint>();
            lock (engine)
            {
                foreach (Endpoint e in engine.Values)
                {
                    if ((now - e.LastAny).TotalSeconds > 30) continue;
                    all.Add(e.Ep);
                    DateTime t = session ? e.LastEnum : e.LastOther;
                    if ((now - t).TotalSeconds <= 30) pick.Add(e.Ep);
                }
            }
            return pick.Count > 0 ? pick : all;
        }

        public string Stats()
        {
            return "client proxy: " + up + " packets up, " + down + " down, " + rewritten + " session answers rewritten, " +
                   foreign + " foreign packets dropped";
        }

        public void Stop()
        {
            stopping = true;
            try { game.Close(); } catch { }
            try { upstream.Close(); } catch { }
        }
    }
}
