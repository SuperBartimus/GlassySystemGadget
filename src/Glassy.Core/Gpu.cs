using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Glassy.Core;

public enum GpuVendor { Other, Nvidia, Amd, Intel }

/// <summary>One graphics card. Id is vendor-device-PCI address, so it survives a reboot and two identical cards differ.
/// Badge is the short chipset name drawn in the icon ("3080 Ti"); Index is the card's place in the list (default colours).</summary>
public sealed record GpuInfo(string Id, GpuVendor Vendor, string Name, string Badge, int Index);

/// <summary>NaN = this card or driver doesn't report it.</summary>
public sealed record GpuReading(float Core, float Encode, float Decode, double VramUsed, double VramTotal, double Watts = double.NaN, double Mhz = double.NaN)
{
    public float VramPct => VramTotal > 0 ? (float)(100 * VramUsed / VramTotal) : float.NaN;
}

public interface IGpuProvider : IDisposable
{
    /// <summary>Every real graphics card (software renderers and virtual displays excluded).</summary>
    IReadOnlyList<GpuInfo> Gpus { get; }
    /// <summary>The latest reading of a tracked card, or null.</summary>
    GpuReading Read(string id);
    /// <summary>Cards to sample; one that is switched off isn't polled.</summary>
    void Track(IEnumerable<string> ids);
    void Update();
}

public sealed class FakeGpuProvider : IGpuProvider
{
    public IReadOnlyList<GpuInfo> Gpus { get; set; } = Array.Empty<GpuInfo>();
    public Dictionary<string, GpuReading> Values = new();
    public List<string> Tracked = new();
    public GpuReading Read(string id) => Values.GetValueOrDefault(id);
    public void Track(IEnumerable<string> ids) => Tracked = ids.ToList();
    public void Update() { }
    public void Dispose() { }
}

public static class GpuFormat
{
    public static GpuVendor VendorOf(uint pciVendor) => pciVendor switch { 0x10DE => GpuVendor.Nvidia, 0x1002 or 0x1022 => GpuVendor.Amd, 0x8086 => GpuVendor.Intel, _ => GpuVendor.Other };

    /// <summary>The chipset part of a driver name: "NVIDIA GeForce RTX 3080 Ti" is "3080 Ti", "Intel(R) UHD Graphics 770" is
    /// "UHD 770". The family (GeForce RTX, Radeon RX, Arc) is only dropped when a model number is left to tell cards apart.</summary>
    public static string ShortName(string name)
    {
        string Clean(string s, string words) => Regex.Replace(Regex.Replace(s, $@"\b({words})\b", " ", RegexOptions.IgnoreCase), @"\s+", " ").Trim();
        string full = Clean(Regex.Replace(name ?? "", @"\((R|TM|C)\)", " ", RegexOptions.IgnoreCase), "NVIDIA|AMD|ATI|Intel|Corporation|Graphics|GPU|Generation");
        string model = Clean(full, "GeForce|RTX|GTX|GT|Quadro|Radeon|RX|Arc");
        string s = model.Any(char.IsDigit) ? model : full;
        return s != "" ? s : "GPU";
    }

    /// <summary>Badges for a list of cards; identical models get "#1", "#2" in list order.</summary>
    public static List<string> Badges(IReadOnlyList<string> names)
    {
        var s = names.Select(ShortName).ToList();
        return s.Select((b, i) => s.Count(x => x == b) == 1 ? b : $"{b} #{s.Take(i + 1).Count(x => x == b)}").ToList();
    }

    /// <summary>One card's load out of the "GPU Engine" counters, which have an instance per process and engine
    /// ("pid_1_luid_0x0_0xAB_phys_0_eng_0_engtype_3D"): summed over processes per engine, then the busiest engine of each
    /// type, as Task Manager does. A card that nothing uses has no instances and reads 0.</summary>
    public static (float core, float enc, float dec) Load(IReadOnlyDictionary<string, double> engines, string luid)
    {
        if (engines.Count == 0) return (float.NaN, float.NaN, float.NaN);
        var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in engines)
        {
            int at = k.IndexOf(luid + "_", StringComparison.OrdinalIgnoreCase); if (at < 0) continue;
            string eng = k[at..]; perEngine[eng] = perEngine.GetValueOrDefault(eng) + v;
        }
        float Busiest(params string[] types) => (float)Math.Min(100, perEngine.Where(e =>
        {
            string type = e.Key[(e.Key.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase) + 8)..].Replace(" ", "").Replace("_", "");
            return types.Any(t => type.StartsWith(t, StringComparison.OrdinalIgnoreCase));
        }).Select(e => e.Value).DefaultIfEmpty(0).Max());
        return (Busiest("3D", "Compute", "Graphics", "Cuda"), Busiest("VideoEncode", "VideoCodec"), Busiest("VideoDecode", "VideoCodec"));   // newer AMD cards have one codec engine for both
    }
}

