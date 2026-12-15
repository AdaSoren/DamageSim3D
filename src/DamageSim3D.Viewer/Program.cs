using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;
using DamageSim3D.Viewer;
using ImGuiNET;
using SDL3;

if (args.Contains("--smoke"))
    return Smoke.Run();
if (args.Contains("--gasbench"))
{
    Console.WriteLine(DamageSim3D.Core.GasFire.GasFireBenchmark.Header);
    var rows = DamageSim3D.Core.GasFire.GasFireBenchmark.RunAll(60, r => Console.WriteLine(DamageSim3D.Core.GasFire.GasFireBenchmark.Format(r)));
    return rows.All(r => r.Conservation == "exact") ? 0 : 3;
}

if (args.Contains("--materials-report"))
    return MaterialsCli.Run(args);

if (args.Contains("--planet") || args.Contains("--planet-screenshot") || args.Contains("--planet-screenshot3d"))
    return PlanetCli.Run(args);

int maxFrames = -1;
int fi = Array.IndexOf(args, "--frames");
if (fi >= 0 && fi + 1 < args.Length) maxFrames = int.Parse(args[fi + 1]);
string? screenshot = null;
int si = Array.IndexOf(args, "--screenshot");
if (si >= 0 && si + 1 < args.Length) { screenshot = args[si + 1]; if (maxFrames < 0) maxFrames = 90; }

if (!SDL.Init(SDL.InitFlags.Video))
{
    Console.Error.WriteLine($"SDL_Init failed: {SDL.GetError()}");
    return 1;
}
if (!SDL.CreateWindowAndRenderer("DamageSim3D — X-Ray Hit-Cam", 1600, 950, SDL.WindowFlags.Resizable | SDL.WindowFlags.HighPixelDensity,
        out nint window, out nint renderer))
{
    Console.Error.WriteLine($"Window/renderer creation failed: {SDL.GetError()}");
    SDL.Quit();
    return 1;
}
SDL.SetRenderVSync(renderer, 1);
SDL.StartTextInput(window);

var ctx = ImGui.CreateContext();
ImGui.SetCurrentContext(ctx);
unsafe { ImGui.GetIO().NativePtr->IniFilename = null; }
ImGui.StyleColorsDark();
var style = ImGui.GetStyle();
style.WindowRounding = 4f;
style.FrameRounding = 3f;
var backend = new ImGuiSdl3Backend(window, renderer);
var cliMaterials = MaterialsCli.FromArgs(args);
var app = new ViewerApp(cliMaterials ?? SampleData.Materials, printReport: cliMaterials != null);
if (screenshot != null)
{
    if (args.Contains("--classic-demo")) app.PrepareDemo();
    else app.PrepareGasDemo();
}
else app.Fire(1);

bool running = true;
int frame = 0;
var clock = Stopwatch.StartNew();
double last = 0;
while (running)
{
    while (SDL.PollEvent(out SDL.Event e))
    {
        var t = (SDL.EventType)e.Type;
        if (t == SDL.EventType.Quit || t == SDL.EventType.WindowCloseRequested) running = false;
        backend.ProcessEvent(e);
    }
    double now = clock.Elapsed.TotalSeconds;
    float dt = (float)Math.Clamp(now - last, 0.0, 0.1);
    last = now;

    backend.NewFrame();
    ImGui.NewFrame();
    app.Frame(dt);
    ImGui.Render();

    SDL.SetRenderDrawColor(renderer, 10, 12, 18, 255);
    SDL.RenderClear(renderer);
    backend.Render(ImGui.GetDrawData());
    if (screenshot != null && frame == maxFrames - 1)
    {
        nint surf = SDL.RenderReadPixels(renderer, null);
        if (surf != 0 && SDL.SaveBMP(surf, screenshot)) Console.WriteLine($"Saved screenshot to {screenshot}");
        else Console.Error.WriteLine($"Screenshot failed: {SDL.GetError()}");
        if (surf != 0) SDL.DestroySurface(surf);
    }
    SDL.RenderPresent(renderer);

    frame++;
    if (maxFrames > 0 && frame >= maxFrames) running = false;
}

Console.WriteLine($"Viewer closed after {frame} frames; {app.State.ShotsFired} shots fired at {app.Ship.Spec.Name}.");
backend.Dispose();
ImGui.DestroyContext(ctx);
SDL.DestroyRenderer(renderer);
SDL.DestroyWindow(window);
SDL.Quit();
return 0;

