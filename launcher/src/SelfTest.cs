using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Dk264
{
    static class SelfTest
    {
        public static int Run(string report)
        {
            var sb = new StringBuilder();
            int failures = 0;
            Action<string, bool> check = (name, ok) => { sb.AppendLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; };

            Func<string, string, string, bool> parses = (input, net, addr) =>
            {
                string n, a;
                return Invitation.TryParse(input, out n, out a) && n == net && a == addr;
            };
            Func<string, bool> rejects = input => { string n, a; return !Invitation.TryParse(input, out n, out a); };
            check("invite ' 0123456789ABCDEF @ 10.77.0.64 '", parses(" 0123456789ABCDEF @ 10.77.0.64 ", "0123456789abcdef", "10.77.0.64"));
            check("network code alone -> auto", parses("0123456789abcdef", "0123456789abcdef", "auto"));
            check("IPv4 -> direct", parses("10.77.0.64", null, "10.77.0.64"));
            check("IPv4:port -> direct", parses("10.77.0.64:7575", null, "10.77.0.64:7575"));
            check("empty -> ask", parses("", null, "ask"));
            check("reject 'code@'", rejects("0123456789abcdef@"));
            check("reject bad IPv4", rejects("0123456789abcdef@10.77.0.256"));
            check("reject bad port", rejects("0123456789abcdef@10.77.0.64:99999"));
            check("reject injected switch", rejects("10.77.0.64 --host"));

            string tmp = Path.Combine(Path.GetTempPath(), "dk2-64-selftest-" + Guid.NewGuid().ToString("N") + ".toml");
            try
            {
                File.WriteAllLines(tmp, new[] { "[flame]", "limit-tps = 60", "", "[registry.configuration.video]", "Screen_Mode_Type = 5" });
                Installer.SetTomlLanguage(tmp, 1033);
                var l = new List<string>(File.ReadAllLines(tmp));
                int r = l.IndexOf("[registry]");
                check("toml: [registry] inserted before its sub-table", r >= 0 && l[r + 1] == "Language = 1033" && r < l.IndexOf("[registry.configuration.video]"));
                Installer.SetTomlLanguage(tmp, 1036);
                l = new List<string>(File.ReadAllLines(tmp));
                check("toml: language replaced, not duplicated", l.FindAll(x => x.StartsWith("Language")).Count == 1 && l.Contains("Language = 1036"));
                check("toml: TomlHasLanguage", Installer.TomlHasLanguage(tmp));
            }
            finally { try { File.Delete(tmp); } catch { } }

            check("language 'fr-FR' -> 1036", GameDetector.LcidFromName("fr-FR") == 1036);
            check("language 'french' -> 1036", GameDetector.LcidFromName("french") == 1036);
            check("language 'English' -> 1033", GameDetector.LcidFromName("English") == 1033);
            check("language '1031' -> 1031", GameDetector.LcidFromName("1031") == 1031);
            check("language 'de-DE' display German", GameDetector.LanguageDisplay(GameDetector.LcidFromName("de-DE")) == "German");
            check("language 'polish' -> 1045", GameDetector.LcidFromName("polish") == 1045);
            check("firewall rule name = helper's (prefix + role + SHA-256 of upper path)",
                  Firewall.RuleName(@"C:\X\DK2-64\DK2-64-direct.exe", "game").StartsWith("DK2-64 multiplayer v2 game ") &&
                  Firewall.RuleName(@"C:\X\DK2-64\DK2-64-direct.exe", "game").Length == "DK2-64 multiplayer v2 game ".Length + 64);
            sb.AppendLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
            if (report != null) File.WriteAllText(report, sb.ToString());
            return failures == 0 ? 0 : 1;
        }
    }
}
