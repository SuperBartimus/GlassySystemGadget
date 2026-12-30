# Glassy System Gadget

![Glassy System Gadget](docs/shot-demo.png)

## Purpose

One native Windows desktop widget (C# / .NET 8, WinForms shell, Direct2D
drawing) that replaces the 8GadgetPack "Glassy CPU Monitor" and "Glassy Network
Monitor" gadgets with a customizable, low-footprint, multi-graph monitor.

Panels (each its own graph group, reorderable, individually switchable):

- CPU: total plus one line per logical thread (P and E cores named and coloured
  separately)
- Memory: in use and committed
- GPU: core load, VRAM and video encode/decode for every graphics card (NVIDIA,
  AMD, Intel), plus power and clock on NVIDIA. One graph per card or one graph
  for all, and any card can be switched off. Each card has an icon: a shape and
  colour for the maker (green hexagon N, red diamond A, blue circle I) with the
  chipset next to it ("3080 Ti", "7900 XTX", "UHD 770")
- Network: download and upload in bits per second, either one combined graph of
  all physical adapters or one graph per adapter you tick
- Drives: one row per mounted drive letter: the letter, a used-space bar with
  "used / total" written over it, a small read/write graph with both rates under
  it, then the volume label when the widget is wide enough. Rows appear and
  disappear as USB drives and discs come and go; network drives get a bar only.
  Any drive can be switched off. Untick "Compact rows" for the older layout: a
  section per drive with a full-size graph and tags for Network, CD/DVD,
  Removable and Read-only volumes.
- Top processes: by CPU or memory, grouped by image name, with a bar behind each
  row that grows and shifts colour with load (green, yellow, amber, orange, red)
- Uptime
- Battery: shown only when Windows reports one (there is no manual on/off for it). Charging status, time
  remaining (to empty while discharging, an estimate from the charge rate while charging - Windows does not
  report that directly), a percentage-over-time graph coloured green while charging and yellow through orange to
  red as it discharges, and a large battery-fullness glyph with the percentage inside it, docked to either side.
- Clipboard: a scrollable history of what you copy (text, formatted text, images,
  file paths from cut/copy in Explorer), newest first, with search, per-item pin
  and delete, and a button per row to open the item in whatever app the OS has
  associated with its type. Hover the panel and scroll - no click, no bringing
  the widget to the foreground - to move a persistent selection one row at a
  time; each row you land on is immediately restored to the OS clipboard (you
  still press Ctrl+V yourself; nothing types into another window for you). The
  clip currently on the clipboard is marked with a coloured accent bar, and a
  new capture auto-selects itself and jumps the list to the top. A row can
  still be clicked directly, and a configurable scrollbar (0 hides it) shows
  where you are in a long history. Captured items are excluded automatically
  when the source app marks them "exclude from clipboard history" (most
  password managers do this). Text wraps across multiple lines (word-wrapped,
  ending in `…` if it still overflows the per-panel line cap); a file list
  shows each path word-wrapped on its own lines with a small tinted type
  glyph, using the row's full width; an image shows an actual scaled
  thumbnail.
- Weather (disabled by default - see Network use below): current conditions
  (temperature, feels-like, humidity, wind/gust, precipitation chance),
  a 4-point hourly forecast (2-hour steps) and a 3-day forecast underneath
  it, plus active severe-weather alerts (US only). Animated drawn vector
  icons (twinkling/rotating sun, drifting clouds, falling rain/snow, a
  strobing lightning bolt) for clear/partly cloudy/overcast/fog/drizzle/
  rain/sleet/snow/thunderstorm - no OS icon interop, same as every other
  glyph in the app. Set a location
  by zip/postal code, city/state, latitude/longitude, or Windows' own
  device location; Fahrenheit or Celsius; polls every 1-180 minutes (5 by
  default) plus a manual "Refresh now" button on its Settings page.
