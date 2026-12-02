using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Dk264
{
    enum ElKind { Text, Button, Progress, Input, Toggle, Check }
    enum BtnKind { Big, Medium, Small, Link }

    sealed class El
    {
        public ElKind Kind;
        public RectangleF R;
        public string Text = "";
        public Font Font;
        public Color Color;
        public bool Shadow;
        public StringAlignment Align = StringAlignment.Near;
        public BtnKind Btn;
        public bool Enabled = true;
        public Action Click;
        public int Value;
        public TextBox Box;
        public string Cue = "";

        public string Label = "";
        public string[] Values, Texts;
        public int Index;
        public string Help = "";
        public Action<string> Changed;
        public bool Checked;
        public bool Primary;
    }

    enum Screen
    {
        Searching, Found, NotFound, WrongVersion, Installing, Done, Error,
        Home, Multiplayer, Settings, Running, Repairing,
        UninstallAsk, Uninstalling, Uninstalled
    }

    sealed class MainForm : Form
    {

        readonly Options opt;
        Screen screen;
        readonly List<El> els = new List<El>();
        El hover;
        Image background;
        float scale = 1f;

        string target;
        DetectionResult detection;
        GameCandidate game;
        string pack;
        bool existingInstall;
        int progressValue;
        string progressText = "";
        string errorText = "";
        InstallReport report;

        string root;
        NetworkHealth health;
        string statusLine = "";
        string helpText = "";
        readonly TextBox nameBox = new TextBox();
        readonly TextBox inviteBox = new TextBox();
        bool deleteSaves;
        bool uninstallMode;

        static readonly Color Gold = Color.FromArgb(242, 200, 105);
        static readonly Color Paper = Color.FromArgb(236, 226, 206);
        static readonly Color Muted = Color.FromArgb(196, 184, 162);
        static readonly Color Warn = Color.FromArgb(255, 170, 120);

        static Font F(string family, float px, FontStyle style) { return new Font(family, px, style, GraphicsUnit.Pixel); }
        readonly Font fTitle = F("Georgia", 46, FontStyle.Bold);
        readonly Font fSub = F("Georgia", 20, FontStyle.Italic);
        readonly Font fHead = F("Georgia", 28, FontStyle.Bold);
        readonly Font fBody = F("Segoe UI", 17, FontStyle.Regular);
        readonly Font fBodyBold = F("Segoe UI", 17, FontStyle.Bold);
        readonly Font fSmall = F("Segoe UI", 14, FontStyle.Regular);
        readonly Font fBig = F("Georgia", 34, FontStyle.Bold);
        readonly Font fMed = F("Georgia", 22, FontStyle.Bold);
        readonly Font fBtnSmall = F("Segoe UI", 15, FontStyle.Bold);
        readonly Font fInput = F("Segoe UI", 20, FontStyle.Regular);

        public const int W = 1000, H = 620;
        const int X0 = 56, ColW = 470;

        public MainForm(Options o)
        {
            opt = o;
            Text = "Dungeon Keeper 2 - 64 bits";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(18, 6, 6);
            DoubleBuffered = true;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Util.SelfPath()); } catch { }
            using (var g = CreateGraphics()) scale = Math.Max(1f, g.DpiX / 96f);
            ClientSize = new Size((int)(W * scale), (int)(H * scale));
            background = LoadBackground();

            foreach (var b in new[] { nameBox, inviteBox })
            {
                b.BorderStyle = BorderStyle.FixedSingle;
                b.BackColor = Color.FromArgb(40, 22, 18);
                b.ForeColor = Gold;
                b.Font = new Font("Segoe UI", 20 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                b.Visible = false;
                Controls.Add(b);
            }
            nameBox.MaxLength = 9;
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                if (inviteBox.Focused && screen == Screen.Multiplayer) { e.Handled = true; e.SuppressKeyPress = true; Join(); return; }
                var p = els.Find(x => x.Kind == ElKind.Button && x.Primary && x.Enabled && x.Click != null);
                if (p != null) { e.Handled = true; e.SuppressKeyPress = true; p.Click(); }
            };
        }

        static Image LoadBackground()
        {
            try
            {
                var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("fond.jpg");
                if (s != null) return Image.FromStream(s);
            }
            catch { }
            return null;
        }

        public void StartSetup(string targetDir)
        {
            target = targetDir;
            existingInstall = Util.IsDk264Install(target);
            pack = Program.FindPack(opt);
            Go(Screen.Searching);
            var t = new Thread(delegate()
            {
                DetectionResult r;
                string forced = opt.Get("game");
                var d = new GameDetector(opt);
                r = forced != null ? d.Check(forced) : d.Detect();
                if (r.Found == null && forced == null && existingInstall)
                {

                    string src = Ini.Read(Installer.StatePath(target), "Install", "Source", "");
                    if (src.Length > 0) { var r2 = new GameDetector(opt).Check(src); if (r2.Found != null) r = r2; }
                }
                Ui(delegate { Detected(r); });
            }) { IsBackground = true };
            t.Start();
        }

        public void SetDetection(DetectionResult r) { Detected(r); }

        void Detected(DetectionResult r)
        {
            detection = r;
            game = r.Found;
            if (game != null) Go(Screen.Found);
            else if (r.Rejected.Count > 0) Go(Screen.WrongVersion);
            else Go(Screen.NotFound);
        }

        public void StartLauncher(string gameRoot)
        {
            root = gameRoot;
            nameBox.Text = PlayerNameSaved();
            statusLine = Summary();
            Go(Screen.Home);
            var t = new Thread(delegate()
            {
                if (!opt.Has("no-nukemnet"))
                {
                    try { Log.Write("nukemnet: " + NukemNetRegistration.Register(root)); } catch (Exception e) { Log.Write("nukemnet: " + e.Message); }
                }
                var h = ZeroTierCheck.Diagnose(root);
                Ui(delegate { health = h; if (screen == Screen.Home) Go(Screen.Home); });
                if (!opt.Has("no-update-check"))
                {
                    var u = Updater.Check();
                    if (u != null) Ui(delegate { update = u; if (screen == Screen.Home) Go(Screen.Home); });
                }
            }) { IsBackground = true };
            t.Start();
        }

        Updater.Info update;

        void InstallUpdate()
        {
            var u = update;
            if (u == null) return;
            helpText = "Downloading version " + u.Tag + "…";
            Go(Screen.Home);
            new Thread(delegate()
            {
                string err = Updater.DownloadAndRun(u);
                Ui(delegate
                {
                    if (err == null) { Close(); return; }
                    helpText = err;
                    Go(Screen.Home);
                });
            }) { IsBackground = true }.Start();
        }

        public void StartUninstall(string dir)
        {
            target = dir;
            uninstallMode = true;
            Go(Screen.UninstallAsk);
        }

        void Ui(MethodInvoker m)
        {
            if (IsDisposed) return;
            if (!IsHandleCreated) { m(); return; }
            try { BeginInvoke(m); } catch (InvalidOperationException) { }
        }

        public void Go(Screen s)
        {
            screen = s;
            Build();
            Invalidate();
            Log.Write("screen " + s + (s == Screen.Error ? ": " + errorText : ""));

            if (opt.Has("auto") && !opt.Has("screenshot") && !opt.Has("dump-ui"))
            {
                if (s == Screen.Found || s == Screen.UninstallAsk)
                {
                    var b = els.Find(x => x.Kind == ElKind.Button && x.Primary);
                    if (b != null) Later(delegate { b.Click(); });
                }
                else if (s == Screen.Done || s == Screen.Error || s == Screen.Uninstalled || s == Screen.NotFound || s == Screen.WrongVersion)
                    Later(delegate { Close(); });
            }
        }

        void Later(MethodInvoker m)
        {
            if (IsHandleCreated) BeginInvoke(m);
            else Shown += delegate { BeginInvoke(m); };
        }

        public Screen Current { get { return screen; } }
        public void SetProgress(int value, string text) { progressValue = value; progressText = text; }
        public void SetHealth(NetworkHealth h) { health = h; }
        public void SetError(string text) { errorText = text; }

        El AddText(float x, float y, float w, float h, string text, Font f, Color c)
        {
            var e = new El { Kind = ElKind.Text, R = new RectangleF(x, y, w, h), Text = text, Font = f, Color = c, Shadow = true };
            els.Add(e);
            return e;
        }

        El AddButton(float x, float y, float w, float h, string text, BtnKind k, Action click)
        {
            var e = new El { Kind = ElKind.Button, R = new RectangleF(x, y, w, h), Text = text, Btn = k, Click = click };
            els.Add(e);
            return e;
        }

        void Header(string sub)
        {
            AddText(X0, 34, 700, 58, "DUNGEON KEEPER 2", fTitle, Gold);
            AddText(X0 + 3, 92, 700, 30, sub, fSub, Paper);
        }

        void Build()
        {
            els.Clear();
            hover = null;
            nameBox.Visible = inviteBox.Visible = false;
            switch (screen)
            {
                case Screen.Searching:
                    Header("64-bit edition · Setup");
                    AddText(X0, 170, ColW, 40, "Looking for Dungeon Keeper 2…", fHead, Gold);
                    AddText(X0, 222, ColW, 60, "This only takes a moment.", fBody, Paper);
                    els.Add(new El { Kind = ElKind.Progress, R = new RectangleF(X0, 300, ColW, 18), Value = -1 });
                    break;

                case Screen.Found:
                {
                    Header(existingInstall ? "64-bit edition · Update" : "64-bit edition · Setup");
                    AddText(X0, 160, ColW, 40, "Dungeon Keeper 2 found", fHead, Gold);
                    AddText(X0, 206, ColW, 50, game.Folder, fBodyBold, Paper);
                    AddText(X0, 256, ColW, 28, "Game language: " + (game.Lcid == 0 ? "as installed" : game.LanguageName), fBody, Paper);
                    AddText(X0, 288, ColW, 50, pack != null ? "HD textures: included."
                        : "HD textures: not included. To add them later, put the Textures-HD .dk2pack files next to this setup and run it again.",
                        fSmall, Muted);
                    var b = AddButton(X0, 352, 340, 96, existingInstall ? "UPDATE" : "INSTALL", BtnKind.Big, StartInstall);
                    b.Primary = true;
                    AddText(X0, 458, ColW, 46, existingInstall
                        ? "Your saved games and settings will be kept."
                        : "No questions asked. It goes to your Programs folder and adds a desktop shortcut.", fSmall, Muted);
                    AddButton(X0, 548, 230, 40, "Use a different copy…", BtnKind.Link, BrowseForGame);
                    AddButton(W - 56 - 130, 548, 130, 44, "Exit", BtnKind.Small, Close);
                    break;
                }

                case Screen.NotFound:
                case Screen.WrongVersion:
                {
                    Header("64-bit edition · Setup");
                    bool wrong = screen == Screen.WrongVersion;
                    AddText(X0, 160, ColW + 60, 80, wrong ? "This Dungeon Keeper 2 is a different version" : "We could not find Dungeon Keeper 2", fHead, Gold);
                    string msg = wrong
                        ? "We found it in " + detection.Rejected[0].Folder + ". This version is not supported: for now DK2-64 only works with the GOG version 1.7 of Dungeon Keeper 2 (Steam and CD copies are not supported yet). Show us a GOG copy if you have one."
                        : "DK2-64 uses your own copy of the game. Install Dungeon Keeper 2 from GOG first, or show us the folder where it is.";
                    AddText(X0, 246, ColW + 40, 150, msg, fBody, Paper);
                    var b = AddButton(X0, 400, 380, 84, wrong ? "SHOW ANOTHER COPY" : "FIND IT MYSELF", BtnKind.Big, BrowseForGame);
                    b.Primary = true;
                    AddText(X0, 492, ColW, 40, "Pick the folder that contains DKII-DX.exe.", fSmall, Muted);
                    AddButton(W - 56 - 130, 548, 130, 44, "Exit", BtnKind.Small, Close);
                    break;
                }

                case Screen.Installing:
                case Screen.Uninstalling:
                    Header(screen == Screen.Uninstalling ? "64-bit edition" : existingInstall ? "64-bit edition · Update" : "64-bit edition · Setup");
                    AddText(X0, 170, ColW, 40, screen == Screen.Uninstalling ? "Removing…" : existingInstall ? "Updating…" : "Installing…", fHead, Gold);
                    AddText(X0, 222, ColW, 60, progressText, fBody, Paper);
                    els.Add(new El { Kind = ElKind.Progress, R = new RectangleF(X0, 290, ColW, 22), Value = progressValue });
                    AddText(X0, 324, ColW, 30, progressValue + " %", fSmall, Muted);
                    break;

                case Screen.Done:
                {
                    Header("64-bit edition");
                    AddText(X0, 160, ColW, 40, existingInstall ? "Update complete!" : "All done!", fHead, Gold);
                    string line = existingInstall ? "DK2-64 is up to date. Your saved games and settings were kept."
                                                  : "DK2-64 is installed. Start it with the \"Dungeon Keeper 2 - 64 bits\" shortcut: on your desktop, in the Start menu and in your Dungeon Keeper 2 folder.";
                    if (report != null && report.FirewallState == "refused")
                        line += "\nOnline games may be blocked because Windows Firewall permission was not given; the game will offer to fix it.";
                    AddText(X0, 210, ColW, 120, line, fBody, Paper);
                    var b = AddButton(X0, 352, 300, 96, "PLAY", BtnKind.Big, PlayFromSetup);
                    b.Primary = true;
                    AddButton(W - 56 - 130, 548, 130, 44, "Close", BtnKind.Small, Close);
                    break;
                }

                case Screen.Error:
                {
                    Header("64-bit edition");
                    AddText(X0, 160, ColW, 40, "Something went wrong", fHead, Gold);
                    AddText(X0, 210, ColW, 140, errorText, fBody, Paper);
                    var b = AddButton(X0, 372, 300, 88, "TRY AGAIN", BtnKind.Big, delegate { if (uninstallMode) Go(Screen.UninstallAsk); else if (game != null) Go(Screen.Found); else StartSetup(target); });
                    b.Primary = true;
                    AddButton(W - 56 - 130, 548, 130, 44, "Exit", BtnKind.Small, Close);
                    break;
                }

                case Screen.Home:
                {
                    Header("64-bit edition");
                    var b = AddButton(X0, 150, 340, 104, "PLAY", BtnKind.Big, Play);
                    b.Primary = true;
                    AddButton(X0, 272, 340, 64, "MULTIPLAYER", BtnKind.Medium, delegate { Go(Screen.Multiplayer); });
                    AddButton(X0, 350, 340, 64, "SETTINGS", BtnKind.Medium, delegate { Go(Screen.Settings); });
                    if (health != null && health.HasProblem)
                    {
                        AddText(X0, 432, ColW, 50, health.Sentence(), fSmall, Warn);
                        AddButton(X0, 484, 240, 46, "Fix connection", BtnKind.Small, FixConnection);
                    }
                    else if (helpText.Length > 0) AddText(X0, 432, ColW + 100, 60, helpText, fSmall, Muted);
                    if (update != null)
                    {
                        AddButton(X0 + 356, 150, 260, 52, "UPDATE TO " + update.Tag, BtnKind.Small, InstallUpdate);
                        AddText(X0 + 356, 208, 300, 40, "A new version is available.", fSmall, Muted);
                    }
                    AddText(X0, 560, 700, 30, statusLine, fSmall, Muted);
                    AddButton(W - 56 - 130, 548, 130, 44, "Exit", BtnKind.Small, Close);
                    break;
                }

                case Screen.Multiplayer:
                {
                    Header("Multiplayer");
                    AddText(X0, 140, 200, 30, "Your name", fBodyBold, Paper);
                    els.Add(new El { Kind = ElKind.Input, R = new RectangleF(X0 + 140, 136, 200, 36), Box = nameBox, Cue = "up to 9 letters" });
                    var host = AddButton(X0, 194, 300, 72, "HOST", BtnKind.Medium, Host);
                    host.Primary = true;
                    AddText(X0 + 316, 198, 330, 70, "Start a game. You get an invitation to send to your friends.", fSmall, Muted);
                    AddText(X0, 296, 600, 30, "Got an invitation? Paste it here:", fBodyBold, Paper);
                    els.Add(new El { Kind = ElKind.Input, R = new RectangleF(X0, 334, 420, 40), Box = inviteBox, Cue = "invitation" });
                    AddButton(X0 + 436, 330, 180, 50, "JOIN", BtnKind.Medium, Join);
                    AddText(X0, 388, 640, 60, "Leave it empty to look for games on your network. Everyone needs DK2-64 and the same game rules.", fSmall, Muted);
                    AddButton(X0, 436, 200, 46, "NUKEMNET", BtnKind.Small, NukemNetHost);
                    AddText(X0 + 216, 440, 430, 44, "Play through NukemNet: opens it on Host Game with DK2-64 selected.", fSmall, Muted);
                    if (helpText.Length > 0) AddText(X0, 490, 640, 52, helpText, fSmall, Warn);
                    AddButton(X0, 548, 130, 44, "Back", BtnKind.Small, delegate { helpText = ""; Go(Screen.Home); });
                    break;
                }

                case Screen.Settings:
                    Header("Settings");
                    BuildSettings();
                    AddButton(X0, 548, 130, 44, "Back", BtnKind.Small, delegate { helpText = ""; statusLine = Summary(); Go(Screen.Home); });
                    AddButton(X0 + 146, 548, 180, 44, "Saved games", BtnKind.Small, OpenSaves);
                    AddButton(W - 56 - 160, 548, 160, 44, "Uninstall…", BtnKind.Small, UninstallFromLauncher);
                    break;

                case Screen.Running:
                    Header("64-bit edition");
                    AddText(X0, 170, ColW, 40, "The game is running…", fHead, Gold);
                    AddText(X0, 222, ColW, 80, progressText, fBody, Paper);
                    break;

                case Screen.Repairing:
                    Header("64-bit edition");
                    AddText(X0, 170, ColW, 40, "Fixing the connection…", fHead, Gold);
                    AddText(X0, 222, ColW, 80, "Windows may ask for permission. This can take up to a minute.", fBody, Paper);
                    els.Add(new El { Kind = ElKind.Progress, R = new RectangleF(X0, 300, ColW, 18), Value = -1 });
                    break;

                case Screen.UninstallAsk:
                {
                    Header("64-bit edition");
                    AddText(X0, 160, ColW, 40, "Remove DK2-64?", fHead, Gold);
                    AddText(X0, 210, ColW, 80, "This removes DK2-64 from " + target + ". Your Dungeon Keeper 2 from GOG or Steam is not touched.", fBody, Paper);
                    els.Add(new El { Kind = ElKind.Check, R = new RectangleF(X0, 300, ColW, 36), Text = "Also delete my saved games", Checked = deleteSaves });
                    var b = AddButton(X0, 360, 300, 88, "REMOVE", BtnKind.Big, DoUninstall);
                    b.Primary = true;
                    AddButton(W - 56 - 130, 548, 130, 44, "Cancel", BtnKind.Small, Close);
                    break;
                }

                case Screen.Uninstalled:
                    Header("64-bit edition");
                    AddText(X0, 160, ColW, 40, "DK2-64 was removed.", fHead, Gold);
                    AddText(X0, 210, ColW, 80, deleteSaves ? "Everything was deleted." : "Your saved games were kept in " + Path.Combine(target, @"Data\Save") + ".", fBody, Paper);
                    AddButton(W - 56 - 130, 548, 130, 44, "Close", BtnKind.Small, Close);
                    break;
            }
            LayoutInputs();
        }

        void LayoutInputs()
        {
            foreach (var e in els)
            {
                if (e.Kind != ElKind.Input) continue;
                e.Box.Bounds = new Rectangle((int)(e.R.X * scale), (int)(e.R.Y * scale), (int)(e.R.Width * scale), (int)(e.R.Height * scale));
                e.Box.Visible = true;
                SetCue(e.Box, e.Cue);
            }
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
        static void SetCue(TextBox b, string cue)
        {
            if (b.IsHandleCreated) SendMessage(b.Handle, 0x1501, (IntPtr)1, cue);
            else b.HandleCreated += delegate { SendMessage(b.Handle, 0x1501, (IntPtr)1, cue); };
        }

        string Ini64 { get { return Path.Combine(root, @"DK2-64\DK2-64.ini"); } }
        string IniR64 { get { return Path.Combine(root, "DK2Remaster64.ini"); } }

        void Toggle(float y, string label, string[] values, string[] texts, string current, string help, Action<string> changed)
        {
            int i = Math.Max(0, Array.FindIndex(values, v => String.Equals(v, current, StringComparison.OrdinalIgnoreCase)));
            els.Add(new El { Kind = ElKind.Toggle, R = new RectangleF(X0, y, 560, 46), Label = label, Values = values, Texts = texts,
                             Index = i, Help = help, Changed = changed });
        }

        void BuildSettings()
        {
            float y = 136;
            const float step = 52;
            Toggle(y, "Game rules", new[] { "1", "0" }, new[] { "Original (Legacy)", "Remaster 64" },
                   Ini.Read(IniR64, "Gameplay", "Legacy", "1") == "0" ? "0" : "1",
                   "Original rules are classic Dungeon Keeper 2 and work in online games with other players. Remaster 64 lets the training room and the combat pit go up to level 10.",
                   v => { Ini.Write(IniR64, "Gameplay", "Legacy", v); Ini.Write(Ini64, "Gameplay", "Legacy", v); });
            y += step;
            var tv = new List<string>(); var tt = new List<string>();
            if (Directory.Exists(Path.Combine(root, @"flame\hd_textures_2048"))) { tv.Add(@"flame\hd_textures_2048"); tt.Add("HD (2048)"); }
            if (Directory.Exists(Path.Combine(root, @"flame\hd_textures_1024"))) { tv.Add(@"flame\hd_textures_1024"); tt.Add("HD (1024)"); }
            tv.Add("0"); tt.Add("Original");
            Toggle(y, "Textures", tv.ToArray(), tt.ToArray(), Ini.Read(Ini64, "Remaster", "TexturesHD", "0"),
                   tv.Count > 1 ? "HD 2048 needs a graphics card with 8 GB of memory. Choose HD 1024 if the game stutters."
                                : "To add HD textures, put the Textures-HD .dk2pack files next to DK2-64-Setup.exe and run the setup again.",
                   v => Ini.Write(Ini64, "Remaster", "TexturesHD", v));
            y += step;
            Toggle(y, "Spell lights", new[] { "1", "0" }, new[] { "On", "Off" }, Ini.Read(Ini64, "Sorts", "Enable", "1"),
                   "Spells, torches and lava light up the dungeon.", v => Ini.Write(Ini64, "Sorts", "Enable", v));
            y += step;
            Toggle(y, "Smoothness", new[] { "max", "gsync", "auto", "classic" },
                   new[] { "Match my screen", "G-SYNC / FreeSync", "Automatic", "Classic (60 fps)" }, Ini.Read(Ini64, "Lanceur", "Fluidite", "max"),
                   "Match my screen uses your display's refresh rate. Pick G-SYNC / FreeSync if your screen has it.",
                   v => Ini.Write(Ini64, "Lanceur", "Fluidite", v));
            y += step;
            Toggle(y, "Intro movies", new[] { "1", "0" }, new[] { "On", "Off" }, Ini.Read(Ini64, "Lanceur", "Films", "1"),
                   "Play the Bullfrog videos when the game starts.", v => Ini.Write(Ini64, "Lanceur", "Films", v));
            y += step;
            Toggle(y, "Creature guide", new[] { "1", "0" }, new[] { "On", "Off" }, Ini.Read(Ini64, "Lanceur", "Overlay", "1"),
                   "Show creature details when you point at them in the game.", v => Ini.Write(Ini64, "Lanceur", "Overlay", v));
            y += step;
            Toggle(y, "Skirmish teams", new[] { "0", "1", "2" }, new[] { "Everyone for themselves", "All computers against me", "First computer on my team" },
                   Ini.Read(Ini64, "Escarmouche", "Equipes", "0"), "Alliances at the start of a skirmish.",
                   v => Ini.Write(Ini64, "Escarmouche", "Equipes", v));
            if (helpText.Length > 0) AddText(X0 + 590, 136, 320, 200, helpText, fSmall, Muted);
            else AddText(X0 + 590, 136, 320, 200, "Click a setting to change it. Changes are saved at once.", fSmall, Muted);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.ScaleTransform(scale, scale);
            Render(g, false);
        }

        public void Render(Graphics g, bool offscreen)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var all = new RectangleF(0, 0, W, H);
            if (background != null)
            {

                float k = Math.Max(W / (float)background.Width, H / (float)background.Height);
                float bw = background.Width * k, bh = background.Height * k;
                float x = 790 - 0.59f * bw;
                x = Math.Min(0, Math.Max(W - bw, x));
                g.DrawImage(background, x, (H - bh) / 2f, bw, bh);
            }
            else
            {
                using (var b = new LinearGradientBrush(all, Color.FromArgb(70, 12, 8), Color.FromArgb(10, 3, 3), 35f)) g.FillRectangle(b, all);
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(520, 80, 620, 620);
                    using (var pb = new PathGradientBrush(path) { CenterColor = Color.FromArgb(110, 210, 60, 20), SurroundColors = new[] { Color.FromArgb(0, 0, 0, 0) } })
                        g.FillPath(pb, path);
                }
            }

            using (var v = new LinearGradientBrush(new RectangleF(0, 0, 780, H), Color.FromArgb(235, 8, 2, 2), Color.FromArgb(0, 8, 2, 2), 0f))
            {
                var blend = new Blend { Factors = new[] { 0f, 0f, 0.25f, 1f }, Positions = new[] { 0f, 0.55f, 0.75f, 1f } };
                v.Blend = blend;
                g.FillRectangle(v, 0, 0, 780, H);
            }
            using (var v = new LinearGradientBrush(new RectangleF(0, H - 110, W, 110), Color.FromArgb(0, 0, 0, 0), Color.FromArgb(200, 0, 0, 0), 90f))
                g.FillRectangle(v, 0, H - 110, W, 110);
            if (screen == Screen.Settings || screen == Screen.Multiplayer)
                using (var v = new SolidBrush(Color.FromArgb(150, 8, 2, 2))) g.FillRectangle(v, 0, 0, W, H);

            foreach (var el in els) PaintEl(g, el, offscreen);
        }

        void PaintEl(Graphics g, El e, bool offscreen)
        {
            switch (e.Kind)
            {
                case ElKind.Text:
                {
                    var sf = new StringFormat { Alignment = e.Align, Trimming = StringTrimming.EllipsisWord };
                    if (e.Shadow)
                        using (var s = new SolidBrush(Color.FromArgb(220, 0, 0, 0)))
                            g.DrawString(e.Text, e.Font, s, new RectangleF(e.R.X + 2, e.R.Y + 2, e.R.Width, e.R.Height), sf);
                    using (var b = new SolidBrush(e.Color)) g.DrawString(e.Text, e.Font, b, e.R, sf);
                    break;
                }
                case ElKind.Button:
                    PaintButton(g, e, e == hover);
                    break;
                case ElKind.Progress:
                {
                    using (var p = Rounded(e.R, 6))
                    using (var b = new SolidBrush(Color.FromArgb(160, 0, 0, 0))) g.FillPath(b, p);
                    float frac = e.Value < 0 ? 0.3f : Math.Max(0, Math.Min(100, e.Value)) / 100f;
                    float x = e.R.X;
                    if (e.Value < 0) x += (float)((Environment.TickCount / 8) % (int)(e.R.Width * 0.7f + 1));
                    var fill = new RectangleF(x, e.R.Y, Math.Max(e.R.Height, e.R.Width * frac), e.R.Height);
                    using (var p = Rounded(fill, 6))
                    using (var b = new LinearGradientBrush(fill, Color.FromArgb(230, 170, 70), Color.FromArgb(150, 30, 15), 90f)) g.FillPath(b, p);
                    using (var p = Rounded(e.R, 6)) using (var pen = new Pen(Color.FromArgb(200, 217, 166, 64), 1.5f)) g.DrawPath(pen, p);
                    break;
                }
                case ElKind.Input:
                    if (!offscreen) break;
                    using (var b = new SolidBrush(e.Box.BackColor)) g.FillRectangle(b, e.R);
                    using (var pen = new Pen(Color.FromArgb(150, 120, 90))) g.DrawRectangle(pen, e.R.X, e.R.Y, e.R.Width, e.R.Height);
                    using (var b = new SolidBrush(e.Box.Text.Length > 0 ? Gold : Color.FromArgb(140, 130, 110)))
                        g.DrawString(e.Box.Text.Length > 0 ? e.Box.Text : e.Cue, fInput, b, e.R.X + 4, e.R.Y + 5);
                    break;
                case ElKind.Toggle:
                {
                    using (var p = Rounded(e.R, 6))
                    using (var b = new SolidBrush(Color.FromArgb(e == hover ? 150 : 100, 0, 0, 0))) g.FillPath(b, p);
                    using (var b = new SolidBrush(Paper)) g.DrawString(e.Label, fBody, b, e.R.X + 14, e.R.Y + 11);
                    using (var b = new SolidBrush(Gold))
                    {
                        var sf = new StringFormat { Alignment = StringAlignment.Far };
                        g.DrawString("‹  " + e.Texts[e.Index] + "  ›", fBodyBold, b, new RectangleF(e.R.X + 180, e.R.Y + 11, e.R.Width - 194, 30), sf);
                    }
                    break;
                }
                case ElKind.Check:
                {
                    var box = new RectangleF(e.R.X, e.R.Y + 6, 24, 24);
                    using (var b = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.FillRectangle(b, box);
                    using (var pen = new Pen(Gold, 2f)) g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
                    if (e.Checked) using (var pen = new Pen(Gold, 3f)) g.DrawLines(pen, new[] { new PointF(box.X + 5, box.Y + 12), new PointF(box.X + 10, box.Y + 18), new PointF(box.X + 19, box.Y + 6) });
                    using (var b = new SolidBrush(Paper)) g.DrawString(e.Text, fBody, b, e.R.X + 36, e.R.Y + 6);
                    break;
                }
            }
        }

        void PaintButton(Graphics g, El e, bool hot)
        {
            if (e.Btn == BtnKind.Link)
            {
                using (var lf = new Font(fSmall, FontStyle.Underline))
                using (var b = new SolidBrush(hot ? Gold : Muted)) g.DrawString(e.Text, lf, b, e.R.X, e.R.Y + 10);
                return;
            }
            int radius = e.Btn == BtnKind.Big ? 12 : 8;
            using (var p = Rounded(e.R, radius))
            {
                Color top = !e.Enabled ? Color.FromArgb(70, 50, 46) : hot ? Color.FromArgb(170, 34, 22) : Color.FromArgb(125, 18, 12);
                Color bottom = !e.Enabled ? Color.FromArgb(46, 34, 32) : hot ? Color.FromArgb(92, 12, 8) : Color.FromArgb(58, 6, 4);
                using (var b = new LinearGradientBrush(e.R, top, bottom, 90f)) g.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(e.Enabled ? 230 : 120, 217, 166, 64), e.Btn == BtnKind.Big ? 3f : 2f)) g.DrawPath(pen, p);
            }
            Font f = e.Btn == BtnKind.Big ? fBig : e.Btn == BtnKind.Medium ? fMed : fBtnSmall;
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            Font owned = null;
            float size = f.Size;
            while (size > 12 && g.MeasureString(e.Text, f).Width > e.R.Width - 24)
            {
                size -= 2;
                if (owned != null) owned.Dispose();
                owned = f = new Font(f.FontFamily, size, f.Style, GraphicsUnit.Pixel);
            }
            using (var s = new SolidBrush(Color.FromArgb(200, 0, 0, 0))) g.DrawString(e.Text, f, s, new RectangleF(e.R.X + 2, e.R.Y + 2, e.R.Width, e.R.Height), sf);
            using (var b = new SolidBrush(e.Enabled ? Color.FromArgb(250, 214, 130) : Color.FromArgb(150, 140, 120))) g.DrawString(e.Text, f, b, e.R, sf);
            if (owned != null) owned.Dispose();
        }

        static GraphicsPath Rounded(RectangleF r, float a)
        {
            var p = new GraphicsPath();
            a = Math.Min(a, Math.Min(r.Width, r.Height) / 2f);
            p.AddArc(r.X, r.Y, 2 * a, 2 * a, 180, 90);
            p.AddArc(r.Right - 2 * a, r.Y, 2 * a, 2 * a, 270, 90);
            p.AddArc(r.Right - 2 * a, r.Bottom - 2 * a, 2 * a, 2 * a, 0, 90);
            p.AddArc(r.X, r.Bottom - 2 * a, 2 * a, 2 * a, 90, 90);
            p.CloseFigure();
            return p;
        }

        El Hit(Point p)
        {
            var q = new PointF(p.X / scale, p.Y / scale);
            for (int i = els.Count - 1; i >= 0; i--)
            {
                var e = els[i];
                if ((e.Kind == ElKind.Button || e.Kind == ElKind.Toggle || e.Kind == ElKind.Check) && e.R.Contains(q)) return e;
            }
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var h = Hit(e.Location);
            if (h != hover)
            {
                hover = h;
                Cursor = h != null && h.Enabled ? Cursors.Hand : Cursors.Default;
                if (h != null && h.Kind == ElKind.Toggle && screen == Screen.Settings && helpText != h.Help) { helpText = h.Help; Build(); hover = Hit(e.Location); }
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            var h = Hit(e.Location);
            if (h == null || !h.Enabled) return;
            if (h.Kind == ElKind.Button && h.Click != null) h.Click();
            else if (h.Kind == ElKind.Toggle)
            {
                h.Index = (h.Index + (e.Button == MouseButtons.Right ? h.Values.Length - 1 : 1)) % h.Values.Length;
                try { h.Changed(h.Values[h.Index]); }
                catch (Exception ex) { MessageBox.Show(this, "The setting could not be saved: " + ex.Message, Text); }
                helpText = h.Help;
                Build();
                Invalidate();
            }
            else if (h.Kind == ElKind.Check) { deleteSaves = !deleteSaves; Build(); Invalidate(); }
            base.OnMouseClick(e);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            var t = new System.Windows.Forms.Timer { Interval = 40 };
            t.Tick += delegate { if (els.Exists(x => x.Kind == ElKind.Progress && x.Value < 0)) Invalidate(); };
            t.Start();
        }

        void BrowseForGame()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose the Dungeon Keeper 2 folder (the one with DKII-DX.exe).", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var r = new GameDetector(opt).Check(d.SelectedPath);
                if (r.Found == null && r.Rejected.Count == 0)
                {
                    MessageBox.Show(this, "This folder does not contain Dungeon Keeper 2. Choose the folder that contains DKII-DX.exe.", Text,
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Detected(r);
            }
        }

        public InstallOptions MakeInstallOptions()
        {
            var o = new InstallOptions {
                Source = game.Folder, Target = target, Lcid = game.Lcid, LanguageName = game.LanguageName, Pack = pack,
                GpuMemoryMb = opt.GetInt("gpu-mem-mb", -1), Shortcuts = !opt.Has("no-shortcuts"), Firewall = !opt.Has("no-firewall"),
                UninstallEntry = !opt.Has("no-uninstall-entry"), NukemNet = !opt.Has("no-nukemnet")
            };
            return o;
        }

        void StartInstall()
        {
            var o = MakeInstallOptions();
            progressValue = 0; progressText = "Starting…";
            Go(Screen.Installing);
            var t = new Thread(delegate()
            {
                try
                {
                    var r = Installer.Install(o, (pc, text) => Ui(delegate { progressValue = pc; progressText = text; if (screen == Screen.Installing) { Build(); Invalidate(); } }));
                    Ui(delegate { report = r; Go(Screen.Done); });
                }
                catch (Exception ex)
                {
                    Log.Write("install failed: " + ex);
                    string msg = ex is UserError ? ex.Message
                        : ex is UnauthorizedAccessException || ex is IOException
                            ? "A file could not be written (" + ex.Message + "). Close the game if it is open, make sure the disk is not full, then try again."
                            : "Unexpected error: " + ex.Message;
                    Ui(delegate { errorText = msg; Go(Screen.Error); });
                }
            }) { IsBackground = true };
            t.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (screen == Screen.Installing || screen == Screen.Uninstalling || screen == Screen.Repairing) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        void PlayFromSetup()
        {
            try
            {
                string exe = Path.Combine(target, Util.LauncherExe);
                Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = target, UseShellExecute = true });
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, "The game could not start: " + ex.Message, Text); }
        }

        string PlayerNameSaved()
        {
            try
            {
                string f = Path.Combine(root, @"flame\dk2launcher-pseudo.txt");
                return File.Exists(f) ? File.ReadAllText(f).Trim() : "";
            }
            catch { return ""; }
        }

        static string CleanName(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").Trim())
                if ((char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.') && sb.Length < 9) sb.Append(c);
            return sb.ToString();
        }

        string Summary()
        {
            if (!File.Exists(Path.Combine(root, @"DK2-64\DK2-64-direct.exe"))) return "DK2-64 files are missing. Run DK2-64 Setup again to repair it.";
            string lang = Ini.Read(Installer.StatePath(root), "Install", "Language", "");
            string tex = Ini.Read(Ini64, "Remaster", "TexturesHD", "0");
            string texText = tex.EndsWith("2048") ? "HD textures 2048" : tex.EndsWith("1024") ? "HD textures 1024" : tex == "0" ? "original textures" : "HD textures";
            string rules = Ini.Read(IniR64, "Gameplay", "Legacy", "1") == "0" ? "Remaster 64 rules" : "original rules";
            return "Ready" + (lang.Length > 0 ? " · " + lang : "") + " · " + texText + " · " + rules;
        }

        public string HelperArgs(string extra)
        {
            string a = "--game-dir " + Util.Quote(root) + " --dk2-64 --smooth " + Ini.Read(Ini64, "Lanceur", "Fluidite", "max");
            if (Ini.Read(Ini64, "Lanceur", "Films", "1") == "0") a += " --no-movies";
            if (Ini.Read(Ini64, "Lanceur", "Overlay", "1") == "0") a += " --no-overlay";
            return a + extra;
        }

        void Launch(string extra, string running)
        {
            string helper = Path.Combine(root, @"DK2-64\DK2Launcher.exe");
            if (!File.Exists(helper)) { MessageBox.Show(this, "Some DK2-64 files are missing. Run DK2-64 Setup again to repair the installation.", Text); return; }
            string flameProblem = Installer.EnsureFlame(root);
            if (flameProblem != null) { MessageBox.Show(this, flameProblem, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Process p;
            string args = HelperArgs(extra);
            Log.Write("start " + helper + " " + args);
            try { p = Process.Start(new ProcessStartInfo(helper, args) { UseShellExecute = false, WorkingDirectory = root }); }
            catch (Exception ex) { MessageBox.Show(this, "The game could not start: " + ex.Message, Text); return; }
            progressText = running;
            Go(Screen.Running);
            Hide();
            var t = new Thread(delegate()
            {
                int exit = -1;
                using (p) { try { p.WaitForExit(); exit = p.ExitCode; } catch { } }
                Log.Write("helper exited " + exit);
                Ui(delegate
                {
                    Show(); Activate();
                    helpText = extra.Length > 0 && exit != 0
                        ? "The online game did not start or ended with an error. Check the invitation, or ask the host to start again."
                        : "";
                    statusLine = Summary();
                    Go(Screen.Home);
                    var th = new Thread(delegate() { var h = ZeroTierCheck.Diagnose(root); Ui(delegate { health = h; if (screen == Screen.Home) Go(Screen.Home); }); }) { IsBackground = true };
                    th.Start();
                });
            }) { IsBackground = true };
            t.Start();
        }

        void Play() { helpText = ""; Launch("", "Have fun! This window comes back when you quit the game."); }

        bool NameReady(out string name)
        {
            name = CleanName(nameBox.Text);
            if (name.Length == 0)
            {
                helpText = "Type your name first (letters and numbers, up to 9).";
                Go(Screen.Multiplayer);
                nameBox.Focus();
                return false;
            }
            nameBox.Text = name;
            return true;
        }

        void NukemNetHost()
        {
            bool found;
            helpText = NukemNetRegistration.OpenHost(root, out found);
            Log.Write("nukemnet button: " + helpText);
            if (!found)
            {
                try { System.Diagnostics.Process.Start("https://nukemnet.com/"); } catch { }
            }
            Go(Screen.Multiplayer);
        }

        void Host()
        {
            string name;
            if (!NameReady(out name)) return;
            Ini.Write(Installer.StatePath(root), "Multiplayer", "LastRole", "host");
            helpText = "";
            Launch(" --name " + name + " --private --host", "Hosting. Send the invitation to your friends; it is already copied.");
        }

        void Join()
        {
            string name;
            if (!NameReady(out name)) return;
            string network, address;
            if (!Invitation.TryParse(inviteBox.Text, out network, out address))
            {
                helpText = "That does not look like an invitation. Ask the host to copy it again and paste it here.";
                Go(Screen.Multiplayer);
                inviteBox.Focus();
                return;
            }
            string extra = " --name " + name;
            if (network != null)
            {
                try { SaveLauncherSetting("zt_join", network); }
                catch (Exception ex) { MessageBox.Show(this, "Could not save the invitation: " + ex.Message, Text); return; }
                extra += " --private";
            }
            Ini.Write(Installer.StatePath(root), "Multiplayer", "LastRole", "join");
            helpText = "";
            Launch(extra + " --join " + address, address == "ask" ? "Looking for games on your network…" : "Connecting to the host…");
        }

        void SaveLauncherSetting(string key, string value)
        {
            string f = Path.Combine(root, "DK2Launcher.ini");
            var lines = new List<string>();
            if (File.Exists(f)) foreach (string l in File.ReadAllLines(f)) if (!l.Trim().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)) lines.Add(l);
            lines.Add(key + "=" + value);
            File.WriteAllLines(f, lines.ToArray());
        }

        void FixConnection()
        {
            Go(Screen.Repairing);
            string result = Path.Combine(Path.GetTempPath(), "dk2-64-repair-" + Guid.NewGuid().ToString("N") + ".txt");
            var t = new Thread(delegate()
            {
                int code;
                bool ok = Util.RunElevated(Util.SelfPath(), "--repair-network --target " + Util.Quote(root) + " --result " + Util.Quote(result)
                                           + (Log.FilePath != null ? " --log " + Util.Quote(Log.FilePath + ".repair.log") : ""), out code);
                string text = "";
                try { if (File.Exists(result)) { text = File.ReadAllText(result); File.Delete(result); } } catch { }
                if (text.Length == 0) text = code == -1 ? "Windows did not give permission, so nothing was changed." : "The connection could not be fixed.";
                var h = ZeroTierCheck.Diagnose(root);
                Ui(delegate { health = h; helpText = text; Go(Screen.Home); });
            }) { IsBackground = true };
            t.Start();
        }

        void OpenSaves()
        {
            string d = Path.Combine(root, @"Data\Save");
            try { Directory.CreateDirectory(d); Process.Start(new ProcessStartInfo(d) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        }

        void UninstallFromLauncher()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Util.SelfPath(), "--uninstall --target " + Util.Quote(root)) { UseShellExecute = false });
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text); }
        }

        void DoUninstall()
        {
            progressValue = 0; progressText = "Removing DK2-64…";
            Go(Screen.Uninstalling);
            bool del = deleteSaves;
            var t = new Thread(delegate()
            {
                try
                {
                    Installer.Uninstall(target, del, !opt.Has("no-shortcuts"), !opt.Has("no-uninstall-entry"), !opt.Has("no-firewall"), !opt.Has("no-nukemnet"),
                        (pc, text) => Ui(delegate { progressValue = pc; progressText = text; Build(); Invalidate(); }));
                    Ui(delegate { Go(Screen.Uninstalled); });
                }
                catch (Exception ex)
                {
                    Log.Write("uninstall failed: " + ex);
                    string msg = ex is UserError ? ex.Message : "DK2-64 could not be removed completely: " + ex.Message;
                    Ui(delegate { errorText = msg; game = null; Go(Screen.Error); });
                }
            }) { IsBackground = true };
            t.Start();
        }

        public void SaveScreenshot(string png)
        {
            CreateControl();
            using (var bmp = new Bitmap(W, H))
            {
                using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.Black); Render(g, true); }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png)));
                bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        public string Dump()
        {
            var sb = new StringBuilder();
            sb.AppendLine("screen " + screen + " (" + W + "x" + H + ", background " + (background == null ? "fallback" : background.Width + "x" + background.Height) + ")");
            foreach (var e in els)
            {
                switch (e.Kind)
                {
                    case ElKind.Text: sb.AppendLine("text   | " + e.Text.Replace("\n", " / ")); break;
                    case ElKind.Button: sb.AppendLine("button | " + e.Text + " [" + e.Btn + (e.Primary ? ", Enter" : "") + "]"); break;
                    case ElKind.Progress: sb.AppendLine("progress | " + e.Value); break;
                    case ElKind.Input: sb.AppendLine("input  | " + (e.Box.Text.Length > 0 ? e.Box.Text : "(" + e.Cue + ")")); break;
                    case ElKind.Toggle: sb.AppendLine("toggle | " + e.Label + " = " + e.Texts[e.Index]); break;
                    case ElKind.Check: sb.AppendLine("check  | " + e.Text + " = " + e.Checked); break;
                }
            }
            return sb.ToString();
        }

        public void PrepareForScreenshot(string screenName, string gameRoot)
        {
            Screen s;
            try { s = (Screen)Enum.Parse(typeof(Screen), screenName, true); }
            catch { throw new UserError("Unknown screen: " + screenName); }
            if (gameRoot != null) { root = gameRoot; nameBox.Text = PlayerNameSaved(); statusLine = Summary(); }
            if (s == Screen.Installing || s == Screen.Uninstalling) { progressValue = 42; progressText = "Copying the game files…"; }
            if (s == Screen.Running) progressText = "Have fun! This window comes back when you quit the game.";
            if (s == Screen.Error && errorText.Length == 0) errorText = "Dungeon Keeper 2 - 64 bits is still running. Close the game and its window, then try again.";
            if (s == Screen.Done) report = new InstallReport { FirewallState = opt.Get("firewall-state", "ok") };
            Go(s);
        }

        public void SetTarget(string t) { target = t; existingInstall = Util.IsDk264Install(t); pack = Program.FindPack(opt); }
    }
}
