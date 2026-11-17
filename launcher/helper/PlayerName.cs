using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class PlayerName
{
    public const int MaxLength = 9;
    const int NameAddress = 0x758340 + 0x17EC + 0xB3D;
    const int NameChars = 32;

    public static string Current;

    static string File_(string gameDir) { return Path.Combine(gameDir, "flame", "dk2launcher-pseudo.txt"); }

    public static string Last(string gameDir)
    {
        try { if (File.Exists(File_(gameDir))) return Clean(File.ReadAllText(File_(gameDir))); } catch { }
        return "";
    }

    public static void Remember(string gameDir, string name)
    {
        Current = Clean(name);
        try { File.WriteAllText(File_(gameDir), Current); } catch { }
    }

    public static string Clean(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in (name ?? "").Trim())
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.') { if (sb.Length < MaxLength) sb.Append(c); }
        return sb.ToString();
    }

    public static string Ask(string gameDir, bool host)
    {
        Application.EnableVisualStyles();
        var form = new Form
        {
            Text = host ? "Dungeon Keeper 2 - Host a game" : "Dungeon Keeper 2 - Join a game",
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false, MinimizeBox = false, TopMost = true,
            ClientSize = new Size(360, 130), Font = new Font("Segoe UI", 10f),
        };
        var label = new Label { Text = "Your name (9 characters max):", Left = 12, Top = 12, Width = 336 };
        var box = new TextBox { Left = 12, Top = 38, Width = 336, MaxLength = MaxLength, Text = Last(gameDir) };
        var ok = new Button { Text = host ? "Host" : "Join", Left = 152, Top = 84, Width = 96, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 252, Top = 84, Width = 96, DialogResult = DialogResult.Cancel };
        form.Controls.AddRange(new Control[] { label, box, ok, cancel });
        form.AcceptButton = ok;
        form.CancelButton = cancel;
        while (form.ShowDialog() == DialogResult.OK)
        {
            string name = Clean(box.Text);
            if (name.Length == 0) { MessageBox.Show(form, "Choose a name using letters and numbers.", form.Text); continue; }
            Remember(gameDir, name);
            return name;
        }
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] buffer, int size, out IntPtr written);

    public static void Apply(Process game, string gameDir)
    {
        if (string.IsNullOrEmpty(Current)) return;
        string name = Current;
        var t = new Thread(() =>
        {
            string log = Path.Combine(gameDir, "MESSAGE.LOG");
            var until = DateTime.Now.AddSeconds(60);
            while (DateTime.Now < until && !game.HasExited)
            {
                if (EngineStarted(log))
                {
                    byte[] buf = new byte[NameChars * 2];
                    Encoding.Unicode.GetBytes(name, 0, name.Length, buf, 0);
                    IntPtr written;
                    bool ok = WriteProcessMemory(game.Handle, new IntPtr(NameAddress), buf, buf.Length, out written);
                    Launcher.Log("player name " + name + (ok ? " set" : " not set: " + Marshal.GetLastWin32Error()));
                    return;
                }
                Thread.Sleep(50);
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    static bool EngineStarted(string messageLog)
    {
        try
        {
            using (var fs = new FileStream(messageLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs))
                return r.ReadToEnd().Contains("Engine Heap Size");
        }
        catch { return false; }
    }
}
