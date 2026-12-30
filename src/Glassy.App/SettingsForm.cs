using System.Diagnostics;
using System.Globalization;
using Glassy.Core;

namespace Glassy.App;

/// <summary>Multi-page settings: General (window, performance, panel order) plus one page per hardware type. Every edit applies live.</summary>
public sealed class SettingsForm : Form
{
    static readonly Color Bg = Color.FromArgb(28, 20, 40), Bg2 = Color.FromArgb(42, 31, 60), Fg = Color.FromArgb(235, 225, 250), Dim = Color.FromArgb(170, 155, 195);
    readonly AppConfig cfg; readonly Engine engine; readonly Action changed;
    readonly Updater updater;   // null in --selftest
    readonly ListBox nav = new(); readonly Panel host = new();
    static readonly PanelKind[] Kinds = { PanelKind.Cpu, PanelKind.Ram, PanelKind.Gpu, PanelKind.Network, PanelKind.Drives, PanelKind.TopProcesses, PanelKind.Uptime, PanelKind.Clipboard, PanelKind.Battery, PanelKind.Weather, PanelKind.Iis, PanelKind.HyperV, PanelKind.FileShare, PanelKind.AiUsage };

    static string PageName(PanelKind k) => k switch
    {
        PanelKind.Cpu => "CPU", PanelKind.Ram => "Memory", PanelKind.Gpu => "GPU", PanelKind.Network => "Network",
        PanelKind.Drives => "Drives", PanelKind.TopProcesses => "Top processes", PanelKind.Clipboard => "Clipboard", PanelKind.Battery => "Battery",
        PanelKind.Weather => "Weather", PanelKind.Iis => "IIS", PanelKind.HyperV => "Hyper-V", PanelKind.FileShare => "File shares", PanelKind.AiUsage => "AI usage", _ => "Uptime",
    };

