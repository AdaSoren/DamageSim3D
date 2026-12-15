using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;
using ImGuiNET;

namespace DamageSim3D.Viewer;

/// <summary>Viewer state + ImGui panels. Independent of SDL (it only draws into ImGui).</summary>
public sealed class ViewerApp
{
    private const float LeftW = 370f, RightW = 430f;

    private readonly IReadOnlyList<ShipSpec> _specs = ShipPresets.All;
    private readonly ShipModel[] _ships;
    private int _shipIdx;
    private ShipDamageState _state;
    private readonly BallisticSolver3D _solver = new();
    private readonly OrbitCamera _cam = new();
    private readonly XRayRenderer _renderer = new();
    private readonly XRayOptions _opt = new();

    // weapon
    private int _weaponIdx;
    private ProjectileSpec _proj = WeaponPresets.All[0];

    // aim
    private float _az = 90f, _el = 5f, _aimX, _aimY, _aimZ, _spread = 3f;
    private ulong _seed = 1;
    private int _batchShotCounter;

    // replay
    private List<HitReplay3D> _batch = new();
    private int _selected;
    private float _playTime;
    private bool _playing;
    private float _speed = 1f;
    private bool _followImpact;
    private readonly List<string> _log = new();

    // adaptive gas / fire
    private bool _adaptive = true;
    private GasFireSim _gas = null!;
    private bool _gasPlaying = true;
    private float _gasSpeed = 1f;
    private double _gasAccum;
    private readonly GasFireRenderer _gasRenderer = new();
    private readonly GasFireViewOptions _gasOpt = new();
    private bool _compactPanels;
    private readonly double[] _stepHistory = new double[120];
    private int _stepHistIdx;

    public ShipModel Ship => _ships[_shipIdx];
    public ShipDamageState State => _state;
    public IReadOnlyList<HitReplay3D> LastBatch => _batch;
    public GasFireSim Gas => _gas;

    public ViewerApp(MaterialDatabase materials, bool printReport = false)
    {
        // The ships resolve through the sample materials file (with --materials: plus the given file / folder, and the report
        // of which entry each material used and every fallback is printed so fallbacks are never silent).
        _ships = _specs.Select(s => ShipLayout3DBuilder.Build(s, materials)).ToArray();
        if (printReport) MaterialsCli.PrintReport(materials, _ships);
        _state = new ShipDamageState(Ship);
        _gas = new GasFireSim(Ship);
        // JIT warm-up on throwaway states so the first displayed solve time is representative.
        foreach (var ship in _ships)
        {
            var scratch = new ShipDamageState(ship);
            for (int i = 0; i < WeaponPresets.All.Count * 4; i++)
                _solver.Fire(ship, scratch, new ShotRequest(WeaponPresets.All[i % WeaponPresets.All.Count], i * 37f, (i % 7) * 6f - 18f, Vector3.Zero, (ulong)i));
        }
        // Gas / fire JIT warm-up (throwaway session) so the first displayed step cost is representative.
        var warmGas = new DamageSession(_ships[0]);
        warmGas.Fire(GasFireBenchmark.FuelTankShot(_ships[0], WeaponPresets.Aphe));
        warmGas.Advance(0.5);
        ResetCamera();
    }

    private void ResetCamera()
    {
        _cam.Target = Vector3.Zero;
        _cam.Distance = Ship.Spec.LengthM * 1.35f;
        _cam.SetView(135f, 25f);
    }

    private void SelectShip(int i)
    {
        _shipIdx = i;
        _state = new ShipDamageState(Ship);
        _gas = new GasFireSim(Ship);
        _batch.Clear();
        _aimX = _aimY = _aimZ = 0f;
        ResetCamera();
        _log.Insert(0, $"Loaded {Ship.Spec.Name}");
    }

    private ShotRequest CurrentAim() => new(_proj, _az, _el, new Vector3(_aimX, _aimY, _aimZ), _seed);

