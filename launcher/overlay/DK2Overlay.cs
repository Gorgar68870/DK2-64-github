using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Overlay
{

    const int SceneObjects = 0x6EE540;
    const int CreatureVtable = 0x66D524;
    const int PlayerInterface = 0x6CEA10;
    const int UnderHandType = PlayerInterface + 0x1068 + 0x1C;
    const int UnderHandTag = PlayerInterface + 0x1068 + 0x20;
    const int PlayMode = 0x75AD4B;

    const int OffType = 0x36F, OffOwner = 0x28, OffLevel = 0x403, OffHealth = 0x40, OffTypeData = 0x370, TypeDataHealth = 0x692;

    public static readonly Color Stone = Color.FromArgb(20, 13, 9), StoneLight = Color.FromArgb(38, 26, 18),
        Gold = Color.FromArgb(214, 168, 76), GoldDim = Color.FromArgb(138, 109, 59), Blood = Color.FromArgb(139, 26, 26),
        Parchment = Color.FromArgb(232, 217, 181), Muted = Color.FromArgb(170, 150, 120), HealthOk = Color.FromArgb(150, 40, 30);
    public static float Scale = 1f;

    static IntPtr game;
    static Process proc;
    public static Bestiary Book;

    [STAThread]
    static int Main(string[] args)
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { try { SetProcessDPIAware(); } catch { } }
        Application.EnableVisualStyles();
        string dir = AppDomain.CurrentDomain.BaseDirectory;
        Book = Bestiary.Load(Path.Combine(dir, "bestiaire.json"));
        int pid = 0;
        string demo = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--pid") pid = int.Parse(args[i + 1]);
            if (args[i] == "--demo") demo = args[i + 1];
        }
        if (demo != null) return Demo.Run(demo);
        try { proc = Process.GetProcessById(pid); } catch { return 1; }
        game = OpenProcess(0x0410, false, pid);
        if (game == IntPtr.Zero) return 1;
        var ui = new Controller(proc);
        Application.Run(ui);
        return 0;
    }

    static readonly byte[] buf = new byte[8];
    public static uint U32(int a) { IntPtr r; return ReadProcessMemory(game, new IntPtr(a), buf, 4, out r) ? BitConverter.ToUInt32(buf, 0) : 0; }
    public static int U16(int a) { IntPtr r; return ReadProcessMemory(game, new IntPtr(a), buf, 2, out r) ? BitConverter.ToUInt16(buf, 0) : 0; }
    public static int U8(int a) { IntPtr r; return ReadProcessMemory(game, new IntPtr(a), buf, 1, out r) ? buf[0] : 0; }
    public static int I32(int a) { return (int)U32(a); }

    public class Hovered
{
    public string Name; public int Level, Health, MaxHealth, Attack, Owner;
    public bool Same(Hovered o)
    {
        return o != null && o.Name == Name && o.Level == Level && o.Health == Health && o.MaxHealth == MaxHealth && o.Attack == Attack && o.Owner == Owner;
    }
}

    public static Hovered HoveredCreature()
    {
        int tag = U16(UnderHandTag);
        if (tag <= 0 || tag >= 4096) return null;
        uint obj = U32(SceneObjects + 4 * tag);
        if (obj == 0 || U32((int)obj) != CreatureVtable) return null;
        var t = Book.TypeById(U8((int)obj + OffType));
        if (t == null) return null;
        int level = Math.Max(1, Math.Min(10, U8((int)obj + OffLevel)));
        uint data = U32((int)obj + OffTypeData);
        int baseHealth = data != 0 ? U16((int)data + TypeDataHealth) : 0;
        double ratio = t.pv[0] > 0 ? t.pv[level - 1] / t.pv[0] : 1;
        int max = baseHealth > 0 ? (int)Math.Round(baseHealth * ratio) : (int)t.pv[level - 1];
        int health = I32((int)obj + OffHealth);
        return new Hovered
        {
            Name = t.nom, Level = level, Health = health, MaxHealth = Math.Max(max, health),
            Attack = (int)t.attaque[level - 1], Owner = U16((int)obj + OffOwner),
        };
    }

    public static bool InLevel() { int m = I32(PlayMode); return m >= 1 && m <= 3; }

    public static Color OwnerColor(int pid)
    {
        switch (pid)
        {
            case 1: return Color.FromArgb(210, 210, 210);
            case 3: return Color.FromArgb(200, 40, 30);
            case 4: return Color.FromArgb(50, 90, 210);
            case 5: return Color.FromArgb(40, 160, 60);
            case 6: return Color.FromArgb(220, 190, 40);
            case 7: return Color.FromArgb(230, 230, 230);
            default: return Muted;
        }
    }

    public static IntPtr GameWindow(Process p)
    {
        IntPtr found = IntPtr.Zero;
        long bestArea = 0;
        EnumWindows((h, l) =>
        {
            uint wpid;
            GetWindowThreadProcessId(h, out wpid);
            if (wpid != p.Id || !IsWindowVisible(h)) return true;
            RECT r;
            GetWindowRect(h, out r);
            long area = (long)(r.R - r.L) * (r.B - r.T);
            if (area > bestArea) { bestArea = area; found = h; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static Font UiFont(float px, bool bold = false)
    {
        return new Font("Palatino Linotype", px * Scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
    }

    public static void Prepare(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
    }

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);

    public static bool IsAbove(IntPtr mine, IntPtr game)
    {
        for (IntPtr h = GetWindow(game, 3); h != IntPtr.Zero; h = GetWindow(h, 3))
            if (h == mine) return true;
        return false;
    }
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr p, IntPtr a, byte[] b, int n, out IntPtr r);
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    public const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
}

public class Creature
{
    public int id;
    public string nom, camp, obtenir;
    public List<Dictionary<string, object>> salles, capacites;
    public List<string> sacrifices;
    public double[] pv, attaque, salaire, xp;
    public double vitesse;
}

public class CreatureType
{
    public int id;
    public string nom;
    public double[] pv, attaque;
}

public class Spell
{
    public int id, mana, entretien;
    public string nom, cout, description, normal, renforce, change, note;
}

public class Bestiary
{
    public string source;
    public List<Creature> creatures;
    public List<CreatureType> types;
    public List<Spell> sorts;
    public Creature ById(int id) { foreach (var c in creatures) if (c.id == id) return c; return null; }
    public CreatureType TypeById(int id) { foreach (var t in types) if (t.id == id) return t; return null; }
    public static Bestiary Load(string path)
    {
        return new JavaScriptSerializer().Deserialize<Bestiary>(File.ReadAllText(path, Encoding.UTF8));
    }
}

class OverlayForm : Form
{
    readonly bool clickThrough;
    public OverlayForm(bool clickThrough)
    {
        this.clickThrough = clickThrough;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Overlay.Stone;
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000  | 0x00000080  | 0x00000008 ;
            if (clickThrough) cp.ExStyle |= 0x00080000  | 0x00000020 ;
            return cp;
        }
    }
    const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = new IntPtr(MA_NOACTIVATE); return; }
        base.WndProc(ref m);
    }

    Rectangle at;
    public void ShowAt(Rectangle r, IntPtr game)
    {
        if (Visible && r == at && Overlay.IsAbove(Handle, game)) return;
        at = r;
        Overlay.SetWindowPos(Handle, Overlay.HWND_TOPMOST, r.X, r.Y, r.Width, r.Height, Overlay.SWP_NOACTIVATE | Overlay.SWP_SHOWWINDOW);
        if (!Visible) Visible = true;
    }
    public void Conceal() { if (Visible) Hide(); }
}