- IIS: shown only on a machine with the IIS role (W3SVC) installed, so the
  same setup works on a desktop and a web server. A graph of total
  requests/sec and connections plus one requests/sec line per site, then
  each site (connections, requests/sec; its dot is its line's colour) and
  each application pool (green running, red stopped, amber in between).
  Read from IIS's own performance counters - no admin rights needed.
- Hyper-V: shown only on a machine with the Hyper-V role (vmms) installed.
  A graph of host CPU - the hypervisor's view, which includes every VM,
  unlike the CPU panel on a Hyper-V host - plus one CPU line per VM, then
  a row per VM: CPU, assigned memory and uptime while running, otherwise
  its state (off, saved, paused...). The full VM list, state and uptime
  come from WMI, which needs admin or membership in Hyper-V
  Administrators; without it, running VMs are still listed from the
  performance counters and the panel says what's missing.
- File shares: shown only on a machine that shares folders (the automatic
  admin shares like C$ don't count). Total SMB read and write bytes/sec in
  the legend, then a row per share: open files, current throughput, a small
  bar for how full its disk is, and its own throughput graph underneath (all
  shares on one scale, so the busy ones stand out). The
  header shows connected sessions and open files server-wide. Shares come
  from the registry and activity from the "SMB Server Shares" / "Server"
  performance counters - no WMI.
- AI usage: shown only where Codex or Claude Code is installed. One row per
  rate-limit window - name, 5h / 7d, a bar in the provider's colour, percent
  (amber from 80%, red from 95%) and when it resets - with how old the
  numbers are under each name. Read from what the tools already write on
  this machine: no API keys, no network. Refreshed every 15 seconds.
  Below the bars, an optional heatmap: one square per day (70 by default),
  coloured by that day's busiest tool and shaded by how busy it was. The
  Stats button opens a flyout with a usage personality (Night Owl, Sprint
  User, Nine-to-Fiver, Steady Drip... plus a secondary trait like Busy Bee
  or Two-Timer), today and the daily average, the split between tools,
  records and streaks, and an hour-of-day pattern. Token counts come from
  the same logs and are kept in `ai-history.json` next to the config.

Memory, GPU, Network and the drive graphs carry a tiny legend of the lines that
are switched on (network, drives and the all-GPUs graph include the current values).

Each graph is split into a history side (coarse buckets, average or peak) and a
live side (default 0.5 s per pixel). Live seconds, history hours and the split
are set per graph, and every line has its own colour, width, glow and fill.

## Network use

Every panel except Weather works entirely offline. Weather is off by
default and, once you set a location, makes outbound HTTPS calls (every
1-180 minutes, or on a manual refresh) to three free, keyless public APIs:

- [Open-Meteo](https://open-meteo.com) - the forecast itself, and
  geocoding for City/State lookups.
- [Zippopotam.us](https://www.zippopotam.us) - postal code lookups.
- [api.weather.gov](https://www.weather.gov/documentation/services-web-api)
  (NWS) - active severe-weather alerts, US locations only (no equivalent
  free feed exists elsewhere, so Alerts is always empty outside the US).

Only the location you set (zip/city/state, or the latitude/longitude
resolved from it, Windows' device location, or coordinates you type in
directly) is ever sent - no other data leaves the machine. "Use my current
location" calls Windows' own Geolocation API, which shows the normal
Windows location-permission prompt the first time.

## Install (PowerShell one-liner)

Installs or updates the app on any Windows 10/11 machine: fetches the .NET 8
Desktop Runtime if it's missing, downloads the latest release, and sets up
the hidden (no console window) launcher shortcut. Re-run it any time to
update.

```powershell
irm https://raw.githubusercontent.com/SuperBartimus/GlassySystemGadget/main/install.ps1 | iex
```

Installs to `%LocalAppData%\GlassySystemGadget`. Nothing is added to PATH,
nothing needs admin rights (the .NET runtime install may prompt once via
`winget`). The launcher calls `dotnet.exe` by its full path, so it works
even when .NET was installed after you logged in. See `install.ps1` for what
it does before running it. It downloads the release before stopping a running
copy, so a failed download leaves the widget running, and it starts the
widget again even if unpacking fails.

## Build from source

Requirements: Windows 10/11 and the .NET 8 SDK.

```powershell
git clone https://github.com/SuperBartimus/GlassySystemGadget.git
dotnet build GlassySystemGadget\Glassy.sln -c Release
```

Start it with no console window by double-clicking `Glassy System Gadget.lnk`
(or `Glassy.vbs`); both run the app through `wscript`, hidden. Running it directly
also works but leaves a console window open:

```powershell
dotnet GlassySystemGadget\src\Glassy.App\bin\Release\net8.0-windows10.0.19041.0\Glassy.App.dll
```

The app is not shipped as an .exe on purpose: Defender ASR on this machine blocks
freshly built, unsigned .exe files ("Access is denied", verified with a built
apphost). Do not enable `UseAppHost`. To rebuild, exit the widget first (right
click, Exit): a running widget locks the DLLs.

Config lives in `%AppData%\GlassySystemGadget\config.json` (created on first
exit or first settings change). Hover the widget and a settings gear appears
in the top-right corner (the widget deliberately never takes focus, so this
is the discoverable way in without right-clicking). Launching the app a
second time also opens Settings in the running widget. Right-click the widget
for Settings, Check for updates, Lock position, Reset position, Restart
and Exit. The same menu is on the tray icon (double-click it for Settings),
which draws a small scrolling CPU line: if it stops moving, the widget has
hung. Check for updates (also "Check now" on the Updates page) asks GitHub
for the latest release; on a copy installed by `install.ps1` it offers to
run the installer again, which closes, updates and restarts the widget. The
Updates page can also check on a schedule and ask, or install on its own.

## Settings

- General: window mode (Normal, TopMost, Bottom), dock to left/right screen edge
  (reserves screen space), whether extra columns reserve it too, monitor, width, opacity, click-through, lock position,
  start with Windows, tray icon, process priority, update interval, efficiency mode
  (EcoQoS), periodic memory release, panel order and visibility.
- Theme: the app's chrome - background, border and text tint (not the graph
  line colours, which stay on each hardware page as before). Nine presets to
  start from, plus four colour pickers to fine-tune or set your own from
  scratch; picking a preset just fills in those four colours, so hand-tuning
  afterward never fights with it. Any panel can also override just its own
  background on its own settings page.
- Every panel's page has a Column choice: Main, or up to two extra columns
  on either side, for when everything won't fit one screen's height. While
  docked only the side away from the edge is offered (a column set to the
  docked side moves across). Docked, extra columns either push other windows
  away like the main column (General: "Extra columns are part of the dock")
  or float over them.
- One page per hardware type: height, live/history durations and split, average
  or peak history, fixed or automatic scale, per-line colour/width/glow/fill.
  GPU adds separate-or-combined graphs and, for each card, show/hide, its own
  graph height, icon text and lines; Network adds combined-or-selected adapters; Drives adds the drive checklist and
  show-activity / show-space-bar / compact-rows switches; Top processes adds rows, sort and the
  percentage at which the bar is full and red (default 25% of total CPU);
  Clipboard adds items kept, image size cap, capture sound (system or a .wav you
  pick), restore-last-item-on-startup, whether the search box starts open,
  scroll bar width (0 hides it), and a "clear history (keep pinned)" button;
  Battery adds only which side its glyph sits on (no show/hide - see Known
  limits); Weather adds location method (zip, city/state, lat/lon, or
  device location) and its fields, units, refresh interval, a "show
  alerts" toggle, and a manual refresh button; IIS adds graph height, show
  sites / show pools, and a per-list row cap (extra rows fold into the
  list's header, e.g. "Sites  8 of 12"); Hyper-V adds graph height, show
  off/saved/paused VMs, and a VM row cap. Per-site and per-VM lines can be
  recoloured or switched off individually like any other graph line; File
  shares adds a share row cap; AI usage adds show/hide and
  a colour per provider, heatmap on/off, days and square height.
- Updates: current version, Check now, and what to do when a new version is
  out - ask (Install now / Later / Skip this version), install automatically
  (optionally only between 1 and 5 AM), or don't check - plus how often to
  check (at least an hour apart; default 6 hours) and a link to the release
  notes.
- About: version, author and a link back
  to this repo.
- Changing a graph's durations or split restarts that graph's history.


### Claude Code limits

Codex writes its 5h and weekly limits into its session logs, so GSG finds
them on its own. Claude Code only hands its limits to a status-line command,
so that command has to save them to `%USERPROFILE%\.claude\rate-limits-cache.json`.
If you don't have a status line yet, this one (Node, which Claude Code
already needs) shows nothing and only writes the file. Save it as
`%USERPROFILE%\.claude\gsg-limits.js`:

```js
let s = "";
process.stdin.on("data", d => (s += d)).on("end", () => {
  try {
    const rl = JSON.parse(s).rate_limits;
    if (rl) require("fs").writeFileSync(require("path").join(require("os").homedir(), ".claude", "rate-limits-cache.json"),
      JSON.stringify({ written_utc: new Date().toISOString(), ...rl }));
  } catch (e) {}
});
```

and point Claude Code at it in `%USERPROFILE%\.claude\settings.json`:

```json
"statusLine": { "type": "command", "command": "node C:/Users/<you>/.claude/gsg-limits.js" }
```

If you already have a status line, add the same write to it instead.
## Build And Test

```powershell
dotnet test GlassySystemGadget\tests\Glassy.Tests -c Release
```

185 tests: ring/bucket maths, config round trip (incl. the theme colours and
per-panel background override), theme preset validity, corrupt-file recovery and
migration (of the old disk panels, and to add the Clipboard, Battery,
Weather, IIS, Hyper-V, File shares and AI usage panels to a config that predates them; a config from a newer
version loses only the panels this one doesn't know), IIS, Hyper-V and file share role
detection, row layout, pool and VM states, per-site/per-VM lines (a new one
keeps the others' history, a custom colour survives a restart, duplicate VM
names, names the counters spell differently), merging the WMI VM list with the counters (and falling back without
WMI), matching share counters to registry shares (scoped instances, renamed
characters, inactive shares left out), share paths from the registry, the
update check's version comparison, scheduling and install decisions (at most
hourly, skip, overnight window, installed copy only), where the AI Stats flyout opens, reading AI limits from Codex logs (only the
tail of a large log, the newest snapshot wins) and the Claude status-line
cache, a limit window past its reset time reading 0%, counting AI tokens from
the logs (repeated records once, cache reads left out, a half-written line
only once complete, a rewritten log recounted, history kept after a log is
deleted), the heatmap's per-tool shading and week grid, AI records, streaks
and personalities, GPU handling (icon text from driver names, load from the
Windows GPU counters, separate and combined graphs, a card switched off, added
or moved to another slot, styling kept from older versions), a real wildcard performance-counter read and a real WMI query, the raw NtQuerySystemInformation
offsets (checked against this process, including a buffer-growth regression this
fixed), real CPU, RAM, drive, network and GPU sampling, autostart launcher
quoting, the load and discharge colour ramps, clipboard classification and
storage (dedup, pin, trim, search, blob round trip - synthetic clipboard data
only, plus one real OS-clipboard round trip on its own STA thread that saves
and restores whatever was actually on the clipboard), the clipboard row/icon
hit-test math over variable row heights (mutation-tested), the scroll-to-
selection and scrollbar geometry, the WMO-weather-code-to-icon mapping, a
weather location query's "is this actually configured" logic, and the
engine's handling of drives, adapters, the clipboard store, the battery and
weather (fake providers - no real network call in any test) all appearing and
changing live. Headless checks of the app itself:

```powershell
dotnet ...\Glassy.App.dll --config $env:TEMP\t.json --shot out.png --demo   # render one frame to PNG
dotnet ...\Glassy.App.dll --config $env:TEMP\t.json --soak 90               # memory soak, no window
dotnet ...\Glassy.App.dll --config $env:TEMP\t.json --selftest              # builds every Settings page against live data
dotnet ...\Glassy.App.dll --config $env:TEMP\t.json --selftest --page Updates --shot page.png   # one Settings page to PNG
```

Always pass `--config` with a throwaway path when testing so your real config is
not touched.

## Known limits

- "Desktop pinned" (reparenting under the shell) does not display on Windows 11
  build 26200: three placements were tried and none was composited. Bottom mode
  (behind all windows, hidden from taskbar and Alt-Tab) is the desktop mode.
  Whether Bottom survives Win+D is not verified.
- Dock supports left and right edges only.
- History is in memory only (lost on restart).
- Device-loss recovery (GPU reset) and multi-monitor DPI changes are coded but
  were not exercised. The GPU renderer was confirmed working inside an RDP
  session; a software (WARP) fallback exists and was tested by forcing it.
- GPUs: NVIDIA cards are read through NVML, all others through the Windows GPU
  counters (what Task Manager uses), which have no power or clock. The dev
  machine has two NVIDIA cards; the counter path was checked on those with NVML
  switched off, but no real AMD or Intel card has been tried.
- Drive activity comes from Windows LogicalDisk counters. Drives with no counter
  (a CD drive) get no graph; a drive is judged by its data (empty for several
  samples in a row), not by whether the counter path was accepted.
- Drive and adapter add/remove is simulated in tests; a real USB stick or disc
  insertion has not been tried live.
- Network drives are polled on their own thread so an unreachable share cannot
  freeze the widget.
- Footprint measured on the dev machine with the Clipboard panel enabled:
  working set about 122-127 MB, private commit about 125-130 MB (mostly the
  NVIDIA driver), CPU about 0.2% of the whole system.
- Clipboard: stored as plain text/PNG under `%AppData%\GlassySystemGadget\
  Clipboard\` - no encryption at rest. The exclusion tag only helps for apps
  that set it; anything else you copy (an API key from a terminal, say) is
  stored like everything else. Row and file-line icons are small drawn glyphs
  (tinted by extension for files), not real OS icons: extracting one via
  SHGetFileInfo -> Icon.FromHandle -> GDI+ reliably produces a fatal,
  uncatchable native crash here, tried twice with two different Direct2D
  upload methods (confirmed by step-by-step bisection each time, including
  fixing a real double-free of the icon handle along the way) - the crash
  recurring on the second attempt, with a different upload method and a
  different file extension, rules out the upload step and points at the
  SHGetFileInfo/Icon.FromHandle/DestroyIcon chain itself. See the comment
  above `DrawFileGlyph` in `D2DRenderer.cs` before revisiting this. Neither a
  real drive/adapter add-remove nor a real clipboard capture round trip (copy
  something outside the app and watch it appear) has been tried live - both
  are simulated in tests only (fake providers; synthetic clipboard data plus
  one real OS-clipboard round trip that only proves the classifier reads back
  what was set, not the WM_CLIPBOARDUPDATE capture path).
- The "Office Clipboard Ring" feature some old gadgets integrate with is a
  discontinued IE9/Office feature; out of scope on purpose.
- Battery: the dev machine is a desktop with no battery, so `CallNtPowerInformation`
  (the real data source) has never been exercised against real hardware - only
  against a fake provider (tests) and a fixed fake reading (`--shot --demo`).
  Presence detection, the graph, and the glyph are verified this way, not live.
  Windows reports no time-to-full while charging, so that estimate is computed
  here from the current charge rate and will be rough (or absent, on hardware
  that doesn't report a rate) rather than exact.
- Weather: icons animate idly (sun twinkle/slow rotation, drifting clouds,
  falling rain/snow, a strobing lightning bolt) on a dedicated redraw-only
  timer (120ms, no extra sampling) so the motion stays smooth regardless of
  the main update interval - it only runs while a Weather panel is actually
  enabled. "Cloudy" and "overcast" share one icon/label, since Open-Meteo's
  weather codes don't distinguish them. Severe-weather alerts are US-only
  (see Network use). Device location is resolved once per click of "Use my
  current location," not re-resolved automatically - a desktop's location
  essentially never changes session to session. The real Open-Meteo /
  Zippopotam.us / NWS fetch path has been exercised live successfully
  (zip lookup -> geocode -> forecast -> alerts, end to end); the real
  Windows Geolocation permission prompt has not been.
- IIS: confirmed on a real IIS server (v0.7.0, per-site lines v0.8.0). The
  tests use a fake provider; the counter-reading code is also exercised
  against `\Processor(*)`. If the "Web Service" / "APP_POOL_WAS" counters
  can't be read, the panel says so and `glassy.log` records the PDH error
  code. Which sites appear (started only, or every configured site) is
  whatever IIS's own counters report.
- Hyper-V: the WMI VM list, states, uptime and host CPU are confirmed on a
  real host (v0.8.0). Per-VM CPU and memory for VMs whose names contain
  `(`, `)`, `#`, `/` or `\` could not be matched in v0.8.0 (performance counters
  rename those characters); fixed in v0.8.1 and confirmed on a real host.
  Memory comes from the "Hyper-V Dynamic Memory VM" counters, so a
  VM with static memory may show none. VM CPU is the average of the VM's
  own virtual processors (not a share of the host), so a VM with 4
  processors pegging one reads 25%. Failures are logged to `glassy.log`
  with their error codes.
- File shares: checked against real shares and SMB counters on the dev
  machine, which runs as admin - reading them as a standard user is
  unverified (if the counters can't be read, the panel says so and
  `glassy.log` records the PDH error code). Whether the panel appears is
  decided at startup: a machine that starts sharing its first folder needs
  a restart to show it; after that, new and removed shares appear within
  10 seconds. A share whose folder is on a volume it can't measure shows
  an empty disk bar.
- Check for updates: confirmed working end to end on a real server
  (0.9.0 to 0.10.0).
- Scheduled update checks and the Install now / Later / Skip prompt are
  covered by tests of the decision rules; the unattended install (no
  window, output to `update.log`) and the overnight window have not been
  run end to end on a real machine yet.
- AI usage: the percentages are whatever the tool last reported on this
  machine, so work done on another machine shows up here only once a tool
  runs here again (the age under each name says how old the numbers are).
  Codex's log format is not a documented interface and may change; Claude's
  numbers depend on a status line writing the cache file (see "Claude Code
  limits" above). Checked against real Codex logs and a real Claude cache
  on the dev machine.
- AI heatmap and Stats count "tokens" as fresh input plus output (cache
  reads are left out; Claude cache writes are counted). Codex and Claude
  count on different scales, so each heatmap square is shaded against that
  tool's own busiest day. Claude Code deletes transcripts older than 30
  days by default, so Claude's history starts at whatever is still on disk
  the first time GSG runs; from then on GSG keeps it. The personalities
  are simple rules over the last 7 days, for fun. In v0.10.0 the Stats
  flyout opened far from the widget; v0.10.1 places it beside the widget,
  toward the middle of its screen.

## License

[MIT](LICENSE).
