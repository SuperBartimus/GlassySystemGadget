using System.Runtime.InteropServices;

namespace Glassy.Core;

/// <summary>Everything the renderer needs for one drawn section (a whole panel, one drive, one network adapter or one GPU).</summary>
public sealed class PanelRuntime
{
    public PanelConfig Cfg = null!;
    public string Sub = "";                           // drive letter or adapter name; "" for ordinary panels
    public string Title = "";                         // "" = renderer default for the kind
    public IPanelSource Source;                       // null for list/text panels and drives without an activity graph
    public SeriesBuffer[] Series = Array.Empty<SeriesBuffer>();
    public float[] Latest = Array.Empty<float>();
    public double ScaleMax = 100;
    public TimeLayout Layout;
    public float Top, Height, PlotTopOffset, PlotHeight;   // DIPs, set by Engine
    public float PlotLeft, PlotRight;                 // 0 = the panel's full width (compact drive rows use a narrow column)
    public float Left;                                // DIP x of the column this section sits in (0 = leftmost column)
    public bool CompactDrive;                         // one compact row of the Drives panel (the rows share one card)
    public bool LegendRow;                            // legend on its own row under the title
    public List<ProcRow> Procs = new();
    public VolumeRow Volume;                          // drive sections
    public string Text = "";
    public string Readout = "";
    /// <summary>Uptime panel only: current uptime as a fraction of the all-time record (0-1), for the small bar.</summary>
    public double UptimeFraction = 1;
    public bool UptimeIsRecord;
    /// <summary>Weather panel only: null until the first successful fetch, or whenever the location isn't configured.</summary>
    public WeatherSnapshot Weather;
    public string WeatherError = "";
    public bool WeatherRefreshing;
    /// <summary>AI usage panel only: the latest provider limits.</summary>
    public AiUsageStatus Ai = new();
    public List<AiHeatCell> AiHeat = new();
    /// <summary>Line keys the Series buffers belong to, in order - lets a changed line set keep surviving history.</summary>
    internal string[] SeriesKeys = Array.Empty<string>();
    internal string TimingKey = "";
    public bool IsSeries => Source != null;
    /// <summary>The graph's lines: the panel's own, except that each GPU has its own set.</summary>
    public List<LineConfig> Lines => OwnLines ?? Cfg.Lines;
    internal List<LineConfig> OwnLines;
}

/// <summary>Owns the data sources and per-section buffers; the UI calls Apply on config changes and Tick on a timer.</summary>
public sealed class Engine : IDisposable
{
    public const float PanelGap = 6, SectionGap = 3, Margin = 4, RowProc = 15, Header = 26, LegendRowH = 12, DriveHeader = 22, DriveBar = 16;
    /// <summary>The Settings gear overlay, top-right corner of the widget - independent of any one panel's own layout.</summary>
    public const float GearSize = 24, GearMargin = 6;
    public const float ClipHeader = 26, ClipIcon = 16, ClipIconTopPad = 3, ClipMinHeight = 90;
    public const float UptimeHeight = 54;
    /// <summary>Title + current-conditions + 4-point hourly row + 3-day row. AlertRowH is only added to the
    /// panel's total height when the setting is on - it isn't reserved space that sits empty otherwise.</summary>
    public const float WeatherBaseHeight = 155, WeatherAlertRowH = 16;
    /// <summary>Row layout, top to bottom: the icon strip (badge + type/age text + open/pin/delete, ClipIconTopPad
    /// to ClipBodyTop), then the wrapped-text/file-list/image body (ClipLineH per line, or an image's scaled
    /// height), then ClipBodyBottomPad. Rows are variable height - a short clip takes less space, a long one grows
    /// to the panel's line cap - but every row uses these same numbers, so drawing and hit-testing agree exactly.</summary>
    public const float ClipLineH = 13.5f, ClipBodyTop = 22, ClipBodyBottomPad = 4;
    /// <summary>The small per-file type icon drawn in front of each file path in a Files row's body.</summary>
    public const float ClipFileIcon = 12;
    public AppConfig Config { get; private set; } = null!;
    public List<PanelRuntime> Panels { get; } = new();
    public float TotalHeight { get; private set; }
    /// <summary>All columns side by side; each is Global.Width wide.</summary>
    public float TotalWidth { get; private set; }
    /// <summary>DIP x of the main column - the one that docks and holds the Settings gear.</summary>
    public float MainLeft { get; private set; }
    /// <summary>Increments whenever the set or size of sections changes (config edit, drive or adapter added/removed).</summary>
    public int LayoutVersion { get; private set; }
    public long TotalPhysBytes { get; private set; }
    /// <summary>Latest total CPU percent from the CPU panel, or NaN when it isn't shown (the tray icon falls back to a pulse).</summary>
    public float CpuTotal => Panels.FirstOrDefault(p => p.Cfg.Kind == PanelKind.Cpu && p.Latest.Length > 0)?.Latest[0] ?? float.NaN;

