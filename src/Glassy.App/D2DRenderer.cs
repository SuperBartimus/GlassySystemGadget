using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Glassy.Core;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;
using DwFontStyle = Vortice.DirectWrite.FontStyle;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using InterpolationMode = Vortice.Direct2D1.InterpolationMode;
using PixelFormat = Vortice.DCommon.PixelFormat;

namespace Glassy.App;

/// <summary>Draws the whole widget with Direct2D (GPU blur for glow) into a BGRA premultiplied surface, then reads it back for UpdateLayeredWindow.</summary>
public sealed class D2DRenderer : IDisposable
{
    readonly ID3D11Device d3d; readonly ID2D1Factory1 factory; readonly ID2D1Device dev; readonly ID2D1DeviceContext dc;
    readonly ID2D1Effect blur; readonly IDWriteFactory dw;
    readonly IDWriteTextFormat fTitle, fBody, fBodyR, fSmall, fSmallR, fTag, fWrap, fCenter, fWeatherTemp, fWeatherCenter;
    readonly Dictionary<string, float> widths = new();
    // Clipboard row content cache, keyed by ClipItem.Id (items are immutable once captured, so the cache never
    // goes stale except on a width/line-cap change, when the whole cache is cleared). Pruned each render pass to
    // whatever is currently in the store, so a deleted item's cached bitmap/layout is released promptly.
    readonly Dictionary<string, IDWriteTextLayout> clipTextCache = new();
    readonly Dictionary<string, ID2D1Bitmap> clipImageCache = new();
    readonly Dictionary<string, float> clipImageHeightCache = new();
    readonly Dictionary<string, FileRows> clipFilesCache = new();
    float clipCacheWidth = -1; int clipCacheMaxLines = -1;

    /// <summary>One Files-kind item's per-file wrapped layouts (each capped to its own share of the line budget),
    /// its type icon key, and how many files didn't fit at all.</summary>
    sealed class FileRows { public List<(IDWriteTextLayout layout, string iconKey)> Shown = new(); public int Hidden; public float Height; }
    readonly ID2D1StrokeStyle roundStroke, dashStroke;
    readonly Dictionary<uint, ID2D1SolidColorBrush> brushes = new();
    readonly Dictionary<string, (byte r, byte g, byte b)> parsed = new();
    readonly List<Vector2> pts = new();
    ID2D1Bitmap1 target, glowSrc, staging;
    public int PxW { get; private set; }
    public int PxH { get; private set; }
    float scale = 1, wDip, hDip;
    /// <summary>Wall-clock seconds, refreshed once per Render() - drives the Weather icons' idle animation
    /// (sun twinkle, cloud drift, falling rain/snow, lightning flash). Not frame-count based, so motion speed
    /// stays correct regardless of how often Render() actually gets called.</summary>
    float animT;

    // Transient per-frame UI state the Clipboard panel needs but Engine/PanelRuntime deliberately don't carry
    // (scroll position and the search box are interaction state owned by MainWindow, not data).
    public float ClipScroll { get; set; }
    public bool ClipSearchVisible { get; set; }
    public string ClipSearchQuery { get; set; } = "";
    /// <summary>The Settings gear, top-left, overlaid on whatever panel happens to be first - only while the
    /// mouse is over the widget (MainWindow sets this from hover state), since the widget never becomes the
    /// active window and so has no title bar of its own to put a settings button on.</summary>
    public bool ShowSettingsGear { get; set; }

    /// <summary>The theme's text tint - was a fixed constant, now set once per frame from GlobalConfig.Theme.Text
    /// in Render(), same value used by every text/glyph brush in the frame.</summary>
    (byte r, byte g, byte b) TitleCol = (245, 225, 255);
    (byte r, byte g, byte b) borderCol = (210, 110, 255);
    (byte r, byte g, byte b) themeBgTop = (38, 14, 58), themeBgBottom = (12, 6, 24);

    /// <summary>"Hardware" normally; "WARP (software)" when no GPU device is available (for example some RDP sessions).</summary>
    public string DeviceKind { get; }

