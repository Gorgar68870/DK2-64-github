using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net;
using System.Text.RegularExpressions;
using System.Windows.Forms;

static class Hub
{

    public static Dictionary<string, string> Ask(string gameDir)
    {
        Application.EnableVisualStyles();
        string own = ZeroTier.OwnNetwork(gameDir);

        bool factions = Faction.Available(gameDir);
        if (factions) Faction.Load(gameDir);
        int dy = factions ? 70 : 0;
        var form = new Form
        {
            Text = factions ? "Dungeon Keeper 2 - edition Humains" : "Dungeon Keeper 2",
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false, ClientSize = new Size(460, 394 + dy), Font = new Font("Segoe UI", 10f),
        };
        var title = new Label { Text = "Dungeon Keeper 2", Left = 16, Top = 10, Width = 428, Height = 34, Font = new Font("Segoe UI", 16f, FontStyle.Bold) };
        var nameLabel = new Label { Text = "Ton pseudo :", Left = 16, Top = 54, Width = 100 };
        var name = new TextBox { Left = 120, Top = 51, Width = 160, MaxLength = PlayerName.MaxLength, Text = PlayerName.Last(gameDir) };

        var legacy = new CheckBox { Text = "Legacy", Left = 300, Top = 52, Width = 144, Checked = Rules.Legacy(gameDir) };
        new ToolTip { AutoPopDelay = 20000 }.SetToolTip(legacy,
            "Coche : les regles d'origine de DK2.\n"
            + "Decoche : salle d'entrainement et arene jusqu'au niveau 10 (plus lentes aux niveaux 8 et 9),\n"
            + "squelettes et vampires a la moitie du niveau de la creature morte.\n"
            + "En multijoueur, tous les joueurs doivent avoir la meme case.");

        var factionBox = new GroupBox { Text = "Faction (en multijoueur)", Left = 16, Top = 86, Width = 428, Height = 62, Visible = factions };
        var keeper = new RadioButton { Text = "Gardien", Left = 12, Top = 26, Width = 90, Checked = !Faction.Humans };
        var humans = new RadioButton { Text = "Humains", Left = 104, Top = 26, Width = 96, Checked = Faction.Humans };
        var aiLabel = new Label { Text = "Ordinateurs :", Left = 210, Top = 28, Width = 92 };
        var ai = new ComboBox { Left = 304, Top = 24, Width = 112, DropDownStyle = ComboBoxStyle.DropDownList };
        ai.Items.AddRange(Faction.AiPolicies);
        ai.SelectedIndex = Faction.AiPolicy;
        factionBox.Controls.AddRange(new Control[] { keeper, humans, aiLabel, ai });

        var hostBox = new GroupBox { Text = "Heberger une partie", Left = 16, Top = 90 + dy, Width = 428, Height = 128 };
        var hostText = new Label { Left = 12, Top = 24, Width = 404, Height = 42,
            Text = own == null
                ? "Cree ton reseau prive (seul le jeu y passe, rien n'est ouvert sur ta box) et te donne un code a envoyer a tes potes."
                : "Envoie ce code a tes potes, ils le collent dans \"Rejoindre\"." };
        var codeShown = new TextBox { Left = 12, Top = 84, Width = 170, ReadOnly = true, Text = own ?? "", Visible = own != null, Font = new Font("Consolas", 11f) };
        var copy = new Button { Text = "Copier", Left = 188, Top = 83, Width = 80, Visible = own != null };
        var host = new Button { Text = "Heberger", Left = 304, Top = 82, Width = 112, Height = 32 };
        hostBox.Controls.AddRange(new Control[] { hostText, codeShown, copy, host });

        var joinBox = new GroupBox { Text = "Rejoindre une partie", Left = 16, Top = 230 + dy, Width = 428, Height = 96 };
        var joinText = new Label { Text = "Code recu de l'hote (ou son adresse IP sur un LAN / Radmin) :", Left = 12, Top = 24, Width = 404 };
        var code = new TextBox { Left = 12, Top = 54, Width = 280, Text = ZeroTier.JoinCode(gameDir) ?? "", Font = new Font("Consolas", 11f) };
        var join = new Button { Text = "Rejoindre", Left = 304, Top = 52, Width = 112, Height = 32 };
        joinBox.Controls.AddRange(new Control[] { joinText, code, join });

        var solo = new Button { Text = "Jouer en solo", Left = 16, Top = 342 + dy, Width = 140, Height = 34 };
        var quit = new Button { Text = "Quitter", Left = 344, Top = 342 + dy, Width = 100, Height = 34, DialogResult = DialogResult.Cancel };

        bool has64 = Dk264.Find(gameDir, null) != null;
        var bits64 = new CheckBox { Text = "64 bits (DK2-64)", Left = 166, Top = 349 + dy, Width = 170, Checked = has64 && Dk264.Chosen(gameDir), Visible = has64 };
        new ToolTip { AutoPopDelay = 20000 }.SetToolTip(bits64,
            "Coche : \"Jouer en solo\" lance DK2-64, le jeu recompile en 64 bits natif\n"
            + "(4K sans bordure, moteur d'affichage de Remaster 64, textures HD, memes regles).\n"
            + "Heberger et Rejoindre restent en 32 bits : le multijoueur 64 bits n'existe pas encore.");
        form.Controls.AddRange(new Control[] { title, nameLabel, name, legacy, factionBox, hostBox, joinBox, solo, bits64, quit });
        form.CancelButton = quit;

        var result = new Dictionary<string, string>();
        Func<bool> named = () =>
        {
            string pseudo = PlayerName.Clean(name.Text);
            if (pseudo.Length == 0) { MessageBox.Show(form, "Choisis un pseudo (lettres et chiffres).", form.Text); name.Focus(); return false; }
            PlayerName.Remember(gameDir, pseudo);
            if (factions)
            {
                Faction.Humans = humans.Checked;
                Faction.AiPolicy = Math.Max(0, ai.SelectedIndex);
                Faction.Save(gameDir);
            }
            return true;
        };
        copy.Click += (s, e) => { try { Clipboard.SetText(codeShown.Text); copy.Text = "Copie !"; } catch { } };
        solo.Click += (s, e) =>
        {
            if (has64 && bits64.Checked) result["dk2-64"] = "";
            form.DialogResult = DialogResult.OK;
        };
        host.Click += (s, e) =>
        {
            if (!named()) return;
            result["private"] = ""; result["host"] = "";
            form.DialogResult = DialogResult.OK;
        };
        join.Click += (s, e) =>
        {
            if (!named()) return;
            string c = Regex.Replace(code.Text, "\\s", "").ToLowerInvariant();
            IPAddress ip;
            if (Regex.IsMatch(c, "^[0-9a-f]{16}$"))
            {
                ZeroTier.SaveJoinCode(gameDir, c);
                result["private"] = ""; result["join"] = "auto";
            }
            else if (IPAddress.TryParse(c.Split(':')[0], out ip) && c.Contains("."))
                result["join"] = c;
            else
            {
                MessageBox.Show(form, "Colle le code de 16 caracteres que l'hote t'a envoye (ou son adresse IP).", form.Text);
                code.Focus();
                return;
            }
            form.DialogResult = DialogResult.OK;
        };
        if (form.ShowDialog() != DialogResult.OK) return null;
        Rules.Save(gameDir, legacy.Checked);

        if (has64) Dk264.Remember(gameDir, bits64.Checked);
        return result;
    }