    /// <summary>Fires <paramref name="count"/> shots (scattered by the spread setting when count &gt; 1); damage accumulates.</summary>
    public void Fire(int count, bool randomSalvo = false)
    {
        _batch = new List<HitReplay3D>();
        var rng = new DetRng(_seed * 7919UL + 17UL);
        var s = Ship.Spec;
        for (int i = 0; i < count; i++)
        {
            float az = _az, el = _el;
            var aim = new Vector3(_aimX, _aimY, _aimZ);
            if (randomSalvo)
            {
                az = rng.Range(0f, 360f);
                el = rng.Range(-30f, 40f);
                aim = new Vector3(rng.Range(-s.LengthM * 0.42f, s.LengthM * 0.42f), rng.Range(-s.BeamM * 0.25f, s.BeamM * 0.25f), rng.Range(-s.HeightM * 0.3f, s.HeightM * 0.3f));
            }
            else if (count > 1)
            {
                aim += new Vector3(rng.Range(-_spread, _spread), rng.Range(-_spread, _spread) * 0.3f, rng.Range(-_spread, _spread) * 0.5f);
            }
            var shot = new ShotRequest(_proj, az, el, aim, _seed++);
            _solver.RecordBreaches = _adaptive;
            var r = _solver.Fire(Ship, _state, shot);
            if (_adaptive) _gas.ApplyShot(r, _state);
            _batch.Add(r);
            _batchShotCounter++;
            _log.Insert(0, $"#{_batchShotCounter} {_proj.Warhead} -> {r.Verdict} ({r.SolveMicroseconds:F0} µs)");
        }
        if (_log.Count > 200) _log.RemoveRange(200, _log.Count - 200);
        _selected = _batch.Count - 1;
        _playTime = 0f;
        _playing = true;
        if (_followImpact) FollowImpact();
    }

    private void FollowImpact()
    {
        var fi = _batch.Count > 0 ? _batch[Math.Clamp(_selected, 0, _batch.Count - 1)].FirstImpact : null;
        if (fi == null) return;
        _cam.Target = fi.Position;
        _cam.Distance = MathF.Max(8f, Ship.Spec.BeamM * 1.6f);
        var d = _batch[_selected].Direction;
        // Look along the shell path from behind and above the impact.
        float yaw = MathF.Atan2(-d.Y, -d.X) * 180f / MathF.PI;
        _cam.SetView(yaw + 25f, 25f);
    }

    /// <summary>Screenshot / demo state: an APHE shot into the Xerxes broadside, paused mid-burst.</summary>
    public void PrepareDemo()
    {
        _weaponIdx = 2;
        _proj = WeaponPresets.All[_weaponIdx];
        _az = 70f; _el = 12f; _aimX = -4f;
        Fire(1);
        _playTime = BatchDuration * 0.9f;
        _playing = false;
    }

    /// <summary>Runs gas / fire steps for <paramref name="seconds"/> of simulated time (at most 60 steps per frame).</summary>
    public void AdvanceGas(double seconds)
    {
        _gasAccum += seconds;
        double dt = _gas.Config.Dt;
        int n = 0;
        while (_gasAccum >= dt && n < 60)
        {
            _gas.Step(_state);
            _gasAccum -= dt;
            n++;
            if (_gas.Stats.LastStepMicroseconds > 0)
            {
                _stepHistory[_stepHistIdx] = _gas.Stats.LastStepMicroseconds;
                _stepHistIdx = (_stepHistIdx + 1) % _stepHistory.Length;
            }
        }
        if (n == 60) _gasAccum = 0;
    }

