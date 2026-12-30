using System.Text.Json;
using System.Text.Json.Serialization;

namespace Glassy.Core;

/// <summary>Bottom = behind every other window, which is the "sits on the desktop" behaviour.
/// Reparenting under the shell was tried (three placements) and is not composited on Windows 11 build 26200.</summary>
public enum WindowMode { Normal, TopMost, Bottom }
public enum DockEdge { None, Left, Right }
public enum ProcPriority { Idle, BelowNormal }
public enum HistoryMode { Average, Peak }
public enum ScaleMode { Auto, Fixed }
/// <summary>Off = only when asked (menu or Settings); Notify = check on a schedule and ask before installing;
/// Auto = check on a schedule and install without asking.</summary>
public enum UpdateMode { Off, Notify, Auto }
/// <summary>DiskIo and DiskSpace are legacy: they exist only so old config files still load, and are merged into Drives on load.</summary>
public enum PanelKind { Cpu, Ram, Gpu, Network, DiskIo, DiskSpace, TopProcesses, Uptime, Drives, Clipboard, Battery, Weather, Iis, HyperV, FileShare, AiUsage }

/// <summary>The app's cosmetic chrome - background, border, text tint. Deliberately separate from per-line graph
/// colours (LineConfig.Color), which stay exactly as configurable as before; this is only the "shell" around them.</summary>
public sealed class ThemeColors
{
    public string BackgroundTop { get; set; } = "#260E3A";
    public string BackgroundBottom { get; set; } = "#0C0618";
    public string Border { get; set; } = "#D26EFF";
    public string Text { get; set; } = "#F5E1FF";
}

/// <summary>Nine starting points; picking one just fills in the four ThemeColors fields above - there is no
/// persisted "current preset", so hand-tuning afterward never fights with it.</summary>
public static class ThemePresets
{
    public static readonly (string Name, ThemeColors Colors)[] All =
    {
        ("Violet (default)", new ThemeColors { BackgroundTop = "#260E3A", BackgroundBottom = "#0C0618", Border = "#D26EFF", Text = "#F5E1FF" }),
        ("Midnight Blue", new ThemeColors { BackgroundTop = "#101B3A", BackgroundBottom = "#060B18", Border = "#6EA8FF", Text = "#E4EEFF" }),
        ("Slate", new ThemeColors { BackgroundTop = "#262B32", BackgroundBottom = "#101317", Border = "#92A3B4", Text = "#E9EDF2" }),
        ("Forest", new ThemeColors { BackgroundTop = "#0E3722", BackgroundBottom = "#061809", Border = "#6EDB9A", Text = "#E3F5EA" }),
        ("Crimson", new ThemeColors { BackgroundTop = "#3A0F17", BackgroundBottom = "#170608", Border = "#FF6E7E", Text = "#FFE3E6" }),
        ("Amber", new ThemeColors { BackgroundTop = "#3A2610", BackgroundBottom = "#180E04", Border = "#FFB463", Text = "#FFEAD3" }),
        ("Teal", new ThemeColors { BackgroundTop = "#0E3838", BackgroundBottom = "#061818", Border = "#5FE3D3", Text = "#E1FBF7" }),
        ("Mono", new ThemeColors { BackgroundTop = "#232323", BackgroundBottom = "#0A0A0A", Border = "#A6A6A6", Text = "#EDEDED" }),
        ("High Contrast", new ThemeColors { BackgroundTop = "#000000", BackgroundBottom = "#000000", Border = "#FFFFFF", Text = "#FFFFFF" }),
    };
}

public sealed class LineConfig
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "#FF3CE6";
    public float Width { get; set; } = 1.5f;
    public bool Visible { get; set; } = true;
    public bool Glow { get; set; }
    public bool Fill { get; set; }
    public LineConfig Clone() => (LineConfig)MemberwiseClone();
}

