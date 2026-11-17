using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

static class JoinDialog
{

    public static string Ask(string gameDir, List<KeyValuePair<string, string>> games)
    {
        return Ask(gameDir, games, false);
    }

    public static string Ask(string gameDir, List<KeyValuePair<string, string>> games, bool privateNetwork)
    {
        string lastFile = Path.Combine(gameDir, "flame", "dk2launcher-last-host.txt");
        string last = "";
        try { if (File.Exists(lastFile)) last = File.ReadAllText(lastFile).Trim(); } catch { }

        Application.EnableVisualStyles();
        var form = new Form
        {
            Text = "Dungeon Keeper 2 - Join a game",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false, MinimizeBox = false, TopMost = true,
            ClientSize = new Size(420, 320), Font = new Font("Segoe UI", 10f),
        };
        var nameLabel = new Label { Text = "Your name (9 characters max):", Left = 12, Top = 12, Width = 396 };
        var name = new TextBox { Left = 12, Top = 36, Width = 396, MaxLength = PlayerName.MaxLength, Text = PlayerName.Last(gameDir) };
        string noGames = privateNetwork
            ? "Host not found. Check that the host is waiting in the lobby."
            : "No games found automatically.";
        var found = new Label { Text = games.Count > 0 ? "Games found on your network:" : noGames, Left = 12, Top = 72, Width = 396 };
        var list = new ListBox { Left = 12, Top = 98, Width = 396, Height = 96 };
        foreach (var g in games) list.Items.Add(g.Value + "'s game  (" + g.Key + ")");
        var typed = new Label { Text = "Or host address (Radmin 26.x.x.x, ZeroTier, LAN):", Left = 12, Top = 204, Width = 396 };
        var address = new TextBox { Left = 12, Top = 230, Width = 396, Text = last };
        var join = new Button { Text = "Join", Left = 212, Top = 274, Width = 96, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", Left = 312, Top = 274, Width = 96, DialogResult = DialogResult.Cancel };
        list.SelectedIndexChanged += (s, e) => { if (list.SelectedIndex >= 0) address.Text = games[list.SelectedIndex].Key; };
        list.DoubleClick += (s, e) => { if (list.SelectedIndex >= 0) { form.DialogResult = DialogResult.OK; form.Close(); } };
        if (games.Count > 0) list.SelectedIndex = 0;
        form.Controls.AddRange(new Control[] { nameLabel, name, found, list, typed, address, join, cancel });
        form.AcceptButton = join;
        form.CancelButton = cancel;

        while (form.ShowDialog() == DialogResult.OK)
        {
            string pseudo = PlayerName.Clean(name.Text);
            string a = address.Text.Trim();
            if (pseudo.Length == 0) { MessageBox.Show(form, "Choose a name using letters and numbers.", form.Text); continue; }
            if (a.Length == 0) { MessageBox.Show(form, "Choose a game or enter the host's address.", form.Text); continue; }
            PlayerName.Remember(gameDir, pseudo);
            try { File.WriteAllText(lastFile, a); } catch { }
            return a;
        }
        return null;
    }
}