class Tooltip : OverlayForm
{
    Overlay.Hovered h;
    public Tooltip() : base(true) { Opacity = 0.93; }
    public void Set(Overlay.Hovered value) { if (value.Same(h)) return; h = value; Invalidate(); }
    public Size Measure()
    {
        using (var g = CreateGraphics())
        using (var f = Overlay.UiFont(15, true))
        using (var s = Overlay.UiFont(13))
        {
            int w = (int)Math.Max(g.MeasureString(h.Name + "   lvl. 10", f).Width,
                                  g.MeasureString("HP 36000 / 36000    Attack 5040", s).Width) + (int)(18 * Overlay.Scale);
            return new Size(w, (int)(54 * Overlay.Scale));
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (h == null) return;
        var g = e.Graphics;
        Overlay.Prepare(g);
        float k = Overlay.Scale, pad = 8 * k;
        using (var border = new Pen(Overlay.GoldDim, 1.5f * k)) g.DrawRectangle(border, 0.75f * k, 0.75f * k, Width - 1.5f * k, Height - 1.5f * k);
        using (var owner = new SolidBrush(Overlay.OwnerColor(h.Owner))) g.FillRectangle(owner, 0, 0, 3 * k, Height);
        using (var f = Overlay.UiFont(15, true))
        using (var s = Overlay.UiFont(13))
        using (var gold = new SolidBrush(Overlay.Gold))
        using (var text = new SolidBrush(Overlay.Parchment))
        using (var muted = new SolidBrush(Overlay.Muted))
        {
            g.DrawString(h.Name, f, gold, pad, 4 * k);
            string lvl = "lvl. " + h.Level;
            g.DrawString(lvl, s, muted, Width - pad - g.MeasureString(lvl, s).Width, 6 * k);
            float barY = 25 * k, barW = Width - 2 * pad;
            double frac = h.MaxHealth > 0 ? Math.Max(0, Math.Min(1, h.Health / (double)h.MaxHealth)) : 0;
            using (var back = new SolidBrush(Overlay.StoneLight)) g.FillRectangle(back, pad, barY, barW, 5 * k);
            using (var hp = new SolidBrush(Overlay.HealthOk)) g.FillRectangle(hp, pad, barY, (float)(barW * frac), 5 * k);
            g.DrawString("HP " + Math.Max(0, h.Health) + " / " + h.MaxHealth + "    Attack " + h.Attack, s, text, pad, 32 * k);
        }
    }
}

class BookButton : OverlayForm
{
    bool hover;
    public event Action Clicked;
    public BookButton() : base(false) { Cursor = Cursors.Hand; BackColor = Color.Magenta; TransparencyKey = Color.Magenta; }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Clicked != null) Clicked(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Overlay.Prepare(g);
        float w = Width, h = Height, k = w / 56f;
        using (var bg = new SolidBrush(hover ? Overlay.StoneLight : Overlay.Stone)) g.FillEllipse(bg, 1, 1, w - 2, h - 2);
        using (var ring = new Pen(hover ? Overlay.Gold : Overlay.GoldDim, 2.2f * k)) g.DrawEllipse(ring, 2, 2, w - 4, h - 4);

        var cover = new RectangleF(16 * k, 13 * k, 25 * k, 30 * k);
        using (var pages = new SolidBrush(Overlay.Parchment)) g.FillRectangle(pages, cover.X + 3 * k, cover.Y + 2 * k, cover.Width, cover.Height - 2 * k);
        using (var red = new SolidBrush(Overlay.Blood)) g.FillRectangle(red, cover);
        using (var gold = new Pen(Overlay.Gold, 1.6f * k))
        {
            g.DrawRectangle(gold, cover.X + 3 * k, cover.Y + 3 * k, cover.Width - 6 * k, cover.Height - 6 * k);

            float cx = cover.X + cover.Width / 2 + 1 * k, cy = cover.Y + cover.Height / 2 + 2 * k, rr = 4.5f * k;
            g.DrawEllipse(gold, cx - rr, cy - rr, 2 * rr, 2 * rr);
            g.DrawBezier(gold, cx - rr, cy - 1 * k, cx - 8 * k, cy - 4 * k, cx - 7 * k, cy - 9 * k, cx - 4 * k, cy - 11 * k);
            g.DrawBezier(gold, cx + rr, cy - 1 * k, cx + 8 * k, cy - 4 * k, cx + 7 * k, cy - 9 * k, cx + 4 * k, cy - 11 * k);
        }
        using (var spine = new SolidBrush(Color.FromArgb(90, 14, 14))) g.FillRectangle(spine, cover.X, cover.Y, 3 * k, cover.Height);
    }
}