/// <summary>What the user chose for one graphics card.</summary>
public sealed class GpuConfig
{
    public string Id { get; set; } = "";              // GpuInfo.Id
    public string Name { get; set; } = "";            // last seen driver name, so Settings can name a card that isn't there now
    public bool Enabled { get; set; } = true;
    public int Height { get; set; }                   // own graph's height; 0 = the panel's Height
    public string Label { get; set; } = "";           // text in the icon; "" = the chipset ("3080 Ti")
    public List<LineConfig> Lines { get; set; } = new();           // in its own graph
    public List<LineConfig> CombinedLines { get; set; } = new();   // in the graph shared by all cards
}

public sealed class PanelConfig
{
    public PanelKind Kind { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Which column the panel sits in: 0 = the main column, -1 / -2 = columns to its left, 1 / 2 = to its right.
    /// While docked, a column on the docked side is drawn on the other side instead (see Engine.ColumnOf).</summary>
    public int Column { get; set; }
    public int Height { get; set; } = 90;
    /// <summary>Time shown by the right-hand (live) part of the graph.</summary>
    public double LiveSeconds { get; set; } = 30;
    /// <summary>Time shown by the left-hand (history) part of the graph.</summary>
    public double HistorySeconds { get; set; } = 6 * 3600;
    public int SplitPercent { get; set; } = 80;
    public HistoryMode History { get; set; } = HistoryMode.Average;
    public ScaleMode Scale { get; set; } = ScaleMode.Fixed;
    public double FixedMax { get; set; } = 100;
    public List<LineConfig> Lines { get; set; } = new();
    // Network
    public bool SeparateAdapters { get; set; }                 // false = one combined graph of all physical adapters
    public List<string> Adapters { get; set; } = new();        // when SeparateAdapters: one graph per adapter listed here
    // GPU
    public bool SeparateGpus { get; set; } = true;              // false = one graph for every switched-on card; true = one graph per card
    public List<GpuConfig> Gpus { get; set; } = new();          // one entry per card ever seen; Lines above only seeds a new card's styling
    // Drives (one section per mounted drive: activity graph + space bar)
    public List<string> HiddenDrives { get; set; } = new();    // drive letters the user turned off
    public bool ShowActivity { get; set; } = true;
    public bool ShowSpaceBar { get; set; } = true;
    public bool DriveCompact { get; set; } = true;              // one row per drive (letter, space bar, small graph, label) instead of a card each
    // Top processes
    public int Count { get; set; } = 5;
    public bool SortByMemory { get; set; }
    /// <summary>Percent (of total CPU, or of physical RAM when sorting by memory) at which a row's bar is full and red.</summary>
    public double BarFullScale { get; set; } = 25;
    // Clipboard
    public int ClipMaxItems { get; set; } = 200;
    public long ClipMaxImageBytes { get; set; } = 5 * 1024 * 1024;
    public bool ClipPlaySound { get; set; } = true;
    /// <summary>"" plays a system sound; otherwise the path to a .wav file.</summary>
    public string ClipSoundFile { get; set; } = "";
    public bool ClipRestoreOnStartup { get; set; }
    public bool ClipSearchExpanded { get; set; }
    /// <summary>Max lines (or the image-thumbnail height equivalent) a single row grows to before it stops - a short clip takes less space.</summary>
    public int ClipMaxPreviewLines { get; set; } = 11;
    /// <summary>0 hides it entirely.</summary>
    public int ClipScrollBarWidth { get; set; } = 5;
    /// <summary>When on (default), a source marking its content "CanIncludeInClipboardHistory=0" is skipped, same
    /// as the more deliberate ExcludeClipboardContentFromMonitorProcessing flag - most password managers set one
    /// of the two. rdpclip.exe (RDP's clipboard bridge) sets this same flag to 0 on everything it bridges, so
    /// turning this off is what makes clipboard sync work over an RDP session, at the cost of that safety net for
    /// any app that only sets this flag (not the other one) to mark content private.</summary>
    public bool ClipHonorHistoryFlag { get; set; } = true;
    // Battery
    public bool BatteryIconLeft { get; set; } = true;
    // Weather
    public WeatherLocationMode WeatherMode { get; set; } = WeatherLocationMode.Zip;
    public string WeatherZip { get; set; } = "";
    /// <summary>Zippopotam.us country code (lowercase ISO 3166-1 alpha-2, e.g. "us", "ca", "gb").</summary>
    public string WeatherCountry { get; set; } = "us";
    public string WeatherCity { get; set; } = "";
    public string WeatherState { get; set; } = "";
    /// <summary>The coordinates actually queried. For LatLon mode these are typed in directly; for every other
    /// mode the provider resolves and overwrites them on each successful lookup, so they always reflect the last
    /// place weather was actually fetched for (and double as Device mode's last-known device location).</summary>
    public double WeatherLat { get; set; }
    public double WeatherLon { get; set; }
    /// <summary>Resolved display name ("Austin, TX") for whichever mode is active - set after a successful lookup.</summary>
    public string WeatherResolvedName { get; set; } = "";
    public bool WeatherFahrenheit { get; set; } = true;
    public int WeatherPollMinutes { get; set; } = 5;
    public bool WeatherShowAlerts { get; set; } = true;
    // IIS (Height is the requests/connections graph height; site and pool rows are added below it)
    public bool IisShowSites { get; set; } = true;
    public bool IisShowPools { get; set; } = true;
    /// <summary>Per list; anything past it collapses into a "+N more" note so a busy server can't grow the widget off-screen.</summary>
    public int IisMaxRows { get; set; } = 8;
    // Hyper-V (Height is the CPU graph height; one row per VM below it)
    public bool HvShowOff { get; set; } = true;
    public int HvMaxRows { get; set; } = 10;
    // File shares (Height is the throughput graph height; one row per share below it)
    public int FsMaxRows { get; set; } = 8;
    // AI usage: provider ids ("codex", "claude") to leave out, and per-provider bar colours overriding AiUsageFormat.DefaultColor
    public List<string> AiHidden { get; set; } = new();
    public Dictionary<string, string> AiColors { get; set; } = new();
    /// <summary>Heatmap under the bars: one square per day, oldest top-left, today bottom-right; each square in the colour
    /// of that day's busiest provider. CellH is the square height in px (widths fill the panel).</summary>
    public bool AiHeatmap { get; set; } = true;
    public int AiHeatDays { get; set; } = 70;
    public int AiHeatCellH { get; set; } = 8;
    // Theme: "" means inherit GlobalConfig.Theme's background for this one panel.
    public string SectionBgTop { get; set; } = "";
    public string SectionBgBottom { get; set; } = "";
}

public sealed class GlobalConfig
{
    public WindowMode Mode { get; set; } = WindowMode.Normal;   // visible on first launch; Bottom is one Settings choice away
    public DockEdge Dock { get; set; } = DockEdge.None;
    /// <summary>While docked: whether extra columns also reserve screen space (push other windows away) or float over them.</summary>
    public bool DockExtraColumns { get; set; }
    public int Monitor { get; set; }
    public int X { get; set; } = 40;
    public int Y { get; set; } = 40;
    public bool LockPosition { get; set; }
    public int Width { get; set; } = 340;
    /// <summary>Glass panel opacity, 0.2 - 1.0.</summary>
    public double Opacity { get; set; } = 0.85;
    public bool ClickThrough { get; set; }
    public int TickMs { get; set; } = 500;
    public ProcPriority Priority { get; set; } = ProcPriority.BelowNormal;
    public bool EcoQos { get; set; } = true;
    public bool TrimMemory { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public bool TrayIcon { get; set; } = true;            // notification-area icon with the widget's menu
    public ThemeColors Theme { get; set; } = new();
    /// <summary>The longest uptime GSG has ever observed on this machine, in seconds - persisted here so it
    /// survives a restart (uptime itself always resets to 0 at boot). Updated live each time current uptime
    /// exceeds it; only actually written to disk on the normal save cadence, so a crash mid-record-run can lose
    /// at most that one session's progress, not the record itself.</summary>
    public double UptimeRecordSeconds { get; set; }
    // Updates (Settings > Updates). CheckHours is clamped to at least 1: GitHub allows 60 unauthenticated API calls
    // an hour per address, and every widget behind one NAT shares that.
    public UpdateMode UpdateMode { get; set; } = UpdateMode.Notify;
    public int UpdateCheckHours { get; set; } = 6;
    /// <summary>Auto mode installs only between 1 and 5 AM local time, so a widget never vanishes mid-use.</summary>
    public bool UpdateOvernightOnly { get; set; }
    /// <summary>A release tag the user chose to skip when asked; a newer one is offered again.</summary>
    public string UpdateSkipVersion { get; set; } = "";
    public DateTime? UpdateLastCheckUtc { get; set; }
}

public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public GlobalConfig Global { get; set; } = new();
    /// <summary>Top-to-bottom order of the list is the on-screen order.</summary>
    public List<PanelConfig> Panels { get; set; } = new();