/// <summary>Finds every graphics card and samples the tracked ones: NVIDIA through NVML (adds power and clock), any other card,
/// or an NVIDIA card NVML can't read, through the vendor-neutral Windows GPU counters.</summary>
public sealed class GpuHub : IGpuProvider
{
    sealed class Card { public GpuInfo Info; public IntPtr Nvml; public string Luid; public double VramTotal; public bool Shared, UseCounters; }

    List<Card> cards = new(); HashSet<string> tracked = new();
    readonly Dictionary<string, GpuReading> readings = new();
    string adapterSig; long checkedAt; bool nvml;
    IntPtr query, engine, dedicated, shared;
    public IReadOnlyList<GpuInfo> Gpus { get; private set; } = Array.Empty<GpuInfo>();

    readonly bool useNvml;
    /// <summary>useNvml false reads NVIDIA cards the way AMD and Intel ones are read, so that path can be tested on any machine.</summary>
    public GpuHub(bool useNvml = true) { this.useNvml = useNvml; Refresh(); }
    public GpuReading Read(string id) => readings.GetValueOrDefault(id);
    public void Track(IEnumerable<string> ids) => tracked = new HashSet<string>(ids);

    /// <summary>Re-reads the card list. The adapter LUIDs change when a card comes or goes and also when a driver restarts
    /// (an update, a crash), which invalidates the NVML handles - so any change there starts over.</summary>
    void Refresh()
    {
        checkedAt = Environment.TickCount64;
        var adapters = Native.DisplayAdapters();
        string sig = string.Join('|', adapters.Select(a => a.Luid));
        if (sig == adapterSig) return;
        adapterSig = sig; readings.Clear();

        var nv = new List<(IntPtr dev, string name, uint ven, uint device, uint bus, uint slot)>();
        try
        {
            if (nvml) Native.nvmlShutdown();
            nvml = useNvml && Native.nvmlInit_v2() == 0;
            if (nvml && Native.nvmlDeviceGetCount_v2(out uint n) == 0)
                for (uint i = 0; i < n; i++)
                {
                    if (Native.nvmlDeviceGetHandleByIndex_v2(i, out var dev) != 0 || Native.nvmlDeviceGetPciInfo_v3(dev, out var pci) != 0) continue;
                    var sb = new StringBuilder(96); if (Native.nvmlDeviceGetName(dev, sb, 96) != 0) sb.Append("NVIDIA");
                    nv.Add((dev, sb.ToString(), pci.PciDeviceId & 0xFFFF, pci.PciDeviceId >> 16, pci.Bus, pci.Device));
                }
        }
        catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException) { nvml = false; }   // no NVIDIA driver

        var found = adapters.Select(a =>
        {
            var hit = nv.FirstOrDefault(x => x.bus == a.Bus && x.slot == a.Slot && a.Vendor == 0x10DE);
            // Integrated graphics have a token amount of memory of their own and really use system memory.
            bool sharedMem = a.DedicatedBytes < 1UL << 30;
            return (vendor: a.Vendor, device: a.Device, bus: a.Bus, slot: a.Slot, name: a.Name, card: new Card { Nvml = hit.dev, Luid = a.Luid, Shared = sharedMem, VramTotal = a.DedicatedBytes + (sharedMem ? a.SharedBytes : 0) });
        }).ToList();
        // Compute-only cards (TCC driver mode) aren't Windows display adapters, but NVML knows them.
        found.AddRange(nv.Where(x => found.All(f => f.card.Nvml != x.dev)).Select(x => (x.ven, x.device, x.bus, x.slot, x.name, new Card { Nvml = x.dev })).ToList());
        found = found.OrderBy(f => f.card.Shared).ThenBy(f => f.bus).ThenBy(f => f.slot).ToList();   // cards first, integrated graphics last

