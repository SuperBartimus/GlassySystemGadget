using Glassy.Core;
using Xunit;

namespace Glassy.Tests;

public class GpuTests
{
    static readonly GpuInfo Nv = new("10DE-2C05-01.00", GpuVendor.Nvidia, "NVIDIA GeForce RTX 5070 Ti", "5070 Ti", 0);
    static readonly GpuInfo Amd = new("1002-744C-02.00", GpuVendor.Amd, "AMD Radeon RX 7900 XTX", "7900 XTX", 1);
    static FakeGpuProvider Two() => new()
    {
        Gpus = new[] { Nv, Amd },
        Values = { [Nv.Id] = new GpuReading(40, 1, 2, 4, 16, 100, 2000), [Amd.Id] = new GpuReading(10, 3, 4, 6, 24) },
    };
    static AppConfig GpuOnly(Action<PanelConfig> tweak = null)
    {
        var c = AppConfig.CreateDefault(); c.Panels = c.Panels.Where(p => p.Kind == PanelKind.Gpu).ToList(); tweak?.Invoke(c.Panels[0]); return c;
    }
    static GpuInfo Shown(PanelRuntime p) => Assert.Single(((GpuView)p.Source).Gpus);

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3080 Ti", "3080 Ti")]
    [InlineData("NVIDIA GeForce RTX 5090", "5090")]
    [InlineData("NVIDIA GeForce RTX 4090 Laptop GPU", "4090 Laptop")]
    [InlineData("NVIDIA GeForce GTX 1660 SUPER", "1660 SUPER")]
    [InlineData("NVIDIA RTX A2000 12GB", "A2000 12GB")]
    [InlineData("AMD Radeon RX 7900 XTX", "7900 XTX")]
    [InlineData("AMD Radeon(TM) 780M Graphics", "780M")]
    [InlineData("AMD Radeon(TM) Graphics", "Radeon")]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "A770")]
    [InlineData("Intel(R) UHD Graphics 770", "UHD 770")]
    [InlineData("Intel(R) Iris(R) Xe Graphics", "Iris Xe")]
    [InlineData("", "GPU")]
    public void Icon_text_is_the_chipset(string name, string badge) => Assert.Equal(badge, GpuFormat.ShortName(name));

    [Fact]
    public void Identical_cards_are_numbered()
    {
        Assert.Equal(new[] { "3090 #1", "A770", "3090 #2" }, GpuFormat.Badges(new[] { "NVIDIA GeForce RTX 3090", "Intel(R) Arc(TM) A770 Graphics", "NVIDIA GeForce RTX 3090" }));
    }

    [Fact]
    public void Counter_load_sums_processes_per_engine_and_takes_the_busiest_engine_of_this_card_only()
    {
        const string Luid = "luid_0x00000000_0x000152FC";
        var engines = new Dictionary<string, double>
        {
            [$"pid_1_{Luid}_phys_0_eng_0_engtype_3D"] = 20, [$"pid_2_{Luid}_phys_0_eng_0_engtype_3D"] = 15,
            [$"pid_1_{Luid}_phys_0_eng_1_engtype_Compute_0"] = 30, [$"pid_1_{Luid}_phys_0_eng_2_engtype_Copy"] = 90,
            [$"pid_1_{Luid}_phys_0_eng_3_engtype_VideoDecode"] = 7,
            ["pid_1_luid_0x00000000_0x00016B1E_phys_0_eng_0_engtype_3D"] = 80,
        };
        Assert.Equal((35f, 0f, 7f), GpuFormat.Load(engines, Luid));
        Assert.Equal((0f, 0f, 0f), GpuFormat.Load(engines, "luid_0x00000000_0x00099999"));   // idle: no instances
        Assert.True(float.IsNaN(GpuFormat.Load(new Dictionary<string, double>(), Luid).core));   // no counters at all
        var codec = new Dictionary<string, double> { [$"pid_1_{Luid}_phys_0_eng_4_engtype_Video Codec 0"] = 12 };
        Assert.Equal((0f, 12f, 12f), GpuFormat.Load(codec, Luid));
    }

    [Fact]
    public void Separate_mode_is_one_graph_per_gpu_with_its_own_height_and_readings()
    {
        var gpu = Two(); var cfg = GpuOnly(p => p.Gpus.Add(new GpuConfig { Id = Amd.Id, Height = 200 }));
        using var e = new Engine(cfg, new FakeVolumes(), gpu: gpu); e.Tick();
        Assert.Equal(new[] { Nv, Amd }, e.Panels.Select(Shown));
        Assert.Equal(new[] { 112f, 200f }, e.Panels.Select(p => p.Height));
        Assert.Equal(new[] { 40f, 25f, 1f, 2f }, e.Panels[0].Latest); Assert.Equal(new[] { 10f, 25f, 3f, 4f }, e.Panels[1].Latest);
        Assert.StartsWith("100 W  2000 MHz  VRAM", e.Panels[0].Readout); Assert.StartsWith("VRAM", e.Panels[1].Readout);
    }

    [Fact]
    public void Combined_mode_is_one_graph_with_lines_for_every_gpu()
    {
        using var e = new Engine(GpuOnly(p => p.SeparateGpus = false), new FakeVolumes(), gpu: Two()); e.Tick();
        var p = Assert.Single(e.Panels);
        Assert.Equal(new[] { 40f, 25f, 1f, 2f, 10f, 25f, 3f, 4f }, p.Latest); Assert.Equal(8, p.Series.Length);
        Assert.Equal(new[] { "5070 Ti Core", "7900 XTX Core" }, p.Lines.Where(l => l.Visible).Select(l => l.Label));
        Assert.Equal(2, p.Lines.Where(l => l.Visible).Select(l => l.Color).Distinct().Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_switched_off_gpu_leaves_the_graphs_isnt_polled_and_keeps_its_styling(bool separate)
    {
        var gpu = Two(); var cfg = GpuOnly(p => p.SeparateGpus = separate);
        using var e = new Engine(cfg, new FakeVolumes(), gpu: gpu);
        var amd = cfg.Panels[0].Gpus.Single(g => g.Id == Amd.Id); amd.Lines[0].Color = amd.CombinedLines[0].Color = "#123456";
        amd.Enabled = false; e.Apply(cfg); e.Tick();
        Assert.Equal(Nv, Shown(Assert.Single(e.Panels))); Assert.Equal(new[] { Nv.Id }, gpu.Tracked);
        amd.Enabled = true; e.Apply(cfg);
        Assert.Contains(e.Panels, p => p.Lines.Any(l => l.Color == "#123456"));
        foreach (var g in cfg.Panels[0].Gpus) g.Enabled = false;
        e.Apply(cfg); Assert.Empty(e.Panels); Assert.Empty(gpu.Tracked);
    }

    [Fact]
    public void Styling_from_before_multi_gpu_carries_over_to_each_card_independently()
    {
        var cfg = GpuOnly(p => p.Lines = new List<LineConfig> { new() { Key = "gpu", Label = "Core", Color = "#ABCDEF" }, new() { Key = "vram", Label = "VRAM", Visible = false } });
        using var e = new Engine(cfg, new FakeVolumes(), gpu: Two());
        Assert.All(e.Panels, p => { Assert.Equal("#ABCDEF", p.Lines[0].Color); Assert.False(p.Lines[1].Visible); });
        e.Panels[0].Lines[0].Color = "#000000"; Assert.Equal("#ABCDEF", e.Panels[1].Lines[0].Color);
    }

    [Fact]
    public void A_card_that_appears_gets_a_graph_and_a_moved_card_keeps_its_settings()
    {
        var gpu = Two(); gpu.Gpus = new[] { Nv }; var cfg = GpuOnly();
        using var e = new Engine(cfg, new FakeVolumes(), gpu: gpu); Assert.Single(e.Panels);
        gpu.Gpus = new[] { Nv, Amd }; e.Tick(); Assert.Equal(2, e.Panels.Count);

        var gc = cfg.Panels[0].Gpus.Single(g => g.Id == Amd.Id); gc.Height = 77; gc.CombinedLines[0].Color = "#123456";
        var moved = Amd with { Id = "1002-744C-05.00" }; gpu.Gpus = new[] { Nv, moved }; e.Tick();
        Assert.Equal(77, e.Panels[1].Height); Assert.Equal(2, cfg.Panels[0].Gpus.Count);
        cfg.Panels[0].SeparateGpus = false; e.Apply(cfg);
        Assert.Contains(e.Panels[0].Lines, l => l.Key == moved.Id + ":gpu" && l.Color == "#123456");
    }

    [Fact]
    public void No_gpu_says_so_instead_of_vanishing()
    {
        using var e = new Engine(GpuOnly(), new FakeVolumes(), gpu: new FakeGpuProvider()); e.Tick();
        Assert.Equal("No GPU found", Assert.Single(e.Panels).Readout);
    }

    [Fact]
    public void A_combined_legend_too_wide_for_the_panel_wraps_and_keeps_every_card()
    {
        var many = Enumerable.Range(0, 5).Select(i => Nv with { Id = $"10DE-2C05-0{i}.00", Badge = $"5070 Ti #{i + 1}", Index = i }).ToArray();
        using var e = new Engine(GpuOnly(p => p.SeparateGpus = false), new FakeVolumes(), gpu: new FakeGpuProvider { Gpus = many });
        var p = Assert.Single(e.Panels); var rows = ((GpuView)p.Source).LegendRows(p.Lines, 312);
        Assert.True(rows.Count > 1); Assert.Equal(many, rows.SelectMany(r => r).Select(c => c.Gpu));
        Assert.Equal(112 + (rows.Count - 1) * Engine.LegendRowH, p.Height);   // the graph itself isn't squeezed
    }

    [Fact]
    public void Gpu_settings_survive_a_save_and_load()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gsg-gpu-" + Guid.NewGuid().ToString("N")); var path = Path.Combine(dir, "config.json");
        try
        {
            var cfg = AppConfig.CreateDefault(); var pc = cfg.Panels.First(p => p.Kind == PanelKind.Gpu);
            pc.SeparateGpus = false; pc.Gpus.Add(new GpuConfig { Id = Amd.Id, Enabled = false, Height = 90, Label = "Game" });
            ConfigStore.Save(cfg, path); var back = ConfigStore.Load(path).Panels.First(p => p.Kind == PanelKind.Gpu);
            Assert.False(back.SeparateGpus); var g = Assert.Single(back.Gpus); Assert.Equal((Amd.Id, false, 90, "Game"), (g.Id, g.Enabled, g.Height, g.Label));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