    /// <summary>Height is the activity graph height of each drive section; the section adds its header and space bar around it.</summary>
    public static PanelConfig DrivesPanel(bool enabled) =>
        new() { Kind = PanelKind.Drives, Enabled = enabled, Height = 38, Scale = ScaleMode.Auto, History = HistoryMode.Peak };

    /// <summary>Height is the total scrollable pane height (title bar and search row included).</summary>
    public static PanelConfig ClipboardPanel(bool enabled) => new() { Kind = PanelKind.Clipboard, Enabled = enabled, Height = 220 };

    /// <summary>Always enabled - visibility is decided purely by whether Engine detects a battery, not a user
    /// preference (there is deliberately no "Show this panel" checkbox for it in Settings).</summary>
    public static PanelConfig BatteryPanel() => new() { Kind = PanelKind.Battery, Enabled = true, Height = 90, Scale = ScaleMode.Fixed, FixedMax = 100 };

    /// <summary>Disabled until a location is set - this is the app's first feature that makes any outbound
    /// network call, so it stays opt-in rather than defaulting on with an empty/misconfigured location.</summary>
    public static PanelConfig WeatherPanel() => new() { Kind = PanelKind.Weather, Enabled = false };

    /// <summary>Enabled, but only shown on a machine where the IIS role (W3SVC) is installed - so the same config
    /// works on a desktop and a web server, and an IIS box gets it without touching Settings.</summary>
    public static PanelConfig IisPanel() => new() { Kind = PanelKind.Iis, Enabled = true, Height = 60, Scale = ScaleMode.Auto, History = HistoryMode.Peak };