    private void DrawGasPanel()
    {
        if (!ImGui.CollapsingHeader("Gas & Fire (adaptive)", ImGuiTreeNodeFlags.DefaultOpen)) return;
        if (ImGui.Checkbox("Adaptive gas/fire sim", ref _adaptive))
        {
            _gas = new GasFireSim(Ship);
            _log.Insert(0, _adaptive ? "Adaptive gas/fire ON (fresh atmosphere)" : "Adaptive gas/fire OFF (classic fire events)");
        }
        if (!_adaptive)
        {
            ImGui.TextDisabled("Classic model: fuel fires are one-shot events.");
            return;
        }
        if (ImGui.Button(_gasPlaying ? "Pause sim" : "Play sim", new Vector2(80, 0))) _gasPlaying = !_gasPlaying;
        ImGui.SameLine();
        if (ImGui.Button("Step", new Vector2(45, 0))) { _gasPlaying = false; _gas.Step(_state); }
        ImGui.SameLine();
        if (ImGui.Button("+1 s", new Vector2(45, 0))) { _gasPlaying = false; for (int i = 0; i < 50; i++) _gas.Step(_state); }
        ImGui.SameLine();
        if (ImGui.Button("Run to settle", new Vector2(100, 0)))
        {
            int n = _gas.RunUntilSettled(120, _state);
            _log.Insert(0, $"Gas sim: {n} steps to settle (t = {_gas.Time:F1} s)");
        }
        ImGui.SetNextItemWidth(200);
        ImGui.SliderFloat("Sim speed", ref _gasSpeed, 0.05f, 10f, "%.2fx", ImGuiSliderFlags.Logarithmic);

        var st = _gas.Stats;
        var l = _gas.Ledger;
        double avgUs = st.Steps > 0 ? st.TotalStepMicroseconds / st.Steps : 0;
        ImGui.Text($"Sim time {_gas.Time:F2} s   steps {st.Steps}   {(_gas.IsSettled ? "settled" : "ACTIVE")}");
        ImGui.Text($"Fine blocks {st.ActiveFineBlocks} / {_gas.Config.MaxActiveFineBlocks}  (cells {st.PatchCells}, plume {st.PlumeCells})");
        ImGui.Text($"Peak {st.PeakActiveFineBlocks}   patches {st.Patches}   cones {st.Plumes}   holes {st.ActiveHoles}/{st.Holes}");
        ImGui.Text($"Step cost {st.LastStepMicroseconds:F0} µs (avg {avgUs:F0}, max {st.MaxStepMicroseconds:F0})");
        var hist = _stepHistory.Select(v => (float)v).ToArray();
        ImGui.PlotLines("##steps", ref hist[0], hist.Length, _stepHistIdx, "step µs", 0f, MathF.Max(500f, hist.Max()), new Vector2(-1, 36));
        ImGui.Text($"Vented {GasUnits.ToKg(l.VentedGas):F1} kg gas, {GasUnits.ToKg(l.VentedFuel):F1} kg fuel");
        ImGui.TextColored(st.BurningCells > 0 ? new Vector4(1f, 0.6f, 0.2f, 1f) : new Vector4(0.7f, 0.7f, 0.7f, 1f),
            $"Burning cells {st.BurningCells}   burned {GasUnits.ToKg(l.BurnedFuel):F2} kg fuel");
        ImGui.Text($"Fire damage {st.FireDamageHp:F1} HP   starved {st.Starved}  blown {st.BlownOut}");
        string cons = _gas.CheckConservation();
        ImGui.TextColored(cons.Length == 0 ? new Vector4(0.4f, 1f, 0.4f, 1f) : new Vector4(1f, 0.3f, 0.3f, 1f),
            cons.Length == 0 ? "Mass ledger: exact (in = held + vented + burned)" : $"Mass ledger: {cons}");
        ImGui.Checkbox("Gas cells", ref _gasOpt.ShowGasCells); ImGui.SameLine();
        ImGui.Checkbox("Fire", ref _gasOpt.ShowFire); ImGui.SameLine();
        ImGui.Checkbox("Vent cones", ref _gasOpt.ShowPlumes);
        ImGui.Checkbox("Slow leaks", ref _gasOpt.ShowCoarseVents); ImGui.SameLine();
        ImGui.Checkbox("Pressure labels", ref _gasOpt.ShowPressureLabels); ImGui.SameLine();
        ImGui.Checkbox("Quiet cells", ref _gasOpt.ShowQuietCells);
        ImGui.SliderFloat("Cell alpha", ref _gasOpt.CellAlpha, 0.05f, 1f);
        ImGui.TextDisabled("blue = low p, cyan = 1 atm, white = high p / fast;");
        ImGui.TextDisabled("orange = fire, yellow-green = fuel spray");
        if (ImGui.TreeNode("Gas/fire events"))
        {
            var ev = _gas.Events;
            for (int i = ev.Count - 1; i >= Math.Max(0, ev.Count - 14); i--)
                ImGui.TextUnformatted($"{ev[i].Time,6:F2}s {ev[i].Note}");
            ImGui.TreePop();
        }
    }

    /// <summary>Screenshot scene: APHE into the Xerxes' fuel tank, gas sim advanced until the vents and fire are well developed.</summary>
    public void PrepareGasDemo()
    {
        _weaponIdx = 2;
        _proj = WeaponPresets.All[_weaponIdx];
        var tank = Ship.Modules.First(m => m.Category == ComponentCategory.FuelTank);
        var c = tank.Box.Center;
        _az = c.Y >= 0 ? 90f : 270f; _el = 5f; _aimX = c.X; _aimY = c.Y; _aimZ = c.Z;
        _seed = 42;
        Fire(1);
        _playTime = BatchDuration;
        _playing = false;
        for (int i = 0; i < 12; i++) _gas.Step(_state);
        _gasPlaying = false;
        _opt.ShowCallouts = false;
        _opt.ModuleAlpha = 0.35f;
        _compactPanels = true;
        _cam.Target = new Vector3(c.X, c.Y * 0.6f, c.Z);
        _cam.Distance = MathF.Max(14f, Ship.Spec.BeamM * 2.2f);
        _cam.SetView(c.Y >= 0 ? 70f : 290f, 30f);
    }