    public static bool ShowInvitation(string nwid, string ip)
    {
        string invitation = nwid + "@" + ip;
        Application.EnableVisualStyles();
        try { Clipboard.SetText(invitation); } catch { }
        using (var form = new Form
        {
            Text = "Dungeon Keeper 2 - Invite friends", FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false, MinimizeBox = false, TopMost = true,
            ClientSize = new Size(500, 190), Font = new Font("Segoe UI", 10f),
        })
        {
            var text = new Label { Left = 16, Top = 14, Width = 468, Height = 50,
                Text = "Click Start game and wait for your lobby to open. Then have your friends paste this invitation into Join." };
            var box = new TextBox { Left = 16, Top = 75, Width = 370, ReadOnly = true, Text = invitation, Font = new Font("Consolas", 11f) };
            var copy = new Button { Text = "Copy", Left = 394, Top = 73, Width = 90 };
            var start = new Button { Text = "Start game", Left = 252, Top = 140, Width = 120, Height = 32, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", Left = 380, Top = 140, Width = 104, Height = 32, DialogResult = DialogResult.Cancel };
            copy.Click += (s, e) => { try { Clipboard.SetText(invitation); copy.Text = "Copied!"; } catch { } };
            form.Controls.AddRange(new Control[] { text, box, copy, start, cancel });
            form.AcceptButton = start;
            form.CancelButton = cancel;
            return form.ShowDialog() == DialogResult.OK;
        }
    }

    public static void ShowCode(string nwid)
    {
        Application.EnableVisualStyles();
        try { Clipboard.SetText(nwid); } catch { }
        var form = new Form
        {
            Text = "Dungeon Keeper 2 - Your game", FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen, MaximizeBox = false, MinimizeBox = false, TopMost = true,
            ClientSize = new Size(420, 190), Font = new Font("Segoe UI", 10f),
        };
        var text = new Label { Left = 16, Top = 14, Width = 388, Height = 60,
            Text = "Your private network is ready. Send this game code (already copied) to your friends "
                + "so they can paste it into Join. This code stays the same for your games." };
        var box = new TextBox { Left = 16, Top = 82, Width = 230, ReadOnly = true, Text = nwid, Font = new Font("Consolas", 13f) };
        var copy = new Button { Text = "Copy", Left = 254, Top = 82, Width = 80 };
        var ok = new Button { Text = "Start game", Left = 284, Top = 140, Width = 120, Height = 32, DialogResult = DialogResult.OK };
        copy.Click += (s, e) => { try { Clipboard.SetText(nwid); copy.Text = "Copied!"; } catch { } };
        form.Controls.AddRange(new Control[] { text, box, copy, ok });
        form.AcceptButton = ok;
        form.ShowDialog();
    }
}

static class Rules
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool WritePrivateProfileString(string section, string key, string value, string file);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetPrivateProfileInt(string section, string key, int def, string file);

    static string Ini(string gameDir) { return System.IO.Path.Combine(gameDir, "DK2Remaster64.ini"); }
    public static bool Legacy(string gameDir) { return GetPrivateProfileInt("Gameplay", "Legacy", 0, Ini(gameDir)) != 0; }
    public static void Save(string gameDir, bool legacy)
    {
        WritePrivateProfileString("Gameplay", "Legacy", legacy ? "1" : "0", Ini(gameDir));
        Launcher.Log("gameplay rules: " + (legacy ? "Legacy (original)" : "remaster"));
    }
}