/// <summary>Headless check: every preset × every warhead, prints a table, fails on anything implausible.</summary>
internal static class Smoke
{
    public static int Run()
    {
        var solver = new BallisticSolver3D();
        int failures = 0;
        // JIT warm-up so the µs column reflects steady-state solve cost.
        var warmShip = ShipLayout3DBuilder.Build(ShipPresets.Xerxes(), SampleData.Materials);
        var warmState = new ShipDamageState(warmShip);
        for (int i = 0; i < 300; i++)
            solver.Fire(warmShip, warmState, new ShotRequest(WeaponPresets.All[i % WeaponPresets.All.Count], i * 37f, (i % 9) * 5f - 20f, Vector3.Zero, (ulong)i));
        Console.WriteLine($"{"Ship",-28} {"Warhead",-34} {"Verdict",-16} {"Angle",6} {"Nom",5} {"LOS",5} {"Spall",5} {"Burst",5} {"Mods",4} {"µs",7}");
        foreach (var spec in ShipPresets.All)
        {
            var ship = ShipLayout3DBuilder.Build(spec, SampleData.Materials);
            foreach (var p in WeaponPresets.All)
            {
                var state = new ShipDamageState(ship);
                var r = solver.Fire(ship, state, new ShotRequest(p, 75f, 10f, Vector3.Zero, 42));
                var f = r.FirstImpact;
                Console.WriteLine($"{spec.Name,-28} {p.Name,-34} {r.Verdict,-16} {f?.AngleDeg ?? 0,6:F1} {f?.NominalMm ?? 0,5:F0} {f?.EffectiveMm ?? 0,5:F0} " +
                                  $"{r.SpallFragmentCount,5} {r.BurstFragmentCount,5} {r.DamagedModules.Count(),4} {r.SolveMicroseconds,7:F1}");
                if (r.Verdict == ShotVerdict.Miss) failures++;
            }
        }
        // Adaptive gas / fire: every preset x warhead at the fuel tank, 3 s of simulated time, exact ledger required.
        Console.WriteLine();
        Console.WriteLine($"{"Ship",-28} {"Warhead",-8} {"Holes",5} {"FineBlk",7} {"Cones",5} {"Burning",7} {"Vent kg",8} {"µs/step",8} Ledger");
        foreach (var spec in ShipPresets.All)
        {
            var ship = ShipLayout3DBuilder.Build(spec, SampleData.Materials);
            foreach (var p in WeaponPresets.All)
            {
                var session = new DamageSim3D.Core.GasFire.DamageSession(ship);
                session.Fire(DamageSim3D.Core.GasFire.GasFireBenchmark.FuelTankShot(ship, p));
                var g = session.Gas!;
                int peakFine = 0, peakCones = 0, peakBurn = 0;
                for (int i = 0; i < 150; i++)
                {
                    session.Step();
                    peakFine = Math.Max(peakFine, g.Stats.ActiveFineBlocks);
                    peakCones = Math.Max(peakCones, g.Stats.Plumes);
                    peakBurn = Math.Max(peakBurn, g.Stats.BurningCells);
                }
                string ledger = g.CheckConservation();
                double us = g.Stats.Steps > 0 ? g.Stats.TotalStepMicroseconds / g.Stats.Steps : 0;
                Console.WriteLine($"{spec.Name,-28} {p.Warhead,-8} {g.Holes.Count,5} {peakFine,7} {peakCones,5} {peakBurn,7} " +
                                  $"{DamageSim3D.Core.GasFire.GasUnits.ToKg(g.Ledger.VentedTotal),8:F1} {us,8:F0} {(ledger.Length == 0 ? "exact" : ledger)}");
                if (ledger.Length > 0 || peakFine > g.Config.MaxActiveFineBlocks) failures++;
            }
        }
        Console.WriteLine(failures == 0 ? "SMOKE OK" : $"SMOKE FAILED ({failures} failures)");
        return failures == 0 ? 0 : 2;
    }
}

/// <summary>
/// The viewer's sample materials (DamageSim3D.Core ships none): Data/materials.json beside the viewer binary (source:
/// src/DamageSim3D.Viewer/Data/materials.json). It has entries for every legacy enum key used by the sample ships and
/// weapons, plus the default bulkhead and projectile keys.
/// </summary>
internal static class SampleData
{
    public static string MaterialsPath => Path.Combine(AppContext.BaseDirectory, "Data", "materials.json");