    public SettingsForm(AppConfig cfg, Engine engine, Action changed, Updater updater = null)
    {
        this.cfg = cfg; this.engine = engine; this.changed = changed; this.updater = updater;
        Text = "Glassy System Gadget - Settings"; ClientSize = new Size(820, 640); MinimumSize = new Size(700, 480);
        StartPosition = FormStartPosition.CenterScreen; BackColor = Bg; ForeColor = Fg; Font = new Font("Segoe UI", 9f);
        nav.Dock = DockStyle.Left; nav.Width = 170; nav.BackColor = Bg2; nav.ForeColor = Fg; nav.BorderStyle = BorderStyle.None;
        nav.Font = new Font("Segoe UI", 10.5f); nav.ItemHeight = 30; nav.DrawMode = DrawMode.OwnerDrawFixed;
        nav.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            e.Graphics.FillRectangle(new SolidBrush(e.State.HasFlag(DrawItemState.Selected) ? Color.FromArgb(90, 50, 130) : Bg2), e.Bounds);
            TextRenderer.DrawText(e.Graphics, nav.Items[e.Index].ToString(), nav.Font, new Rectangle(e.Bounds.X + 12, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height), Fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        nav.Items.Add("General"); nav.Items.Add("Theme"); foreach (var k in Kinds) nav.Items.Add(PageName(k)); nav.Items.Add("Updates"); nav.Items.Add("About");
        host.Dock = DockStyle.Fill; host.AutoScroll = true; host.BackColor = Bg;
        Controls.Add(host); Controls.Add(nav);
        nav.SelectedIndexChanged += (_, _) => ShowPage(nav.SelectedIndex);
        nav.SelectedIndex = 0;
    }

    /// <summary>Headless check (--selftest): builds every page against live data and returns how many were built.</summary>
    bool shotMode;
    protected override bool ShowWithoutActivation => shotMode;

    /// <summary>--selftest --page: renders one page to a PNG. WinForms only paints child controls of a shown window, so
    /// it is shown fully transparent, off-screen, out of the taskbar and without taking focus, then captured.</summary>
    internal void SavePage(string name, string png)
    {
        shotMode = true; Opacity = 0; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; Location = new Point(-32000, -32000);
        Show(); Application.DoEvents();
        int i = Math.Max(0, nav.Items.IndexOf(name));
        nav.SelectedIndex = i; ShowPage(i);   // explicit: selecting the already-selected General fires no change event, leaving BuildAllPages' last page up
        Application.DoEvents();
        using var bmp = new Bitmap(Width, Height);
        DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
        bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
    }

    internal int BuildAllPages()
    {
        for (int i = 0; i <= Kinds.Length + 3; i++) ShowPage(i);
        return Kinds.Length + 4;
    }

    void ShowPage(int i)
    {
        foreach (Control c in host.Controls) c.Dispose();
        host.Controls.Clear();
        host.Controls.Add(i == 0 ? GeneralPage() : i == 1 ? ThemePage() : i == Kinds.Length + 2 ? UpdatesPage() : i == Kinds.Length + 3 ? AboutPage() : KindPage(Kinds[i - 2]));
    }

    /// <summary>Rebuilds the page in place, for a choice that changes which settings it has.</summary>
    void ReloadPage() { int y = -host.AutoScrollPosition.Y; ShowPage(nav.SelectedIndex); host.AutoScrollPosition = new Point(0, y); }

    // ------------------------------------------------------------ control helpers
    TableLayoutPanel Table()
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(18, 14, 18, 8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return t;
    }
    void Row(TableLayoutPanel t, string label, Control c)
    {
        t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 8, 7) });
        c.Margin = new Padding(0, 3, 0, 3); t.Controls.Add(c);
    }
    Label Note(string s) => new() { Text = s, AutoSize = true, ForeColor = Dim, MaximumSize = new Size(380, 0), Margin = new Padding(0, 4, 0, 4) };
    Label Heading(string s) => new() { Text = s, AutoSize = true, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Padding = new Padding(18, 14, 0, 0), Dock = DockStyle.Top };

    NumericUpDown Num(decimal min, decimal max, decimal val, int dec, decimal inc, Action<decimal> set)
    {
        var n = new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = dec, Increment = inc, Width = 110, BackColor = Bg2, ForeColor = Fg };
        n.Value = Math.Clamp(val, min, max);
        n.ValueChanged += (_, _) => { set(n.Value); changed(); };
        return n;
    }
    CheckBox Chk(string text, bool val, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Checked = val, AutoSize = true };
        c.CheckedChanged += (_, _) => { set(c.Checked); changed(); };
        return c;
    }
    ComboBox Combo<T>(T cur, Action<T> set) where T : struct, Enum
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, FlatStyle = FlatStyle.Flat, BackColor = Bg2, ForeColor = Fg };
        foreach (var v in Enum.GetValues<T>()) c.Items.Add(v);
        c.SelectedItem = cur;
        c.SelectedIndexChanged += (_, _) => { set((T)c.SelectedItem!); changed(); };
        return c;
    }
    Button Btn(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Bg2, ForeColor = Fg, Padding = new Padding(8, 2, 8, 2) };
        b.FlatAppearance.BorderColor = Color.FromArgb(120, 80, 170); b.Click += (_, _) => click(); return b;
    }
    /// <summary>A button whose fill shows the current colour and whose label shows its hex; click opens the
    /// system colour picker. Rebuilds the current page on a change so the swatch itself repaints.</summary>
    Button ColorSwatch(string hex, Action<string> set)
    {
        Color Parse(string h) { try { return ColorTranslator.FromHtml(h); } catch (Exception ex) when (ex is FormatException || ex is ArgumentException) { return Color.Magenta; } }
        var c = Parse(hex);
        double luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
        var b = new Button { Text = hex.ToUpperInvariant(), Width = 100, Height = 26, FlatStyle = FlatStyle.Flat, BackColor = c, ForeColor = luma > 0.5 ? Color.Black : Color.White };
        b.FlatAppearance.BorderColor = Color.FromArgb(120, 80, 170);
        b.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { Color = c, FullOpen = true };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            set($"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}");
            changed(); ShowPage(nav.SelectedIndex);
        };
        return b;
    }

    // ------------------------------------------------------------ General page
    Control GeneralPage()
    {
        var g = cfg.Global; var page = new Panel { Dock = DockStyle.Top, AutoSize = true };
        var t = Table();
        Row(t, "Window mode", Combo(g.Mode, v => g.Mode = v));
        Row(t, "Dock to screen edge", Combo(g.Dock, v => g.Dock = v));
        Row(t, "", Chk("Extra columns are part of the dock (push windows away too)", g.DockExtraColumns, v => g.DockExtraColumns = v));
        var mon = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, FlatStyle = FlatStyle.Flat, BackColor = Bg2, ForeColor = Fg };
        var scr = Screen.AllScreens; for (int i = 0; i < scr.Length; i++) mon.Items.Add($"Monitor {i + 1}{(scr[i].Primary ? " (primary)" : "")}");
        mon.SelectedIndex = Math.Clamp(g.Monitor, 0, scr.Length - 1); mon.SelectedIndexChanged += (_, _) => { g.Monitor = mon.SelectedIndex; changed(); };
        Row(t, "Monitor (used when docked)", mon);
        Row(t, "Widget width (px)", Num(240, 900, g.Width, 0, 10, v => g.Width = (int)v));
        var op = new TrackBar { Minimum = 20, Maximum = 100, TickFrequency = 10, Value = (int)Math.Clamp(g.Opacity * 100, 20, 100), Width = 220, AutoSize = false, Height = 30 };
        op.ValueChanged += (_, _) => { g.Opacity = op.Value / 100.0; changed(); };
        Row(t, "Panel opacity", op);
        Row(t, "", Chk("Click-through (reopen Settings from the tray icon)", g.ClickThrough, v => g.ClickThrough = v));
        Row(t, "", Chk("Lock position (no dragging)", g.LockPosition, v => g.LockPosition = v));
        Row(t, "", Chk("Start with Windows", g.StartWithWindows, v => g.StartWithWindows = v));
        Row(t, "", Chk("Show tray icon (same menu as right-clicking the widget)", g.TrayIcon, v => g.TrayIcon = v));
        page.Controls.Add(t);

        var perf = Table(); perf.Dock = DockStyle.Top;
        Row(perf, "Process priority", Combo(g.Priority, v => g.Priority = v));
        Row(perf, "Update interval (ms)", Num(100, 5000, g.TickMs, 0, 100, v => g.TickMs = (int)v));
        Row(perf, "", Chk("Efficiency mode (EcoQoS: runs on efficient cores when possible)", g.EcoQos, v => g.EcoQos = v));
        Row(perf, "", Chk("Release unused memory periodically", g.TrimMemory, v => g.TrimMemory = v));

        var order = new CheckedListBox { Height = 190, Width = 260, BackColor = Bg2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, CheckOnClick = true };
        void FillOrder(int select)
        {
            order.Items.Clear();
            foreach (var p in cfg.Panels) order.Items.Add(PageName(p.Kind), p.Enabled);
            if (order.Items.Count > 0) order.SelectedIndex = Math.Clamp(select, 0, order.Items.Count - 1);
        }
        FillOrder(0);
        order.ItemCheck += (_, e) =>
        {
            if (e.Index >= cfg.Panels.Count) return;
            // Battery has no "enabled" user preference - visibility is hardware detection only (see KindPage).
            if (cfg.Panels[e.Index].Kind == PanelKind.Battery) { e.NewValue = CheckState.Checked; return; }
            cfg.Panels[e.Index].Enabled = e.NewValue == CheckState.Checked; changed();
        };
        void Move(int d)
        {
            int i = order.SelectedIndex, j = i + d; if (i < 0 || j < 0 || j >= cfg.Panels.Count) return;
            (cfg.Panels[i], cfg.Panels[j]) = (cfg.Panels[j], cfg.Panels[i]); FillOrder(j); changed();
        }
        var btns = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
        btns.Controls.Add(Btn("Move up", () => Move(-1))); btns.Controls.Add(Btn("Move down", () => Move(1)));
        var orderRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(18, 4, 0, 8) };
        orderRow.Controls.Add(order); orderRow.Controls.Add(btns);

        var reset = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(18, 4, 0, 16) };
        reset.Controls.Add(Btn("Reset everything to defaults", () =>
        {
            if (MessageBox.Show(this, "Reset all settings, colours and panel order to defaults?", "Reset", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var d = AppConfig.CreateDefault(); cfg.Global = d.Global; cfg.Panels.Clear(); cfg.Panels.AddRange(d.Panels); changed(); ShowPage(nav.SelectedIndex);
        }));

        var stack = new Panel { Dock = DockStyle.Top, AutoSize = true };
        stack.Controls.Add(reset); stack.Controls.Add(orderRow);
        stack.Controls.Add(new Label { Text = "Panel order (top of list = top of widget) and visibility", AutoSize = true, Padding = new Padding(18, 8, 0, 2), Dock = DockStyle.Top });
        stack.Controls.Add(perf);
        stack.Controls.Add(new Label { Text = "Performance", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Padding = new Padding(18, 12, 0, 0), Dock = DockStyle.Top });
        stack.Controls.Add(page);
        stack.Controls.Add(Heading("General"));
        // Dock.Top stacks in reverse add order, so the heading added last ends up first.
        return stack;
    }

    // ------------------------------------------------------------ Updates page
    static readonly (UpdateMode Mode, string Text)[] UpdateModes =
    {
        (UpdateMode.Notify, "Ask me when a new version is out"),
        (UpdateMode.Auto, "Install new versions automatically"),
        (UpdateMode.Off, "Don't check (only when I ask)"),
    };

    Control UpdatesPage()
    {
        var g = cfg.Global;
        var stack = new Panel { Dock = DockStyle.Top, AutoSize = true };
        var t = Table();
        var ver = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), WrapContents = false };
        ver.Controls.Add(new Label { Text = Updater.CurrentText, AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
        var result = new Label { AutoSize = true, ForeColor = Dim, Margin = new Padding(0, 6, 0, 0), Text = updater?.LastResult ?? "" };
        ver.Controls.Add(Btn("Check now", async () =>
        {
            if (updater == null) return;
            await updater.CheckNow(this);
            if (!result.IsDisposed) result.Text = updater.LastResult;
        }));
        Row(t, "Version", ver);
        Row(t, "", result);

        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, BackColor = Bg2, ForeColor = Fg, FlatStyle = FlatStyle.Flat };
        foreach (var (_, text) in UpdateModes) mode.Items.Add(text);
        mode.SelectedIndex = Math.Max(0, Array.FindIndex(UpdateModes, x => x.Mode == g.UpdateMode));
        mode.SelectedIndexChanged += (_, _) => { g.UpdateMode = UpdateModes[mode.SelectedIndex].Mode; changed(); };
        Row(t, "New versions", mode);
        Row(t, "Check every (hours)", Num(1, 168, g.UpdateCheckHours, 0, 1, v => g.UpdateCheckHours = (int)v));
        Row(t, "", Chk("Install automatically only overnight (1-5 AM)", g.UpdateOvernightOnly, v => g.UpdateOvernightOnly = v));
        if (g.UpdateSkipVersion != "")
        {
            var skip = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0), WrapContents = false };
            skip.Controls.Add(new Label { Text = g.UpdateSkipVersion, AutoSize = true, Margin = new Padding(0, 6, 12, 0) });
            skip.Controls.Add(Btn("Stop skipping", () => { g.UpdateSkipVersion = ""; changed(); ShowPage(nav.SelectedIndex); }));
            Row(t, "Skipped version", skip);
        }
        var notes = new LinkLabel { Text = "Release notes on GitHub", AutoSize = true, LinkColor = Color.FromArgb(180, 140, 255) };
        notes.Click += (_, _) => Updater.OpenUrl(Updates.ReleasesPage);
        Row(t, "", notes);
        t.Controls.Add(new Label());
        t.Controls.Add(Note("Updates come from the GitHub releases and are installed by install.ps1, the same script as a " +
            "first install: it downloads the release, closes the gadget, replaces it and starts it again. Asking shows " +
            "Install now / Later (asks again in a day) / Skip this version. Installing automatically runs the script with " +
            "no window and writes its output to update.log next to the config. Checks run at most once an hour " +
            "(GitHub allows 60 an hour per address, shared by every machine behind one router); \"Check now\" and the " +
            "right-click menu always check." +
            (Updater.InstalledCopy ? "" : "\n\nThis copy runs from outside the folder install.ps1 installs to (a source " +
                "build, say), so it can't replace itself - it only points you at the release page.")));
        stack.Controls.Add(t);
        stack.Controls.Add(Heading("Updates"));
        return stack;
    }

    // ------------------------------------------------------------ About page
    Control AboutPage()
    {
        var stack = new Panel { Dock = DockStyle.Top, AutoSize = true };
        var t = Table();
        Row(t, "Version", new Label { Text = Updater.CurrentText, AutoSize = true });
        Row(t, "Author", new Label { Text = "Bart Strauss", AutoSize = true });
        var link = new LinkLabel { Text = "github.com/SuperBartimus/GlassySystemGadget", AutoSize = true, LinkColor = Color.FromArgb(180, 140, 255) };
        link.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("https://github.com/SuperBartimus/GlassySystemGadget") { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { } };
        Row(t, "GitHub", link);
        Row(t, "License", new Label { Text = "MIT", AutoSize = true });
        stack.Controls.Add(t);
        stack.Controls.Add(Heading("About"));
        return stack;
    }

    // ------------------------------------------------------------ Theme page
    Control ThemePage()
    {
        var th = cfg.Global.Theme;
        var t = Table();
        Row(t, "Background (top)", ColorSwatch(th.BackgroundTop, v => th.BackgroundTop = v));
        Row(t, "Background (bottom)", ColorSwatch(th.BackgroundBottom, v => th.BackgroundBottom = v));
        Row(t, "Border", ColorSwatch(th.Border, v => th.Border = v));
        Row(t, "Text", ColorSwatch(th.Text, v => th.Text = v));

        var presets = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(18, 4, 0, 12) };
        foreach (var (name, colors) in ThemePresets.All)
        {
            presets.Controls.Add(Btn(name, () =>
            {
                th.BackgroundTop = colors.BackgroundTop; th.BackgroundBottom = colors.BackgroundBottom;
                th.Border = colors.Border; th.Text = colors.Text;
                changed(); ShowPage(nav.SelectedIndex);
            }));
        }

        var stack = new Panel { Dock = DockStyle.Top, AutoSize = true };
        stack.Controls.Add(t);
        stack.Controls.Add(new Label { Text = "Custom colours (fine-tune after picking a preset, or set your own from scratch)", AutoSize = true, Padding = new Padding(18, 8, 0, 2), Dock = DockStyle.Top });
        stack.Controls.Add(presets);
        stack.Controls.Add(new Label { Text = "Presets", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Padding = new Padding(18, 4, 0, 2), Dock = DockStyle.Top });
        stack.Controls.Add(Note("Applies to the app's chrome only - background, border, text. Each panel's own graph " +
            "line colours are unaffected and stay on their own settings page. A panel can override just its own " +
            "background on its own page, below."));
        stack.Controls.Add(Heading("Theme"));
        return stack;
    }

    // ------------------------------------------------------------ hardware pages
    static string Duration(double s) => s >= 3600 ? $"{s / 3600:0.#} h" : s >= 90 ? $"{s / 60:0.#} min" : $"{s:0.#} s";

    string TimeInfo(PanelConfig p)
    {
        var t = new TimeLayout(Engine.PlotCells(p, cfg.Global), p.SplitPercent, p.LiveSeconds, p.HistorySeconds, cfg.Global.TickMs);
        double tick = cfg.Global.TickMs / 1000.0;
        return $"Live side: {t.LiveCells} px, {t.TicksPerLive * tick:0.##} s per pixel = {Duration(t.LiveCells * t.TicksPerLive * tick)}.   " +
               $"History side: {t.HistCells} px, {Duration(t.TicksPerHist * tick)} per pixel = {Duration(t.HistCells * t.TicksPerHist * tick)}.";
    }

    /// <summary>Main or an extra column. Docked, only the side away from the edge is offered (Engine.ColumnOf moves a
    /// column set before docking the same way).</summary>
    ComboBox ColumnCombo(PanelConfig p)
    {
        var dock = cfg.Global.Dock;
        var cols = new[] { -2, -1, 0, 1, 2 }.Where(c => dock == DockEdge.None || c == 0 || (dock == DockEdge.Right) == (c < 0)).ToList();
        string Name(int c) => c == 0 ? "Main" : (c < 0 ? "Left " : "Right ") + Math.Abs(c);
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170, FlatStyle = FlatStyle.Flat, BackColor = Bg2, ForeColor = Fg };
        foreach (var c in cols) box.Items.Add(Name(c));
        box.SelectedIndex = Math.Max(0, cols.IndexOf(Engine.ColumnOf(p, dock)));
        box.SelectedIndexChanged += (_, _) => { p.Column = cols[box.SelectedIndex]; changed(); };
        return box;
    }

    Control KindPage(PanelKind kind)
    {
        var p = cfg.Panels.FirstOrDefault(x => x.Kind == kind);
        var stack = new Panel { Dock = DockStyle.Top, AutoSize = true };
        if (p == null) { stack.Controls.Add(Note("This panel is not in the current config. Use Reset on the General page.")); return stack; }
        bool series = kind == PanelKind.Cpu || kind == PanelKind.Ram || kind == PanelKind.Gpu || kind == PanelKind.Network || kind == PanelKind.Drives || kind == PanelKind.Iis || kind == PanelKind.HyperV || kind == PanelKind.FileShare;
        var t = Table();
        if (kind == PanelKind.Battery)
            Row(t, "", Note("Shown automatically when Windows reports a battery; there is no manual on/off for it."));
        else
            Row(t, "", Chk("Show this panel", p.Enabled, v => p.Enabled = v));
        Row(t, "Column", ColumnCombo(p));
        bool bgOverride = p.SectionBgTop != "";
        var bgChk = Chk("Override background for this panel", bgOverride, v =>
        {
            if (v) { p.SectionBgTop = cfg.Global.Theme.BackgroundTop; p.SectionBgBottom = cfg.Global.Theme.BackgroundBottom; }
            else { p.SectionBgTop = ""; p.SectionBgBottom = ""; }
            ShowPage(nav.SelectedIndex);
        });
        Row(t, "", bgChk);
        if (bgOverride)
        {
            Row(t, "Background (top)", ColorSwatch(p.SectionBgTop, v => p.SectionBgTop = v));
            Row(t, "Background (bottom)", ColorSwatch(p.SectionBgBottom, v => p.SectionBgBottom = v));
        }
        if (series)
        {
            var info = Note(TimeInfo(p)); void Refresh() => info.Text = TimeInfo(p);
            // With a graph per GPU, each GPU's own block below has its height.
            if (kind != PanelKind.FileShare && !(kind == PanelKind.Gpu && p.SeparateGpus && engine.GpuSettings(p).Count > 0)) Row(t, kind == PanelKind.Drives ? "Activity graph height (px)" : kind == PanelKind.Iis || kind == PanelKind.HyperV || kind == PanelKind.FileShare ? "Graph height (px)" : "Height (px)", Num(kind == PanelKind.Drives || kind == PanelKind.Iis || kind == PanelKind.HyperV || kind == PanelKind.FileShare ? 20 : 50, 500, p.Height, 0, 5, v => p.Height = (int)v));
            if (kind == PanelKind.Drives)
            {
                Row(t, "", Chk("Show activity graph (read / write)", p.ShowActivity, v => p.ShowActivity = v));
                Row(t, "", Chk("Show space bar", p.ShowSpaceBar, v => p.ShowSpaceBar = v));
                Row(t, "", Chk("Compact rows (one line per drive; graph height is fixed)", p.DriveCompact, v => { p.DriveCompact = v; Refresh(); }));
            }
            if (kind == PanelKind.Iis)
            {
                Row(t, "", Chk("Show sites (connections, requests/sec)", p.IisShowSites, v => p.IisShowSites = v));
                Row(t, "", Chk("Show application pools (state)", p.IisShowPools, v => p.IisShowPools = v));
                Row(t, "Max rows per list", Num(1, 50, p.IisMaxRows, 0, 1, v => p.IisMaxRows = (int)v));
                t.Controls.Add(new Label());
                t.Controls.Add(Note("Appears only on a machine with the IIS role (W3SVC) installed. Read from IIS's own " +
                    "performance counters, so no admin rights are needed. Sites and pools are listed as those counters report them; " +
                    "a pool's dot is green when running, red when stopped, amber in between. Each site gets its own " +
                    "requests/sec line, coloured like its dot; turn individual lines off in the list below."));
            }
            if (kind == PanelKind.HyperV)
            {
                Row(t, "", Chk("List VMs that are off, saved or paused", p.HvShowOff, v => p.HvShowOff = v));
                Row(t, "Max VM rows", Num(1, 50, p.HvMaxRows, 0, 1, v => p.HvMaxRows = (int)v));
                t.Controls.Add(new Label());
                t.Controls.Add(Note("Appears only on a machine with the Hyper-V role (vmms) installed. Host CPU is the " +
                    "hypervisor's view, including every VM - the CPU panel on a Hyper-V host only sees the host's own share. " +
                    "Each running VM gets its own CPU line, coloured like its dot. CPU and memory come from performance " +
                    "counters; the full VM list, state and uptime come from WMI, which needs admin or membership in " +
                    "Hyper-V Administrators - without it, only running VMs are listed."));
            }
            if (kind == PanelKind.FileShare)
            {
                Row(t, "Max share rows", Num(1, 50, p.FsMaxRows, 0, 1, v => p.FsMaxRows = (int)v));
                t.Controls.Add(new Label());
                t.Controls.Add(Note("Appears only on a machine that shares folders (the automatic admin shares like C$ " +
                    "don't count). Read and write are SMB traffic across all shares; each share's row has its own small " +
                    "throughput graph, coloured like its dot, on one shared scale so the busy shares stand out. Rows show open " +
                    "files, current throughput and how full the share's disk is. " +
                    "The header shows connected sessions and open files server-wide."));
            }
            Row(t, "Live side shows (seconds)", Num(2, 7200, (decimal)p.LiveSeconds, 0, 5, v => { p.LiveSeconds = (double)v; Refresh(); }));
            Row(t, "History side shows (hours)", Num(0.05m, 336, (decimal)(p.HistorySeconds / 3600), 2, 0.5m, v => { p.HistorySeconds = (double)v * 3600; Refresh(); }));
            Row(t, "History share of width (%)", Num(30, 95, p.SplitPercent, 0, 1, v => { p.SplitPercent = (int)v; Refresh(); }));
            Row(t, "Older history keeps", Combo(p.History, v => p.History = v));
            Row(t, "Vertical scale", Combo(p.Scale, v => p.Scale = v));
            Row(t, "Fixed scale maximum", Num(1, 1_000_000_000, (decimal)p.FixedMax, 0, 10, v => p.FixedMax = (double)v));
            t.Controls.Add(new Label()); t.Controls.Add(info);
            t.Controls.Add(new Label()); t.Controls.Add(Note("Changing the durations or split restarts that graph's history."));
        }
        else if (kind == PanelKind.TopProcesses)
        {
            Row(t, "Rows", Num(1, 15, p.Count, 0, 1, v => p.Count = (int)v));
            Row(t, "Sort by", Combo(p.SortByMemory ? SortBy.Memory : SortBy.Cpu, v => p.SortByMemory = v == SortBy.Memory));
            Row(t, "Bar is full and red at (%)", Num(1, 100, (decimal)p.BarFullScale, 0, 5, v => p.BarFullScale = (double)v));
            t.Controls.Add(new Label());
            t.Controls.Add(Note("Percent of total CPU (or of physical memory when sorting by memory). Lower it so small processes show a visible bar; 100 means the bar only fills for a process using the whole machine."));
        }
        else if (kind == PanelKind.Clipboard)
        {
            Row(t, "Pane height (px)", Num(80, 900, p.Height, 0, 5, v => p.Height = (int)v));
            Row(t, "Max preview lines per item", Num(1, 40, p.ClipMaxPreviewLines, 0, 1, v => p.ClipMaxPreviewLines = (int)v));
            Row(t, "Items kept", Num(5, 2000, p.ClipMaxItems, 0, 5, v => p.ClipMaxItems = (int)v));
            Row(t, "Image size cap (MB)", Num(0.1m, 50m, (decimal)p.ClipMaxImageBytes / 1048576m, 1, 0.5m, v => p.ClipMaxImageBytes = (long)(v * 1048576m)));
            Row(t, "", Chk("Play a sound when something new is copied", p.ClipPlaySound, v => p.ClipPlaySound = v));
            Row(t, "", Chk("Put the most recent item back on the clipboard at startup", p.ClipRestoreOnStartup, v => p.ClipRestoreOnStartup = v));
            Row(t, "", Chk("Search box starts open", p.ClipSearchExpanded, v => p.ClipSearchExpanded = v));
            Row(t, "Scroll bar width (px, 0 hides it)", Num(0, 6, p.ClipScrollBarWidth, 0, 1, v => p.ClipScrollBarWidth = (int)v));
            Row(t, "", Chk("Skip anything marked \"exclude from clipboard history\" (recommended)", p.ClipHonorHistoryFlag, v => p.ClipHonorHistoryFlag = v));
            t.Controls.Add(new Label());
            t.Controls.Add(Note("Most password managers mark what they copy this way, so GSG skips it automatically. Turning " +
                "this off trades that safety net for something else: Remote Desktop's own clipboard bridge (rdpclip.exe) marks " +
                "everything it carries between an RDP session and the local machine the same way, for its own unrelated reasons - " +
                "so with this on, nothing copied on the other side of an RDP connection is ever captured here. Turn it off only " +
                "if you rely on RDP clipboard sync and accept that GSG can no longer tell that case apart from a password manager " +
                "asking to be skipped."));
            t.Controls.Add(new Label());
            t.Controls.Add(Note("A row grows to fit its content - short clips take less space - up to the max preview lines above " +
                "(an image counts its scaled height as roughly that many lines). Longer text is truncated with … rather than cut " +
                "off silently; a long file list shows a \"+N more\" line instead of listing every path."));
            t.Controls.Add(new Label());
            t.Controls.Add(Note("Pinned items are never deleted by the item-count limit. Anything you copy - including plain " +
                "text like an API key - is stored as plain text on disk unless skipped above. There is no encryption."));
        }
        else if (kind == PanelKind.Battery)
        {
            Row(t, "Height (px)", Num(50, 300, p.Height, 0, 5, v => p.Height = (int)v));
            Row(t, "Battery icon side", Combo(p.BatteryIconLeft ? Side.Left : Side.Right, v => p.BatteryIconLeft = v == Side.Left));
            t.Controls.Add(new Label());
            t.Controls.Add(Note("Green graph line and glyph while charging; yellow to orange to red while discharging, by charge level."));
        }
        else if (kind == PanelKind.AiUsage)
        {
            foreach (var (id, name) in new[] { ("codex", "Codex"), ("claude", "Claude") })
            {
                Row(t, "", Chk($"Show {name}", !p.AiHidden.Contains(id, StringComparer.OrdinalIgnoreCase), v =>
                {
                    p.AiHidden.RemoveAll(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));
                    if (!v) p.AiHidden.Add(id);
                }));
                Row(t, $"{name} colour", ColorSwatch(AiUsageFormat.Color(p, id), v => p.AiColors[id] = v));
            }
            Row(t, "", Chk("Show usage heatmap", p.AiHeatmap, v => p.AiHeatmap = v));
            Row(t, "Heatmap days", Num(7, 365, p.AiHeatDays, 0, 7, v => p.AiHeatDays = (int)v));
            Row(t, "Square height (px)", Num(3, 30, p.AiHeatCellH, 0, 1, v => p.AiHeatCellH = (int)v));
            t.Controls.Add(new Label());
            t.Controls.Add(Note("Appears only where Codex or Claude Code is installed, and reads what they already write on " +
                "this machine - no API keys, no network. Percentages are your account's limits as the tool last reported them, " +
                "so the age under each name says how fresh they are; a window whose reset time has passed shows 0%.\n\n" +
                "Codex: read from its session logs (CODEX_HOME, default %USERPROFILE%\\.codex).\n\n" +
                "Claude Code only gives its limits to a status-line command, so one has to save them: write the status line's " +
                "rate_limits to rate-limits-cache.json in %USERPROFILE%\\.claude as {\"written_utc\": ..., \"five_hour\": " +
                "{\"used_percentage\": .., \"resets_at\": ..}, \"seven_day\": {..}}. See the README for an example.\n\n" +
                "Heatmap and Stats count tokens (fresh input plus output) from the same logs, kept in ai-history.json next to " +
                "the config so history survives the tools cleaning up old logs. Each heatmap square is one day, coloured by " +
                "that day's busiest tool; the colours above apply. Stats opens from the button in the panel's corner."));
        }

        // Dock.Top stacks in reverse add order: the last control added ends up at the top.
        if (kind == PanelKind.Gpu) stack.Controls.Add(GpuExtras(p));
        else if (series && p.Lines.Count > 0) { stack.Controls.Add(LinesGrid(p.Lines)); stack.Controls.Add(LineButtons(p.Lines)); }
        if (kind == PanelKind.Network) stack.Controls.Add(NetworkExtras(p));
        if (kind == PanelKind.Drives) stack.Controls.Add(DrivesExtras(p));
        if (kind == PanelKind.Clipboard) stack.Controls.Add(ClipboardExtras(p));
        if (kind == PanelKind.Weather) stack.Controls.Add(WeatherExtras(p));
        stack.Controls.Add(t);
        stack.Controls.Add(Heading(PageName(kind)));
        return stack;
    }

    enum SortBy { Cpu, Memory }
    enum Side { Left, Right }

    CheckedListBox ChecklistBox(int height) => new()
    {
        Height = height, Width = 420, BackColor = Bg2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle, CheckOnClick = true,
    };

    Control NetworkExtras(PanelConfig p)
    {
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 4, 18, 8) };
        var list = ChecklistBox(120);
        var all = new RadioButton { Text = "All physical adapters (one combined graph)", AutoSize = true, Checked = !p.SeparateAdapters, Dock = DockStyle.Top };
        var sel = new RadioButton { Text = "Selected adapters (one graph each; tick them below)", AutoSize = true, Checked = p.SeparateAdapters, Dock = DockStyle.Top };
        var names = engine.CurrentAdapters.ToList(); foreach (var a in p.Adapters.Where(a => !names.Contains(a))) names.Add(a);
        foreach (var n in names) list.Items.Add(n, p.Adapters.Contains(n));
        list.Enabled = p.SeparateAdapters;
        sel.CheckedChanged += (_, _) => { p.SeparateAdapters = sel.Checked; list.Enabled = sel.Checked; changed(); };
        list.ItemCheck += (_, e) =>
        {
            var n = (string)list.Items[e.Index];
            if (e.NewValue == CheckState.Checked) { if (!p.Adapters.Contains(n)) p.Adapters.Add(n); } else p.Adapters.Remove(n);
            changed();
        };
        var head = new Label { Text = "Adapters", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Dock = DockStyle.Top, Padding = new Padding(0, 6, 0, 4) };
        list.Dock = DockStyle.Top;
        box.Controls.Add(list); box.Controls.Add(sel); box.Controls.Add(all); box.Controls.Add(head);
        return box;
    }

    Control GpuExtras(PanelConfig p)
    {
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true };
        Label Sub(string s) => new() { Text = s, AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Dock = DockStyle.Top, Padding = new Padding(18, 10, 0, 0) };
        var parts = new List<Control>();   // top to bottom; added in reverse below, as Dock.Top wants

        var modes = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 4, 18, 4) };
        var one = new RadioButton { Text = "One graph for all GPUs", AutoSize = true, Checked = !p.SeparateGpus, Dock = DockStyle.Top };
        var each = new RadioButton { Text = "A separate graph for each GPU", AutoSize = true, Checked = p.SeparateGpus, Dock = DockStyle.Top };
        each.CheckedChanged += (_, _) => { p.SeparateGpus = each.Checked; changed(); BeginInvoke(ReloadPage); };   // after the click is done with these two buttons
        modes.Controls.Add(one); modes.Controls.Add(each);
        parts.Add(Sub("Graphs")); parts.Add(modes);

        var cards = engine.GpuSettings(p);
        if (cards.Count == 0) { var none = Table(); none.Controls.Add(new Label()); none.Controls.Add(Note("No graphics card was found.")); parts.Add(none); }
        foreach (var (info, gc) in cards)
        {
            parts.Add(Sub(info.Badge == GpuFormat.ShortName(gc.Name) ? gc.Name : $"{gc.Name}  ({info.Badge})"));
            var t = Table();
            Row(t, "", Chk("Show this GPU", gc.Enabled, v => gc.Enabled = v));
            if (p.SeparateGpus) Row(t, "Height (px)", Num(50, 500, gc.Height > 0 ? gc.Height : p.Height, 0, 5, v => gc.Height = (int)v));
            var label = new TextBox { Text = gc.Label, PlaceholderText = GpuFormat.ShortName(gc.Name), MaxLength = 16, Width = 160, BackColor = Bg2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle };
            label.TextChanged += (_, _) => { gc.Label = label.Text; changed(); };
            Row(t, "Icon text (empty = chipset)", label);
            var lines = p.SeparateGpus ? gc.Lines : gc.CombinedLines;
            parts.Add(t); parts.Add(LineButtons(lines)); parts.Add(LinesGrid(lines));
        }
        var gone = p.Gpus.Where(g => cards.All(c => c.Cfg != g)).ToList();
        if (gone.Count > 0)
        {
            var t = Table();
            foreach (var g in gone) Row(t, g.Name, Btn("Forget", () => { p.Gpus.Remove(g); changed(); BeginInvoke(ReloadPage); }));
            parts.Add(Sub("Not in this computer now")); parts.Add(t);
        }
        for (int i = parts.Count - 1; i >= 0; i--) box.Controls.Add(parts[i]);
        return box;
    }

    Control DrivesExtras(PanelConfig p)
    {
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 4, 18, 8) };
        var list = ChecklistBox(130); list.Dock = DockStyle.Top;
        var now = engine.CurrentVolumes.ToList();
        foreach (var v in now)
        {
            string kind = v.Kind switch { VolKind.Network => "network", VolKind.Optical => "CD/DVD", VolKind.Removable => "removable", _ => "local" };
            string ro = v.ReadOnly ? ", read-only" : "";
            list.Items.Add($"{v.Letter}:  {(v.Label == "" ? "" : v.Label + "  ")}({kind}{ro}, {Fmt.Bytes(v.Total)})", !p.HiddenDrives.Contains(v.Letter, StringComparer.OrdinalIgnoreCase));
        }
        var letters = now.Select(v => v.Letter).ToList();
        foreach (var h in p.HiddenDrives.Where(h => !letters.Contains(h, StringComparer.OrdinalIgnoreCase)))
        { list.Items.Add($"{h}:  (not connected)", false); letters.Add(h); }
        list.ItemCheck += (_, e) =>
        {
            if (e.Index >= letters.Count) return;
            string l = letters[e.Index];
            p.HiddenDrives.RemoveAll(x => string.Equals(x, l, StringComparison.OrdinalIgnoreCase));
            if (e.NewValue != CheckState.Checked) p.HiddenDrives.Add(l);
            changed();
        };
        var head = new Label { Text = "Drives (untick to hide; new drives appear automatically)", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Dock = DockStyle.Top, Padding = new Padding(0, 6, 0, 4) };
        box.Controls.Add(list); box.Controls.Add(head);
        return box;
    }

    Control ClipboardExtras(PanelConfig p)
    {
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 4, 18, 8) };
        var soundLabel = new Label { AutoSize = true, ForeColor = Dim, Text = p.ClipSoundFile == "" ? "System sound" : Path.GetFileName(p.ClipSoundFile), Margin = new Padding(0, 6, 10, 0) };
        var pick = Btn("Choose sound file...", () =>
        {
            using var dlg = new OpenFileDialog { Filter = "Sound files (*.wav)|*.wav|All files (*.*)|*.*", CheckFileExists = true };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            p.ClipSoundFile = dlg.FileName; soundLabel.Text = Path.GetFileName(dlg.FileName); changed();
        });
        var reset = Btn("Use system sound", () => { p.ClipSoundFile = ""; soundLabel.Text = "System sound"; changed(); });
        var soundRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 8) };
        soundRow.Controls.Add(soundLabel); soundRow.Controls.Add(pick); soundRow.Controls.Add(reset);

        var countLabel = new Label { AutoSize = true, ForeColor = Dim, Text = $"{engine.Clipboard.Items.Count} items currently stored ({engine.Clipboard.Items.Count(i => i.Pinned)} pinned).", Margin = new Padding(0, 6, 0, 4) };
        var clear = Btn("Clear history (keep pinned)", () =>
        {
            if (MessageBox.Show(this, "Delete every unpinned clipboard item? This cannot be undone.", "Clear clipboard history", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            int n = engine.Clipboard.ClearUnpinned();
            countLabel.Text = $"{engine.Clipboard.Items.Count} items currently stored ({engine.Clipboard.Items.Count(i => i.Pinned)} pinned).";
            changed();
        });
        var clearRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, Padding = new Padding(0, 0, 0, 8) };
        clearRow.Controls.Add(countLabel); clearRow.Controls.Add(clear);

        // Dock.Top stacks in reverse add order, so this list is added bottom-section-first.
        box.Controls.Add(soundRow);
        box.Controls.Add(new Label { Text = "Sound", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 2) });
        box.Controls.Add(clearRow);
        box.Controls.Add(new Label { Text = "History", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 2) });
        return box;
    }

    enum Units { Fahrenheit, Celsius }

    TextBox Field(string text, Action<string> set)
    {
        var tb = new TextBox { Text = text, Width = 160, BackColor = Bg2, ForeColor = Fg, BorderStyle = BorderStyle.FixedSingle };
        tb.Leave += (_, _) => { set(tb.Text); changed(); };
        return tb;
    }

    Control WeatherExtras(PanelConfig p)
    {
        var box = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 4, 18, 8) };
        void Reload() { changed(); ShowPage(nav.SelectedIndex); }

        var t = Table();
        Row(t, "Location method", Combo(p.WeatherMode, v => { p.WeatherMode = v; Reload(); }));
        if (p.WeatherMode == WeatherLocationMode.Zip)
        {
            Row(t, "Zip / postal code", Field(p.WeatherZip, v => p.WeatherZip = v.Trim()));
            Row(t, "Country code (2-letter)", Field(p.WeatherCountry, v => p.WeatherCountry = v.Trim().ToLowerInvariant()));
        }
        else if (p.WeatherMode == WeatherLocationMode.CityState)
        {
            Row(t, "City", Field(p.WeatherCity, v => p.WeatherCity = v.Trim()));
            Row(t, "State / region", Field(p.WeatherState, v => p.WeatherState = v.Trim()));
        }
        else if (p.WeatherMode == WeatherLocationMode.LatLon)
        {
            Row(t, "Latitude", Num(-90, 90, (decimal)p.WeatherLat, 4, 0.1m, v => p.WeatherLat = (double)v));
            Row(t, "Longitude", Num(-180, 180, (decimal)p.WeatherLon, 4, 0.1m, v => p.WeatherLon = (double)v));
        }
        else
        {
            Row(t, "", Note(p.WeatherResolvedName != "" ? $"Last resolved: {p.WeatherResolvedName} ({p.WeatherLat:0.###}, {p.WeatherLon:0.###})" : "Not resolved yet - click below."));
            Row(t, "", Btn("Use my current location (Windows Location)", () => UseDeviceLocation(p, Reload)));
        }
        Row(t, "Units", Combo(p.WeatherFahrenheit ? Units.Fahrenheit : Units.Celsius, v => p.WeatherFahrenheit = v == Units.Fahrenheit));
        Row(t, "Refresh every (minutes)", Num(1, 180, p.WeatherPollMinutes, 0, 1, v => p.WeatherPollMinutes = (int)v));
        Row(t, "", Chk("Show severe weather alerts (US only)", p.WeatherShowAlerts, v => { p.WeatherShowAlerts = v; Reload(); }));
        Row(t, "", Btn("Refresh now", () => engine.RequestWeatherRefresh()));

        box.Controls.Add(t);
        box.Controls.Add(Note("Fetches from Open-Meteo (forecast + City/State geocoding) and Zippopotam.us (postal " +
            "code lookup) - both free, keyless public APIs. US locations additionally check api.weather.gov for " +
            "active alerts (no equivalent free feed exists elsewhere, so alerts are always empty outside the US). " +
            "Only the location set here, or its resolved coordinates, is ever sent."));
        box.Controls.Add(new Label { Text = "Location", AutoSize = true, Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 2) });
        return box;
    }

    async void UseDeviceLocation(PanelConfig p, Action reload)
    {
        var result = await DeviceLocation.TryGetAsync();
        if (result == null)
        {
            MessageBox.Show(this, "Could not get the device's location. Check Windows Settings > Privacy > Location (location services, and permission for this app, must both be on).", "Location unavailable", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        p.WeatherLat = result.Value.lat; p.WeatherLon = result.Value.lon; p.WeatherResolvedName = "Current location";
        engine.RequestWeatherRefresh();
        reload();
    }

    Control LineButtons(List<LineConfig> lines)
    {
        var f = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(18, 0, 0, 4) };
        f.Controls.Add(Btn("Show all lines", () => { foreach (var l in lines) l.Visible = true; changed(); Reload(); }));
        f.Controls.Add(Btn("Hide all but first", () => { for (int i = 0; i < lines.Count; i++) lines[i].Visible = i == 0; changed(); Reload(); }));
        return f;
        void Reload() => ShowPage(nav.SelectedIndex);
    }

    Control LinesGrid(List<LineConfig> lines)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Top, Height = Math.Min(360, 34 + lines.Count * 24), AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, BackgroundColor = Bg2, GridColor = Color.FromArgb(70, 55, 95), BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None, ScrollBars = ScrollBars.Vertical,
        };
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(60, 40, 90); grid.ColumnHeadersDefaultCellStyle.ForeColor = Fg;
        grid.DefaultCellStyle.BackColor = Bg2; grid.DefaultCellStyle.ForeColor = Fg; grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(90, 50, 130); grid.DefaultCellStyle.SelectionForeColor = Fg;
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Show", Width = 50 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Line", ReadOnly = true, Width = 200 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Colour (click)", ReadOnly = true, Width = 110 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Width", Width = 60 });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Glow", Width = 50 });
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Fill", Width = 50 });
        foreach (var l in lines)
        {
            int r = grid.Rows.Add(l.Visible, l.Label, l.Color, l.Width.ToString("0.0#", CultureInfo.CurrentCulture), l.Glow, l.Fill);
            grid.Rows[r].Tag = l; Swatch(grid.Rows[r].Cells[2], l.Color);
        }
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex < 0 || grid.Rows[e.RowIndex].Tag is not LineConfig l) return;
            var c = grid.Rows[e.RowIndex].Cells;
            switch (e.ColumnIndex)
            {
                case 0: l.Visible = (bool)c[0].Value; break;
                case 4: l.Glow = (bool)c[4].Value; break;
                case 5: l.Fill = (bool)c[5].Value; break;
                case 3:
                    if (float.TryParse(c[3].Value?.ToString(), NumberStyles.Float, CultureInfo.CurrentCulture, out var w)) l.Width = Math.Clamp(w, 0.5f, 8f);
                    c[3].Value = l.Width.ToString("0.0#", CultureInfo.CurrentCulture); break;
                default: return;
            }
            changed();
        };
        grid.CellClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 2 || grid.Rows[e.RowIndex].Tag is not LineConfig l) return;
            using var dlg = new ColorDialog { FullOpen = true, Color = ColorFromHex(l.Color) };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            l.Color = $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}"; grid.Rows[e.RowIndex].Cells[2].Value = l.Color; Swatch(grid.Rows[e.RowIndex].Cells[2], l.Color); changed();
        };
        return grid;
    }

    static Color ColorFromHex(string h)
    {
        try { return ColorTranslator.FromHtml(h); } catch (Exception ex) when (ex is ArgumentException || ex is FormatException) { return Color.White; }
    }
    static void Swatch(DataGridViewCell c, string hex)
    {
        var col = ColorFromHex(hex); c.Style.BackColor = col; c.Style.SelectionBackColor = col;
        var fg = col.GetBrightness() > 0.55 ? Color.Black : Color.White; c.Style.ForeColor = fg; c.Style.SelectionForeColor = fg;
    }
}
