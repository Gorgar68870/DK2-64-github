using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Dk264
{
    static class Updater
    {
        public const string Repository = "Gorgar68870/DK2-64bit-github";
        public const string AssetName = "DK2-64-Setup.exe";
        const string PublicKey = "<RSAKeyValue><Modulus>omFusk4ZTlkwDmFkVMEbdVz1BXs0kXN98BzKvKcsC3JIZXD70iTY8vzTM1fAg05dsN+tqghKYBa05KyJvp1cn6eMeBgT+bWXy0hb4L314S08XRZ5GAwSP5cJC/1sJ44AoZE54oOJ4H+LMsMuWRE+9ZAUUhUohFo9O2Ixy55lXTNbUwY9J0giK2iOgF9OW2VJbFPbIrpdp0wqbgk16PkU9KzLMltxCF1uZVXBTjdMymVDFPCcYS9MaenMcyHDw72lbjKvQUU0WtuNyb/bNPlZmeufG+wCkjdTsT870itqDFtjVZwbpA4lH7X74j6AYymBpZPo8+3Y0HbfSDteyx3+S2HklUoI/AnAvJu8/E+tDdgiothf0tY4DKRT/1W7Wi2lw4zAemBFiRSShsMK3Fo357bQiwRDccUNDn1e1dUw114lhzzlgwceANfH71fi/PyfLubWA/sMStFX5ZwmgxNYus/pIc2qdj25C7rBEpsf9ysvqdLfmtMMJ9OcG+fQU8Th</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        public sealed class Info { public Version Version; public string Tag, SetupUrl, SignatureUrl; }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            var wc = new WebClient();
            wc.Headers[HttpRequestHeader.UserAgent] = "DK2-64-Launcher";
            return wc;
        }

        public static Version Current()
        {
            return typeof(Updater).Assembly.GetName().Version;
        }

        public static Info Check()
        {
            try
            {
                string json;
                using (var wc = Client()) json = wc.DownloadString("https://api.github.com/repos/" + Repository + "/releases/latest");
                var tag = Regex.Match(json, @"""tag_name""\s*:\s*""v?([0-9]+(?:\.[0-9]+){1,3})""");
                if (!tag.Success) return null;
                var v = new Version(tag.Groups[1].Value);
                if (v <= Current()) return null;
                var info = new Info { Version = v, Tag = tag.Groups[1].Value };
                foreach (Match m in Regex.Matches(json, @"""browser_download_url""\s*:\s*""(https://github\.com/" + Regex.Escape(Repository) + @"/releases/download/[^""]+)"""))
                {
                    string url = m.Groups[1].Value;
                    if (url.EndsWith("/" + AssetName, StringComparison.OrdinalIgnoreCase)) info.SetupUrl = url;
                    else if (url.EndsWith("/" + AssetName + ".sig", StringComparison.OrdinalIgnoreCase)) info.SignatureUrl = url;
                }
                if (info.SetupUrl == null || info.SignatureUrl == null) return null;
                return info;
            }
            catch (Exception e) { Log.Write("update check: " + e.Message); return null; }
        }

        public static bool SignatureValid(byte[] data, byte[] signature)
        {
            try
            {
                using (var rsa = new RSACryptoServiceProvider(new CspParameters(24)))
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(PublicKey);
                    using (var sha = SHA256.Create()) return rsa.VerifyHash(sha.ComputeHash(data), CryptoConfig.MapNameToOID("SHA256"), signature);
                }
            }
            catch { return false; }
        }

        public static string DownloadAndRun(Info info)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "DK2-64-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                byte[] setup, sig;
                using (var wc = Client()) { setup = wc.DownloadData(info.SetupUrl); sig = wc.DownloadData(info.SignatureUrl); }
                string text = System.Text.Encoding.ASCII.GetString(sig).Trim();
                byte[] raw;
                try { raw = Convert.FromBase64String(text); } catch { raw = sig; }
                if (!SignatureValid(setup, raw))
                {
                    Log.Write("update: signature check FAILED for " + info.SetupUrl);
                    return "The update could not be verified, so it was not installed.";
                }
                string exe = Path.Combine(dir, AssetName);

                using (var f = new FileStream(exe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) f.Write(setup, 0, setup.Length);
                using (var held = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var check = new byte[held.Length];
                    int n = 0;
                    while (n < check.Length) { int r = held.Read(check, n, check.Length - n); if (r <= 0) break; n += r; }
                    if (n != setup.Length || !SignatureValid(check, raw)) return "The update could not be verified, so it was not installed.";
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                }
                Log.Write("update: started version " + info.Tag);
                return null;
            }
            catch (Exception e) { Log.Write("update: " + e.Message); return "The update could not be downloaded. Try again later."; }
        }
    }
}