    private static readonly Lazy<MaterialDatabase> Lazy = new(() => MaterialDatabase.Load(MaterialsPath));

    /// <summary>The sample materials file, loaded once.</summary>
    public static MaterialDatabase Materials => Lazy.Value;
}

/// <summary>
/// Materials file options:
///   --materials PATH          resolve the preset ships through the sample materials file with PATH (a .json file or a folder of
///                             them, sorted by file name) laid over it; prints which entry each material used and every fallback
///   --materials-report [--materials PATH]   headless: prints the database, the preset ships' report and a ship built only
///                             from caller materials (ceramic and plastic have no entry: shown as fallbacks), then exits
/// </summary>
internal static class MaterialsCli
{
    public static MaterialDatabase? FromArgs(string[] args)
    {
        int i = Array.IndexOf(args, "--materials");
        if (i < 0 || i + 1 >= args.Length) return null;
        string path = args[i + 1];
        var log = (MaterialLogMessage m) => Console.WriteLine("materials: " + m);
        var mod = Directory.Exists(path) ? MaterialDatabase.LoadDirectory(path) : MaterialDatabase.Load(path);
        return SampleData.Materials.Overlay(mod).WithLog(m => { if (m.Level == MaterialLogLevel.Warning) log(m); });
    }

    public static void PrintReport(MaterialDatabase db, IEnumerable<ShipModel> ships)
    {
        Console.WriteLine($"Materials: {db}");
        foreach (var ship in ships)
        {
            Console.WriteLine($"  {ship.Spec.Name}:");
            foreach (var line in ship.MaterialReport.Lines()) Console.WriteLine("    " + line);
            int n = ship.MaterialReport.Fallbacks.Count;
            Console.WriteLine(n == 0 ? "    no fallbacks" : $"    {n} FALLBACK(S) to the profile derivation");
        }
    }

    public static int Run(string[] args)
    {
        var db = FromArgs(args) ?? SampleData.Materials;
        foreach (var e in db.Entries) Console.WriteLine($"entry {e.Id,-18} aliases [{string.Join(", ", e.Aliases)}] from {string.Join(" + ", e.Files)}");
        PrintReport(db, ShipPresets.All.Select(s => ShipLayout3DBuilder.Build(s, db)));
        var x = ShipPresets.Xerxes();
        var table = new Dictionary<string, MaterialSpec>
        {
            ["armor:stainless-steel"] = new("armor:stainless-steel", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6),
            ["ceramic"] = new("ceramic", 3950, 880, 30, 2345, 300e6, 300e6, 1400),
            ["plastic"] = new("plastic", 1175, 1500, 0.2, 430, 50e6, 65e6, 20, 0.05),
            ["steel"] = new("steel", 7850, 486, 50, 1723, 250e6, 400e6, 116),
        };
        var demo = x with
        {
            Name = "Caller-material demo",
            Armour = ArmourSpec.Uniform(ZoneArmour.Layered(ArmourLayer.Ref("ceramic", 15f), ArmourLayer.Ref("armor:stainless-steel", 40f, 0.2f))),
            Components = x.Components.Select(c => c with { MaterialKey = c.Category == ComponentCategory.Bridge ? "plastic" : "steel" }).ToList(),
            BulkheadMaterialKey = "steel",
            Materials = table,
        };
        var ship = ShipLayout3DBuilder.Build(demo, db);
        PrintReport(db, new[] { ship });
        var round = new ProjectileSpec("30 mm W AP", WarheadType.AP, 30f, 1.2f, 1500f) { MaterialKey = "tungsten" };
        var r = new BallisticSolver3D().Fire(ship, new ShipDamageState(ship), new ShotRequest(round, 90f, 0f, Vector3.Zero, 1));
        Console.WriteLine($"  shot: {r.Verdict}, projectile material hash {r.ProjectileMaterialHash:X16}");
        Console.WriteLine($"  after the shot: {ship.MaterialReport.Uses.Last()}");
        return 0;
    }
}