class BestiaryPanel : OverlayForm
{
    string camp = "Keeper";
    Creature sel;
    Spell selSpell;
    readonly List<KeyValuePair<RectangleF, Action>> hits = new List<KeyValuePair<RectangleF, Action>>();
    public event Action CloseRequested;
    public BestiaryPanel() : base(false) { Opacity = 0.96; }
    static string CreatureCamp(string value)
    {
        return value == "Gardien" || value == "Keeper" ? "Keeper" : value == "Heros" || value == "Hero" || value == "Heroes" ? "Hero" : value;
    }
    public void Select(Creature c) { sel = c; camp = CreatureCamp(c.camp); Invalidate(); }
    public void SelectSpell(Spell s) { selSpell = s; camp = "Spells"; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        foreach (var h in hits) if (h.Key.Contains(e.Location)) { h.Value(); return; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Overlay.Prepare(g);
        hits.Clear();
        float k = Overlay.Scale, pad = 16 * k;
        using (var border = new Pen(Overlay.GoldDim, 2f * k)) g.DrawRectangle(border, k, k, Width - 2 * k, Height - 2 * k);
        using (var title = Overlay.UiFont(24, true))
        using (var head = Overlay.UiFont(15, true))
        using (var body = Overlay.UiFont(14))
        using (var small = Overlay.UiFont(12))
        using (var gold = new SolidBrush(Overlay.Gold))
        using (var text = new SolidBrush(Overlay.Parchment))
        using (var muted = new SolidBrush(Overlay.Muted))
        using (var red = new SolidBrush(Overlay.Blood))
        using (var line = new Pen(Overlay.GoldDim, 1f * k))
        {
            g.DrawString("Bestiary", title, gold, pad, pad * 0.7f);
            var close = new RectangleF(Width - pad - 22 * k, pad * 0.8f, 22 * k, 22 * k);
            g.DrawString("×", title, muted, close.X, close.Y - 6 * k);
            hits.Add(new KeyValuePair<RectangleF, Action>(close, () => { if (CloseRequested != null) CloseRequested(); }));

            float y = pad * 0.7f + 40 * k, x = pad;
            var tabs = Overlay.Book.sorts != null && Overlay.Book.sorts.Count > 0 ? new[] { "Keeper", "Hero", "Spells" } : new[] { "Keeper", "Hero" };
            foreach (var tab in tabs)
            {
                string label = tab == "Keeper" ? "Keepers" : tab == "Hero" ? "Heroes" : "Spells";
                var size = g.MeasureString(label, head);
                var r = new RectangleF(x, y, size.Width + 16 * k, size.Height + 6 * k);
                if (tab == camp) using (var b = new SolidBrush(Overlay.StoneLight)) g.FillRectangle(b, r);
                g.DrawString(label, head, tab == camp ? gold : muted, x + 8 * k, y + 3 * k);
                string t = tab;
                hits.Add(new KeyValuePair<RectangleF, Action>(r, () => { camp = t; sel = null; Invalidate(); }));
                x += r.Width + 6 * k;
            }
            y += 34 * k;
            g.DrawLine(line, pad, y, Width - pad, y);
            y += 8 * k;
            if (camp == "Spells") { PaintSpells(g, k, pad, y, title, head, body, small, gold, text, muted, red, line); return; }

            float listW = 170 * k, ly = y;
            foreach (var c in Overlay.Book.creatures)
            {
                if (CreatureCamp(c.camp) != camp) continue;
                if (sel == null) sel = c;
                var r = new RectangleF(pad, ly, listW, 22 * k);
                if (c == sel) using (var b = new SolidBrush(Overlay.StoneLight)) g.FillRectangle(b, r);
                g.DrawString(Display(c.nom), body, c == sel ? gold : text, pad + 6 * k, ly + 2 * k);
                Creature cc = c;
                hits.Add(new KeyValuePair<RectangleF, Action>(r, () => { sel = cc; Invalidate(); }));
                ly += 24 * k;
            }
            g.DrawLine(line, pad + listW + 8 * k, y, pad + listW + 8 * k, Height - pad);
            if (sel == null) return;

            float px = pad + listW + 22 * k, pw = Width - px - pad, py = y;
            g.DrawString(Display(sel.nom), Overlay.UiFont(20, true), gold, px, py);
            py += 30 * k;
            Func<string, string, float> section = (label, content) =>
            {
                if (string.IsNullOrEmpty(content)) return 0;
                g.DrawString(label, head, red, px, py);
                var area = new RectangleF(px, py + 20 * k, pw, 400 * k);
                var size = g.MeasureString(content, body, (int)pw);
                g.DrawString(content, body, text, area);
                float used = 20 * k + size.Height + 8 * k;
                py += used;
                return used;
            };
            var rooms = new List<string>();
            foreach (var s in sel.salles)
            {
                int min = Convert.ToInt32(s["min"]);
                rooms.Add(Display((string)s["salle"]) + (min > 0 ? " (" + min + " tiles min.)" : ""));
            }
            string attract = rooms.Count > 0 ? string.Join(" + ", rooms) + (CreatureCamp(sel.camp) == "Hero" ? ", a free Lair and a Portal (Human faction)." : ", a free Lair and a Portal.") : "";
            section("How to attract", (attract + " " + Display(sel.obtenir)).Trim());
            if (sel.sacrifices.Count > 0) section("Temple sacrifice", string.Join("\n", sel.sacrifices.ConvertAll(Display)));
            var abil = new List<string>();
            foreach (var a in sel.capacites) abil.Add(Display((string)a["nom"]) + " : level " + Convert.ToInt32(a["niveau"]));
            section("Abilities", abil.Count > 0 ? string.Join("\n", abil) : "None (melee).");

            g.DrawString("Levels", head, red, px, py);
            py += 22 * k;
            int[] levels = { 1, 4, 7, 10 };
            float col0 = px, colW = (pw - 90 * k) / levels.Length;
            g.DrawString("", small, muted, col0, py);
            for (int i = 0; i < levels.Length; i++) g.DrawString("lvl. " + levels[i], small, muted, col0 + 90 * k + i * colW, py);
            py += 20 * k;
            Action<string, double[]> row = (label, v) =>
            {
                g.DrawString(label, body, muted, col0, py);
                for (int i = 0; i < levels.Length; i++) g.DrawString(((int)v[levels[i] - 1]).ToString(), body, text, col0 + 90 * k + i * colW, py);
                py += 20 * k;
            };
            row("HP", sel.pv);
            row("Attack", sel.attaque);
            row("Pay", sel.salaire);
            row("XP to next", sel.xp);
            g.DrawString("Game values (Creatures.kwd), including level bonuses.", small, muted, px, Height - pad - 16 * k);
        }
    }

    void PaintSpells(Graphics g, float k, float pad, float y, Font title, Font head, Font body, Font small, Brush gold,
                     Brush text, Brush muted, Brush red, Pen line)
    {
        float listW = 200 * k, ly = y;
        foreach (var s in Overlay.Book.sorts)
        {
            if (selSpell == null) selSpell = s;
            var r = new RectangleF(pad, ly, listW, 22 * k);
            if (s == selSpell) using (var b = new SolidBrush(Overlay.StoneLight)) g.FillRectangle(b, r);
            g.DrawString(Display(s.nom), body, s == selSpell ? gold : text, pad + 6 * k, ly + 2 * k);
            Spell ss = s;
            hits.Add(new KeyValuePair<RectangleF, Action>(r, () => { selSpell = ss; Invalidate(); }));
            ly += 24 * k;
        }
        g.DrawLine(line, pad + listW + 8 * k, y, pad + listW + 8 * k, Height - pad);
        if (selSpell == null) return;
        float px = pad + listW + 22 * k, pw = Width - px - pad, py = y;
        using (var big = Overlay.UiFont(20, true)) g.DrawString(Display(selSpell.nom), big, gold, px, py);
        py += 30 * k;
        Action<string, string> section = (label, content) =>
        {
            if (string.IsNullOrEmpty(content)) return;
            g.DrawString(label, head, red, px, py);
            var size = g.MeasureString(content, body, (int)pw);
            g.DrawString(content, body, text, new RectangleF(px, py + 20 * k, pw, size.Height + 4 * k));
            py += 20 * k + size.Height + 8 * k;
        };
        string cost = !string.IsNullOrEmpty(selSpell.cout) ? selSpell.cout
                    : (selSpell.mana > 0 ? selSpell.mana + " mana" : "free");
        section("Cost", Display(cost) + ".");
        section("Effect", Display(selSpell.description));
        if (!string.IsNullOrEmpty(selSpell.normal)) section("Normal", Display(selSpell.normal) + ".");
        if (!string.IsNullOrEmpty(selSpell.renforce)) section("Upgraded (Library research)", Display(selSpell.renforce) + ".");
        section("What changes", Display(selSpell.change).TrimEnd('.') + ".");
        section("Human Edition", Display(selSpell.note).Replace("Human Edition: ", ""));
        g.DrawString("Game values (KeeperSpells.kwd).", small, muted, px, Height - pad - 16 * k);
    }

    static string Display(string s) { return s ?? ""; }
}

class Controller : ApplicationContext
{
    readonly Process proc;
    readonly Tooltip tip = new Tooltip();
    readonly BookButton book = new BookButton();
    readonly BestiaryPanel panel = new BestiaryPanel();
    readonly Timer timer = new Timer { Interval = 50 };
    IntPtr gameWnd;
    bool panelOpen;