    private float BatchDuration => _batch.Count == 0 ? 0f : _batch.Max(b => b.Duration);

    public void Frame(float dt)
    {
        var io = ImGui.GetIO();
        var display = io.DisplaySize;
        var vpMin = new Vector2(LeftW, 0);
        var vpSize = new Vector2(MathF.Max(display.X - LeftW - RightW, 50f), display.Y);

        // ---- camera input over the viewport ----
        var mouse = io.MousePos;
        bool overViewport = mouse.X >= vpMin.X && mouse.X <= vpMin.X + vpSize.X && mouse.Y >= 0 && mouse.Y <= vpSize.Y;
        if (!io.WantCaptureMouse && overViewport)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) _cam.Orbit(io.MouseDelta.X, io.MouseDelta.Y);
            if (ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle)) _cam.Pan(io.MouseDelta.X, io.MouseDelta.Y);
            if (io.MouseWheel != 0) _cam.Zoom(io.MouseWheel);
        }
        if (!io.WantCaptureKeyboard)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Space)) _playing = !_playing;
        }

        // ---- playback ----
        float dur = BatchDuration;
        if (_playing && dur > 0f)
        {
            // At 1x the whole shot plays out over ~4 s of wall time (heavy slow-motion of a few-millisecond event).
            _playTime += dt * _speed * dur / 4f;
            if (_playTime >= dur) { _playTime = dur; _playing = false; }
        }

        // ---- adaptive gas / fire time (simulated seconds, independent of the hit-cam's slow motion) ----
        if (_adaptive && _gasPlaying) AdvanceGas(dt * _gasSpeed);

        _cam.Update(vpMin, vpSize);
        var dl = ImGui.GetBackgroundDrawList();
        dl.AddRectFilledMultiColor(vpMin, vpMin + vpSize, XRayRenderer.Rgba(0.06f, 0.07f, 0.10f, 1f), XRayRenderer.Rgba(0.06f, 0.07f, 0.10f, 1f),
            XRayRenderer.Rgba(0.02f, 0.02f, 0.04f, 1f), XRayRenderer.Rgba(0.02f, 0.02f, 0.04f, 1f));
        dl.PushClipRect(vpMin, vpMin + vpSize, true);
        _renderer.Draw(dl, _cam, Ship, _state, _batch, _playTime, MathF.Max(dur * 0.15f, 1e-5f), _opt, _opt.ShowAimPreview ? CurrentAim() : null);
        if (_adaptive) _gasRenderer.Draw(dl, _cam, _gas, _gasOpt);
        DrawAxesGizmo(dl, vpMin + new Vector2(50, 75));
        dl.AddText(vpMin + new Vector2(12, 10), XRayRenderer.Rgba(0.8f, 0.9f, 1f, 0.9f),
            $"{Ship.Spec.Name}   |   {_proj.Name}   |   shots fired: {_state.ShotsFired}");
        dl.PopClipRect();

        DrawControls(display);
        DrawBreakdown(display);
        DrawPlaybackBar(vpMin, vpSize, dur);
    }

    private void DrawAxesGizmo(ImDrawListPtr dl, Vector2 at)
    {
        var axes = new[] { (Vector3.UnitX, "Bow", XRayRenderer.Rgba(1f, 0.4f, 0.4f, 1f)), (Vector3.UnitY, "Port", XRayRenderer.Rgba(0.4f, 1f, 0.4f, 1f)), (Vector3.UnitZ, "Up", XRayRenderer.Rgba(0.4f, 0.6f, 1f, 1f)) };
        var r = _cam.Right; var u = _cam.Up;
        foreach (var (ax, name, col) in axes)
        {
            var end = at + new Vector2(Vector3.Dot(ax, r), -Vector3.Dot(ax, u)) * 30f;
            dl.AddLine(at, end, col, 2f);
            dl.AddText(end + new Vector2(2, -6), col, name);
        }
    }

    // ------------------------------------------------------------------ left panel

    private void DrawControls(Vector2 display)
    {
        ImGui.SetNextWindowPos(Vector2.Zero, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(LeftW, display.Y), ImGuiCond.Always);
        ImGui.Begin("Controls", ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse);

        if (_compactPanels) ImGui.SetNextItemOpen(false, ImGuiCond.Once);
        if (ImGui.CollapsingHeader("Ship", ImGuiTreeNodeFlags.DefaultOpen))
        {
            int si = _shipIdx;
            string[] names = _specs.Select(s => s.Name).ToArray();
            if (ImGui.Combo("Preset", ref si, names, names.Length)) SelectShip(si);
            var s = Ship.Spec;
            ImGui.TextDisabled(s.ClassDescription);
            ImGui.Text($"Hull {s.LengthM:F0} x {s.BeamM:F1} x {s.HeightM:F1} m  (~{s.EstimatedTonnage:F0} t)");
            ImGui.Text($"{Ship.HullPlateCount} hull plates, {Ship.Plates.Count - Ship.HullPlateCount} bulkhead tris, {Ship.Modules.Count} modules");
            ImGui.Text($"BVH: {Ship.Bvh.NodeCount} nodes, depth {Ship.Bvh.Depth}");
            if (ImGui.BeginTable("armour", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg))
            {
                ImGui.TableSetupColumn("Zone"); ImGui.TableSetupColumn("Material"); ImGui.TableSetupColumn("mm (RHA)");
                ImGui.TableHeadersRow();
                foreach (var z in Enum.GetValues<ArmourZone>())
                {
                    var a = s.Armour[z];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.Text(z.ToString());
                    var zm = a.MaterialSpec?.Derived; // the built ship's spec has every zone resolved
                    ImGui.TableNextColumn(); ImGui.Text(a.IsLayered ? $"{a.Layers!.Count} layers" : zm?.Name ?? "?");
                    ImGui.TableNextColumn(); ImGui.Text($"{a.ThicknessMm:F0} ({a.ThicknessMm * (zm?.RhaFactor ?? 0f):F0})");
                }
                ImGui.EndTable();
            }
        }

        if (_compactPanels) ImGui.SetNextItemOpen(false, ImGuiCond.Once);
        if (ImGui.CollapsingHeader("Weapon / Warhead", ImGuiTreeNodeFlags.DefaultOpen))
        {
            string[] wn = { "Railgun AP", "Autocannon AP", "APHE", "HEAT", "HESH", "HE" };
            int wi = _weaponIdx;
            if (ImGui.Combo("Weapon", ref wi, wn, wn.Length)) { _weaponIdx = wi; _proj = WeaponPresets.All[wi]; }
            ImGui.TextDisabled(_proj.Name);
            float cal = _proj.CalibreMm, mass = _proj.MassKg, vel = _proj.VelocityMs, len = _proj.LengthCalibres;
            bool changed = false;
            changed |= ImGui.DragFloat("Calibre (mm)", ref cal, 0.5f, 5f, 400f, "%.1f");
            changed |= ImGui.DragFloat("Mass (kg)", ref mass, 0.05f, 0.01f, 200f, "%.2f");
            changed |= ImGui.DragFloat("Velocity (m/s)", ref vel, 10f, 100f, 12000f, "%.0f");
            changed |= ImGui.DragFloat("Length (cal)", ref len, 0.1f, 1f, 30f, "%.1f");
            int mat = (int)(_proj.Material ?? ProjectileMaterial.Steel); // unset: the database's default projectile key (sample: steel)
            changed |= ImGui.Combo("Material", ref mat, new[] { "Steel", "Tungsten", "Aluminium" }, 3);
            float ex = _proj.ExplosiveKg, fs = _proj.FuseSensitivityMm, fd = _proj.FuseDelayM, hp = _proj.HeatPenetrationMm, hs = _proj.HeshPenetrationMm;
            if (_proj.Warhead != WarheadType.AP) changed |= ImGui.DragFloat("Explosive (kg TNT)", ref ex, 0.01f, 0f, 50f, "%.2f");
            if (_proj.Warhead == WarheadType.APHE)
            {
                changed |= ImGui.DragFloat("Fuse sensitivity (mm)", ref fs, 0.5f, 0f, 200f, "%.0f");
                changed |= ImGui.DragFloat("Fuse delay (m)", ref fd, 0.05f, 0f, 10f, "%.2f");
            }
            if (_proj.Warhead == WarheadType.HEAT) changed |= ImGui.DragFloat("Jet penetration (mm)", ref hp, 2f, 0f, 1500f, "%.0f");
            if (_proj.Warhead == WarheadType.HESH) changed |= ImGui.DragFloat("HESH rating (mm)", ref hs, 1f, 0f, 400f, "%.0f");
            if (changed)
                _proj = _proj with
                {
                    CalibreMm = cal, MassKg = mass, VelocityMs = vel, LengthCalibres = len, Material = (ProjectileMaterial)mat,
                    ExplosiveKg = ex, FuseSensitivityMm = fs, FuseDelayM = fd, HeatPenetrationMm = hp, HeshPenetrationMm = hs,
                };
            if (_proj.IsKinetic) ImGui.Text($"Penetration @ muzzle: {Ship.ResolveProjectile(_proj).PenetrationAt(_proj.VelocityMs):F0} mm RHA");
            else if (_proj.Warhead == WarheadType.HEAT) ImGui.Text($"Jet: {_proj.HeatPenetrationMm:F0} mm RHA (velocity independent)");
            else if (_proj.Warhead == WarheadType.HESH) ImGui.Text($"Scabs plates up to {_proj.HeshPenetrationMm:F0} mm");
            else ImGui.Text($"Blast breaches up to {_proj.HeBlastPenetrationMm:F0} mm RHA");
            var (rmin, rmax) = _proj.RicochetWindow;
            ImGui.TextDisabled($"Ricochet window {rmin:F0}-{rmax:F0}°, KE {_proj.KineticEnergyJ(_proj.VelocityMs) / 1e6f:F2} MJ");
            if (ImGui.SmallButton("Reset weapon to preset")) _proj = WeaponPresets.All[_weaponIdx];
        }

        if (_compactPanels) ImGui.SetNextItemOpen(false, ImGuiCond.Once);
        if (ImGui.CollapsingHeader("Aim & Fire", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var s = Ship.Spec;
            ImGui.SliderFloat("Azimuth (°)", ref _az, 0f, 360f, "%.0f");
            ImGui.TextDisabled("  0 = from bow, 90 = port, 180 = stern, 270 = starboard");
            ImGui.SliderFloat("Elevation (°)", ref _el, -60f, 89f, "%.0f");
            ImGui.SliderFloat("Along hull X (m)", ref _aimX, -s.LengthM * 0.5f, s.LengthM * 0.5f, "%.1f");
            ImGui.SliderFloat("Vertical Z (m)", ref _aimZ, -s.HeightM * 0.5f, s.HeightM * 0.5f, "%.1f");
            ImGui.SliderFloat("Lateral Y (m)", ref _aimY, -s.BeamM * 0.5f, s.BeamM * 0.5f, "%.1f");
            ImGui.SliderFloat("Salvo spread (m)", ref _spread, 0f, 15f, "%.1f");
            ImGui.Text($"Next seed: {_seed}");
            if (ImGui.Button("Fire 1", new Vector2(80, 30))) Fire(1);
            ImGui.SameLine();
            if (ImGui.Button("Fire 10", new Vector2(80, 30))) Fire(10);
            ImGui.SameLine();
            if (ImGui.Button("Random salvo", new Vector2(110, 30))) Fire(10, randomSalvo: true);
            if (ImGui.Button("Reset Ship", new Vector2(120, 26)))
            {
                _state = new ShipDamageState(Ship);
                _gas = new GasFireSim(Ship);
                _batch.Clear();
                _log.Insert(0, "Ship repaired");
            }
        }

        DrawGasPanel();

        if (ImGui.CollapsingHeader("View", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.Button("Front")) { _followImpact = false; _cam.Target = Vector3.Zero; _cam.SetView(0f, 8f); }
            ImGui.SameLine(); if (ImGui.Button("Side")) { _followImpact = false; _cam.Target = Vector3.Zero; _cam.SetView(90f, 5f); }
            ImGui.SameLine(); if (ImGui.Button("Top")) { _followImpact = false; _cam.Target = Vector3.Zero; _cam.SetView(90f, 89.5f); }
            ImGui.SameLine(); if (ImGui.Button("Iso")) { _followImpact = false; ResetCamera(); }
            ImGui.SameLine(); if (ImGui.Button("Follow-Impact")) { _followImpact = true; FollowImpact(); }
            ImGui.Checkbox("Armour thickness colours", ref _opt.ThicknessColours);
            ImGui.Checkbox("Bulkheads", ref _opt.ShowBulkheads); ImGui.SameLine();
            ImGui.Checkbox("Hull wireframe", ref _opt.ShowHullWire);
            ImGui.Checkbox("Hit callouts", ref _opt.ShowCallouts); ImGui.SameLine();
            ImGui.Checkbox("Aim preview", ref _opt.ShowAimPreview);
            ImGui.SliderFloat("Hull alpha", ref _opt.HullAlpha, 0.02f, 0.6f);
            ImGui.SliderFloat("Module alpha", ref _opt.ModuleAlpha, 0.1f, 1f);
            ImGui.TextDisabled("LMB-drag orbit, RMB-drag pan, wheel zoom, Space play/pause");
        }

        if (ImGui.CollapsingHeader("Log"))
        {
            foreach (var l in _log.Take(40)) ImGui.TextUnformatted(l);
        }
        ImGui.End();
    }

    // ------------------------------------------------------------------ right panel

    private static Vector4 VerdictColour(ShotVerdict v) => v switch
    {
        ShotVerdict.Penetration or ShotVerdict.HeshSpall or ShotVerdict.HeBreach => new(0.4f, 1f, 0.4f, 1f),
        ShotVerdict.Overpenetration => new(0.7f, 1f, 0.5f, 1f),
        ShotVerdict.Ricochet => new(0.3f, 0.9f, 1f, 1f),
        ShotVerdict.Miss => new(0.6f, 0.6f, 0.6f, 1f),
        _ => new(1f, 0.4f, 0.35f, 1f),
    };

    private void DrawBreakdown(Vector2 display)
    {
        ImGui.SetNextWindowPos(new Vector2(display.X - RightW, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(RightW, display.Y), ImGuiCond.Always);
        ImGui.Begin("Shot Breakdown", ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse);

        if (_batch.Count == 0)
        {
            ImGui.TextWrapped("No shot yet. Pick a ship and a warhead, aim, then press Fire 1.");
        }
        else
        {
            if (_batch.Count > 1)
            {
                int sel = _selected;
                if (ImGui.SliderInt("Shot in salvo", ref sel, 0, _batch.Count - 1)) { _selected = sel; if (_followImpact) FollowImpact(); }
                int pen = _batch.Count(b => b.Verdict is ShotVerdict.Penetration or ShotVerdict.Overpenetration or ShotVerdict.HeshSpall or ShotVerdict.HeBreach);
                ImGui.Text($"Salvo: {pen}/{_batch.Count} effective, {_batch.Count(b => b.Verdict == ShotVerdict.Ricochet)} ricochets, " +
                           $"avg {_batch.Average(b => b.SolveMicroseconds):F0} µs/shot");
            }
            var r = _batch[Math.Clamp(_selected, 0, _batch.Count - 1)];
            ImGui.TextColored(VerdictColour(r.Verdict), $"VERDICT: {r.Verdict.ToString().ToUpperInvariant()}");
            ImGui.Text($"Round: {r.ProjectileName}");
            var fi = r.FirstImpact;
            if (fi != null)
            {
                ImGui.Text($"Plate: {fi.PlateName}");
                ImGui.Text($"Impact angle: {fi.AngleDeg:F1}° from normal");
                ImGui.Text($"Nominal: {fi.NominalMm:F0} mm   Effective LOS: {fi.EffectiveMm:F0} mm");
                if (fi.PenetrationMm > 0) ImGui.Text($"Penetration available: {fi.PenetrationMm:F0} mm");
                ImGui.Text($"Velocity: {fi.VelocityBefore:F0} -> {fi.VelocityAfter:F0} m/s");
                ImGui.Text($"Volumetric samples: {r.VolumetricSamplesHit}/9{(r.VolumetricSeam ? "  (seam / edge)" : "")}");
                if (fi.Note.Length > 0) ImGui.TextDisabled(fi.Note);
            }
            ImGui.Text($"Spall fragments: {r.SpallFragmentCount}   Burst fragments: {r.BurstFragmentCount}");
            ImGui.Text($"Solve time: {r.SolveMicroseconds:F1} µs   ({r.Segments.Count} segments, {r.Events.Count} events)");

            ImGui.SeparatorText("Events");
            if (ImGui.BeginTable("events", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, new Vector2(0, 170)))
            {
                ImGui.TableSetupColumn("ms", ImGuiTableColumnFlags.WidthFixed, 44f); ImGui.TableSetupColumn("Event", ImGuiTableColumnFlags.WidthFixed, 100f);
                ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch); ImGui.TableSetupColumn("Data", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableHeadersRow();
                foreach (var e in r.Events.OrderBy(e => e.Time))
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.Text($"{e.Time * 1000f:F2}");
                    ImGui.TableNextColumn(); ImGui.Text(e.Kind.ToString());
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(e.PlateName.Length > 0 ? e.PlateName : e.Note);
                    ImGui.TableNextColumn();
                    if (e.PlateIndex >= 0) ImGui.Text($"{e.AngleDeg:F0}° {e.NominalMm:F0}/{e.EffectiveMm:F0}mm pen {e.PenetrationMm:F0}");
                }
                ImGui.EndTable();
            }

            ImGui.SeparatorText("Modules hit this shot");
            var byModule = r.ModuleHits.GroupBy(h => h.ModuleIndex).ToList();
            if (byModule.Count == 0) ImGui.TextDisabled("none");
            if (ImGui.BeginTable("mods", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp, new Vector2(0, 170)))
            {
                ImGui.TableSetupColumn("Module"); ImGui.TableSetupColumn("Hits"); ImGui.TableSetupColumn("HP"); ImGui.TableSetupColumn("State");
                ImGui.TableHeadersRow();
                foreach (var g in byModule)
                {
                    var m = Ship.Modules[g.Key];
                    float before = g.First().HpBefore, after = g.Last().HpAfter;
                    bool destroyed = g.Any(h => h.Destroyed);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(m.Name);
                    ImGui.TableNextColumn(); ImGui.Text(g.Count().ToString());
                    ImGui.TableNextColumn(); ImGui.Text($"{before:F0} -> {after:F0}");
                    ImGui.TableNextColumn();
                    ImGui.TextColored(destroyed ? new Vector4(1f, 0.3f, 0.3f, 1f) : new Vector4(1f, 0.8f, 0.2f, 1f), destroyed ? "DESTROYED" : "damaged");
                }
                ImGui.EndTable();
            }
        }

        ImGui.SeparatorText("Ship status (cumulative)");
        ImGui.Text($"Intact {_state.CountWhere(ModuleCondition.Intact)}   Damaged {_state.CountWhere(ModuleCondition.Damaged)}   Destroyed {_state.CountWhere(ModuleCondition.Destroyed)}");
        ImGui.Text($"Fires {_state.OnFire.Count(f => f)}   Leaks {_state.Leaking.Count(f => f)}   Ammo detonations {_state.Detonated.Count(f => f)}");
        if (ImGui.BeginTable("status", 3, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp, new Vector2(0, 0)))
        {
            ImGui.TableSetupColumn("Module"); ImGui.TableSetupColumn("Health"); ImGui.TableSetupColumn("Flags");
            ImGui.TableHeadersRow();
            for (int i = 0; i < Ship.Modules.Count; i++)
            {
                var m = Ship.Modules[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var cc = XRayRenderer.CategoryColour(m.Category);
                ImGui.TextColored(new Vector4(cc, 1f), m.Name);
                ImGui.TableNextColumn();
                float f = _state.HealthFraction(i);
                var dc = XRayRenderer.DamageColour(m.Category, f, f <= 0f);
                ImGui.PushStyleColor(ImGuiCol.PlotHistogram, new Vector4(dc, 1f));
                ImGui.ProgressBar(f, new Vector2(-1, 0), $"{_state.Hp[i]:F0}/{_state.MaxHp[i]:F0}");
                ImGui.PopStyleColor();
                ImGui.TableNextColumn();
                string flags = (_state.OnFire[i] ? "FIRE " : "") + (_state.Leaking[i] ? "LEAK " : "") + (_state.Detonated[i] ? "BOOM" : "");
                ImGui.TextUnformatted(flags);
            }
            ImGui.EndTable();
        }
        ImGui.End();
    }

    private void DrawPlaybackBar(Vector2 vpMin, Vector2 vpSize, float dur)
    {
        float w = MathF.Min(vpSize.X - 20f, 720f);
        ImGui.SetNextWindowPos(new Vector2(vpMin.X + (vpSize.X - w) * 0.5f, vpSize.Y - 92f), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(w, 82f), ImGuiCond.Always);
        ImGui.SetNextWindowBgAlpha(0.7f);
        ImGui.Begin("Hit-cam", ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoTitleBar);
        if (ImGui.Button(_playing ? "Pause" : "Play", new Vector2(60, 0)))
        {
            if (!_playing && _playTime >= dur) _playTime = 0f;
            _playing = !_playing;
        }
        ImGui.SameLine();
        if (ImGui.Button("Replay", new Vector2(60, 0))) { _playTime = 0f; _playing = true; }
        ImGui.SameLine();
        if (ImGui.Button("End", new Vector2(45, 0))) { _playTime = dur; _playing = false; }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(160);
        ImGui.SliderFloat("Speed", ref _speed, 0.05f, 4f, "%.2fx", ImGuiSliderFlags.Logarithmic);
        float tms = _playTime * 1000f, dms = MathF.Max(dur * 1000f, 0.001f);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##time", ref tms, 0f, dms, $"t = %.3f / {dms:F3} ms"))
        {
            _playTime = tms / 1000f;
            _playing = false;
        }
        ImGui.End();
    }
}