/// <summary>
/// Headless whole-planet impact runs. Examples:
///   --planet [--preset coarse|medium|fine] [--threads N] [--angle deg] [--slope deg] [--lag N] [--print s] [--history]
///   --planet --all                       every preset, one after another, then a markdown table
///   --planet --determinism [--steps N]   short medium run at 1 and 6 threads, compares state hashes
///   --set Field=Value                    override any PlanetConfig field (repeatable)
///   --planet-screenshot out.png [--preset X]   cross-section when the crater froze (top) and after the settle (bottom)
///   --planet-screenshot3d out.png [--preset X] CPU ray-cast 3D views: out-cutaway.png (at the freeze), out-settled.png,
///                                              out-earth.png (whole Earth, impact site marked) [--width N]
///   --colonies sample|file.json          assess colonies after the run: prints a table per colony, and with
///                                        --planet-screenshot3d marks them (coloured by damage) on the settled cut-away
///                                        and the whole-Earth view. JSON format: see ColonyFile in the core library.
/// </summary>
internal static class PlanetCli
{
    public static int Run(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        double Num(string s) => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        DamageSim3D.Core.Planet.PlanetConfig Make(string preset)
        {
            var c = args.Contains("--quick") ? DamageSim3D.Core.Planet.PlanetConfig.Quick() : DamageSim3D.Core.Planet.PlanetConfig.Preset(preset);
            if (Arg("--simtime") is { } st) c.MaxSimSeconds = Num(st);
            if (Arg("--threads") is { } th) c.Threads = int.Parse(th);
            if (Arg("--lag") is { } lg) c.TopologyLag = int.Parse(lg);
            if (Arg("--slope") is { } sl) c.SettleSlopeDeg = Num(sl);
            if (Arg("--angle") is { } an) { c.ImpactAngleDeg = Num(an); c.Name += $"@{an}°"; }
            if (Arg("--colonies") is { } col)
            {
                if (col == "sample") c.Colonies = DamageSim3D.Core.Planet.ColonyPresets.Sample();
                else (c.Colonies, c.ImpactLatitudeDeg, c.ImpactLongitudeDeg) = DamageSim3D.Core.Planet.ColonyFile.Load(col);
            }
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] != "--set") continue;
                var kv = args[i + 1].Split('=', 2);
                var f = typeof(DamageSim3D.Core.Planet.PlanetConfig).GetField(kv[0]) ?? throw new ArgumentException($"no PlanetConfig field '{kv[0]}'");
                f.SetValue(c, Convert.ChangeType(kv[1], f.FieldType, System.Globalization.CultureInfo.InvariantCulture));
                Console.WriteLine($"set {kv[0]} = {kv[1]}");
            }
            return c;
        }
        double every = Arg("--print") is { } pe ? Num(pe) : 5;

        if (args.Contains("--determinism"))
        {
            int steps = Arg("--steps") is { } sp ? int.Parse(sp) : 60;
            var cfg = Make(Arg("--preset") ?? "medium");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (h1, h6, same) = DamageSim3D.Core.Planet.PlanetBenchmark.Determinism(cfg, steps);
            Console.WriteLine($"determinism [{cfg.Name}, {steps} steps]: 1 thread {h1}, {cfg.EffectiveThreads} threads {h6} -> {(same ? "IDENTICAL" : "DIFFERENT")} ({sw.Elapsed.TotalSeconds:F1} s)");
            return same ? 0 : 4;
        }

        string? shot = Arg("--planet-screenshot");
        string? shot3d = Arg("--planet-screenshot3d");
        int width3d = Arg("--width") is { } wd ? int.Parse(wd) : 1440;
        var presets = args.Contains("--all") ? DamageSim3D.Core.Planet.PlanetConfig.PresetNames : [Arg("--preset") ?? "medium"];
        var results = new List<DamageSim3D.Core.Planet.PlanetRunResult>();
        foreach (var name in presets)
        {
            var cfg = Make(name);
            DamageSim3D.Core.Planet.PlanetImage.Panel? frozen = null, frozen3d = null;
            string Name3d(string kind) => Path.ChangeExtension(shot3d!, null) + (presets.Length > 1 ? "-" + name : "") + "-" + kind + ".png";
            DamageSim3D.Core.Planet.PlanetRender3D.Options Opt3d(string title) => new()
            {
                Width = width3d, Height = width3d * 2 / 3, Threads = cfg.EffectiveThreads, Title = title,
            };
            var r = DamageSim3D.Core.Planet.PlanetBenchmark.Run(cfg, Console.WriteLine, every,
                shot != null || shot3d != null ? sim =>
                {
                    if (shot != null) frozen = DamageSim3D.Core.Planet.PlanetImage.CrossSection(sim);
                    if (shot3d != null)
                    {
                        var sw3 = System.Diagnostics.Stopwatch.StartNew();
                        frozen3d = DamageSim3D.Core.Planet.PlanetRender3D.Cutaway(sim, Opt3d(
                            $"END OF EXCAVATION, T = {sim.Time:F1} S ({cfg.Name.ToUpperInvariant()}): CRATER AND EJECTA CURTAIN, {sim.FlyingCount} PARCELS IN FLIGHT"));
                        Console.WriteLine($"3D cut-away rendered in {sw3.Elapsed.TotalSeconds:F1} s");
                    }
                } : null);
            results.Add(r);
            if (args.Contains("--negheat"))
                foreach (var line in r.Sim.NegativeHeatReport()) Console.WriteLine(line);
            if (args.Contains("--history"))
                foreach (var line in DamageSim3D.Core.Planet.PlanetBenchmark.HistoryTable(r.Sim)) Console.WriteLine(line);
            if (r.Sim.ColonyReports.Count > 0)
            {
                var ctx = r.Sim.ColonyContext();
                var fit = r.Sim.EjectaFit();
                Console.WriteLine();
                Console.WriteLine($"COLONIES ({r.Sim.ColonyReports.Count}, assessed in {r.Sim.ColonyEvaluationMs:F2} ms): impact {ctx.Effects.EnergyMt:N0} Mt, crater destroys everything within {ctx.CraterRadiusM / 1000:F2} km " +
                                  $"(rim zone to {DamageSim3D.Core.Planet.ImpactEffectConstants.RimZoneFactor * ctx.CraterRadiusM / 1000:F2} km); {ctx.Source}; " +
                                  $"solid ejecta beyond the rim {fit.SimSolidVolumeBeyondRimM3 / 1e9:F2} km³ (ejecta law A = {ctx.Effects.EjectaAmplitudeM4:E2} m⁴, Collins would give {fit.CollinsAmplitudeM4:E2})");
                foreach (var line in DamageSim3D.Core.Planet.ColonyDamageModel.Table(r.Sim.ColonyReports)) Console.WriteLine(line);
                foreach (var cr in r.Sim.ColonyReports) Console.WriteLine($"  {cr.Name}: destroyed by kind: {DamageSim3D.Core.Planet.ColonyDamageModel.ByKind(cr)}");
            }
            if (shot != null && frozen != null)
            {
                string path = presets.Length > 1 ? Path.ChangeExtension(shot, null) + "-" + name + Path.GetExtension(shot) : shot;
                DamageSim3D.Core.Planet.PlanetImage.SavePng(path, frozen, DamageSim3D.Core.Planet.PlanetImage.CrossSection(r.Sim));
                Console.WriteLine($"Saved cross-section to {path}");
            }
            if (shot3d != null && frozen3d != null)
            {
                var sw3 = System.Diagnostics.Stopwatch.StartNew();
                DamageSim3D.Core.Planet.PlanetImage.SavePng(Name3d("cutaway"), frozen3d);
                var f = r.Sim.FinalCrater;
                var settledOpt = Opt3d($"AFTER SETTLING ({cfg.Name.ToUpperInvariant()}): FINAL CRATER {f.DiameterKm:F0} KM ACROSS, {f.DepthM / 1000:F1} KM DEEP; ALL EJECTA LANDED");
                var colonyReports = r.Sim.ColonyReports.Count > 0 ? r.Sim.ColonyReports : null;
                settledOpt.Colonies = colonyReports;
                DamageSim3D.Core.Planet.PlanetImage.SavePng(Name3d("settled"), DamageSim3D.Core.Planet.PlanetRender3D.Cutaway(r.Sim, settledOpt));
                DamageSim3D.Core.Planet.PlanetImage.SavePng(Name3d("earth"), DamageSim3D.Core.Planet.PlanetRender3D.Earth(r.Sim, width3d, width3d * 3 / 4, cfg.EffectiveThreads, colonyReports));
                Console.WriteLine($"Saved 3D views to {Name3d("cutaway")}, {Name3d("settled")}, {Name3d("earth")} ({sw3.Elapsed.TotalSeconds:F1} s)");
            }
            Console.WriteLine();
            GC.Collect();
        }
        Console.WriteLine(DamageSim3D.Core.Planet.PlanetBenchmark.TableHeader);
        foreach (var r in results) Console.WriteLine(DamageSim3D.Core.Planet.PlanetBenchmark.TableRow(r));
        return results.All(r => r.Ledger.Length == 0) ? 0 : 3;
    }
}