    public D2DRenderer(bool forceSoftware = false)
    {
        ID3D11Device device = null; string kind = "Hardware";
        if (!forceSoftware)
        {
            try { D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, new[] { FeatureLevel.Level_11_0 }, out device).CheckError(); }
            catch (Exception) { device = null; }
        }
        if (device == null)
        {
            D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, new[] { FeatureLevel.Level_11_0 }, out device).CheckError();
            kind = "WARP (software)";
        }
        d3d = device; DeviceKind = kind;
        using var dxgi = d3d.QueryInterface<IDXGIDevice>();
        factory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
        dev = factory.CreateDevice(dxgi);
        dc = dev.CreateDeviceContext(DeviceContextOptions.None);
        blur = new ID2D1Effect(dc.CreateEffect(EffectGuids.GaussianBlur));
        blur.SetValue((uint)GaussianBlurProperties.StandardDeviation, 4.5f);
        dw = DWrite.DWriteCreateFactory<IDWriteFactory>();
        IDWriteTextFormat F(float size, FontWeight w, TextAlignment a)
        {
            var f = dw.CreateTextFormat("Segoe UI", null, w, DwFontStyle.Normal, FontStretch.Normal, size);
            f.TextAlignment = a; f.WordWrapping = WordWrapping.NoWrap; return f;
        }
        fTitle = F(11.5f, FontWeight.Bold, TextAlignment.Leading);
        fBody = F(10f, FontWeight.Normal, TextAlignment.Leading); fBodyR = F(10f, FontWeight.Normal, TextAlignment.Trailing);
        fSmall = F(8.5f, FontWeight.Normal, TextAlignment.Leading); fSmallR = F(8.5f, FontWeight.Normal, TextAlignment.Trailing);
        fTag = F(8f, FontWeight.Normal, TextAlignment.Leading);
        fWrap = F(10f, FontWeight.Normal, TextAlignment.Leading);
        fWrap.WordWrapping = WordWrapping.Wrap;
        fWrap.SetTrimming(new Trimming { Granularity = TrimmingGranularity.Character }, dw.CreateEllipsisTrimmingSign(fWrap));
        fCenter = F(8.5f, FontWeight.Bold, TextAlignment.Center);
        fWeatherTemp = F(16f, FontWeight.Bold, TextAlignment.Leading);
        fWeatherCenter = F(8.5f, FontWeight.Normal, TextAlignment.Center); fWeatherCenter.WordWrapping = WordWrapping.NoWrap;
        roundStroke = factory.CreateStrokeStyle(new StrokeStyleProperties { LineJoin = LineJoin.Round, StartCap = CapStyle.Round, EndCap = CapStyle.Round });
        dashStroke = factory.CreateStrokeStyle(new StrokeStyleProperties { DashStyle = DashStyle.Dash });
    }

    /// <summary>(Re)creates the surfaces for a widget of the given size in DIPs at the given DPI scale.</summary>
    public void Resize(float widthDip, float heightDip, float dpiScale)
    {
        int w = (int)Math.Ceiling(widthDip * dpiScale), h = (int)Math.Ceiling(heightDip * dpiScale);
        if (target != null && w == PxW && h == PxH && dpiScale == scale) return;
        target?.Dispose(); glowSrc?.Dispose(); staging?.Dispose();
        PxW = w; PxH = h; scale = dpiScale; wDip = widthDip; hDip = heightDip;
        var fmt = new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied); float dpi = 96 * dpiScale;
        target = dc.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0, new BitmapProperties1(fmt, dpi, dpi, BitmapOptions.Target));
        glowSrc = dc.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0, new BitmapProperties1(fmt, dpi, dpi, BitmapOptions.Target));
        staging = dc.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0, new BitmapProperties1(fmt, dpi, dpi, BitmapOptions.CpuRead | BitmapOptions.CannotDraw));
        blur.SetInput(0, glowSrc, true);
    }

    // ------------------------------------------------------------ brushes and colours
    ID2D1SolidColorBrush Br(byte r, byte g, byte b, float a = 1f)
    {
        uint key = (uint)(r << 24 | g << 16 | b << 8 | (byte)Math.Round(a * 255));
        if (!brushes.TryGetValue(key, out var br)) brushes[key] = br = dc.CreateSolidColorBrush(new Color4(r / 255f, g / 255f, b / 255f, a));
        return br;
    }
    ID2D1SolidColorBrush Br((byte r, byte g, byte b) c, float a = 1f) => Br(c.r, c.g, c.b, a);
    (byte r, byte g, byte b) Hex(string s)
    {
        if (parsed.TryGetValue(s, out var c)) return c;
        c = (255, 255, 255);
        if (s != null && s.Length == 7 && s[0] == '#' && int.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            c = ((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return parsed[s ?? ""] = c;
    }

    void Text(string s, IDWriteTextFormat f, float l, float t, float r, float b, ID2D1Brush br) =>
        dc.DrawText(s, f, new RawRectF(l, t, r, b), br, DrawTextOptions.Clip);

    // ------------------------------------------------------------ frame
    sealed class LineGeo { public PanelRuntime P; public LineConfig Cfg; public ID2D1PathGeometry Line, Area; public RawRectF Plot; }

    public void Render(Engine e, GlobalConfig g)
    {
        float W = g.Width; float op = (float)Math.Clamp(g.Opacity, 0.2, 1.0);
        animT = Environment.TickCount64 / 1000f;
        TitleCol = Hex(g.Theme.Text); borderCol = Hex(g.Theme.Border);
        themeBgTop = Hex(g.Theme.BackgroundTop); themeBgBottom = Hex(g.Theme.BackgroundBottom);
        var geos = new List<LineGeo>();
        try
        {
            foreach (var p in e.Panels.Where(p => p.IsSeries)) BuildGeometry(p, W, geos);

            // Pass 1: wide glow strokes for lines that ask for it; blurred by the GPU below.
            bool anyGlow = geos.Any(x => x.Cfg.Glow && x.Line != null);
            if (anyGlow)
            {
                dc.Target = glowSrc; dc.BeginDraw(); dc.Clear(new Color4(0, 0, 0, 0));
                foreach (var x in geos.Where(x => x.Cfg.Glow && x.Line != null))
                {
                    At(x.P.Left);
                    dc.PushAxisAlignedClip(Grow(x.Plot, 6), AntialiasMode.Aliased);
                    dc.DrawGeometry(x.Line, Br(Hex(x.Cfg.Color), 0.95f), x.Cfg.Width * 2.6f, roundStroke);
                    dc.PopAxisAlignedClip();
                }
                At(0);
                dc.EndDraw();
            }

            // Pass 2: backgrounds, grid, fills, glow, crisp lines, text.
            dc.Target = target; dc.BeginDraw(); dc.Clear(new Color4(0, 0, 0, 0));
            for (int i = 0; i < e.Panels.Count; i++)
            {
                var p = e.Panels[i];
                At(p.Left);
                if (!p.CompactDrive) Background(p, W, op, p.Top, p.Top + p.Height);
                else if (i == 0 || !e.Panels[i - 1].CompactDrive)   // first compact drive row draws the one card for all of them
                {
                    int j = i; while (j + 1 < e.Panels.Count && e.Panels[j + 1].CompactDrive) j++;
                    Background(p, W, op, p.Top - DriveRowLayout.Pad, e.Panels[j].Top + e.Panels[j].Height + DriveRowLayout.Pad);
                }
                if (p.IsSeries) GridAndFill(p, W, geos);
            }
            At(0);
            if (anyGlow) dc.DrawImage(blur.Output, null, null, InterpolationMode.Linear, CompositeMode.SourceOver);
            foreach (var x in geos.Where(x => x.Line != null))
            {
                At(x.P.Left);
                dc.PushAxisAlignedClip(Grow(x.Plot, 1), AntialiasMode.Aliased);
                dc.DrawGeometry(x.Line, Br(Lighten(Hex(x.Cfg.Color), x.Cfg.Glow ? 0.45f : 0f)), x.Cfg.Width, roundStroke);
                dc.PopAxisAlignedClip();
            }
            foreach (var p in e.Panels) { At(p.Left); Content(p, W, e); }
            At(e.MainLeft);
            if (ShowSettingsGear) DrawSettingsGear(W);
            At(0);
            dc.EndDraw();
        }
        finally { foreach (var x in geos) { x.Line?.Dispose(); x.Area?.Dispose(); } }
    }

    /// <summary>Panels draw in their own column's coordinates (x from 0 to Global.Width); this shifts them into place.</summary>
    void At(float x) => dc.Transform = Matrix3x2.CreateTranslation(x, 0);

    static RawRectF Grow(RawRectF r, float d) => new(r.Left - d, r.Top - d, r.Right + d, r.Bottom + d);
    static (byte r, byte g, byte b) Lighten((byte r, byte g, byte b) c, float t) =>
        ((byte)(c.r + (255 - c.r) * t), (byte)(c.g + (255 - c.g) * t), (byte)(c.b + (255 - c.b) * t));

    static RawRectF PlotRect(PanelRuntime p, float W) =>
        new(p.PlotRight > 0 ? p.PlotLeft : Engine.Margin + 8, p.Top + p.PlotTopOffset, p.PlotRight > 0 ? p.PlotRight : W - Engine.Margin - 8, p.Top + p.PlotTopOffset + p.PlotHeight);

    void BuildGeometry(PanelRuntime p, float W, List<LineGeo> outList)
    {
        if (p.PlotHeight <= 0) return;   // file shares: no panel graph, each row draws its own
        var plot = PlotRect(p, W); int cells = p.Layout.HistCells + p.Layout.LiveCells;
        float cw = (plot.Right - plot.Left) / cells, ph = plot.Bottom - plot.Top; double max = Math.Max(1e-9, p.ScaleMax);
        for (int li = 0; li < p.Lines.Count && li < p.Series.Length; li++)
        {
            var lc = p.Lines[li]; if (!lc.Visible) continue;
            pts.Clear(); var s = p.Series[li];
            for (int i = 0; i < cells; i++)
            {
                float v = s.Cell(i); if (float.IsNaN(v)) continue;
                pts.Add(new Vector2(plot.Left + (i + 0.5f) * cw, plot.Bottom - (float)Math.Clamp(v / max, 0, 1) * ph));
            }
            var geo = new LineGeo { P = p, Cfg = lc, Plot = plot };
            if (pts.Count >= 2)
            {
                var arr = pts.ToArray();
                geo.Line = factory.CreatePathGeometry();
                using (var sink = geo.Line.Open()) { sink.BeginFigure(arr[0], FigureBegin.Hollow); sink.AddLines(arr.AsSpan(1).ToArray()); sink.EndFigure(FigureEnd.Open); sink.Close(); }
                if (lc.Fill)
                {
                    geo.Area = factory.CreatePathGeometry();
                    using var sink = geo.Area.Open();
                    sink.BeginFigure(new Vector2(arr[0].X, plot.Bottom), FigureBegin.Filled); sink.AddLines(arr);
                    sink.AddLine(new Vector2(arr[^1].X, plot.Bottom)); sink.EndFigure(FigureEnd.Closed); sink.Close();
                }
            }
            outList.Add(geo);
        }
    }

    // ------------------------------------------------------------ panel parts
    void Background(PanelRuntime p, float W, float op, float top, float bottom)
    {
        // A panel with its own SectionBgTop/Bottom set overrides the app-wide theme background for just this
        // section; "" (the default) inherits it. Border and text stay app-wide only - Bart only asked for a
        // per-section override on background.
        var (tr, tg, tb) = p.Cfg.SectionBgTop != "" ? Hex(p.Cfg.SectionBgTop) : themeBgTop;
        var (br2, bg2, bb2) = p.Cfg.SectionBgBottom != "" ? Hex(p.Cfg.SectionBgBottom) : themeBgBottom;
        var rr = new RoundedRectangle(new RawRectF(Engine.Margin, top, W - Engine.Margin, bottom), 9, 9);
        using (var gs = dc.CreateGradientStopCollection(new[]
        {
            new GradientStop { Position = 0, Color = new Color4(tr / 255f, tg / 255f, tb / 255f, 0.94f * op) },
            new GradientStop { Position = 1, Color = new Color4(br2 / 255f, bg2 / 255f, bb2 / 255f, op) },
        }))
        using (var bg = dc.CreateLinearGradientBrush(new LinearGradientBrushProperties { StartPoint = new Vector2(0, top), EndPoint = new Vector2(0, bottom) }, gs))
            dc.FillRoundedRectangle(rr, bg);
        dc.DrawRoundedRectangle(rr, Br(borderCol, 0.55f * Math.Min(1f, op + 0.2f)), 1.1f);
    }

    void GridAndFill(PanelRuntime p, float W, List<LineGeo> geos)
    {
        if (p.PlotHeight <= 0) return;
        var plot = PlotRect(p, W); var grid = Br(220, 150, 255, 0.14f); float ph = plot.Bottom - plot.Top;
        if (p.CompactDrive) dc.FillRectangle(plot, Br(255, 255, 255, 0.05f));   // too short for grid lines: a faint well instead
        else for (int i = 0; i <= 4; i++) { float y = plot.Top + ph * i / 4f; dc.DrawLine(new Vector2(plot.Left, y), new Vector2(plot.Right, y), grid, 1f); }
        int cells = p.Layout.HistCells + p.Layout.LiveCells; float xd = plot.Left + (plot.Right - plot.Left) * p.Layout.HistCells / cells;
        dc.DrawLine(new Vector2(xd, plot.Top), new Vector2(xd, plot.Bottom), Br(255, 255, 255, 0.35f), 1f, dashStroke);
        foreach (var x in geos.Where(x => x.P == p && x.Area != null))
        {
            var c = Hex(x.Cfg.Color);
            using var gs = dc.CreateGradientStopCollection(new[]
            {
                new GradientStop { Position = 0, Color = new Color4(c.r / 255f, c.g / 255f, c.b / 255f, 0.34f) },
                new GradientStop { Position = 1, Color = new Color4(c.r / 255f, c.g / 255f, c.b / 255f, 0f) },
            });
            using var fill = dc.CreateLinearGradientBrush(new LinearGradientBrushProperties { StartPoint = new Vector2(0, plot.Top), EndPoint = new Vector2(0, plot.Bottom) }, gs);
            dc.PushAxisAlignedClip(plot, AntialiasMode.Aliased); dc.FillGeometry(x.Area, fill); dc.PopAxisAlignedClip();
        }
    }

    static string TitleOf(PanelRuntime p) => p.Title != "" ? p.Title : p.Cfg.Kind switch
    {
        PanelKind.Cpu => "CPU", PanelKind.Ram => "Memory", PanelKind.Gpu => "GPU", PanelKind.Network => "Network", PanelKind.TopProcesses => "Top processes", PanelKind.Iis => "IIS", PanelKind.HyperV => "Hyper-V", PanelKind.FileShare => "File shares", _ => "",
    };

    float Measure(string s, IDWriteTextFormat f)
    {
        string key = s + "|" + f.FontSize;
        if (widths.TryGetValue(key, out var w)) return w;
        if (widths.Count > 400) widths.Clear();   // legend values change constantly; keep the cache bounded
        using var layout = dw.CreateTextLayout(s, f, 2000f, 30f);
        return widths[key] = layout.Metrics.Width;
    }

    List<(string text, (byte r, byte g, byte b) col, float w)> LegendItems(PanelRuntime p)
    {
        var items = new List<(string, (byte, byte, byte), float)>();
        for (int i = 0; i < p.Lines.Count; i++)
        {
            var lc = p.Lines[i]; if (!lc.Visible) continue;   // only lines that are switched on
            if (p.Source is PerItemSource ps && ps.IsItemLine(lc.Key)) continue;   // per-site/per-VM colours are shown on their rows instead
            string t = lc.Label;
            if (p.Source.LegendWithValues && i < p.Latest.Length && !float.IsNaN(p.Latest[i])) t += " " + p.Source.Format(p.Latest[i]);
            items.Add((t, Hex(lc.Color), Measure(t, fSmall)));
        }
        return items;
    }

    void DrawLegend(List<(string text, (byte r, byte g, byte b) col, float w)> items, float x, float y, float maxRight)
    {
        var txt = Br(TitleCol, 0.75f);
        foreach (var it in items)
        {
            if (x + 12 + it.w > maxRight + 1) break;
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x, y + 5.5f, x + 9, y + 8f), 1, 1), Br(it.col));
            Text(it.text, fSmall, x + 12, y + 1, x + 14 + it.w, y + 14, txt);
            x += 12 + it.w + 10;
        }
    }

    float Chip(string s, (byte r, byte g, byte b) c, float x, float y)
    {
        float w = Measure(s, fTag) + 10; var rr = new RoundedRectangle(new RawRectF(x, y, x + w, y + 13), 3, 3);
        dc.FillRoundedRectangle(rr, Br(c, 0.20f)); dc.DrawRoundedRectangle(rr, Br(c, 0.65f), 0.8f);
        Text(s, fTag, x + 5, y + 1, x + w, y + 13, Br(c));
        return x + w + 4;
    }

    /// <summary>A graphics card's icon: a mark for the maker and the chipset next to it. The marks differ in shape and letter as
    /// well as colour, so they don't rely on telling red from green, and are deliberately not the makers' logos.
    /// Returns the x after it.</summary>
    float GpuBadge(GpuInfo g, float x, float y)
    {
        const float H = 12, R = H / 2;
        var (col, letter) = g.Vendor switch
        {
            GpuVendor.Nvidia => (((byte)118, (byte)185, (byte)0), "N"),
            GpuVendor.Amd => (((byte)237, (byte)50, (byte)55), "A"),
            GpuVendor.Intel => (((byte)0, (byte)150, (byte)235), "I"),
            _ => (((byte)150, (byte)150, (byte)165), "G"),
        };
        float w = H + 4 + Measure(g.Badge, fTag) + 5; var c = new Vector2(x + R, y + R);
        dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x + R, y, x + w, y + H), 3, 3), Br(col, 0.28f));
        dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(x + R, y, x + w, y + H), 3, 3), Br(col, 0.75f), 0.8f);
        if (g.Vendor == GpuVendor.Intel) dc.FillEllipse(new Ellipse(c, R + 0.5f, R + 0.5f), Br(col));
        else if (g.Vendor == GpuVendor.Other) dc.FillRectangle(new RawRectF(x, y, x + H, y + H), Br(col));
        else
        {
            int n = g.Vendor == GpuVendor.Nvidia ? 6 : 4;   // hexagon or diamond, a corner pointing up
            var pt = Enumerable.Range(0, n).Select(i => c + (R + 1) * new Vector2(MathF.Sin(i * MathF.Tau / n), -MathF.Cos(i * MathF.Tau / n))).ToArray();
            using var geo = factory.CreatePathGeometry();
            using (var sink = geo.Open()) { sink.BeginFigure(pt[0], FigureBegin.Filled); sink.AddLines(pt[1..]); sink.EndFigure(FigureEnd.Closed); sink.Close(); }
            dc.FillGeometry(geo, Br(col));
        }
        Text(letter, fCenter, x, y, x + H, y + H + 1, Br(255, 255, 255));
        Text(g.Badge, fTag, x + H + 3, y + 0.5f, x + w, y + H + 1, Br(TitleCol));
        return x + w;
    }

    /// <summary>The combined GPU graph's legend: each card's icon, then a colour tick and the value of each of its visible lines.</summary>
    void GpuLegend(PanelRuntime p, GpuView view, float l, float y, float r)
    {
        foreach (var row in view.LegendRows(p.Lines, r - l))
        {
            float x = l;
            foreach (var card in row)
            {
                x = GpuBadge(card.Gpu, x, y + 1) + 4;
                foreach (var (line, name) in card.Items)
                {
                    string s = name + (line < p.Latest.Length && !float.IsNaN(p.Latest[line]) ? view.Format(p.Latest[line]) : "-"); float w = Measure(s, fSmall);
                    dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x, y + 5.5f, x + 9, y + 8f), 1, 1), Br(Hex(p.Lines[line].Color)));
                    Text(s, fSmall, x + 12, y + 1, x + 14 + w, y + 14, Br(TitleCol, 0.75f));
                    x += 12 + w + 7;
                }
                x += 4;
            }
            y += Engine.LegendRowH;
        }
    }

    void Content(PanelRuntime p, float W, Engine e)
    {
        float l = Engine.Margin + 10, r = W - Engine.Margin - 10, t = p.Top;
        var txt = Br(TitleCol, 0.95f); var dim = Br(TitleCol, 0.60f);
        if (p.Cfg.Kind == PanelKind.Drives) { DriveContent(p, W, l, r, t, txt, dim); return; }
        if (p.Cfg.Kind == PanelKind.Clipboard) { ClipboardContent(p, W, e, l, r, t, txt, dim); return; }
        if (p.Cfg.Kind == PanelKind.Battery) { BatteryContent(p, W, l, r, t, txt, dim); return; }
        if (p.Cfg.Kind == PanelKind.Weather) { WeatherContent(p, l, r, t, txt, dim); return; }
        if (p.Cfg.Kind == PanelKind.AiUsage) { AiContent(p, l, r, t, txt, dim); return; }
        switch (p.Cfg.Kind)
        {
            case PanelKind.Uptime:
                Text(p.Text, fBody, l, t + 4, r, t + 21, txt);
                Text(p.Readout ?? "", fSmall, l, t + 22, r, t + 35, p.UptimeIsRecord ? Br(Fmt.LoadColor(1.0), 0.95f) : dim);
                // The all-time-record bar: how far the current streak is toward (or past, if UptimeIsRecord) the
                // longest uptime GSG has ever seen here - "nothing too bloated" per Bart, so one line and one bar.
                float ut = t + 40;
                dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(l, ut, r, ut + 6), 3, 3), Br(255, 255, 255, 0.10f));
                float uw = (float)Math.Clamp(p.UptimeFraction, 0, 1) * (r - l);
                if (uw > 1) dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(l, ut, l + uw, ut + 6), 3, 3), Br(Fmt.LoadColor(p.UptimeFraction), 0.85f));
                return;
            case PanelKind.TopProcesses:
                Text(p.Cfg.SortByMemory ? "Top processes (memory)" : "Top processes (CPU)", fTitle, l, t + 4, r, t + 22, txt);
                Text(p.Cfg.SortByMemory ? "" : "CPU", fSmallR, r - 90, t + 8, r - 62, t + 22, dim); Text("Memory", fSmallR, r - 56, t + 8, r, t + 22, dim);
                for (int i = 0; i < p.Procs.Count; i++)
                {
                    var pr = p.Procs[i]; float y = t + Engine.Header + i * Engine.RowProc;
                    // Bar behind the row: length and colour follow the load (green -> yellow -> amber -> orange -> red at the full-scale value).
                    double pct = p.Cfg.SortByMemory ? 100.0 * pr.Mem / Math.Max(1, e.TotalPhysBytes) : pr.Cpu;
                    double frac = Math.Clamp(pct / Math.Max(0.1, p.Cfg.BarFullScale), 0, 1);
                    float bw = (float)frac * (r - l + 8);
                    if (bw >= 2) dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(l - 4, y + 1, l - 4 + bw, y + 14), 3, 3), Br(Fmt.LoadColor(frac), 0.42f));
                    string n = pr.Instances > 1 ? $"{pr.Name} ({pr.Instances})" : pr.Name;
                    Text(n, fBody, l, y, r - 96, y + 15, txt);
                    Text(pr.Cpu.ToString("0.0", CultureInfo.InvariantCulture) + "%", fBodyR, r - 96, y, r - 58, y + 15, txt);
                    Text(Fmt.Bytes(pr.Mem), fBodyR, r - 58, y, r, y + 15, dim);
                }
                return;
        }
        // series panels: title + readout, optional legend row, axis label
        Text(TitleOf(p), fTitle, l, t + 4, l + 150, t + 22, txt);
        float titleEnd = l + Measure(TitleOf(p), fTitle) + 8;
        var gpus = p.Source as GpuView;
        if (gpus is { Combined: false, Gpus.Count: 1 }) titleEnd = GpuBadge(gpus.Gpus[0], titleEnd, t + 7) + 8;
        Text(p.Readout ?? "", fSmallR, Math.Max(titleEnd, l + 70), t + 7, r, t + 22, dim);
        if (gpus is { Combined: true }) GpuLegend(p, gpus, l, t + 21, r);
        else if (p.LegendRow) DrawLegend(LegendItems(p), l, t + 21, r);
        var plot = PlotRect(p, W);
        if (p.PlotHeight > 0)         Text(p.Source.Format((float)p.ScaleMax), fSmall, plot.Left + 2, plot.Top + 1, plot.Left + 90, plot.Top + 14, Br(TitleCol, 0.45f));
        if (p.Source is IisSource iis) IisRows(p, iis, l, r, plot.Bottom + 6, txt, dim);
        if (p.Source is HyperVSource hv) HyperVRows(p, hv, l, r, plot.Bottom + 6, txt, dim);
        if (p.Source is FileShareSource fs) FileShareRows(p, fs, l, r, plot.Bottom + 6, txt, dim);
    }

    /// <summary>A per-item row's dot is the colour of that item's graph line, so the row doubles as the legend;
    /// falls back to the given colour when the line is hidden (or the item has none).</summary>
    (byte r, byte g, byte b) LineColour(PanelRuntime p, PerItemSource src, string item, (byte r, byte g, byte b) fallback) =>
        p.Cfg.Lines.FirstOrDefault(x => x.Key == src.ItemKey(item)) is { Visible: true } lc ? Hex(lc.Color) : fallback;

    void Dot(float x, float y, (byte r, byte g, byte b) c) => dc.FillEllipse(new Ellipse(new Vector2(x + 4, y + 7.5f), 3.2f, 3.2f), Br(c, 0.9f));

    /// <summary>One row per VM: dot (its CPU line's colour while running, else grey off / violet saved-paused / amber
    /// transitional), name, CPU, assigned memory, then uptime while running or the state word otherwise.</summary>
    /// <summary>One row per share: dot (its throughput line's colour), name, open files, current read + write rate, and a
    /// short used-space bar on the load ramp (left empty when the share's path can't be measured).</summary>
    void FileShareRows(PanelRuntime p, FileShareSource src, float l, float r, float y, ID2D1Brush txt, ID2D1Brush dim)
    {
        foreach (var row in FileShareFormat.Rows(p.Cfg, src.Status))
        {
            if (row.Kind == FileShareRowKind.Header) Text(row.Text, fSmall, l, y + 2, r, y + 15, Br(TitleCol, 0.5f));
            else if (row.Kind == FileShareRowKind.Note) Text(row.Text, fBody, l + 12, y, r, y + 15, dim);
            else
            {
                var s = row.Share;
                Dot(l, y, LineColour(p, src, s.Name, ((byte)124, (byte)255, (byte)107)));
                Text(row.Text, fBody, l + 12, y, r - 150, y + 15, txt);
                Text($"{s.OpenFiles:0} open", fSmallR, r - 150, y + 2, r - 100, y + 15, s.OpenFiles > 0 ? txt : dim);
                Text(Fmt.Bytes(s.Bps) + "/s", fBodyR, r - 100, y, r - 40, y + 15, s.Bps > 0 ? txt : dim);
                float bl = r - 32, bt = y + 6;
                dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bl, bt, r, bt + 4), 2, 2), Br(255, 255, 255, 0.10f));
                if (s.Total > 0)
                {
                    double used = 1 - s.Free / s.Total;
                    float fw = (float)Math.Clamp(used, 0, 1) * (r - bl);
                    if (fw > 1) dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bl, bt, bl + fw, bt + 4), 2, 2), Br(Fmt.LoadColor(used), 0.9f));
                }
                Spark(p, src.ItemKey(s.Name), l, y + Engine.RowProc + 1, r, y + Engine.RowProc + 1 + FileShareFormat.SparkH, LineColour(p, src, s.Name, ((byte)124, (byte)255, (byte)107)));
            }
            y += row.Kind == FileShareRowKind.Share ? FileShareFormat.ShareRowH : Engine.RowProc;
        }
    }

    /// <summary>One line's history as a small filled graph in its own well, on the panel's shared scale - so a busy share
    /// stands out against quiet ones. Same time layout as a full graph (history left of the dashed divider, live right).</summary>
    void Spark(PanelRuntime p, string key, float l, float t, float r, float b, (byte r, byte g, byte b) c)
    {
        var well = new RawRectF(l, t, r, b);
        dc.FillRectangle(well, Br(255, 255, 255, 0.05f));
        int li = p.Cfg.Lines.FindIndex(x => x.Key == key); if (li < 0 || li >= p.Series.Length) return;
        int cells = p.Layout.HistCells + p.Layout.LiveCells; if (cells < 2) return;
        float xd = l + (r - l) * p.Layout.HistCells / cells;
        dc.DrawLine(new Vector2(xd, t), new Vector2(xd, b), Br(255, 255, 255, 0.25f), 1f, dashStroke);
        float cw = (r - l) / cells, h = b - t; double max = Math.Max(1e-9, p.ScaleMax);
        pts.Clear(); var s = p.Series[li];
        for (int i = 0; i < cells; i++)
        {
            float v = s.Cell(i); if (float.IsNaN(v)) continue;
            pts.Add(new Vector2(l + (i + 0.5f) * cw, b - (float)Math.Clamp(v / max, 0, 1) * h));
        }
        if (pts.Count < 2) return;
        var arr = pts.ToArray();
        using var area = factory.CreatePathGeometry();
        using (var sink = area.Open()) { sink.BeginFigure(new Vector2(arr[0].X, b), FigureBegin.Filled); sink.AddLines(arr); sink.AddLine(new Vector2(arr[^1].X, b)); sink.EndFigure(FigureEnd.Closed); sink.Close(); }
        using var line = factory.CreatePathGeometry();
        using (var sink = line.Open()) { sink.BeginFigure(arr[0], FigureBegin.Hollow); sink.AddLines(arr.AsSpan(1).ToArray()); sink.EndFigure(FigureEnd.Open); sink.Close(); }
        dc.PushAxisAlignedClip(well, AntialiasMode.Aliased);
        dc.FillGeometry(area, Br(c, 0.22f)); dc.DrawGeometry(line, Br(c, 0.95f), 1.2f, roundStroke);
        dc.PopAxisAlignedClip();
    }

    void HyperVRows(PanelRuntime p, HyperVSource src, float l, float r, float y, ID2D1Brush txt, ID2D1Brush dim)
    {
        foreach (var row in HyperVFormat.Rows(p.Cfg, src.Status))
        {
            if (row.Kind == HyperVRowKind.Header) Text(row.Text, fSmall, l, y + 2, r, y + 15, Br(TitleCol, 0.5f));
            else if (row.Kind == HyperVRowKind.Note) Text(row.Text, fSmall, l + 12, y + 2, r, y + 15, dim);
            else
            {
                var vm = row.Vm; var (label, tone) = HyperVFormat.State(vm.State);
                var toneCol = tone switch
                {
                    VmTone.Running => ((byte)124, (byte)255, (byte)107), VmTone.Off => ((byte)150, (byte)150, (byte)160),
                    VmTone.Parked => ((byte)150, (byte)140, (byte)255), _ => ((byte)255, (byte)200, (byte)87),
                };
                bool on = tone == VmTone.Running;
                Dot(l, y, on ? LineColour(p, src, vm.Name, toneCol) : toneCol);
                Text(row.Text, fBody, l + 12, y, on ? r - 150 : r - 56, y + 15, on ? txt : dim);   // stopped VMs have no CPU/memory columns, so the name gets their room
                if (on && !double.IsNaN(vm.CpuPct)) Text(Fmt.Pct(vm.CpuPct), fBodyR, r - 150, y, r - 110, y + 15, txt);
                if (on && !double.IsNaN(vm.MemoryMB)) Text(Fmt.Bytes(vm.MemoryMB * 1024 * 1024), fSmallR, r - 110, y + 2, r - 56, y + 15, dim);
                string last = on ? (vm.Uptime is { } up ? Fmt.Uptime(up).Split(' ').Take(2).Aggregate((a, b) => a + " " + b) : "") : label;
                Text(last, fSmallR, r - 56, y + 2, r, y + 15, on ? dim : Br(toneCol, 0.95f));
            }
            y += Engine.RowProc;
        }
    }

    /// <summary>Site and app-pool rows under the IIS graph: a dot (a site's is its graph line colour), the name, then connections + req/s for a
    /// site or the state word for a pool. Row list comes from IisFormat.Rows, the same one Engine sized the panel by.</summary>
    void IisRows(PanelRuntime p, IisSource src, float l, float r, float y, ID2D1Brush txt, ID2D1Brush dim)
    {
        var green = ((byte)124, (byte)255, (byte)107); var red = ((byte)255, (byte)90, (byte)90); var amber = ((byte)255, (byte)200, (byte)87);
        foreach (var row in IisFormat.Rows(p.Cfg, src.Status))
        {
            switch (row.Kind)
            {
                case IisRowKind.Header: Text(row.Text, fSmall, l, y + 2, r, y + 15, Br(TitleCol, 0.5f)); break;
                case IisRowKind.Note: Text(row.Text, fBody, l + 12, y, r, y + 15, dim); break;
                case IisRowKind.Site:
                    Dot(l, y, LineColour(p, src, row.Site.Name, green));
                    Text(row.Text, fBody, l + 12, y, r - 104, y + 15, txt);
                    Text(row.Site.Connections.ToString("0", CultureInfo.InvariantCulture) + " conn", fSmallR, r - 104, y + 2, r - 50, y + 15, dim);
                    Text(row.Site.RequestsPerSec.ToString("0.#", CultureInfo.InvariantCulture) + "/s", fBodyR, r - 50, y, r, y + 15, txt);
                    break;
                case IisRowKind.Pool:
                    var (label, health) = IisFormat.PoolState(row.Pool.State);
                    var col = health > 0 ? green : health < 0 ? red : amber;
                    dc.FillEllipse(new Ellipse(new Vector2(l + 4, y + 7.5f), 3.2f, 3.2f), Br(col, 0.9f));
                    Text(row.Text, fBody, l + 12, y, r - 90, y + 15, txt);
                    Text(label, fSmallR, r - 90, y + 2, r, y + 15, health > 0 ? dim : Br(col, 0.95f));
                    break;
            }
            y += Engine.RowProc;
        }
    }

    void DriveContent(PanelRuntime p, float W, float l, float r, float t, ID2D1Brush txt, ID2D1Brush dim)
    {
        if (p.CompactDrive) { CompactDriveRow(p, l, r, t, txt, dim); return; }
        var v = p.Volume; float x = l;
        Text(p.Title, fTitle, x, t + 3, x + 40, t + 20, txt); x += Measure(p.Title, fTitle) + 6;
        if (v.Label != "")
        {
            string lab = v.Label.Length > 16 ? v.Label.Substring(0, 15) + "..." : v.Label;
            Text(lab, fSmall, x, t + 6, x + 110, t + 20, dim); x += Measure(lab, fSmall) + 6;
        }
        var violet = ((byte)190, (byte)160, (byte)255);
        if (v.Kind == VolKind.Network) x = Chip("Network", ((byte)77, (byte)225, (byte)255), x, t + 5);
        else if (v.Kind == VolKind.Optical) x = Chip("CD/DVD", violet, x, t + 5);
        else if (v.Kind == VolKind.Removable) x = Chip("Removable", violet, x, t + 5);
        if (v.ReadOnly) x = Chip("Read-only", ((byte)255, (byte)200, (byte)87), x, t + 5);

        if (p.IsSeries)
        {
            var items = LegendItems(p); float total = items.Sum(i => 12 + i.w + 10) - 10;
            DrawLegend(items, Math.Max(x + 4, r - total), t + 4, r);
            var plot = PlotRect(p, W);
            Text(p.Source.Format((float)p.ScaleMax), fSmall, plot.Left + 2, plot.Top + 1, plot.Left + 90, plot.Top + 14, Br(TitleCol, 0.45f));
        }

        float by = p.Top + p.PlotTopOffset + (p.IsSeries ? p.PlotHeight + 4 : 0);
        if (p.Cfg.ShowSpaceBar)
        {
            float bl = l, br = r - 124, bt = by + 4;
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bl, bt, br, bt + 8), 4, 4), Br(255, 255, 255, 0.10f));
            float fw = (float)Math.Clamp(v.UsedFraction, 0, 1) * (br - bl);
            // Read-only media (a full disc) is not a warning, so it gets a neutral colour instead of the load ramp.
            var barCol = v.ReadOnly ? ((byte)170, (byte)150, (byte)215) : Fmt.LoadColor(v.UsedFraction);
            if (fw > 1) dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bl, bt, bl + fw, bt + 8), 4, 4), Br(barCol, v.ReadOnly ? 0.75f : 0.9f));
            Text($"{Fmt.Bytes(v.Free)} free of {Fmt.Bytes(v.Total)}", fSmallR, br + 6, by + 1, r, by + 15, dim);
        }
    }

    /// <summary>One compact Drives row: letter, a dark used-space bar with "used / total" in bright text over it, the small
    /// activity graph with its read and write rates (in their line colours) under it, then the label if there is room.
    /// A drive with no graph (network, CD) lets the label start where the graph would be.</summary>
    void CompactDriveRow(PanelRuntime p, float l, float r, float t, ID2D1Brush txt, ID2D1Brush dim)
    {
        var v = p.Volume; var dl = DriveRowLayout.For(l, r);
        Text(p.Title, fTitle, l, t + 3, dl.BarL, t + 20, txt);

        float bt = t + 3, bb = t + DriveRowLayout.RowH - 3;
        var rr = new RoundedRectangle(new RawRectF(dl.BarL, bt, dl.BarR, bb), 3, 3);
        dc.FillRoundedRectangle(rr, Br(255, 255, 255, 0.07f));
        float fw = (float)Math.Clamp(v.UsedFraction, 0, 1) * (dl.BarR - dl.BarL);
        var c = v.ReadOnly ? ((byte)170, (byte)150, (byte)215) : Fmt.LoadColor(v.UsedFraction);
        var dark = ((byte)(c.Item1 * 0.5f), (byte)(c.Item2 * 0.5f), (byte)(c.Item3 * 0.5f));
        if (p.Cfg.ShowSpaceBar && fw > 1) dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(dl.BarL, bt, dl.BarL + fw, bb), 3, 3), Br(dark, 0.9f));
        dc.DrawRoundedRectangle(rr, Br(c, 0.35f), 0.8f);
        Text($"{Fmt.Bytes(v.Total - v.Free)} / {Fmt.Bytes(v.Total)}", fCenter, dl.BarL, bt + 2.5f, dl.BarR, bb, Br(255, 255, 255, 0.95f));

        float labelL = dl.LabelL;
        if (p.IsSeries)
        {
            float ty = t + DriveRowLayout.GraphTop + DriveRowLayout.GraphH;
            var lines = p.Cfg.Lines;
            for (int i = 0; i < 2 && i < lines.Count && i < p.Latest.Length; i++)
            {
                if (!lines[i].Visible || float.IsNaN(p.Latest[i])) continue;
                Text(Fmt.Bytes(p.Latest[i]), i == 0 ? fSmall : fSmallR, dl.GraphL, ty, dl.GraphR, ty + 12, Br(Hex(lines[i].Color), 0.95f));
            }
        }
        else labelL = dl.GraphL;
        string label = v.Label != "" ? v.Label : v.Kind == VolKind.Network ? "network" : v.Kind == VolKind.Optical ? "CD/DVD" : "";
        if (r - labelL >= DriveRowLayout.MinLabel) Text(label, fSmall, labelL, t + 5, r, t + 19, dim);
    }

    // ------------------------------------------------------------ Battery panel
    /// <summary>Draws its own graph line (bypassing the generic single-colour BuildGeometry pass - both of this
    /// panel's LineConfigs are Visible = false for exactly that reason) so each point can be coloured green while
    /// charging or by the yellow-orange-red discharge ramp while discharging, plus a battery-fullness glyph docked
    /// to whichever side Settings picked.</summary>
    void BatteryContent(PanelRuntime p, float W, float l, float r, float t, ID2D1Brush txt, ID2D1Brush dim)
    {
        Text("Battery", fTitle, l, t + 4, l + 90, t + 22, txt);
        Text(p.Readout ?? "", fSmallR, l + 80, t + 7, r, t + 22, dim);

        float latestPct = !float.IsNaN(p.Latest[0]) ? p.Latest[0] : (p.Latest.Length > 1 && !float.IsNaN(p.Latest[1]) ? p.Latest[1] : float.NaN);
        bool latestCharging = !float.IsNaN(p.Latest[0]);

        const float glyphW = 30;
        var full = PlotRect(p, W);
        bool left = p.Cfg.BatteryIconLeft;
        var plot = left ? new RawRectF(full.Left + glyphW + 8, full.Top, full.Right, full.Bottom) : new RawRectF(full.Left, full.Top, full.Right - glyphW - 8, full.Bottom);

        int cells = p.Layout.HistCells + p.Layout.LiveCells; float cw = (plot.Right - plot.Left) / cells, ph = plot.Bottom - plot.Top;
        Vector2? prev = null;
        for (int i = 0; i < cells; i++)
        {
            float vc = p.Series[0].Cell(i), vd = p.Series[1].Cell(i);
            bool have = !float.IsNaN(vc) || !float.IsNaN(vd);
            if (!have) { prev = null; continue; }
            bool charging = !float.IsNaN(vc); float v = charging ? vc : vd;
            var pt = new Vector2(plot.Left + (i + 0.5f) * cw, plot.Bottom - (float)Math.Clamp(v / 100.0, 0, 1) * ph);
            if (prev is { } pp)
            {
                var col = charging ? ((byte)124, (byte)255, (byte)107) : Fmt.DischargeColor(v);
                dc.DrawLine(pp, pt, Br(col), 2f, roundStroke);
            }
            prev = pt;
        }

        DrawBatteryGlyph(left ? full.Left : full.Right - glyphW, full.Top, glyphW, full.Bottom - full.Top, latestPct, latestCharging, txt);
    }

    /// <summary>A drawn battery silhouette (body + terminal nub), filled bottom-up to the charge percentage and
    /// tinted the same way as the graph line, with the percentage centred inside it.</summary>
    void DrawBatteryGlyph(float x, float y, float w, float h, float percent, bool charging, ID2D1Brush txt)
    {
        if (float.IsNaN(percent)) percent = 0;
        float nub = w * 0.4f, nubH = 4f, bodyTop = y + nubH + 1;
        dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x + (w - nub) / 2, y, x + (w + nub) / 2, bodyTop), 1.5f, 1.5f), Br(TitleCol, 0.55f));
        var body = new RoundedRectangle(new RawRectF(x, bodyTop, x + w, y + h), 4, 4);
        dc.DrawRoundedRectangle(body, Br(TitleCol, 0.6f), 1.6f);
        float pad = 3, innerH = (y + h) - bodyTop - pad * 2, fillH = innerH * (float)Math.Clamp(percent / 100.0, 0, 1);
        var fillCol = charging ? ((byte)124, (byte)255, (byte)107) : Fmt.DischargeColor(percent);
        if (fillH > 1)
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x + pad, y + h - pad - fillH, x + w - pad, y + h - pad), 2.5f, 2.5f), Br(fillCol, 0.85f));
        Text($"{percent:0}%", fCenter, x, (bodyTop + y + h) / 2 - 6, x + w, (bodyTop + y + h) / 2 + 8, txt);
    }

    // ------------------------------------------------------------ Weather panel
    static readonly (byte r, byte g, byte b) WeatherSun = (255, 196, 64), WeatherCloud = (190, 200, 220), WeatherRainCol = (100, 170, 255), WeatherSnowCol = (225, 235, 250);
    static readonly (byte r, byte g, byte b) WeatherAlertCol = (255, 90, 90);

    /// <summary>One row per rate-limit window: provider name (its colour) on the first row and the data's age under it,
    /// window label, a bar in the provider's colour, percent (amber from 80, red from 95), reset time. Rows come from
    /// AiUsageFormat.Rows, the same list Engine sized the panel by. Data more than 12 h old is drawn faded.</summary>
    void AiContent(PanelRuntime p, float l, float r, float t, ID2D1Brush txt, ID2D1Brush dim)
    {
        Text("AI usage", fTitle, l, t + 4, r, t + 22, txt);
        var (bx, by, bw, bh) = AiUsageFormat.StatsButton(t, r + Engine.Margin + 10);
        var btn = new RoundedRectangle(new RawRectF(bx, by, bx + bw, by + bh), 4, 4);
        dc.FillRoundedRectangle(btn, Br(TitleCol, 0.10f)); dc.DrawRoundedRectangle(btn, Br(TitleCol, 0.35f), 0.8f);
        Text("Stats", fWeatherCenter, bx, by + 1, bx + bw, by + bh, txt);
        var now = DateTimeOffset.Now;
        float y = t + Engine.Header;
        foreach (var row in AiUsageFormat.Rows(p.Cfg, p.Ai))
        {
            if (row.Kind == AiRowKind.Separator)
            {
                dc.FillRectangle(new RawRectF(l, y + 2, r, y + 2.8f), Br(255, 255, 255, 0.08f));
                y += AiUsageFormat.SeparatorH; continue;
            }
            var pv = row.Provider; var col = Hex(AiUsageFormat.Color(p.Cfg, pv.Id));
            bool stale = pv.ObservedAt is { } at && now - at > TimeSpan.FromHours(12);
            if (row.First) Text(pv.Name, fBody, l, y, l + 48, y + 15, Br(col, 0.95f));
            else if (row.Window == pv.Windows.ElementAtOrDefault(1)) Text(AiUsageFormat.Age(pv.ObservedAt, now), fSmall, l, y + 2, l + 48, y + 15, dim);
            if (row.Kind == AiRowKind.Note) { Text(pv.Note, fSmall, l + 50, y + 2, r, y + 15, dim); y += Engine.RowProc; continue; }

            var w = row.Window; double pct = AiUsageFormat.Effective(w, now);
            Text(w.Label, fSmall, l + 50, y + 2, l + 76, y + 15, dim);
            float bl = l + 78, br = r - 118, bt = y + 5;
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bl, bt, br, bt + 6), 3, 3), Br(255, 255, 255, 0.10f));
            float fw = (float)Math.Clamp(pct / 100, 0, 1) * (br - bl);
            if (fw > 1) dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bl, bt, bl + fw, bt + 6), 3, 3), Br(col, stale ? 0.4f : 0.9f));
            var pctBrush = pct >= 95 ? Br(Fmt.LoadColor(1.0), 0.95f) : pct >= 80 ? Br(Fmt.LoadColor(0.75), 0.95f) : stale ? dim : txt;
            Text(Fmt.Pct(pct), fBodyR, r - 116, y, r - 82, y + 15, pctBrush);
            Text(AiUsageFormat.Reset(w, now), fSmallR, r - 80, y + 2, r, y + 15, dim);
            y += Engine.RowProc;
        }
        if (p.Cfg.AiHeatmap) AiHeatmap(p, l, r, y + AiUsageFormat.HeatTop);
    }

    /// <summary>Contribution-graph style: a column per week, Sunday on top, today bottom-right. A square takes its
    /// day's busiest provider's colour, in four strengths by share of that provider's busiest day; idle days are faint.</summary>
    void AiHeatmap(PanelRuntime p, float l, float r, float y)
    {
        var (pos, cols) = AiUsageFormat.HeatGrid(p.AiHeat);
        if (cols == 0) return;
        float g = AiUsageFormat.HeatGap, h = Math.Clamp(p.Cfg.AiHeatCellH, 3, 30), w = (r - l - (cols - 1) * g) / cols;
        float rad = Math.Min(2, Math.Min(w, h) / 3);
        for (int i = 0; i < p.AiHeat.Count; i++)
        {
            var c = p.AiHeat[i]; var (col, row) = pos[i];
            float x = l + col * (w + g), yy = y + row * (h + g);
            int step = AiStats.Step(c.Level);
            var brush = step == 0 ? Br(255, 255, 255, 0.07f) : Br(Hex(AiUsageFormat.Color(p.Cfg, c.Provider)), step switch { 1 => 0.28f, 2 => 0.5f, 3 => 0.72f, _ => 0.95f });
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x, yy, x + w, yy + h), rad, rad), brush);
        }
    }

    void WeatherContent(PanelRuntime p, float l, float r, float t, ID2D1Brush txt, ID2D1Brush dim)
    {
        var pc = p.Cfg; var w = p.Weather;
        Text("Weather", fTitle, l, t + 4, l + 90, t + 20, txt);
        string loc = pc.WeatherResolvedName != "" ? pc.WeatherResolvedName : (w?.LocationName ?? "");
        Text(p.WeatherRefreshing ? "Updating..." : loc, fSmallR, l + 70, t + 7, r, t + 20, dim);

        if (w == null)
        {
            bool configured = new WeatherQuery(pc.WeatherMode, pc.WeatherZip, pc.WeatherCountry, pc.WeatherCity, pc.WeatherState, pc.WeatherLat, pc.WeatherLon).IsConfigured;
            string msg = configured
                ? (p.WeatherError != "" ? "Couldn't fetch weather: " + p.WeatherError : "Fetching weather...")
                : "Set a location on this panel's Settings page.";
            Text(msg, fBody, l, t + 30, r, t + 60, dim);
            return;
        }

        float cy = t + 24;
        DrawWeatherIcon(l + 2, cy, 34, w.Condition, dim);
        Text(Fmt.Temp(w.TempC, pc.WeatherFahrenheit), fWeatherTemp, l + 42, cy - 2, l + 110, cy + 22, txt);
        Text(WeatherCodes.Label(w.Condition), fSmall, l + 42, cy + 20, l + 150, cy + 32, dim);
        string feels = $"Feels {Fmt.Temp(w.FeelsLikeC, pc.WeatherFahrenheit)}   {w.HumidityPct:0}% humidity";
        string wind = $"Wind {(pc.WeatherFahrenheit ? Fmt.KmhToMph(w.WindKmh) : w.WindKmh):0} {(pc.WeatherFahrenheit ? "mph" : "km/h")}" +
            (w.WindGustKmh > w.WindKmh * 1.15 ? $" (gust {(pc.WeatherFahrenheit ? Fmt.KmhToMph(w.WindGustKmh) : w.WindGustKmh):0})" : "");
        Text(feels, fSmallR, l + 42, cy - 2, r, cy + 10, dim);
        Text(wind, fSmallR, l + 42, cy + 10, r, cy + 22, dim);
        if (w.PrecipChance > 0) Text($"{w.PrecipChance:0}% precip", fSmallR, l + 42, cy + 22, r, cy + 34, Br(WeatherRainCol, 0.9f));

        float y = t + 62;
        if (pc.WeatherShowAlerts)
        {
            if (w.Alerts.Count > 0)
            {
                var a = w.Alerts[0];
                string tail = w.Alerts.Count > 1 ? $" (+{w.Alerts.Count - 1} more)" : "";
                dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(l, y, r, y + 14), 3, 3), Br(WeatherAlertCol, 0.18f));
                Text("⚠ " + a.Event + tail, fSmall, l + 4, y, r - 4, y + 14, Br(WeatherAlertCol, 0.95f));
            }
            y += Engine.WeatherAlertRowH;
        }

        float colW = (r - l) / 4f;
        for (int i = 0; i < w.Hourly.Count && i < 4; i++)
        {
            var hp = w.Hourly[i]; float cx = l + colW * i + colW / 2;
            Text(hp.Time.ToString("h tt", CultureInfo.InvariantCulture), fWeatherCenter, cx - colW / 2, y, cx + colW / 2, y + 11, dim);
            DrawWeatherIcon(cx - 9, y + 11, 18, hp.Condition, txt);
            Text(Fmt.Temp(hp.TempC, pc.WeatherFahrenheit), fWeatherCenter, cx - colW / 2, y + 30, cx + colW / 2, y + 41, txt);
        }
        y += 47;

        float dColW = (r - l) / 3f;
        for (int i = 0; i < w.Daily.Count && i < 3; i++)
        {
            var dp = w.Daily[i]; float cx = l + dColW * i + dColW / 2;
            Text(dp.Time.ToString("ddd", CultureInfo.InvariantCulture), fWeatherCenter, cx - dColW / 2, y, cx + dColW / 2, y + 11, dim);
            DrawWeatherIcon(cx - 9, y + 11, 18, dp.Condition, txt);
            string hilo = $"{Fmt.Temp(dp.TempC, pc.WeatherFahrenheit)}/{Fmt.Temp(dp.TempLowC, pc.WeatherFahrenheit)}";
            Text(hilo, fWeatherCenter, cx - dColW / 2, y + 30, cx + dColW / 2, y + 41, txt);
        }
    }

    /// <summary>Drawn vector weather glyphs - no bitmap/icon interop, matching every other icon in the app. A sun
    /// (filled circle + rays), a cloud (two overlapping rounded blobs), and small accents (drops, flakes, a
    /// lightning zigzag) compose into each of the WeatherCondition values. Static for now; a slow per-frame time
    /// offset could animate the accents later without changing this shape vocabulary.</summary>
    static float Frac(float v) => v - MathF.Floor(v);

    /// <summary>Static shapes composed with time-driven parameters - each helper reads the shared `animT` clock
    /// (refreshed once per Render(), see the field comment) rather than taking a time parameter, so call sites
    /// below stay exactly as they were before animation existed.</summary>
    void DrawWeatherIcon(float x, float y, float size, WeatherCondition cond, ID2D1Brush dimTxt)
    {
        float s = size;
        void Sun(float cx, float cy, float rad)
        {
            var br = Br(WeatherSun);
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4 + animT * 0.2;                              // slow rotation
                float wob = 2.5f + 1.5f * MathF.Sin(animT * 2f + i * 1.3f);            // per-ray twinkle
                var p0 = new Vector2(cx + (float)Math.Cos(a) * (rad + 1), cy + (float)Math.Sin(a) * (rad + 1));
                var p1 = new Vector2(cx + (float)Math.Cos(a) * (rad + 1 + wob), cy + (float)Math.Sin(a) * (rad + 1 + wob));
                dc.DrawLine(p0, p1, br, 1.4f, roundStroke);
            }
            dc.FillEllipse(new Ellipse(new Vector2(cx, cy), rad, rad), br);
        }
        void Cloud(float cx, float cy, float w, ID2D1Brush br)
        {
            cx += MathF.Sin(animT * 0.5f + cx * 0.07f) * w * 0.035f;                   // gentle drift, phase seeded by position so stacked clouds don't move in lockstep
            dc.FillEllipse(new Ellipse(new Vector2(cx - w * 0.22f, cy + w * 0.06f), w * 0.26f, w * 0.22f), br);
            dc.FillEllipse(new Ellipse(new Vector2(cx + w * 0.12f, cy - w * 0.04f), w * 0.32f, w * 0.28f), br);
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(cx - w * 0.42f, cy, cx + w * 0.42f, cy + w * 0.22f), w * 0.1f, w * 0.1f), br);
        }
        var cloudBr = Br(WeatherCloud, 0.9f);
        switch (cond)
        {
            case WeatherCondition.Clear: Sun(x + s / 2, y + s / 2, s * 0.3f); break;
            case WeatherCondition.PartlyCloudy:
                Sun(x + s * 0.32f, y + s * 0.32f, s * 0.2f);
                Cloud(x + s * 0.58f, y + s * 0.62f, s * 0.72f, cloudBr);
                break;
            case WeatherCondition.Fog:
                Cloud(x + s / 2, y + s * 0.42f, s * 0.8f, Br(WeatherCloud, 0.55f));
                for (int i = 0; i < 3; i++) dc.DrawLine(new Vector2(x + s * 0.1f, y + s * 0.72f + i * 4), new Vector2(x + s * 0.9f, y + s * 0.72f + i * 4), dimTxt, 1.1f);
                break;
            case WeatherCondition.Drizzle: case WeatherCondition.Rain: case WeatherCondition.RainShowers:
                Cloud(x + s / 2, y + s * 0.4f, s * 0.84f, cloudBr);
                DrawDrops(x, y, s, cond == WeatherCondition.Drizzle ? 2 : 3);
                break;
            case WeatherCondition.Sleet:
                Cloud(x + s / 2, y + s * 0.4f, s * 0.84f, cloudBr);
                DrawDrops(x, y, s, 2); DrawFlakes(x, y, s, 1);
                break;
            case WeatherCondition.Snow: case WeatherCondition.SnowShowers:
                Cloud(x + s / 2, y + s * 0.4f, s * 0.84f, cloudBr);
                DrawFlakes(x, y, s, cond == WeatherCondition.Snow ? 2 : 3);
                break;
            case WeatherCondition.Thunderstorm:
                Cloud(x + s / 2, y + s * 0.38f, s * 0.84f, Br(WeatherCloud, 0.7f));
                DrawBolt(x + s * 0.5f, y + s * 0.6f, s * 0.32f);
                break;
            case WeatherCondition.Overcast: default:
                Cloud(x + s * 0.4f, y + s * 0.42f, s * 0.7f, Br(WeatherCloud, 0.55f));
                Cloud(x + s * 0.6f, y + s * 0.56f, s * 0.78f, cloudBr);
                break;
        }
    }
    /// <summary>Each drop loops top-to-bottom on its own phase (offset by index so they don't fall in unison),
    /// fading in and out with a sine envelope rather than popping at the loop seam.</summary>
    void DrawDrops(float x, float y, float s, int n)
    {
        float topY = y + s * 0.58f, botY = y + s * 0.92f;
        for (int i = 0; i < n; i++)
        {
            float phase = Frac(animT * 1.1f + i * 0.37f);
            float dx = x + s * (0.3f + 0.22f * i), dy = topY + (botY - topY) * phase;
            float alpha = MathF.Sin(phase * MathF.PI);
            dc.DrawLine(new Vector2(dx, dy), new Vector2(dx - s * 0.05f, dy + s * 0.12f), Br(WeatherRainCol, 0.15f + 0.8f * alpha), 1.4f, roundStroke);
        }
    }
    /// <summary>Same falling/fading idea as DrawDrops, plus a slow side-to-side sway per flake.</summary>
    void DrawFlakes(float x, float y, float s, int n)
    {
        float topY = y + s * 0.56f, botY = y + s * 0.96f;
        for (int i = 0; i < n; i++)
        {
            float phase = Frac(animT * 0.35f + i * 0.4f);
            float baseX = x + s * (0.32f + 0.2f * i);
            float cx = baseX + MathF.Sin(animT * 1.6f + i * 2f) * s * 0.05f, cy = topY + (botY - topY) * phase;
            float alpha = MathF.Sin(phase * MathF.PI);
            var br = Br(WeatherSnowCol, 0.2f + 0.75f * alpha); float rr = s * 0.07f;
            dc.DrawLine(new Vector2(cx - rr, cy), new Vector2(cx + rr, cy), br, 1.1f);
            dc.DrawLine(new Vector2(cx, cy - rr), new Vector2(cx, cy + rr), br, 1.1f);
            dc.DrawLine(new Vector2(cx - rr * 0.7f, cy - rr * 0.7f), new Vector2(cx + rr * 0.7f, cy + rr * 0.7f), br, 1.1f);
            dc.DrawLine(new Vector2(cx - rr * 0.7f, cy + rr * 0.7f), new Vector2(cx + rr * 0.7f, cy - rr * 0.7f), br, 1.1f);
        }
    }
    /// <summary>Mostly dim, strobes bright on a loop - a lightning flash rather than a static glyph.</summary>
    void DrawBolt(float cx, float cy, float h)
    {
        float cycle = Frac(animT * 0.4f);
        float flash = cycle < 0.12f ? 1f : cycle < 0.22f ? 0.55f : 0.22f;
        var br = Br(255, 221, 87, flash);
        using var geo = factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.BeginFigure(new Vector2(cx + h * 0.15f, cy - h), FigureBegin.Hollow);
            sink.AddLine(new Vector2(cx - h * 0.25f, cy + h * 0.1f));
            sink.AddLine(new Vector2(cx + h * 0.05f, cy + h * 0.1f));
            sink.AddLine(new Vector2(cx - h * 0.15f, cy + h));
            sink.EndFigure(FigureEnd.Open); sink.Close();
        }
        dc.DrawGeometry(geo, br, 1.6f, roundStroke);
    }

    // ------------------------------------------------------------ Clipboard panel
    static string Age(DateTime createdUtc)
    {
        var s = DateTime.UtcNow - createdUtc;
        return s.TotalMinutes < 1 ? "just now" : s.TotalHours < 1 ? $"{(int)s.TotalMinutes}m ago" : s.TotalDays < 1 ? $"{(int)s.TotalHours}h ago" : $"{(int)s.TotalDays}d ago";
    }

    /// <summary>The items a search currently matches (or everything, if the query is blank) - the same list drawing and hit-testing must agree on.</summary>
    public static IReadOnlyList<ClipItem> ClipVisibleItems(Engine e, string query) =>
        string.IsNullOrWhiteSpace(query) ? e.Clipboard.Items : e.Clipboard.Search(query).ToList();

    /// <summary>Each item's current row height (DIPs), for the given content width and line cap. MainWindow calls
    /// this for hit-testing/scrolling with the exact same numbers the last Render() drew, since it reads (and
    /// lazily fills) the same per-item cache Render() uses - drawing and hit-testing can never disagree.</summary>
    public float[] ClipRowHeights(IReadOnlyList<ClipItem> items, ClipboardStore store, float bodyWidth, int maxLines)
    {
        EnsureClipCacheFresh(bodyWidth, maxLines);
        var heights = new float[items.Count];
        for (int i = 0; i < items.Count; i++) heights[i] = RowContentHeight(items[i], store, bodyWidth, maxLines);
        return heights;
    }

    void EnsureClipCacheFresh(float width, int maxLines)
    {
        if (width == clipCacheWidth && maxLines == clipCacheMaxLines) return;
        foreach (var l in clipTextCache.Values) l.Dispose(); clipTextCache.Clear();
        foreach (var b in clipImageCache.Values) b?.Dispose(); clipImageCache.Clear(); clipImageHeightCache.Clear();
        foreach (var fr in clipFilesCache.Values) foreach (var (layout, _) in fr.Shown) layout.Dispose(); clipFilesCache.Clear();
        clipCacheWidth = width; clipCacheMaxLines = maxLines;
    }

    /// <summary>Drops cached content for any item no longer in the store, so a deleted item's cached bitmap/layout is released promptly.</summary>
    void PruneClipCache(IReadOnlyList<ClipItem> allItems)
    {
        if (clipTextCache.Count == 0 && clipImageCache.Count == 0 && clipFilesCache.Count == 0) return;
        var live = new HashSet<string>(allItems.Select(i => i.Id));
        foreach (var id in clipTextCache.Keys.Where(id => !live.Contains(id)).ToList()) { clipTextCache[id].Dispose(); clipTextCache.Remove(id); }
        foreach (var id in clipImageCache.Keys.Where(id => !live.Contains(id)).ToList()) { clipImageCache[id]?.Dispose(); clipImageCache.Remove(id); clipImageHeightCache.Remove(id); }
        foreach (var id in clipFilesCache.Keys.Where(id => !live.Contains(id)).ToList()) { foreach (var (layout, _) in clipFilesCache[id].Shown) layout.Dispose(); clipFilesCache.Remove(id); }
    }

    float RowContentHeight(ClipItem item, ClipboardStore store, float width, int maxLines) => item.Kind switch
    {
        ClipKind.Text or ClipKind.RichText => ClipboardLayout.RowHeightForLines(Math.Clamp((int)(GetOrBuildTextLayout(item, width, maxLines)?.Metrics.LineCount ?? 1), 1, maxLines)),
        ClipKind.Image => ClipboardLayout.RowHeightForImage(GetOrBuildImageThumb(item, store, width, maxLines).height),
        _ => GetOrBuildFileRows(item, width, maxLines).Height,
    };

    void ClipboardContent(PanelRuntime p, float W, Engine e, float l, float r, float t, ID2D1Brush txt, ID2D1Brush dim)
    {
        var store = e.Clipboard;
        Text("Clipboard", fTitle, l, t + 4, l + 90, t + 22, txt);
        Text($"{store.Items.Count} items", fSmallR, l + 80, t + 7, r - Engine.ClipIcon - 6, t + 22, dim);
        GlyphSearch(r - Engine.ClipIcon, t + 5, ClipSearchVisible ? Br(TitleCol, 0.95f) : dim);

        var items = ClipVisibleItems(e, ClipSearchQuery);
        int maxLines = Math.Max(1, p.Cfg.ClipMaxPreviewLines);
        float bodyWidth = ClipboardLayout.BodyWidth(W);
        PruneClipCache(store.Items);
        var heights = ClipRowHeights(items, store, bodyWidth, maxLines);

        float headerBottom = t + Engine.ClipHeader;
        float listTop = headerBottom + (ClipSearchVisible ? Engine.ClipHeader : 0);
        float listBottom = t + p.Height;
        dc.PushAxisAlignedClip(new RawRectF(l - 6, listTop, r + 6, listBottom), AntialiasMode.Aliased);
        float acc = 0;
        for (int i = 0; i < items.Count; i++)
        {
            float rowTop = listTop + acc - ClipScroll;
            if (rowTop + heights[i] >= listTop && rowTop <= listBottom) DrawClipRow(items[i], store, l, r, rowTop, heights[i], bodyWidth, maxLines, txt, dim);
            acc += heights[i];
            if (rowTop > listBottom) break;   // rows are drawn top-to-bottom; once we're past the visible area, the rest are too
        }
        dc.PopAxisAlignedClip();
        if (items.Count == 0)
            Text(ClipSearchQuery != "" ? "No matches." : "Nothing copied yet.", fBody, l, listTop + 6, r, listTop + 24, dim);

        int barW = p.Cfg.ClipScrollBarWidth;
        if (barW > 0)
        {
            var (thumbTop, thumbH) = ClipboardLayout.ScrollThumb(p.Height, ClipSearchVisible, heights, ClipScroll);
            if (thumbH > 0)
            {
                float bx = r + 3;
                dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bx, listTop, bx + barW, listBottom), barW / 2f, barW / 2f), Br(255, 255, 255, 0.06f));
                dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(bx, listTop + thumbTop, bx + barW, listTop + thumbTop + thumbH), barW / 2f, barW / 2f), Br(TitleCol, 0.35f));
            }
        }
    }

    static readonly (byte r, byte g, byte b) ClipSelectedCol = (77, 225, 255);

    void DrawClipRow(ClipItem item, ClipboardStore store, float l, float r, float rowTop, float rowHeight, float bodyWidth, int maxLines, ID2D1Brush txt, ID2D1Brush dim)
    {
        if (store.SelectedId != "" && item.Id == store.SelectedId)
        {
            // The one row that's actually on the OS clipboard right now - a persistent marker, not a hover state.
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(l - 4, rowTop, r, rowTop + rowHeight - 1), 4, 4), Br(ClipSelectedCol, 0.07f));
            dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(l - 4, rowTop + 2, l - 1, rowTop + rowHeight - 3), 1.5f, 1.5f), Br(ClipSelectedCol, 0.9f));
        }
        var g = ClipboardLayout.Row(l, r, rowTop);
        DrawTypeBadge(g.TypeIconX, g.IconY, item, dim);
        Text(item.TypeLabel + "  " + Age(item.CreatedUtc), fSmall, g.TextLeft, rowTop + 2, g.OpenX - 6, rowTop + 14, dim);
        GlyphOpen(g.OpenX, g.IconY, dim);
        GlyphPin(g.PinX, g.IconY, item.Pinned, item.Pinned ? Br(255, 214, 79) : dim);
        GlyphDelete(g.DeleteX, g.IconY, Br(255, 130, 140, 0.75f));

        float bodyTop = ClipboardLayout.BodyTop(rowTop);
        switch (item.Kind)
        {
            case ClipKind.Text: case ClipKind.RichText:
                var layout = GetOrBuildTextLayout(item, bodyWidth, maxLines);
                if (layout != null) dc.DrawTextLayout(new Vector2(g.TextLeft, bodyTop), layout, txt);
                break;
            case ClipKind.Image:
                var (bmp, h) = GetOrBuildImageThumb(item, store, bodyWidth, maxLines);
                if (bmp != null)
                {
                    float bw = bmp.Size.Width;
                    dc.DrawBitmap(bmp, new RawRectF(g.TextLeft, bodyTop, g.TextLeft + bw, bodyTop + h), 1f, BitmapInterpolationMode.Linear, null);
                }
                else Text("(preview unavailable)", fSmall, g.TextLeft, bodyTop, g.TextRight, bodyTop + Engine.ClipLineH, dim);
                break;
            default:
                var fr = GetOrBuildFileRows(item, bodyWidth, maxLines);
                float fy = bodyTop; float textX = g.TextLeft + Engine.ClipFileIcon + 4;
                foreach (var (fileLayout, iconKey) in fr.Shown)
                {
                    DrawFileGlyph(g.TextLeft, fy + 1, iconKey);
                    dc.DrawTextLayout(new Vector2(textX, fy), fileLayout, txt);
                    fy += Math.Max(Engine.ClipLineH, fileLayout.Metrics.Height);
                }
                if (fr.Hidden > 0) Text($"+ {fr.Hidden} more", fSmall, g.TextLeft, fy, g.TextRight, fy + Engine.ClipLineH, dim);
                break;
        }
        dc.DrawLine(new Vector2(l, rowTop + rowHeight - 1), new Vector2(r, rowTop + rowHeight - 1), Br(255, 255, 255, 0.06f), 1f);
    }

    /// <summary>Text/RichText only: a word-wrapped layout capped at maxLines (DirectWrite trims the last line with
    /// an ellipsis if it overflows). Cached per item; LineCount from this same bounded layout is what determines
    /// the row's height, so the two can never disagree.</summary>
    IDWriteTextLayout GetOrBuildTextLayout(ClipItem item, float width, int maxLines)
    {
        if (clipTextCache.TryGetValue(item.Id, out var cached)) return cached;
        float capHeight = maxLines * Engine.ClipLineH;
        IDWriteTextLayout layout;
        try { layout = dw.CreateTextLayout(item.PlainText, fWrap, Math.Max(10, width), capHeight); }
        catch (ExternalException ex) { AppLog.Write("clipboard text layout failed for item " + item.Id + ": " + ex.Message); return null; }
        clipTextCache[item.Id] = layout;
        return layout;
    }

    /// <summary>Image only: a scaled thumbnail decoded from the stored PNG blob, cached per item. Uses
    /// CopyFromMemory into a bitmap created empty - a different, more established Direct2D API than the
    /// create-with-initial-data constructor that crashed for row type icons (see DrawTypeBadge); verified safe by
    /// dedicated headless checks before being wired in here.</summary>
    (ID2D1Bitmap bmp, float height) GetOrBuildImageThumb(ClipItem item, ClipboardStore store, float maxWidth, int maxLines)
    {
        if (clipImageCache.TryGetValue(item.Id, out var cachedBmp) && clipImageHeightCache.TryGetValue(item.Id, out var cachedH)) return (cachedBmp, cachedH);
        float capHeight = maxLines * Engine.ClipLineH;
        try
        {
            var bytes = store.ReadBlobBytes(item);
            using var ms = new MemoryStream(bytes);
            using var src = new Bitmap(ms);
            float scale = Math.Min(1f, Math.Min(maxWidth / src.Width, capHeight / src.Height));
            int w = Math.Max(1, (int)(src.Width * scale)), h = Math.Max(1, (int)(src.Height * scale));
            var (bmp, _) = BuildBitmapFromGdi(src, w, h);
            clipImageCache[item.Id] = bmp; clipImageHeightCache[item.Id] = h;
            return (bmp, h);
        }
        catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is ExternalException || ex is OutOfMemoryException)
        {
            AppLog.Write("clipboard image thumbnail failed for item " + item.Id + ": " + ex.Message);
            clipImageCache[item.Id] = null; clipImageHeightCache[item.Id] = Engine.ClipLineH;
            return (null, Engine.ClipLineH);
        }
    }

    /// <summary>Scales `src` to w x h, uploads it as a premultiplied ID2D1Bitmap via CopyFromMemory (byte[] overload
    /// - no unsafe pointer in this code at all).</summary>
    (ID2D1Bitmap, int) BuildBitmapFromGdi(Image src, int w, int h)
    {
        using var thumb = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(thumb)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, w, h); }
        var data = thumb.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        byte[] buf;
        try
        {
            buf = new byte[w * h * 4];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            for (int i = 0; i < w * h; i++)
            {
                byte a = buf[i * 4 + 3];
                buf[i * 4] = (byte)(buf[i * 4] * a / 255); buf[i * 4 + 1] = (byte)(buf[i * 4 + 1] * a / 255); buf[i * 4 + 2] = (byte)(buf[i * 4 + 2] * a / 255);
            }
        }
        finally { thumb.UnlockBits(data); }
        var fmt = new PixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied);
        var bmp = dc.CreateBitmap(new SizeI(w, h), IntPtr.Zero, 0, new BitmapProperties1(fmt, 96, 96, BitmapOptions.None));
        bmp.CopyFromMemory(buf, (uint)(w * 4));
        return (bmp, h);
    }

    /// <summary>Files only: each file path gets its own word-wrapped layout (so a long path wraps instead of
    /// clipping), drawn with its real file-type icon. Files are shown in order until the panel's line budget runs
    /// out; anything after that is dropped and counted into Hidden rather than measured.</summary>
    FileRows GetOrBuildFileRows(ClipItem item, float bodyWidth, int maxLines)
    {
        if (clipFilesCache.TryGetValue(item.Id, out var cached)) return cached;
        var result = BuildFileRows(item, bodyWidth, maxLines, maxLines);
        if (result.Hidden > 0 && maxLines > 1)   // reserve one line for "+N more" and remeasure, now that we know it is needed
        {
            foreach (var (layout, _) in result.Shown) layout.Dispose();
            result = BuildFileRows(item, bodyWidth, maxLines, maxLines - 1);
        }
        clipFilesCache[item.Id] = result;
        return result;
    }

    FileRows BuildFileRows(ClipItem item, float bodyWidth, int maxLines, int lineBudget)
    {
        float textWidth = Math.Max(10, bodyWidth - Engine.ClipFileIcon - 4);
        var fr = new FileRows(); int used = 0;
        foreach (var path in item.Files)
        {
            if (used >= lineBudget) { fr.Hidden++; continue; }
            IDWriteTextLayout layout;
            try { layout = dw.CreateTextLayout(path, fWrap, textWidth, (lineBudget - used) * Engine.ClipLineH); }
            catch (ExternalException ex) { AppLog.Write("clipboard file path layout failed: " + ex.Message); fr.Hidden++; continue; }
            used += Math.Clamp((int)layout.Metrics.LineCount, 1, lineBudget - used);
            string ext = Path.GetExtension(path);
            fr.Shown.Add((layout, ext == "" ? "\0dir" : ext.ToLowerInvariant()));
        }
        fr.Height = ClipboardLayout.RowHeightForLines(Math.Max(1, used + (fr.Hidden > 0 ? 1 : 0)));
        return fr;
    }

    // ponytail: retried real per-extension icon extraction here with a different, more established D2D upload API
    // (CopyFromMemory, proven safe by the image-thumbnail feature above) instead of the create-with-pointer
    // overload that crashed the first attempt (see the comment on DrawTypeBadge). It crashed again, with the same
    // fatal/uncatchable signature, on an extension the first attempt never exercised - which rules out the D2D
    // upload step as the cause and points at the SHGetFileInfo/Icon.FromHandle/DestroyIcon chain itself being
    // unsafe in this app's context, regardless of what happens to the icon afterward. Not retrying a third way;
    // a drawn glyph, tinted by a small extension->colour table, gives some of the same visual variety with no
    // Windows icon interop at all.
    static readonly (byte r, byte g, byte b) FileGlyphNeutral = (190, 160, 255);
    static (byte r, byte g, byte b) FileGlyphColor(string ext) => ext switch
    {
        ".doc" or ".docx" or ".rtf" => (90, 150, 255),
        ".xls" or ".xlsx" or ".csv" => (110, 220, 130),
        ".ppt" or ".pptx" => (255, 140, 90),
        ".pdf" => (255, 100, 100),
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" => (255, 200, 90),
        ".zip" or ".rar" or ".7z" => (200, 170, 120),
        ".txt" or ".md" or ".log" => (190, 190, 200),
        _ => FileGlyphNeutral,
    };

    /// <summary>A small drawn file/folder glyph per line, tinted by extension - no Windows icon interop.</summary>
    void DrawFileGlyph(float x, float y, string extKey)
    {
        bool isDir = extKey == "\0dir";
        var c = isDir ? FileGlyphNeutral : FileGlyphColor(extKey);
        var br = Br(c, 0.85f);
        float s = Engine.ClipFileIcon;
        if (isDir)
        {
            dc.DrawLine(new Vector2(x + 1, y + 3.5f), new Vector2(x + 4.5f, y + 3.5f), br, 1f);
            dc.DrawLine(new Vector2(x + 4.5f, y + 3.5f), new Vector2(x + 6, y + 2f), br, 1f);
            dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(x + 1, y + 3.5f, x + s - 1, y + s - 1), 1, 1), br, 1f);
        }
        else
        {
            dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(x + 1.5f, y + 0.5f, x + s - 1.5f, y + s - 0.5f), 1, 1), br, 1f);
            for (int i = 0; i < 2; i++) { float ly = y + 3.5f + i * 3f; dc.DrawLine(new Vector2(x + 3.5f, ly), new Vector2(x + s - 3.5f, ly), br, 0.9f); }
        }
    }

    // Small drawn glyphs for the row actions - the widget's whole style is Direct2D primitives, so these match
    // rather than importing icon fonts/resources. The type icon (below) is the one place a real OS icon is used.
    void GlyphOpen(float cx, float cy, ID2D1Brush br)
    {
        float s = Engine.ClipIcon;
        dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(cx + 2, cy + 2, cx + s - 2, cy + s - 2), 2, 2), br, 1f);
        dc.DrawLine(new Vector2(cx + 5, cy + s - 5), new Vector2(cx + s - 5, cy + 5), br, 1.3f);
        dc.DrawLine(new Vector2(cx + s - 9, cy + 5), new Vector2(cx + s - 5, cy + 5), br, 1.3f);
        dc.DrawLine(new Vector2(cx + s - 5, cy + 5), new Vector2(cx + s - 5, cy + 9), br, 1.3f);
    }
    /// <summary>A map-pin / teardrop: rounded top tapering to a point at the bottom. Deliberately not a circle with
    /// a diagonal line - that reads as the magnifying-glass search icon at this size, not as "pin".</summary>
    void GlyphPin(float cx, float cy, bool filled, ID2D1Brush br)
    {
        float mid = cx + Engine.ClipIcon / 2f, top = cy + 2.5f, rad = 3.3f;
        using var geo = factory.CreatePathGeometry();
        using (var sink = geo.Open())
        {
            sink.BeginFigure(new Vector2(mid - rad, top + rad), FigureBegin.Filled);
            sink.AddArc(new ArcSegment { Point = new Vector2(mid + rad, top + rad), Size = new Vortice.Mathematics.Size(rad, rad), SweepDirection = SweepDirection.Clockwise, ArcSize = ArcSize.Large });
            sink.AddLine(new Vector2(mid, top + rad * 2 + 4.5f));   // the point at the bottom
            sink.EndFigure(FigureEnd.Closed);
            sink.Close();
        }
        if (filled) dc.FillGeometry(geo, br); else dc.DrawGeometry(geo, br, 1.3f);
    }
    void GlyphDelete(float cx, float cy, ID2D1Brush br)
    {
        float s = Engine.ClipIcon, pad = 4;
        dc.DrawLine(new Vector2(cx + pad, cy + pad), new Vector2(cx + s - pad, cy + s - pad), br, 1.4f);
        dc.DrawLine(new Vector2(cx + s - pad, cy + pad), new Vector2(cx + pad, cy + s - pad), br, 1.4f);
    }
    void GlyphSearch(float cx, float cy, ID2D1Brush br)
    {
        var center = new Vector2(cx + 6, cy + 6);
        dc.DrawEllipse(new Ellipse(center, 4.5f, 4.5f), br, 1.3f);
        dc.DrawLine(new Vector2(cx + 9.5f, cy + 9.5f), new Vector2(cx + 13, cy + 13), br, 1.5f);
    }

    static readonly (byte r, byte g, byte b) GearAccent = (255, 90, 220);

    /// <summary>A solid, filled gear/sprocket (thick radial teeth + filled body), overlaid at the widget's
    /// top-right corner - a backing plate keeps it legible over whatever panel content happens to be underneath.
    /// Solid and accent-coloured on purpose (Bart: "make it bigger... colored/solid to make it more noticeable"),
    /// unlike every other glyph in the app, which are all thin outlines - this one is a primary action, not a
    /// passive status indicator, and needs to read as a button even glanced at quickly.</summary>
    void DrawSettingsGear(float W)
    {
        float size = Engine.GearSize;
        float x = W - Engine.GearMargin - size, y = Engine.GearMargin;
        float cx = x + size / 2, cy = y + size / 2, rOuter = size / 2, rBody = rOuter - 7f;
        dc.FillRoundedRectangle(new RoundedRectangle(new RawRectF(x - 4, y - 4, x + size + 4, y + size + 4), 8, 8), Br(20, 10, 35, 0.75f));
        var br = Br(GearAccent);
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            var inner = new Vector2(cx + (float)(Math.Cos(a) * (rBody - 1)), cy + (float)(Math.Sin(a) * (rBody - 1)));
            var outer = new Vector2(cx + (float)(Math.Cos(a) * rOuter), cy + (float)(Math.Sin(a) * rOuter));
            dc.DrawLine(inner, outer, br, 4f, roundStroke);
        }
        dc.FillEllipse(new Ellipse(new Vector2(cx, cy), rBody, rBody), br);
    }

    // ponytail: a real per-extension OS icon (SHGetFileInfo -> Icon.FromHandle -> GDI+ -> premultiply -> ID2D1Bitmap
    // with an initial-data pointer) reliably produced a fatal, uncatchable native crash here, confirmed by
    // marker-instrumented bisection of every step, including after fixing a real double-free of the icon handle
    // found along the way. CreateBitmap-with-initial-data is a code path nothing else in this renderer uses -
    // every other bitmap here is created empty (CreateBitmap(size, IntPtr.Zero, ...)) and drawn into, never
    // constructed from a raw pointer. A drawn vector badge is strictly safer (no GDI+/icon interop at all) and
    // matches the pin/open/delete glyphs already drawn this way. Upgrade path, if ever revisited: render the icon
    // to a WIC bitmap and hand Direct2D an IWICBitmapSource instead of a raw byte pointer.
    void DrawTypeBadge(float x, float y, ClipItem item, ID2D1Brush br)
    {
        float s = Engine.ClipIcon;
        switch (item.Kind)
        {
            case ClipKind.Text: case ClipKind.RichText:
                dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(x + 2, y + 1, x + s - 2, y + s - 1), 1.5f, 1.5f), br, 1f);
                for (int i = 0; i < 3; i++) { float ly = y + 4 + i * 3.5f; dc.DrawLine(new Vector2(x + 4, ly), new Vector2(x + s - 4 - (i == 2 ? 3 : 0), ly), br, 1f); }
                break;
            case ClipKind.Image:
                dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(x + 1, y + 2, x + s - 1, y + s - 2), 1.5f, 1.5f), br, 1f);
                dc.FillEllipse(new Ellipse(new Vector2(x + 5.5f, y + 6), 1.6f, 1.6f), br);
                dc.DrawLine(new Vector2(x + 3, y + s - 4), new Vector2(x + 7, y + 7.5f), br, 1f);
                dc.DrawLine(new Vector2(x + 7, y + 7.5f), new Vector2(x + s - 3, y + s - 4), br, 1f);
                break;
            default:   // Files: a small folder
                dc.DrawLine(new Vector2(x + 2, y + 5), new Vector2(x + 6, y + 5), br, 1f);
                dc.DrawLine(new Vector2(x + 6, y + 5), new Vector2(x + 8, y + 3.5f), br, 1f);
                dc.DrawRoundedRectangle(new RoundedRectangle(new RawRectF(x + 2, y + 5, x + s - 2, y + s - 2), 1, 1), br, 1f);
                break;
        }
    }

    // ------------------------------------------------------------ readback
    /// <summary>Copies the rendered frame (premultiplied BGRA, PxW*4 bytes per row) to dst.</summary>
    public unsafe void CopyTo(IntPtr dst)
    {
        staging.CopyFromBitmap(target);
        var map = staging.Map(MapOptions.Read);
        try { for (int y = 0; y < PxH; y++) Buffer.MemoryCopy((byte*)map.Bits + (long)y * map.Pitch, (byte*)dst + (long)y * PxW * 4, PxW * 4, PxW * 4); }
        finally { staging.Unmap(); }
    }

    public void Dispose()
    {
        foreach (var b in brushes.Values) b.Dispose();
        foreach (var l in clipTextCache.Values) l.Dispose();
        foreach (var b in clipImageCache.Values) b?.Dispose();
        foreach (var fr in clipFilesCache.Values) foreach (var (layout, _) in fr.Shown) layout.Dispose();
        target?.Dispose(); glowSrc?.Dispose(); staging?.Dispose(); blur.Dispose();
        fTitle.Dispose(); fBody.Dispose(); fBodyR.Dispose(); fSmall.Dispose(); fSmallR.Dispose(); fTag.Dispose(); fWrap.Dispose(); fCenter.Dispose();
        fWeatherTemp.Dispose(); fWeatherCenter.Dispose(); roundStroke.Dispose(); dashStroke.Dispose();
        dw.Dispose(); dc.Dispose(); dev.Dispose(); factory.Dispose(); d3d.Dispose();
    }
}