    /// <summary>Same role-detected pattern as IIS: enabled, shown only where the Hyper-V role (vmms) is installed.</summary>
    public static PanelConfig HyperVPanel() => new() { Kind = PanelKind.HyperV, Enabled = true, Height = 60, Scale = ScaleMode.Fixed, FixedMax = 100 };

    /// <summary>Same role-detected pattern again: enabled, shown only where the machine shares folders (LanmanServer\Shares).</summary>
    public static PanelConfig FileSharePanel() => new() { Kind = PanelKind.FileShare, Enabled = true, Height = 60, Scale = ScaleMode.Auto, History = HistoryMode.Peak };

    /// <summary>Shown only where Codex or Claude Code is installed (its config folder exists).</summary>
    public static PanelConfig AiUsagePanel() => new() { Kind = PanelKind.AiUsage, Enabled = true };

    public static AppConfig CreateDefault()
    {
        PanelConfig P(PanelKind k, int h, ScaleMode s, double max = 100, HistoryMode hm = HistoryMode.Average) =>
            new PanelConfig { Kind = k, Height = h, Scale = s, FixedMax = max, History = hm };
        return new AppConfig
        {
            Panels =
            {
                P(PanelKind.Cpu, 130, ScaleMode.Fixed),
                P(PanelKind.Ram, 92, ScaleMode.Fixed),
                P(PanelKind.Gpu, 112, ScaleMode.Fixed),
                P(PanelKind.Network, 102, ScaleMode.Auto, 0, HistoryMode.Peak),
                DrivesPanel(true),
                P(PanelKind.TopProcesses, 0, ScaleMode.Fixed),
                P(PanelKind.Uptime, 0, ScaleMode.Fixed),
                ClipboardPanel(true),
                BatteryPanel(),
                WeatherPanel(),
                IisPanel(),
                HyperVPanel(),
                FileSharePanel(),
                AiUsagePanel(),
            }
        };
    }
}

public static class ConfigStore
{
    static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GlassySystemGadget", "config.json");