    readonly Dictionary<PanelKind, IPanelSource> sources = new();
    readonly Dictionary<(PanelKind, string), PanelRuntime> runtimes = new();
    IVolumeProvider volumes; readonly bool ownsVolumes;
    INetProvider net; readonly bool ownsNet;
    IGpuProvider gpu; readonly bool ownsGpu;
    IBatteryProvider battery; readonly bool ownsBattery;
    IWeatherProvider weather; readonly bool ownsWeather;
    IIisProvider iis; readonly bool ownsIis;
    IHyperVProvider hyperV; readonly bool ownsHyperV;
    IFileShareProvider shares; readonly bool ownsShares;
    IAiUsageProvider ai; readonly bool ownsAi;
    DriveActivityHub activity;
    ProcessSampler procs;
    readonly ClipboardStore clipboard;
    readonly string dataDir;
    readonly double initialUptimeRecordSeconds;
    string layoutSig = "";
    long lastProc, lastSlow;
    bool weatherForceRefresh;

    /// <summary>The Clipboard folder that belongs next to a given config.json - so a test or a --config override
    /// gets its own isolated clipboard history instead of silently sharing the real one in %AppData%.</summary>
    public static string ClipboardDirFor(string configPath) => Path.Combine(Path.GetDirectoryName(configPath)!, "Clipboard");
    public static string DefaultClipboardDir => ClipboardDirFor(ConfigStore.DefaultPath);

    public Engine(AppConfig cfg, IVolumeProvider volumes = null, INetProvider net = null, ClipboardStore clipboard = null, string configPath = null, IBatteryProvider battery = null, IWeatherProvider weather = null, IIisProvider iis = null, IHyperVProvider hyperV = null, IFileShareProvider shares = null, IAiUsageProvider ai = null, bool demoDriveGraphs = false, IGpuProvider gpu = null)
    {
        this.volumes = volumes; ownsVolumes = volumes == null;
        this.net = net; ownsNet = net == null;
        this.gpu = gpu; ownsGpu = gpu == null;
        this.battery = battery; ownsBattery = battery == null;
        this.weather = weather; ownsWeather = weather == null;
        this.iis = iis; ownsIis = iis == null;
        this.hyperV = hyperV; ownsHyperV = hyperV == null;
        this.shares = shares; ownsShares = shares == null;
        this.ai = ai; ownsAi = ai == null;
        this.demoDriveGraphs = demoDriveGraphs;
        dataDir = Path.GetDirectoryName(configPath ?? ConfigStore.DefaultPath)!;
        this.clipboard = clipboard ?? new ClipboardStore(ClipboardDirFor(configPath ?? ConfigStore.DefaultPath));
        initialUptimeRecordSeconds = cfg.Global.UptimeRecordSeconds;   // captured once, before this session's own ticks can raise it, so "new record" means genuinely new
        Apply(cfg);
    }

    IVolumeProvider Volumes => volumes ??= new VolumeWatcher();
    INetProvider Net => net ??= new NetHub();
    IGpuProvider Gpu => gpu ??= new GpuHub();
    IBatteryProvider Battery => battery ??= new SystemBatteryProvider();
    IWeatherProvider Weather => weather ??= new OpenMeteoWeatherProvider();
    IIisProvider Iis => iis ??= new PdhIisProvider();
    IHyperVProvider HyperV => hyperV ??= new PdhHyperVProvider();
    IFileShareProvider Shares => shares ??= new PdhFileShareProvider();
    IAiUsageProvider Ai => ai ??= new LocalAiUsageProvider(Path.Combine(dataDir, "ai-history.json"));
    DriveActivityHub Activity => activity ??= new DriveActivityHub();
    readonly bool demoDriveGraphs;   // --demo shots: fake drive letters have no real counters, so treat every one as having a graph
    bool HasDriveCounter(string letter) => demoDriveGraphs || Activity.Has(letter);
    /// <summary>Bypasses the poll interval on the next Tick - Settings' manual "Refresh now" button and a fresh
    /// device-location resolution both call this.</summary>
    public void RequestWeatherRefresh() => weatherForceRefresh = true;
    /// <summary>The clipboard history store; App reads/mutates it directly (add on capture, delete/pin/search from the UI).</summary>
    public ClipboardStore Clipboard => clipboard;