    public Controller(Process p)
    {
        proc = p;
        book.Clicked += () => { panelOpen = !panelOpen; if (!panelOpen) panel.Conceal(); Tick(); };
        panel.CloseRequested += () => { panelOpen = false; panel.Conceal(); };
        timer.Tick += (s, e) => Tick();
        timer.Start();
    }

    void Tick()
    {
        proc.Refresh();
        if (proc.HasExited) { ExitThread(); return; }
        if (gameWnd == IntPtr.Zero || !Overlay.IsWindowVisible(gameWnd)) gameWnd = Overlay.GameWindow(proc);
        IntPtr fg = Overlay.GetForegroundWindow();
        bool front = gameWnd != IntPtr.Zero && fg == gameWnd && !Overlay.IsIconic(gameWnd);
        bool level = front && Overlay.InLevel();
        if (!level) { HideAll(); return; }
        Overlay.RECT r;
        Overlay.GetWindowRect(gameWnd, out r);
        int w = r.R - r.L, h = r.B - r.T;
        Overlay.Scale = Math.Max(1f, h / 1080f);
        int bs = (int)(56 * Overlay.Scale);
        Point c;
        Overlay.GetCursorPos(out c);

        bool nearBook = c.X >= r.R - 3 * bs && c.Y >= r.T + (int)(h * 0.08) && c.Y <= r.T + (int)(h * 0.5);
        if (panelOpen || nearBook) book.ShowAt(new Rectangle(r.R - bs - (int)(14 * Overlay.Scale), r.T + (int)(h * 0.22), bs, bs), gameWnd);
        else book.Conceal();
        if (panelOpen)
        {
            int pw = (int)Math.Min(w * 0.42, 720 * Overlay.Scale), ph = (int)Math.Min(h * 0.8, 560 * Overlay.Scale);
            panel.ShowAt(new Rectangle(r.R - pw - bs - (int)(28 * Overlay.Scale), r.T + (int)(h * 0.12), pw, ph), gameWnd);
        }
        var hov = panelOpen ? null : Overlay.HoveredCreature();
        if (hov == null) { tip.Conceal(); return; }
        tip.Set(hov);
        var size = tip.Measure();
        int x = Math.Min(c.X + (int)(22 * Overlay.Scale), r.R - size.Width), y = Math.Min(c.Y + (int)(26 * Overlay.Scale), r.B - size.Height);
        tip.ShowAt(new Rectangle(x, y, size.Width, size.Height), gameWnd);
    }

