using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Dk264
{
    static class Program
    {
        public const string Version = "2.1.1";

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            var o = new Options(args);
            string selfDir = Util.SelfDir();
            bool inInstall = Util.IsDk264Install(selfDir) && String.Equals(Path.GetFileName(Util.SelfPath()), Util.LauncherExe, StringComparison.OrdinalIgnoreCase);
            string logFile = o.Get("log");
            if (logFile == null)
                logFile = inInstall ? Path.Combine(selfDir, @"DK2-64\dk2-64-launcher.log") : Path.Combine(Path.GetTempPath(), "DK2-64-Setup.log");
            Log.Open(logFile);
            Log.Write("DK2-64 " + Version + " " + Util.SelfPath() + " " + String.Join(" ", args));
            if (!o.Has("uninstall-run")) CleanTemporaryCopies();
            try
            {
                if (o.Has("remove-firewall")) return Firewall.RemoveElevated(Required(o, "target"));
                if (o.Has("add-firewall")) return Firewall.AddElevated(Required(o, "target"));
                if (o.Has("repair-network")) return Repair.Run(Required(o, "target"), o.Get("result"));
                if (o.Has("detect")) return Detect(o);
                if (o.Has("self-test")) return SelfTest.Run(o.Get("report"));
                if (o.Has("nukemnet-user"))
                {

                    string user = Path.GetFullPath(o.Get("nukemnet-user"));
                    string root = Required(o, "target");
                    string action = o.Get("nukemnet-action", "register");
                    string line;
                    if (action == "unregister") { NukemNetRegistration.UnregisterFrom(user, root); line = "unregistered"; }
                    else { bool changed; string err = NukemNetRegistration.RegisterInto(user, root, out changed); line = err ?? ("registered, changed=" + changed); }
                    if (o.Get("gamedef-out") != null) File.WriteAllText(o.Get("gamedef-out"), NukemNetRegistration.GamedefSource());
                    if (o.Get("report") != null) File.WriteAllText(o.Get("report"), line);
                    Log.Write("nukemnet test: " + action + " " + user + ": " + line);
                    return line.StartsWith("registered") || line == "unregistered" ? 0 : 1;
                }
                if (o.Has("diagnose-network"))
                {

                    var h = ZeroTierCheck.Diagnose(Required(o, "target"));
                    string text = "firewall_missing=" + h.FirewallMissing + "\r\nzerotier_installed=" + ZeroTierCheck.Installed()
                        + "\r\nnetwork=" + (h.NetworkId ?? "") + "\r\nproblem=" + h.HasProblem + "\r\nsentence=" + h.Sentence() + "\r\n"
                        + "rules=" + Firewall.RuleList(Required(o, "target")) + "\r\n";
                    if (o.Get("report") != null) File.WriteAllText(o.Get("report"), text);
                    return h.HasProblem ? 1 : 0;
                }
                if (o.Has("uninstall")) return Uninstall(o, selfDir, inInstall);

                bool launcher = o.Has("launcher") || (inInstall && !o.Has("setup"));
                if (launcher)
                {
                    string root = o.Get("target", selfDir);
                    if (!Util.IsDk264Install(root)) throw new UserError("DK2-64 is not installed in " + root + ".");
                    return RunWindow(o, f => f.StartLauncher(root), f => f.PrepareForScreenshot(o.Get("screen", "Home"), root));
                }
                string target = o.Get("target");
                if (target == null)
                {
                    string at = UninstallEntry.InstalledLocation();
                    target = at != null && Util.IsDk264Install(at) ? at : Util.DefaultTarget();
                }
                target = Path.GetFullPath(target).TrimEnd('\\');
                if (o.Has("silent")) return SilentInstall(o, target);
                return RunWindow(o, f => f.StartSetup(target), f =>
                {
                    f.SetTarget(target);
                    string screen = o.Get("screen", "Found");
                    if (screen.Equals("Found", StringComparison.OrdinalIgnoreCase) || screen.Equals("NotFound", StringComparison.OrdinalIgnoreCase)
                        || screen.Equals("WrongVersion", StringComparison.OrdinalIgnoreCase))
                    {
                        var d = new GameDetector(o);
                        string forced = o.Get("game");
                        f.SetDetection(forced != null ? d.Check(forced) : d.Detect());
                    }
                    else f.PrepareForScreenshot(screen, null);
                });
            }
            catch (Exception e)
            {
                Log.Write("ERROR " + e);
                if (o.Has("silent") || o.Has("screenshot") || o.Has("detect")) { Console.Error.WriteLine(e.Message); return 1; }
                MessageBox.Show(e is UserError ? e.Message : "DK2-64 stopped because of an error:\n" + e.Message + (Log.FilePath != null ? "\n\nDetails: " + Log.FilePath : ""),
                                "Dungeon Keeper 2 - 64 bits", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static void CleanTemporaryCopies()
        {
            try
            {
                foreach (string f in Directory.GetFiles(Path.GetTempPath(), "DK2-64-Uninstall-*.exe"))
                {
                    try
                    {
                        if (DateTime.UtcNow - File.GetCreationTimeUtc(f) > TimeSpan.FromMinutes(2)) File.Delete(f);
                    }
                    catch { }
                }
            }
            catch { }
        }

        static string Required(Options o, string key)
        {
            string v = o.Get(key);
            if (String.IsNullOrEmpty(v)) throw new UserError("Missing --" + key);
            return Path.GetFullPath(v).TrimEnd('\\');
        }

        public static string FindPack(Options o)
        {
            if (o.Has("no-pack")) return null;
            string p = o.Get("pack");
            if (!String.IsNullOrEmpty(p)) return File.Exists(p) ? Path.GetFullPath(p) : null;
            string beside = Path.Combine(Util.SelfDir(), "Textures-HD.dk2pack");
            if (File.Exists(beside)) return beside;
            try
            {
                var parts = Directory.GetFiles(Util.SelfDir(), "Textures-HD*.dk2pack");
                Array.Sort(parts, StringComparer.OrdinalIgnoreCase);
                return parts.Length > 0 ? parts[0] : null;
            }
            catch { return null; }
        }

        static int RunWindow(Options o, Action<MainForm> start, Action<MainForm> prepareShot)
        {
            if (!o.Has("screenshot") && !o.Has("dump-ui")) SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var f = new MainForm(o))
            {
                if (o.Has("screenshot") || o.Has("dump-ui"))
                {

                    prepareShot(f);
                    if (o.Has("screenshot")) f.SaveScreenshot(o.Get("screenshot"));
                    if (o.Has("dump-ui")) File.WriteAllText(o.Get("dump-ui"), f.Dump(), Encoding.UTF8);
                    Log.Write("screen drawn: " + f.Current);
                    return 0;
                }
                start(f);
                Application.Run(f);
            }
            return 0;
        }

        static int Detect(Options o)
        {
            var d = new GameDetector(o);
            string forced = o.Get("game");
            var r = forced != null ? d.Check(forced) : d.Detect();
            var sb = new StringBuilder();
            sb.AppendLine("found=" + (r.Found == null ? "" : r.Found.Folder));
            if (r.Found != null)
            {
                sb.AppendLine("source=" + r.Found.Source);
                sb.AppendLine("sha256=" + r.Found.Hash);
                sb.AppendLine("lcid=" + r.Found.Lcid);
                sb.AppendLine("language=" + r.Found.LanguageName);
                sb.AppendLine("language_source=" + r.Found.LanguageSource);
            }
            foreach (var c in r.Rejected) sb.AppendLine("rejected=" + c.Folder + " sha256=" + c.Hash);
            sb.AppendLine("drive_scan=" + (r.DriveScanUsed ? "1" : "0"));
            foreach (string s in r.Steps) sb.AppendLine("step=" + s);
            string text = sb.ToString();
            string report = o.Get("report");
            if (report != null) File.WriteAllText(report, text, Encoding.UTF8);
            Console.Write(text);
            return r.Found != null ? 0 : r.Rejected.Count > 0 ? 3 : 2;
        }

        static int SilentInstall(Options o, string target)
        {
            var d = new GameDetector(o);
            string forced = o.Get("game");
            var r = forced != null ? d.Check(forced) : d.Detect();
            if (r.Found == null)
            {
                Log.Write(r.Rejected.Count > 0 ? "silent: wrong game version" : "silent: game not found");
                return r.Rejected.Count > 0 ? 3 : 2;
            }
            var opts = new InstallOptions {
                Source = r.Found.Folder, Target = target, Lcid = r.Found.Lcid, LanguageName = r.Found.LanguageName,
                Pack = FindPack(o), GpuMemoryMb = o.GetInt("gpu-mem-mb", -1), Shortcuts = !o.Has("no-shortcuts"),
                Firewall = !o.Has("no-firewall"), UninstallEntry = !o.Has("no-uninstall-entry"), NukemNet = !o.Has("no-nukemnet")
            };
            int last = -10;
            var rep = Installer.Install(opts, (pc, text) => { if (pc >= last + 10 || pc == 100) { last = pc; Log.Write("progress " + pc + "% " + text); } });
            Log.Write("silent: done, updated " + rep.Updated + ", textures " + rep.TextureSet + ", firewall " + rep.FirewallState + ", " + rep.NukemNetLine);
            return 0;
        }

        static int Uninstall(Options o, string selfDir, bool inInstall)
        {
            string target = o.Get("target");
            if (target == null) target = inInstall ? selfDir : UninstallEntry.InstalledLocation();
            if (target == null) throw new UserError("No DK2-64 installation was found.");
            target = Path.GetFullPath(target).TrimEnd('\\');

            if (Util.IsSameOrInside(Util.SelfPath(), target) && !o.Has("uninstall-run"))
            {
                string copy = Path.Combine(Path.GetTempPath(), "DK2-64-Uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                File.Copy(Util.SelfPath(), copy);
                var sb = new StringBuilder();
                foreach (string a in o.Raw) sb.Append(Util.Quote(a)).Append(' ');
                if (!o.Has("target")) sb.Append("--target ").Append(Util.Quote(target)).Append(' ');

                sb.Append("--uninstall-run --wait-pid ").Append(Process.GetCurrentProcess().Id);
                Process.Start(new ProcessStartInfo(copy, sb.ToString()) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }).Dispose();
                return 0;
            }
            int waitPid = o.GetInt("wait-pid", 0);
            if (waitPid > 0)
            {
                try { using (var parent = Process.GetProcessById(waitPid)) parent.WaitForExit(30000); }
                catch (ArgumentException) { }
            }
            int code = 0;
            if (o.Has("silent"))
            {
                Installer.Uninstall(target, o.Has("delete-saves"), !o.Has("no-shortcuts"), !o.Has("no-uninstall-entry"), !o.Has("no-firewall"),
                                    !o.Has("no-nukemnet"), (pc, text) => Log.Write("progress " + pc + "% " + text));
            }
            else code = RunWindow(o, f => f.StartUninstall(target), f => { f.StartUninstall(target); f.PrepareForScreenshot(o.Get("screen", "UninstallAsk"), null); });

            return code;
        }
    }
}