    IPanelSource SourceFor(PanelKind k)
    {
        if (sources.TryGetValue(k, out var s)) return s;
        s = k switch { PanelKind.Cpu => new CpuSource(), PanelKind.Ram => new RamSource(), PanelKind.Battery => new BatterySource(() => Battery.Snapshot), PanelKind.Iis => new IisSource(() => Iis), PanelKind.HyperV => new HyperVSource(() => HyperV), PanelKind.FileShare => new FileShareSource(() => Shares), _ => null };
        if (s != null) sources[k] = s;
        return s;
    }

    /// <summary>Adds missing lines (first run, CPU thread count changed) and drops lines a source no longer produces; keeps user styling.</summary>
    public static void ReconcileLines(PanelConfig p, IPanelSource src)
    {
        p.Lines = Reconcile(p.Lines, src.DefaultLines());
    }
    static List<LineConfig> Reconcile(IEnumerable<LineConfig> have, IReadOnlyList<LineConfig> defaults)
    {
        var byKey = have.ToDictionary(l => l.Key);
        return defaults.Select(d => byKey.TryGetValue(d.Key, out var h) ? h : d).ToList();
    }

    /// <summary>Every graphics card present with its settings, which are created the first time a card is seen. The GpuInfo
    /// carries the user's own icon text when there is one.</summary>
    public List<(GpuInfo Info, GpuConfig Cfg)> GpuSettings(PanelConfig pc)
    {
        var result = new List<(GpuInfo, GpuConfig)>();
        foreach (var g in Gpu.Gpus)
        {
            var gc = pc.Gpus.FirstOrDefault(x => x.Id == g.Id);
            if (gc == null)
            {
                // The PCI address in the id changes when a card is moved or other hardware shifts the numbering: the same
                // model at an address nothing uses now is taken to be that card and keeps its settings.
                gc = pc.Gpus.FirstOrDefault(x => x.Id.Length > 9 && g.Id.StartsWith(x.Id[..9]) && Gpu.Gpus.All(o => o.Id != x.Id));
                if (gc != null) foreach (var l in gc.CombinedLines) l.Key = l.Key.Replace(gc.Id, g.Id);
                else pc.Gpus.Add(gc = new GpuConfig());
                gc.Id = g.Id;
            }
            gc.Name = g.Name;
            var info = string.IsNullOrWhiteSpace(gc.Label) ? g : g with { Badge = gc.Label.Trim() };
            gc.Lines = Reconcile(gc.Lines.Count > 0 ? gc.Lines : pc.Lines.Select(l => l.Clone()), GpuView.SingleLines());
            var combined = GpuView.CombinedLines(info); gc.CombinedLines = Reconcile(gc.CombinedLines, combined);
            for (int i = 0; i < combined.Count; i++) gc.CombinedLines[i].Label = combined[i].Label;   // follows the icon text
            result.Add((info, gc));
        }
        return result;
    }

    static bool HasLegendRow(PanelKind k) => k == PanelKind.Ram || k == PanelKind.Gpu || k == PanelKind.Network || k == PanelKind.Iis || k == PanelKind.HyperV || k == PanelKind.FileShare;

    IEnumerable<VolumeRow> VisibleVolumes(PanelConfig pc) =>
        Volumes.Snapshot.Where(v => !pc.HiddenDrives.Contains(v.Letter, StringComparer.OrdinalIgnoreCase));

    List<string> SelectedAdapters(PanelConfig pc) =>
        pc.SeparateAdapters ? pc.Adapters.Where(a => Net.Adapters.Contains(a)).Distinct().ToList() : null;

    /// <summary>Battery presence, not a user preference: the panel is enabled in config but only ever shown when
    /// hardware actually reports one (this dev machine, a desktop, never will).</summary>
    bool BatteryPresent => Battery.Snapshot?.Present == true;