    /// <summary>Loads the config; a missing file gives defaults, a corrupt file is kept as .bad and replaced by defaults.</summary>
    public static AppConfig Load(string path)
    {
        if (!File.Exists(path)) return AppConfig.CreateDefault();
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(DropUnknownPanels(File.ReadAllBytes(path)), Opts);
            if (cfg?.Global == null || cfg.Panels == null || cfg.Panels.Count == 0) throw new JsonException("empty config");
            Migrate(cfg);
            return cfg;
        }
        catch (Exception ex) when (ex is JsonException || ex is IOException || ex is NotSupportedException)
        {
            try { File.Move(path, path + ".bad", true); } catch (IOException) { /* best effort */ }
            return AppConfig.CreateDefault();
        }
    }

    /// <summary>Removes panels whose Kind this build doesn't know (a config saved by a newer version), so running an
    /// older build loses just those panels instead of treating the whole file as corrupt and resetting to defaults -
    /// which is what happened when a stale pre-Weather build met a config with a Weather panel (2026-10-16).
    /// Anything that isn't the expected shape is returned untouched for the normal parse to accept or reject.</summary>
    internal static byte[] DropUnknownPanels(byte[] json)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject root || root["Panels"] is not System.Text.Json.Nodes.JsonArray panels) return json;
            var unknown = panels.Where(p => p?["Kind"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) && !Enum.TryParse<PanelKind>(s, true, out _)).ToList();
            if (unknown.Count == 0) return json;
            foreach (var u in unknown) panels.Remove(u);
            return JsonSerializer.SerializeToUtf8Bytes(root);
        }
        catch (JsonException) { return json; }
    }

    /// <summary>Brings an older saved config up to the current panel set. Each step is independent - one not applying never skips another.</summary>
    public static void Migrate(AppConfig cfg)
    {
        // Old configs had separate Disk activity and Disk space panels; they are now one Drives panel at the position of the first.
        bool Old(PanelConfig p) => p.Kind == PanelKind.DiskIo || p.Kind == PanelKind.DiskSpace;
        int first = cfg.Panels.FindIndex(Old);
        if (first >= 0)
        {
            bool enabled = cfg.Panels.Where(Old).Any(p => p.Enabled);
            cfg.Panels.RemoveAll(Old);
            if (!cfg.Panels.Any(p => p.Kind == PanelKind.Drives)) cfg.Panels.Insert(Math.Min(first, cfg.Panels.Count), AppConfig.DrivesPanel(enabled));
        }
        // A config saved before the Clipboard panel existed: add it at the end, enabled, rather than silently omitting a feature the user asked for.
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.Clipboard)) cfg.Panels.Add(AppConfig.ClipboardPanel(true));
        // Same for Battery - it has no "enabled" preference, only hardware detection, but still needs to exist in
        // the list (for its Settings page and panel order) even for a config saved before it existed.
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.Battery)) cfg.Panels.Add(AppConfig.BatteryPanel());
        // Weather is new and makes outbound network calls, so an upgraded config gets it disabled (not omitted) -
        // present in the panel list/Settings so it's discoverable, but never silently starts calling out.
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.Weather)) cfg.Panels.Add(AppConfig.WeatherPanel());
        // IIS is role-detected (invisible where IIS isn't installed), so an upgraded config gets it enabled.
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.Iis)) cfg.Panels.Add(AppConfig.IisPanel());
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.HyperV)) cfg.Panels.Add(AppConfig.HyperVPanel());
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.FileShare)) cfg.Panels.Add(AppConfig.FileSharePanel());
        if (!cfg.Panels.Any(p => p.Kind == PanelKind.AiUsage)) cfg.Panels.Add(AppConfig.AiUsagePanel());
    }

    /// <summary>Atomic save (temp file + replace); UTF-8 without BOM.</summary>
    public static void Save(AppConfig cfg, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(cfg, Opts));
        File.Move(tmp, path, true);
    }
}