        var badges = GpuFormat.Badges(found.Select(f => f.name).ToList()); var ids = new HashSet<string>();
        for (int i = 0; i < found.Count; i++)
        {
            var f = found[i]; string id = $"{f.vendor:X4}-{f.device:X4}-{f.bus:X2}.{f.slot:X2}", unique = id;
            for (int k = 2; !ids.Add(unique); k++) unique = $"{id}.{k}";   // paravirtualized cards have no PCI address
            f.card.Info = new GpuInfo(unique, GpuFormat.VendorOf(f.vendor), f.name, badges[i], i);
        }
        cards = found.Select(f => f.card).ToList(); Gpus = cards.Select(c => c.Info).ToList();
    }

    public void Update()
    {
        if (Environment.TickCount64 - checkedAt >= 30000) Refresh();
        var on = cards.Where(c => tracked.Contains(c.Info.Id)).ToList();
        Dictionary<string, double> eng = null, ded = null, sha = null;
        if (on.Any(c => c.Luid != null && (c.Nvml == IntPtr.Zero || c.UseCounters)) && OpenCounters())
        {
            Native.PdhCollectQueryData(query);
            eng = PdhInstances.Read(engine); ded = PdhInstances.Read(dedicated); sha = PdhInstances.Read(shared);
        }
        foreach (var c in on)
        {
            float core = float.NaN, enc = float.NaN, dec = float.NaN; double used = double.NaN, total = c.VramTotal, watts = double.NaN, mhz = double.NaN;
            if (eng != null && c.Luid != null)
            {
                (core, enc, dec) = GpuFormat.Load(eng, c.Luid);
                double Mem(Dictionary<string, double> d) => d.Where(x => x.Key.StartsWith(c.Luid + "_", StringComparison.OrdinalIgnoreCase)).Sum(x => x.Value);
                if (ded.Count > 0) used = Mem(ded) + (c.Shared ? Mem(sha) : 0);
            }
            if (c.Nvml != IntPtr.Zero)
            {
                if (Native.nvmlDeviceGetUtilizationRates(c.Nvml, out var u) == 0) core = u.Gpu; else c.UseCounters = true;   // some older cards don't report it
                if (Native.nvmlDeviceGetMemoryInfo(c.Nvml, out var m) == 0 && m.Total > 0) { used = m.Used; total = m.Total; }
                if (Native.nvmlDeviceGetEncoderUtilization(c.Nvml, out uint e, out _) == 0) enc = e;
                if (Native.nvmlDeviceGetDecoderUtilization(c.Nvml, out uint d, out _) == 0) dec = d;
                if (Native.nvmlDeviceGetPowerUsage(c.Nvml, out uint mw) == 0) watts = mw / 1000.0;
                if (Native.nvmlDeviceGetClockInfo(c.Nvml, 0, out uint clk) == 0) mhz = clk;
            }
            readings[c.Info.Id] = new GpuReading(core, enc, dec, used, total, watts, mhz);
        }
    }

    bool OpenCounters()
    {
        if (query != IntPtr.Zero) return true;
        if (Native.PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return false; }
        Native.PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out engine);
        Native.PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out dedicated);
        Native.PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out shared);
        return true;
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero) { Native.PdhCloseQuery(query); query = IntPtr.Zero; }
        if (nvml) { Native.nvmlShutdown(); nvml = false; }
    }
}

/// <summary>One GPU graph: a single card, or every switched-on card together with a set of lines each.</summary>
public sealed class GpuView : IPanelSource
{
    /// <summary>Core-load colours of the combined graph, by card.</summary>
    static readonly string[] Palette = { "#4DA6FF", "#FF7AD9", "#FFD166", "#06D6A0", "#FF8A5C", "#B59BFF" };
    readonly IGpuProvider hub; string readout = "";
    public IReadOnlyList<GpuInfo> Gpus { get; }
    public bool Combined { get; }
    public GpuView(IGpuProvider hub, IReadOnlyList<GpuInfo> gpus, bool combined) { this.hub = hub; Gpus = gpus; Combined = combined; }
    public PanelKind Kind => PanelKind.Gpu;
    public float MinScale => 100;
    public double UnitBase => 1000;
    public bool LegendWithValues => Combined;

    public IReadOnlyList<LineConfig> DefaultLines() => Combined ? Gpus.SelectMany(CombinedLines).ToList() : SingleLines();