    /// <summary>Role detection: battery and IIS panels are enabled in config but only shown where the hardware/role exists.</summary>
    bool Present(PanelConfig p, bool batteryPresent) => p.Kind switch
    {
        PanelKind.Battery => batteryPresent,
        PanelKind.Iis => Iis.Installed,
        PanelKind.HyperV => HyperV.Installed,
        PanelKind.FileShare => Shares.Installed,
        PanelKind.AiUsage => Ai.Installed,
        _ => true,
    };

    /// <summary>Everything dynamic that affects layout: which drives (and their tags), which adapters, and whether a battery are present.</summary>
    string Signature()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var pc in Config.Panels.Where(p => p.Enabled))
        {
            if (pc.Kind == PanelKind.Drives) sb.Append("D:").AppendJoin(';', VisibleVolumes(pc).Select(v => v.Key + (HasDriveCounter(v.Letter) ? "+" : "-"))).Append('|');
            else if (pc.Kind == PanelKind.Network && pc.SeparateAdapters) sb.Append("N:").AppendJoin(';', SelectedAdapters(pc)).Append('|');
            else if (pc.Kind == PanelKind.Gpu) sb.Append("G:").AppendJoin(';', Gpu.Gpus.Select(g => g.Id)).Append('|');
            else if (pc.Kind == PanelKind.Battery) sb.Append("B:").Append(BatteryPresent).Append('|');
            else if (pc.Kind == PanelKind.AiUsage && runtimes.TryGetValue((PanelKind.AiUsage, ""), out var art)) sb.Append("A:").AppendJoin(',', AiUsageFormat.Rows(pc, art.Ai).Select(r => r.Kind)).Append('|');   // a provider gaining or losing a window resizes the panel
            else if (sources.GetValueOrDefault(pc.Kind) is PerItemSource ps) sb.Append(pc.Kind).Append(':').Append(ps.LayoutSignature(pc)).Append('|');   // a site or VM appearing adds a line and a row
        }
        return sb.ToString();
    }

    public void Apply(AppConfig cfg) { Config = cfg; Rebuild(); }

    void Rebuild()
    {
        Panels.Clear();
        var mem = new Native.MemoryStatusEx { Length = (uint)Marshal.SizeOf<Native.MemoryStatusEx>() };
        if (Native.GlobalMemoryStatusEx(ref mem)) TotalPhysBytes = (long)mem.TotalPhys;
        int plotCells = (int)(Config.Global.Width - 2 * Margin - 16);
        var live = new HashSet<(PanelKind, string)>(); var adapters = new List<string>(); var gpus = new List<string>();
        var colY = new Dictionary<int, float>();   // next free y per column

        var drivesCfg = Config.Panels.FirstOrDefault(p => p.Enabled && p.Kind == PanelKind.Drives);
        if (drivesCfg != null) Activity.Sync(drivesCfg.ShowActivity ? VisibleVolumes(drivesCfg).Where(v => v.HasActivity).Select(v => v.Letter).ToList() : new List<string>());
        else if (activity != null) activity.Sync(Array.Empty<string>());

        bool batteryPresent = BatteryPresent;
        foreach (var pc in Config.Panels.Where(p => p.Enabled && Present(p, batteryPresent)).GroupBy(p => p.Kind).Select(g => g.First()))   // one panel per kind; a hand-edited duplicate is ignored
        {
            var subs = new List<(string sub, string title, VolumeRow vol)>();
            if (pc.Kind == PanelKind.Drives) subs.AddRange(VisibleVolumes(pc).Select(v => (v.Letter, v.Letter + ":", v)));
            else if (pc.Kind == PanelKind.Network && pc.SeparateAdapters) subs.AddRange(SelectedAdapters(pc).Select(a => (a, a, (VolumeRow)null)));
            else if (pc.Kind == PanelKind.Gpu)
            {
                var on = GpuSettings(pc).Where(g => g.Cfg.Enabled).Select(g => g.Info.Id).ToList(); gpus.AddRange(on);
                if (pc.SeparateGpus && on.Count > 0) subs.AddRange(on.Select(id => (id, "", (VolumeRow)null)));
                else if (on.Count > 0 || Gpu.Gpus.Count == 0) subs.Add(("", "", null));   // no card at all still says so; every card switched off shows nothing
            }
            else subs.Add(("", "", null));

            int col = ColumnOf(pc, Config.Global.Dock);
            float y = colY.GetValueOrDefault(col, Margin);
            for (int i = 0; i < subs.Count; i++)
            {
                var (sub, title, vol) = subs[i];
                if (!runtimes.TryGetValue((pc.Kind, sub), out var rt)) runtimes[(pc.Kind, sub)] = rt = new PanelRuntime();
                rt.Cfg = pc; rt.Sub = sub; rt.Title = title; rt.Volume = vol;
                Configure(rt, plotCells);
                // Compact drive rows sit edge to edge inside one card, padded at its top and bottom.
                if (rt.CompactDrive && i == 0) y += DriveRowLayout.Pad;
                rt.Top = y; y += rt.Height + (i < subs.Count - 1 ? (rt.CompactDrive ? 0 : SectionGap) : (rt.CompactDrive ? DriveRowLayout.Pad : 0) + PanelGap);
                rt.Left = col;   // column number for now; turned into an x below once every column is known
                Panels.Add(rt); live.Add((pc.Kind, sub));
                if (pc.Kind == PanelKind.Network && sub != "") adapters.Add(sub);
            }
            colY[col] = y;
        }
        // Columns sit side by side in order (an unused Left 1 with a used Left 2 leaves no gap); the main one always exists.
        colY.TryAdd(0, Margin);
        var cols = colY.Keys.OrderBy(c => c).ToList();
        foreach (var p in Panels) p.Left = cols.IndexOf((int)p.Left) * Config.Global.Width;
        MainLeft = cols.IndexOf(0) * Config.Global.Width;
        TotalWidth = cols.Count * Config.Global.Width;
        float bottom = colY.Values.Max();
        foreach (var dead in runtimes.Keys.Where(k => !live.Contains(k)).ToList()) runtimes.Remove(dead);   // a removed USB stick or adapter releases its history
        if (net != null || adapters.Count > 0) Net.Track(adapters);
        gpu?.Track(gpus);

        TotalHeight = Math.Max(20, bottom - PanelGap + Margin);
        layoutSig = Signature();
        LayoutVersion++;
        lastSlow = 0; lastProc = 0;   // refresh list panels immediately
    }

    /// <summary>The column a panel is drawn in. Docked, a column on the docked edge would sit off-screen, so it goes to
    /// the other side at the same distance (docked right: Right 1 becomes Left 1).</summary>
    public static int ColumnOf(PanelConfig pc, DockEdge dock)
    {
        int c = Math.Clamp(pc.Column, -2, 2);
        return dock == DockEdge.Right ? -Math.Abs(c) : dock == DockEdge.Left ? Math.Abs(c) : c;
    }

    /// <summary>A graph's width in samples (one per DIP): the panel's inner width, or a compact drive row's narrow graph column.</summary>
    public static int PlotCells(PanelConfig pc, GlobalConfig g)
    {
        if (pc.Kind != PanelKind.Drives || !pc.DriveCompact) return (int)(g.Width - 2 * Margin - 16);
        var dl = DriveRowLayout.For(Margin + 10, (float)g.Width - Margin - 10);
        return Math.Max(8, (int)(dl.GraphR - dl.GraphL));
    }

    void Configure(PanelRuntime rt, int plotCells)
    {
        var pc = rt.Cfg; var kind = pc.Kind;
        rt.LegendRow = HasLegendRow(kind);
        rt.CompactDrive = kind == PanelKind.Drives && pc.DriveCompact;
        rt.PlotLeft = rt.PlotRight = 0;
        float height = pc.Height, extraLegend = 0;   // a GPU can have its own height; the combined GPU legend can wrap
        if (rt.CompactDrive)
        {
            var dl = DriveRowLayout.For(Margin + 10, (float)Config.Global.Width - Margin - 10);
            rt.PlotLeft = dl.GraphL; rt.PlotRight = dl.GraphR; plotCells = PlotCells(pc, Config.Global);
        }
        switch (kind)
        {
            case PanelKind.Cpu: case PanelKind.Ram: case PanelKind.Battery: case PanelKind.Iis: case PanelKind.HyperV: case PanelKind.FileShare: rt.Source = SourceFor(kind); break;
            case PanelKind.Gpu:
                var cards = GpuSettings(pc).Where(g => rt.Sub == "" ? g.Cfg.Enabled : g.Info.Id == rt.Sub).ToList();
                bool combined = rt.Sub == "" && cards.Count > 0; var view = new GpuView(Gpu, cards.Select(g => g.Info).ToList(), combined);
                rt.Source = view; rt.OwnLines = combined ? cards.SelectMany(g => g.Cfg.CombinedLines).ToList() : cards.FirstOrDefault().Cfg?.Lines ?? GpuView.SingleLines();
                if (combined) extraLegend = Math.Max(0, view.LegendRows(rt.Lines, (float)Config.Global.Width - 2 * (Margin + 10)).Count - 1) * LegendRowH;
                else if (cards.Count > 0 && cards[0].Cfg.Height > 0) height = cards[0].Cfg.Height;
                break;
            case PanelKind.Network:
                if (rt.Source is not NetView nv || nv.Adapter != (rt.Sub == "" ? null : rt.Sub)) rt.Source = new NetView(Net, rt.Sub == "" ? null : rt.Sub);
                break;
            case PanelKind.Drives:
                bool act = pc.ShowActivity && rt.Volume.HasActivity && HasDriveCounter(rt.Sub);   // no counter (e.g. CD drive) = no graph
                if (!act) rt.Source = null;
                else if (rt.Source is not DriveView dv || dv.Letter != rt.Sub) rt.Source = new DriveView(Activity, rt.Sub);
                break;
            default: rt.Source = null; break;
        }

        if (rt.Source != null)
        {
            if (kind != PanelKind.Gpu && !(rt.Source is PerItemSource { Ready: false } && pc.Lines.Count > 0)) ReconcileLines(pc, rt.Source);
            rt.Source.Configure(pc);
            var t = new TimeLayout(plotCells, pc.SplitPercent, pc.LiveSeconds, pc.HistorySeconds, Config.Global.TickMs);
            string key = $"{plotCells}|{Config.Global.TickMs}|{pc.LiveSeconds}|{pc.HistorySeconds}|{pc.SplitPercent}|{pc.History}";
            var lineKeys = rt.Lines.Select(l => l.Key).ToArray();
            if (key != rt.TimingKey)
            {
                rt.TimingKey = key; rt.Layout = t;
                rt.Series = rt.Lines.Select(_ => new SeriesBuffer(t, pc.History)).ToArray();
            }
            else if (!lineKeys.SequenceEqual(rt.SeriesKeys))
            {
                // Lines added or removed (a site or VM came or went, a CPU thread count changed): keep every surviving
                // line's history, matched by key, and start only the new ones empty.
                var old = rt.SeriesKeys.Zip(rt.Series).ToDictionary(x => x.First, x => x.Second);
                rt.Series = lineKeys.Select(k => old.TryGetValue(k, out var b) ? b : new SeriesBuffer(t, pc.History)).ToArray();
            }
            if (rt.Latest.Length != lineKeys.Length) rt.Latest = Enumerable.Repeat(float.NaN, lineKeys.Length).ToArray();
            rt.SeriesKeys = lineKeys;
        }

        if (rt.CompactDrive) { rt.PlotTopOffset = DriveRowLayout.GraphTop; rt.PlotHeight = DriveRowLayout.GraphH; rt.Height = DriveRowLayout.RowH; }
        else if (kind == PanelKind.Drives)
        {
            bool act = rt.Source != null;
            rt.PlotTopOffset = DriveHeader; rt.PlotHeight = pc.Height;
            rt.Height = Math.Max(26, DriveHeader + (act ? pc.Height + 4 : 0) + (pc.ShowSpaceBar ? DriveBar : 0) + 4);
        }
        else if (rt.Source is FileShareSource fs)
        {
            // No panel graph: each share row carries its own (see FileShareFormat.ShareRowH).
            rt.PlotTopOffset = Header - 2 + LegendRowH; rt.PlotHeight = 0;
            rt.Height = rt.PlotTopOffset + 6 + FileShareFormat.RowsHeight(FileShareFormat.Rows(pc, fs.Status)) + 4;
        }
        else if (rt.Source is PerItemSource ps)
        {
            // IIS / Hyper-V: graph (pc.Height) under the title + legend, then one RowProc per site/pool/VM row.
            rt.PlotTopOffset = Header - 2 + LegendRowH; rt.PlotHeight = pc.Height;
            rt.Height = rt.PlotTopOffset + pc.Height + 6 + ps.RowCount(pc) * RowProc + 4;
        }
        else if (rt.Source != null)
        {
            rt.PlotTopOffset = Header - 2 + (rt.LegendRow ? LegendRowH : 0) + extraLegend;
            rt.Height = height + extraLegend; rt.PlotHeight = Math.Max(10, rt.Height - rt.PlotTopOffset - 8);
        }
        else if (kind == PanelKind.TopProcesses) rt.Height = Header + pc.Count * RowProc + 6;
        else if (kind == PanelKind.Clipboard) rt.Height = Math.Max(ClipMinHeight, pc.Height);
        else if (kind == PanelKind.Uptime) rt.Height = UptimeHeight;   // title + record/since line + a small bar
        else if (kind == PanelKind.Weather) rt.Height = WeatherBaseHeight + (pc.WeatherShowAlerts ? WeatherAlertRowH : 0);
        else if (kind == PanelKind.AiUsage) rt.Height = Header + AiUsageFormat.RowsHeight(AiUsageFormat.Rows(pc, rt.Ai)) + AiUsageFormat.HeatmapHeight(pc) + 4;
        else rt.Height = 28;
    }

    /// <summary>One sampling step. Cheap; list panels refresh at their own slower cadence.</summary>
    public void Tick()
    {
        long now = Environment.TickCount64;
        bool doProc = now - lastProc >= 2000, doSlow = now - lastSlow >= 30000;

        if (net != null) net.Update();   // may add/remove adapters, so before the layout check
        gpu?.Update();                   // likewise for graphics cards
        if (Signature() != layoutSig) Rebuild();
        else if (volumes != null)
            foreach (var p in Panels.Where(p => p.Volume != null)) p.Volume = volumes.Snapshot.FirstOrDefault(v => v.Letter == p.Sub) ?? p.Volume;   // free-space changes

        if (activity != null) activity.Update();
        foreach (var p in Panels)
        {
            if (p.IsSeries)
            {
                var vals = new float[p.Series.Length];
                p.Source.Sample(vals);
                for (int i = 0; i < vals.Length && i < p.Series.Length; i++) p.Series[i].Push(vals[i]);
                p.Latest = vals; p.Readout = p.Source.Readout(vals);
                p.ScaleMax = p.Cfg.Scale == ScaleMode.Fixed ? Math.Max(1, p.Cfg.FixedMax) : AutoScale(p);
            }
            else if (p.Cfg.Kind == PanelKind.TopProcesses && doProc)
                p.Procs = (procs ??= new ProcessSampler()).Sample(p.Cfg.Count, p.Cfg.SortByMemory);
            else if (p.Cfg.Kind == PanelKind.Uptime && (doSlow || p.Text == ""))
            {
                var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
                if (up.TotalSeconds > Config.Global.UptimeRecordSeconds) Config.Global.UptimeRecordSeconds = up.TotalSeconds;
                var boot = DateTime.Now - up;
                p.Text = "Uptime  " + Fmt.Uptime(up);
                p.UptimeIsRecord = initialUptimeRecordSeconds > 0 && up.TotalSeconds > initialUptimeRecordSeconds;
                p.Readout = (p.UptimeIsRecord ? "New record!" : "Record " + Fmt.Uptime(TimeSpan.FromSeconds(Config.Global.UptimeRecordSeconds)))
                    + "   Since " + boot.ToString("MMM d, h:mm tt");
                p.UptimeFraction = Config.Global.UptimeRecordSeconds > 0 ? Math.Clamp(up.TotalSeconds / Config.Global.UptimeRecordSeconds, 0, 1) : 1;
            }
            else if (p.Cfg.Kind == PanelKind.Weather)
            {
                var pc = p.Cfg;
                var q = new WeatherQuery(pc.WeatherMode, pc.WeatherZip, pc.WeatherCountry, pc.WeatherCity, pc.WeatherState, pc.WeatherLat, pc.WeatherLon);
                Weather.Poll(q, TimeSpan.FromMinutes(Math.Max(1, pc.WeatherPollMinutes)), weatherForceRefresh);
                p.Weather = Weather.Snapshot; p.WeatherError = Weather.LastError ?? ""; p.WeatherRefreshing = Weather.Refreshing;
            }
            else if (p.Cfg.Kind == PanelKind.AiUsage)
            {
                var s = Ai.Sample();
                if (!ReferenceEquals(s, p.Ai) || p.AiHeat.Count != Math.Max(7, p.Cfg.AiHeatDays)) { p.Ai = s; p.AiHeat = AiStats.Heatmap(s.Hours, DateTime.Today, Math.Max(7, p.Cfg.AiHeatDays)); }
            }
        }
        weatherForceRefresh = false;
        if (doProc) lastProc = now; if (doSlow) lastSlow = now;
    }

    /// <summary>Fills every graph with synthetic waves. Only used by the headless --shot mode to check layout and drawing.</summary>
    public void DemoFill()
    {
        var rng = new Random(11);
        foreach (var p in Panels.Where(p => p.Cfg.Kind == PanelKind.Battery))
        {
            // Battery's two lines are mutually NaN-gated (see BatterySource), so it gets its own realistic
            // discharge curve here instead of the generic simultaneous-sine-wave fill below.
            int n = p.Layout.HistCells * p.Layout.TicksPerHist + p.Layout.LiveCells * p.Layout.TicksPerLive;
            for (int i = 0; i < n; i++) p.Series[1].Push((float)Math.Clamp(90 - 35.0 * i / Math.Max(1, n - 1), 0, 100));
            p.Latest = new[] { float.NaN, p.Series[1].Latest };
            p.Readout = Fmt.Pct(p.Series[1].Latest) + "  On battery  " + Fmt.Uptime(TimeSpan.FromMinutes(96));
            p.ScaleMax = 100;
        }
        foreach (var p in Panels.Where(p => p.IsSeries && p.Cfg.Kind != PanelKind.Battery))
        {
            double top = p.Cfg.Scale == ScaleMode.Fixed ? p.Cfg.FixedMax : p.Source.MinScale * 20;
            int n = p.Layout.HistCells * p.Layout.TicksPerHist + p.Layout.LiveCells * p.Layout.TicksPerLive;
            for (int li = 0; li < p.Series.Length; li++)
            {
                double amp = li == 0 ? 0.45 : 0.15 + 0.3 * rng.NextDouble(), ph = rng.NextDouble() * 6;
                for (int i = 0; i < n; i++)
                {
                    double wave = 0.5 + 0.5 * Math.Sin(i / (p.Layout.TicksPerHist * 9.0) + ph) * Math.Sin(i / (p.Layout.TicksPerHist * 3.1 + 7) + li);
                    double v = top * (0.06 + amp * wave + 0.05 * rng.NextDouble());
                    if (rng.NextDouble() < 0.0006) v += top * 0.35;
                    p.Series[li].Push((float)Math.Clamp(v, 0, top));
                }
                if (li < p.Latest.Length && float.IsNaN(p.Latest[li])) p.Latest[li] = p.Series[li].Latest;   // fake sources have no live reading

            }
            p.ScaleMax = p.Cfg.Scale == ScaleMode.Fixed ? p.Cfg.FixedMax : AutoScale(p);
        }
    }

    static double AutoScale(PanelRuntime p)
    {
        float max = 0;
        for (int i = 0; i < p.Series.Length; i++) if (p.Lines[i].Visible) max = Math.Max(max, p.Series[i].MaxDisplayed());
        return Math.Max(p.Source.MinScale, Fmt.NiceCeilUnits(max * 1.05, p.Source.UnitBase));
    }

    /// <summary>Drives currently mounted, for the Settings page (regardless of what is hidden).</summary>
    public IReadOnlyList<VolumeRow> CurrentVolumes => Volumes.Snapshot;
    /// <summary>Network adapters currently present, for the Settings page.</summary>
    public IReadOnlyList<string> CurrentAdapters { get { Net.Update(); return Net.Adapters; } }

    public void Dispose()
    {
        foreach (var s in sources.Values) s.Dispose();
        procs?.Dispose(); activity?.Dispose();
        if (ownsVolumes) volumes?.Dispose();
        if (ownsNet) net?.Dispose();
        if (ownsGpu) gpu?.Dispose();
        if (ownsBattery) battery?.Dispose();
        if (ownsWeather) weather?.Dispose();
        if (ownsIis) iis?.Dispose();
        if (ownsHyperV) hyperV?.Dispose();
        if (ownsShares) shares?.Dispose();
        if (ownsAi) ai?.Dispose();
    }
}