    void HideAll() { tip.Conceal(); book.Conceal(); panel.Conceal(); }
}

static class Demo
{
    public static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        Overlay.Scale = 1.5f;
        var c = Overlay.Book.ById(4) ?? Overlay.Book.creatures[0];
        var tip = new Tooltip();
        tip.Set(new Overlay.Hovered { Name = c.nom, Level = 6, Health = 3700, MaxHealth = (int)c.pv[5], Attack = (int)c.attaque[5], Owner = 3 });
        Shot(tip, tip.Measure(), Path.Combine(dir, "infobulle.png"));
        var book = new BookButton();
        Shot(book, new Size(84, 84), Path.Combine(dir, "livre.png"));
        var panel = new BestiaryPanel();
        panel.Select(c);
        Shot(panel, new Size(1080, 840), Path.Combine(dir, "bestiaire-gardien.png"));
        var hero = Overlay.Book.ById(30) ?? c;
        panel.Select(hero);
        Shot(panel, new Size(1080, 840), Path.Combine(dir, "bestiaire-heros.png"));
        if (Overlay.Book.sorts != null)
            foreach (var s in Overlay.Book.sorts)
                if (s.id == 4 || s.id == 6)
                {
                    panel.SelectSpell(s);
                    Shot(panel, new Size(1080, 840), Path.Combine(dir, "bestiaire-sort-" + s.id + ".png"));
                }
        return 0;
    }

    static void Shot(Form f, Size s, string path)
    {
        f.Size = s;
        f.Location = new Point(-5000, -5000);
        var created = f.Handle;
        using (var bmp = new Bitmap(s.Width, s.Height))
        {
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, s));
            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }
}