    public static List<LineConfig> SingleLines() => new()
    {
        new() { Key = "gpu", Label = "Core", Color = "#4DA6FF", Width = 2f, Glow = true, Fill = true },
        new() { Key = "vram", Label = "VRAM", Color = "#FF7AD9", Width = 1.5f },
        new() { Key = "enc", Label = "Video encode", Color = "#FFD166", Width = 1f, Visible = false },
        new() { Key = "dec", Label = "Video decode", Color = "#06D6A0", Width = 1f, Visible = false },
    };

    /// <summary>The same four lines for one card of the combined graph, in shades of that card's colour; only core load shows
    /// at first, or a few cards would already be a tangle.</summary>
    public static List<LineConfig> CombinedLines(GpuInfo g)
    {
        string c = Palette[g.Index % Palette.Length];
        return new()
        {
            new() { Key = g.Id + ":gpu", Label = g.Badge + " Core", Color = c, Width = 2f, Glow = true },
            new() { Key = g.Id + ":vram", Label = g.Badge + " VRAM", Color = Shade(c, 255, 0.5), Width = 1.5f, Visible = false },
            new() { Key = g.Id + ":enc", Label = g.Badge + " Video encode", Color = Shade(c, 0, 0.25), Width = 1f, Visible = false },
            new() { Key = g.Id + ":dec", Label = g.Badge + " Video decode", Color = Shade(c, 0, 0.45), Width = 1f, Visible = false },
        };
    }

    static string Shade(string hex, int toward, double t)
    {
        int C(int at) { int v = Convert.ToInt32(hex.Substring(at, 2), 16); return (int)(v + (toward - v) * t); }
        return $"#{C(1):X2}{C(3):X2}{C(5):X2}";
    }

    public void Configure(PanelConfig cfg) { }
    public void Sample(float[] into)
    {
        Array.Fill(into, float.NaN);
        var all = new List<GpuReading>();
        for (int i = 0; i < Gpus.Count; i++)
        {
            if (hub.Read(Gpus[i].Id) is not { } r) continue;
            all.Add(r); new[] { r.Core, r.VramPct, r.Encode, r.Decode }.CopyTo(into, i * 4);
        }
        if (Gpus.Count == 0) { readout = "No GPU found"; return; }
        var parts = new List<string>();
        if (all.Any(r => !double.IsNaN(r.Watts))) parts.Add($"{all.Where(r => !double.IsNaN(r.Watts)).Sum(r => r.Watts):0} W");
        if (!Combined && all.Count == 1 && !double.IsNaN(all[0].Mhz)) parts.Add($"{all[0].Mhz:0} MHz");
        var mem = all.Where(r => !float.IsNaN(r.VramPct)).ToList();
        if (mem.Count > 0) parts.Add($"VRAM {Fmt.Bytes(mem.Sum(r => r.VramUsed))}/{Fmt.Bytes(mem.Sum(r => r.VramTotal))}");
        readout = string.Join("  ", parts);
    }
    public string Readout(float[] l) => readout;
    public string Format(float v) => Fmt.Pct(v);
    public void Dispose() { }

    /// <summary>One card's part of the combined legend: its icon, then a colour tick and value per visible line
    /// (indexes into the panel's lines). A lone core line needs no name.</summary>
    public sealed record LegendCard(GpuInfo Gpu, List<(int line, string name)> Items);

    /// <summary>Wraps the combined legend so every card keeps its icon. Engine sizes the panel by the row count and the renderer
    /// draws exactly these rows. ponytail: widths are estimated from character counts because Core can't measure text; a
    /// label of very wide letters may crowd, so measure in the renderer if that ever shows.</summary>
    public List<List<LegendCard>> LegendRows(IReadOnlyList<LineConfig> lines, float width)
    {
        var rows = new List<List<LegendCard>>(); float x = 0;
        for (int i = 0; i < Gpus.Count; i++)
        {
            var on = Enumerable.Range(i * 4, 4).Where(k => k < lines.Count && lines[k].Visible).ToList();
            if (on.Count == 0) continue;
            var items = on.Select(k => (k, on.Count == 1 && k % 4 == 0 ? "" : new[] { "Core ", "VRAM ", "Enc ", "Dec " }[k % 4])).ToList();
            float w = 24 + Gpus[i].Badge.Length * 5f + items.Sum(it => 16 + (it.Item2.Length + 4) * 4.8f);
            if (rows.Count == 0 || x + w > width) { rows.Add(new()); x = 0; }
            rows[^1].Add(new LegendCard(Gpus[i], items)); x += w;
        }
        return rows;
    }
}
