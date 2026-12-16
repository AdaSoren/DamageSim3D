using System.Diagnostics;
using System.Numerics;
using DamageSim3D.Core.Geometry;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.Ballistics;

/// <summary>
/// One shot at the ship. Azimuth is where the shot comes FROM, around the ship's vertical axis: 0° = dead ahead of the
/// bow, 90° = from port, 180° = from astern, 270° = from starboard. Elevation &gt; 0 = plunging from above.
/// <see cref="AimPoint"/> is in ship coordinates (+X bow, +Y port, +Z up).
/// </summary>
public sealed record ShotRequest(ProjectileSpec Projectile, float AzimuthDeg, float ElevationDeg, Vector3 AimPoint, ulong Seed)
{
    public Vector3 Direction
    {
        get
        {
            float az = AzimuthDeg * MathF.PI / 180f, el = ElevationDeg * MathF.PI / 180f;
            var from = new Vector3(MathF.Cos(az) * MathF.Cos(el), MathF.Sin(az) * MathF.Cos(el), MathF.Sin(el));
            return Vector3.Normalize(-from);
        }
    }
}

/// <summary>Geometry of a shell striking one plate.</summary>
public readonly record struct PlateImpact(
    float AngleDeg, float CosAngle, float NominalMm, float RhaMm, float EffectiveMm, bool Overmatch, bool FromOutside);

/// <summary>
/// Armour-penetration 3D ballistics: volumetric impact sampling, obliquity / effective thickness, overmatch, ricochet,
/// De Marre penetration with residual velocity, module absorption, spall cones, APHE fuse/burst, HEAT jets, HESH scabbing,
/// HE blast, and secondary hazards (fuel fires, ammo detonations). Deterministic for a given seed.
/// Not thread-safe: use one solver per thread (it keeps scratch buffers to stay allocation-light).
/// </summary>
public sealed class BallisticSolver3D
{
    public const int MaxRicochets = 3;
    public const float MinCos = 0.1f;
    private const float Eps = 1e-3f;
    private const float JetSpeed = 7000f;

    private readonly List<RayHit> _shellHits = new(64);
    private readonly List<RayHit> _fragHits = new(64);
    private readonly Queue<(int Module, float Time)> _detonations = new();

    private ShipModel _ship = null!;
    private ShipDamageState _state = null!;
    private HitReplay3D _replay = null!;
    private ProjectileSpec _p = null!;
    private DetRng _rng;

    /// <summary>
    /// When true, every hole the shot makes (hull and bulkhead perforations, module wall hits, blast ruptures) is added to
    /// <see cref="HitReplay3D.Breaches"/> for the adaptive gas / fire simulation. Off by default; recording never changes
    /// the ballistic result or the RNG sequence.
    /// </summary>
    public bool RecordBreaches { get; set; }

    /// <summary>
    /// Hypervelocity breakup (on by default): a kinetic round perforating a plate faster than ~2.5 km/s (normal component)
    /// sheds part or all of itself as an expanding debris cloud (<see cref="HypervelocityModel"/>), blended in smoothly up to
    /// 3.5 km/s. Below 2.5 km/s nothing changes. Turn off to get the classic intact-slug behaviour at every speed.
    /// </summary>
    public bool HypervelocityBreakup { get; set; } = true;

    /// <summary>Deepest residual-cloud stage traced (a cloud that tears a plate continues as a weaker cloud).</summary>
    public const int MaxDebrisCloudStages = 3;

    // ---------------------------------------------------------------- public helpers

    /// <summary>Line-of-sight thickness t / cos θ (cos clamped at <see cref="MinCos"/>).</summary>
    public static float EffectiveThickness(float thicknessMm, float angleDeg) =>
        thicknessMm / MathF.Max(MathF.Cos(angleDeg * MathF.PI / 180f), MinCos);

    /// <summary>Impact geometry of a round of <paramref name="calibreMm"/> travelling along <paramref name="dir"/> onto <paramref name="plate"/>.</summary>
    public static PlateImpact ComputeImpact(in Plate plate, Vector3 dir, float calibreMm, bool allowOvermatch = true)
    {
        float dot = Vector3.Dot(dir, plate.Normal);
        float cos = Math.Clamp(MathF.Abs(dot), 0f, 1f);
        float angle = MathF.Acos(cos) * 180f / MathF.PI;
        float rha = plate.RhaThicknessMm;
        float ratio = plate.ThicknessMm > 0 ? calibreMm / plate.ThicknessMm : 99f;
        bool overmatch = allowOvermatch && ratio >= 3f;
        // Partial normalisation between 1x and 3x calibre/thickness; full overmatch ignores the slope.
        float slopeScale = !allowOvermatch || ratio <= 1f ? 1f : Math.Clamp((3f - ratio) / 2f, 0f, 1f);
        float eff = EffectiveThickness(rha, angle * slopeScale);
        bool fromOutside = plate.Kind == PlateKind.Hull ? dot < 0f : true;
        return new PlateImpact(angle, cos, plate.ThicknessMm, rha, eff, overmatch, fromOutside);
    }

    /// <summary>
    /// Ricochet probability of <paramref name="p"/> on <paramref name="plate"/>: <see cref="RicochetProbability(ProjectileSpec, float)"/>
    /// for a built-in material; for a caller-supplied one the window moves by <see cref="DerivedMaterial.RicochetShiftDeg"/>
    /// (hard faces deflect rounds at shallower angles, soft ones grip them).
    /// </summary>
    public static float RicochetProbability(ProjectileSpec p, float angleDeg, in Plate plate) =>
        plate.CustomMaterial is null ? RicochetProbability(p, angleDeg) : RicochetProbability(p, angleDeg - plate.Props.RicochetShiftDeg);

    /// <summary>Shatter speed of <paramref name="p"/> against <paramref name="plate"/> (scaled by the plate's hardness for a caller-supplied material).</summary>
    public static float ShatterSpeed(ProjectileSpec p, in Plate plate) =>
        plate.CustomMaterial is null ? p.ShatterVelocityMs : p.ShatterVelocityMs * plate.Props.ShatterSpeedScale;

    /// <summary>Probability of a ricochet at <paramref name="angleDeg"/> for this round (0 below the window, 1 above).</summary>
    public static float RicochetProbability(ProjectileSpec p, float angleDeg)
    {
        var (min, max) = p.RicochetWindow;
        if (angleDeg <= min) return 0f;
        if (angleDeg >= max) return 1f;
        return (angleDeg - min) / (max - min);
    }

    // ---------------------------------------------------------------- entry point

    public HitReplay3D Fire(ShipModel ship, ShipDamageState state, ShotRequest shot)
    {
        long start = Stopwatch.GetTimestamp();
        _ship = ship; _state = state; _p = ship.ResolveProjectile(shot.Projectile);
        _rng = new DetRng(shot.Seed);
        _detonations.Clear();
        var dir = shot.Direction;
        var origin = shot.AimPoint - dir * (ship.BoundingRadius + 15f);
        _replay = new HitReplay3D
        {
            Seed = shot.Seed, ProjectileName = _p.Name, Warhead = _p.Warhead, Origin = origin, Direction = dir,
            // 0 for a round whose numbers are exactly an old built-in row (shot logs from before the change compare equal).
            ProjectileMaterialHash = _p.CustomMaterial is { } pm && LegacyFingerprints.RoundOf(pm.Projectile) == null ? pm.ContentHash() : 0,
        };

        if (_p.IsKinetic) SolveKinetic(origin, dir);
        else SolveContactFused(origin, dir);

        ProcessDetonations();
        if (_replay.Events.Count > 1)
        {
            // Chronological (stable: same-time events keep solve order).
            var ordered = _replay.Events.OrderBy(e => e.Time).ToList();
            _replay.Events.Clear();
            _replay.Events.AddRange(ordered);
        }
        state.ShotsFired++;
        _replay.SolveMicroseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds * 1000.0;
        var r = _replay;
        _replay = null!; _ship = null!; _state = null!; _p = null!;
        return r;
    }

    // ---------------------------------------------------------------- internal detonation

    /// <summary>Blast rays cast from an internal detonation to find the plates it can open.</summary>
    public const int InternalBlastRays = 48;

    /// <summary>
    /// Resolves an explosive detonation inside the hull (<see cref="InternalDetonationSpec"/>) like a shot: same damage state,
    /// replay, breach records (when <see cref="RecordBreaches"/>), hazards (fuel fires, chained magazine detonations) and
    /// contents loss. See docs/contact-bursts.md, "Internal detonations".
    /// <list type="number">
    /// <item>The module it is in is destroyed (unless <see cref="InternalDetonationSpec.DestroysModule"/> is false).</item>
    /// <item>Blast: overpressure around the burst point out to <see cref="InternalDetonationSpec.EffectiveBlastRadiusM"/> (5 ∛kg m),
    /// peak <see cref="InternalDetonationSpec.EffectiveBlastPeakDamage"/> (20 + 45 ∛kg HP), falling as (1 − d/r)², a quarter behind a plate.</item>
    /// <item>Structure: <see cref="InternalBlastRays"/> rays to the nearest plate within that radius; a plate at distance d is
    /// breached when 10.5 √(W_eff) mm RHA ≥ its RHA / cos θ, W_eff = W × min(1, (0.5 ∛W / d)³) (Hopkinson scaled distance,
    /// as for a stand-off burst). Each plate counts once.</item>
    /// <item>Fragments (optional): as a contact burst's, from the burst point, until stopped.</item>
    /// </list>
    /// </summary>
    public HitReplay3D Detonate(ShipModel ship, ShipDamageState state, InternalDetonationSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.ModuleIndex < 0 || spec.ModuleIndex >= ship.Modules.Count)
            throw new ArgumentOutOfRangeException(nameof(spec), spec.ModuleIndex, $"module index must be 0..{ship.Modules.Count - 1}");
        long start = Stopwatch.GetTimestamp();
        _ship = ship; _state = state; _p = null!;
        _rng = new DetRng(spec.Seed);
        _detonations.Clear();
        var mod = ship.Modules[spec.ModuleIndex];
        var point = spec.Point ?? mod.Box.Center;
        float kg = spec.ExplosiveKg, cr = MathF.Cbrt(kg);
        float hePen = 10.5f * MathF.Sqrt(kg);
        _replay = new HitReplay3D
        {
            Seed = spec.Seed, ProjectileName = $"Internal detonation ({kg:G4} kg in {mod.Name})", Warhead = WarheadType.HE,
            Origin = point, Direction = Vector3.UnitZ,
        };
        _time = 0f;
        var e = new ReplayEvent(EventKind.InternalDetonation, 0f, point, -1, mod.Name, 0f, 0f, 0f, hePen, true, 0f, 0f,
            $"{kg:G4} kg detonated inside {mod.Name}");
        _replay.Events.Add(e);
        _replay.FirstImpact = e;
        _replay.Verdict = ShotVerdict.InternalDetonation;

        if (spec.DestroysModule && state.Hp[spec.ModuleIndex] > 0f)
            DamageModule(spec.ModuleIndex, state.Hp[spec.ModuleIndex], 0f, SegmentKind.Detonation, point);
        if (RecordBreaches) ModuleBreach(spec.ModuleIndex, point, MathF.Min(1f, 0.2f + 0.35f * cr), SegmentKind.Detonation);

        float radius = spec.EffectiveBlastRadiusM;
        Overpressure(point, radius, spec.EffectiveBlastPeakDamage, 0f, SegmentKind.Detonation);

        // Structure: open what the charge can breach at its distance.
        var opened = new HashSet<int>();
        float near = 0.5f * cr;
        for (int i = 0; i < InternalBlastRays; i++)
        {
            var d = SphereDir();
            var h = ship.Bvh.RaycastFirstPlate(point, d, 1e-3f, radius);
            float len = h?.T ?? radius;
            _replay.Segments.Add(new ReplaySegment(SegmentKind.Detonation, point, point + d * len, 0f, len / 1200f));
            if (h == null || !opened.Add(h.Value.Index)) continue;
            var plate = ship.Plates[h.Value.Index];
            float dist = MathF.Max(h.Value.T, 1e-3f);
            float share = dist > near ? MathF.Pow(near / dist, 3f) : 1f;
            float pen = 10.5f * MathF.Sqrt(kg * share);
            float cos = MathF.Max(MathF.Abs(Vector3.Dot(d, plate.Normal)), MinCos);
            float eff = plate.RhaThicknessMm / cos;
            var at = point + d * h.Value.T;
            state.PlateHits[plate.Index]++;
            bool breached = pen >= eff;
            _replay.Events.Add(new ReplayEvent(breached ? EventKind.Perforation : EventKind.NonPenetration, len / 1200f, at, plate.Index, plate.Name,
                MathF.Acos(MathF.Min(cos, 1f)) * 180f / MathF.PI, plate.ThicknessMm, eff, pen, breached, 0f, 0f,
                breached ? "Internal blast breached the plate" : "Internal blast held by the plate"));
            if (breached && RecordBreaches) PlateBreach(plate, at, d, (0.2f + 0.35f * cr) * MathF.Cbrt(share), SegmentKind.Detonation);
        }

        if (spec.Fragments is { } f)
        {
            int n = Math.Min(f.Count, WarheadFragmentsSpec.MaxTraced);
            float bundle = (float)f.Count / n, pen0 = f.PenetrationMm(f.SpeedMs), range = 2f * ship.BoundingRadius + 2f;
            for (int i = 0; i < n; i++)
                TraceFragment(point, SphereDir(), f.SpeedMs, f.MassKg * bundle, pen0, range, SegmentKind.BurstFragment, 0f);
            _replay.BurstFragmentCount += f.Count;
        }

        ProcessDetonations();
        if (_replay.Events.Count > 1)
        {
            var ordered = _replay.Events.OrderBy(x => x.Time).ToList();
            _replay.Events.Clear();
            _replay.Events.AddRange(ordered);
        }
        state.ShotsFired++;
        _replay.SolveMicroseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds * 1000.0;
        var r = _replay;
        _replay = null!; _ship = null!; _state = null!;
        return r;
    }

    // ---------------------------------------------------------------- shell path bookkeeping

    private Vector3 _segStart;
    private float _time;
    private SegmentKind _segKind;

    private void Emit(Vector3 to, float speed)
    {
        float d = Vector3.Distance(_segStart, to);
        float t1 = _time + d / MathF.Max(speed, 1f);
        if (d > 1e-5f) _replay.Segments.Add(new ReplaySegment(_segKind, _segStart, to, _time, t1));
        _time = t1;
        _segStart = to;
    }

    private void SetFirstImpact(ReplayEvent e, ShotVerdict verdict)
    {
        if (_replay.FirstImpact != null) return;
        _replay.FirstImpact = e;
        _replay.Verdict = verdict;
    }

    // ---------------------------------------------------------------- kinetic (AP / APHE)

    private void SolveKinetic(Vector3 pos, Vector3 dir)
    {
        var p = _p;
        float v = p.VelocityMs;
        _segStart = pos; _time = 0f; _segKind = SegmentKind.Shell;
        int ricochets = 0, lastPlate = -1;
        bool armed = false, entered = false, exited = false;
        float fuseRemaining = float.PositiveInfinity;
        float maxRange = _ship.BoundingRadius * 2f + 40f;
        var bvh = _ship.Bvh;

        for (int step = 0; step < 128; step++)
        {
            bvh.RaycastAll(pos, dir, 1e-4f, maxRange, _shellHits);
            if (step == 0 && !_shellHits.Exists(h => h.Kind == HitKind.Plate) && TryEdgeGraze(ref pos, dir))
            {
                _segStart = pos;
                bvh.RaycastAll(pos, dir, 1e-4f, maxRange, _shellHits);
            }

            bool redirected = false, done = false;
            for (int hi = 0; hi < _shellHits.Count && !redirected && !done; hi++)
            {
                var hit = _shellHits[hi];
                if (hit.Kind == HitKind.Plate && hit.Index == lastPlate && hit.T < 0.01f) continue;

                // Fuse completes in free flight before this hit?
                if (armed && fuseRemaining <= hit.T)
                {
                    var bp = pos + dir * fuseRemaining;
                    Emit(bp, v);
                    ApheBurst(bp, dir, _time);
                    done = true;
                    break;
                }

                if (hit.Kind == HitKind.Module)
                {
                    if (!entered) continue;
                    var module = _ship.Modules[hit.Index];
                    float enter = hit.T;
                    float exit = MathF.Min(hit.TExit, armed ? fuseRemaining : float.PositiveInfinity);
                    if (exit <= enter) continue;
                    Emit(pos + dir * enter, v);
                    float path = exit - enter;
                    float penBefore = p.PenetrationAt(v);
                    float absorb = module.RhaMmPerMetre * path;
                    float vAfter;
                    bool stopped = false;
                    Vector3 endPoint;
                    if (absorb >= penBefore)
                    {
                        float frac = penBefore / MathF.Max(absorb, 1e-6f);
                        endPoint = pos + dir * (enter + path * frac);
                        vAfter = 0f;
                        stopped = true;
                    }
                    else
                    {
                        vAfter = p.VelocityForPenetration(penBefore - absorb, v);
                        endPoint = pos + dir * exit;
                    }
                    float deposited = (p.KineticEnergyJ(v) - p.KineticEnergyJ(vAfter)) / 1000f;
                    float dmg = MathF.Min(250f, p.CalibreMm * 0.5f + 0.02f * deposited);
                    Emit(endPoint, 0.5f * (v + MathF.Max(vAfter, 1f)));
                    DamageModule(hit.Index, dmg, _time, SegmentKind.Shell, pos + dir * enter);
                    if (RecordBreaches)
                    {
                        float hd = p.CalibreMm * 1.2f / 1000f;
                        ModuleBreach(hit.Index, pos + dir * enter, hd, SegmentKind.Shell);
                        if (!stopped) ModuleBreach(hit.Index, endPoint, hd, SegmentKind.Shell);
                    }
                    v = vAfter;
                    if (stopped)
                    {
                        if (armed) ApheBurst(endPoint, dir, _time);
                        else
                        {
                            _replay.Events.Add(new ReplayEvent(EventKind.ShellStopped, _time, endPoint, Note: $"Shell stopped inside {module.Name}"));
                        }
                        done = true;
                    }
                    else if (armed && exit >= fuseRemaining - 1e-5f)
                    {
                        ApheBurst(endPoint, dir, _time);
                        done = true;
                    }
                    continue;
                }

                // ---- plate ----
                var plate = _ship.Plates[hit.Index];
                var point = pos + dir * hit.T;
                Emit(point, v);
                var imp = ComputeImpact(plate, dir, p.CalibreMm);
                bool external = plate.Kind == PlateKind.Hull && imp.FromOutside;
                bool hullExit = plate.Kind == PlateKind.Hull && !imp.FromOutside;
                float eff = imp.EffectiveMm;
                if (external)
                {
                    var (volEff, samples, seam) = VolumetricThickness(pos, dir, hit.T, imp, plate);
                    if (_replay.FirstImpact == null) { _replay.VolumetricSamplesHit = samples; _replay.VolumetricSeam = seam; }
                    eff = MathF.Max(eff, volEff);
                }
                float pen = p.PenetrationAt(v);
                int priorHits = _state.PlateHits[plate.Index];
                _state.PlateHits[plate.Index]++;
                // A cracked brittle plate (caller-supplied ceramic and the like) is worth less on every later hit.
                if (plate.CustomMaterial != null && priorHits > 0 && plate.Props.MultiHitLossPerHit > 0f)
                    eff *= plate.Props.RhaFactorAfterHits(priorHits) / plate.Props.RhaFactor;

                // Ricochet (external hull only, never when overmatched).
                if (external && !imp.Overmatch && ricochets < MaxRicochets && _rng.NextFloat() < RicochetProbability(p, imp.AngleDeg, plate))
                {
                    var n = plate.Normal;
                    var refl = dir - 2f * Vector3.Dot(dir, n) * n;
                    var normalPart = Vector3.Dot(refl, n) * n;
                    var newDir = Vector3.Normalize(refl - normalPart * 0.65f);
                    var (rmin, _) = p.RicochetWindow;
                    if (plate.CustomMaterial != null) rmin += plate.Props.RicochetShiftDeg;
                    float keep = 0.6f + 0.3f * Math.Clamp((imp.AngleDeg - rmin) / MathF.Max(90f - rmin, 1f), 0f, 1f);
                    float vNew = v * keep;
                    var e = new ReplayEvent(EventKind.Ricochet, _time, point, plate.Index, plate.Name, imp.AngleDeg, imp.NominalMm, eff, pen,
                        false, v, vNew, $"Ricochet #{ricochets + 1}");
                    _replay.Events.Add(e);
                    SetFirstImpact(e, ShotVerdict.Ricochet);
                    ricochets++;
                    if (armed) fuseRemaining -= hit.T;
                    dir = newDir; v = vNew; pos = point + dir * Eps; _segStart = pos; _segKind = SegmentKind.Ricochet;
                    lastPlate = plate.Index;
                    redirected = true;
                    break;
                }

                if (plate.CustomMaterial != null && plate.Props.Brittleness >= 0.5f)
                    _replay.Events.Add(new ReplayEvent(EventKind.PlateFractured, _time, point, plate.Index, plate.Name, imp.AngleDeg, imp.NominalMm,
                        eff, pen, pen >= eff, v, v, priorHits > 0 ? $"Brittle plate cracked further (hit {priorHits + 1})" : "Brittle plate cracked"));

                if (pen >= eff)
                {
                    float vbl = p.VelocityForPenetration(eff, v);
                    float vr = MathF.Sqrt(MathF.Max(v * v - vbl * vbl, 0f));
                    // Hypervelocity breakup (weight 0, i.e. skipped entirely, below 2.5 km/s normal speed).
                    BreakupResult br = HypervelocityBreakup && !hullExit
                        ? HypervelocityModel.Breakup(p, v, imp.CosAngle, plate.Props.Hypervelocity, plate.ThicknessMm, vr)
                        : default;
                    bool hv = br.FragmentedFraction > 0f;
                    bool destroyed = hv && br.FragmentedFraction >= 0.999f;
                    string note = imp.Overmatch ? "Overmatch" : "";
                    if (hv) note += (note.Length > 0 ? ", " : "") + (destroyed ? "projectile broke up" : $"{br.FragmentedFraction * 100f:F0}% of projectile broke up");
                    var e = new ReplayEvent(hullExit ? EventKind.Exit : EventKind.Perforation, _time, point, plate.Index, plate.Name,
                        imp.AngleDeg, imp.NominalMm, eff, pen, true, v, vr, note);
                    _replay.Events.Add(e);
                    SetFirstImpact(e, ShotVerdict.Penetration);
                    if (RecordBreaches) PlateBreach(plate, point, dir, (hv ? br.HoleDiameterMm : p.CalibreMm * 1.2f) / 1000f, _segKind);
                    var preDir = dir;
                    if (armed) fuseRemaining -= hit.T;

                    // Normalisation towards the plate normal (steel AP only, a few degrees).
                    var into = imp.FromOutside ? -plate.Normal : plate.Normal;
                    if (plate.Kind == PlateKind.Bulkhead) into = Vector3.Dot(dir, plate.Normal) > 0 ? plate.Normal : -plate.Normal;
                    if (p.Normalises && imp.AngleDeg > 0.5f)
                    {
                        float k = MathF.Min(imp.AngleDeg, 4f) / imp.AngleDeg;
                        dir = Vector3.Normalize(Vector3.Lerp(dir, into, k));
                    }

                    if (!hullExit && !destroyed) KineticSpall(point + dir * 0.01f, dir, plate, eff, vr, _time);
                    if (external) entered = true;
                    if (hullExit)
                    {
                        exited = true;
                        entered = false;
                    }

                    if (hv)
                    {
                        float mass = br.TotalMassKg;
                        SolveDebrisCloud(new Cloud(0, point, preDir, _time, plate.Index, br.Regime, br.HalfAngleDeg,
                            br.FragmentCount, mass, br.ProjectileDebrisMassKg, br.LargestFragmentDiameterMm(p.CalibreMm), p.DensityKgM3,
                            br.MeltFraction, br.ShockPressureGPa, br.MeanSpeedMs, br.MaxSpeedMs, br.KineticEnergyJ, p.CalibreMm));
                        if (destroyed)
                        {
                            // Nothing intact is left: the debris cloud carries on alone (an APHE filler is dispersed, not fired).
                            done = true;
                            break;
                        }
                        float keep = 1f - br.FragmentedFraction;
                        _p = p = p with { MassKg = p.MassKg * keep, LengthCalibres = p.LengthCalibres * keep };
                    }

                    if (p.Warhead == WarheadType.APHE && !armed && eff >= p.FuseSensitivityMm)
                    {
                        armed = true;
                        fuseRemaining = p.FuseDelayM;
                        _replay.Events.Add(new ReplayEvent(EventKind.FuseArmed, _time, point, plate.Index, plate.Name, imp.AngleDeg,
                            imp.NominalMm, eff, pen, true, v, vr, $"Fuse armed ({eff:F0} mm ≥ {p.FuseSensitivityMm:F0} mm), delay {p.FuseDelayM:F1} m"));
                    }

                    v = vr; pos = point + dir * Eps; _segStart = pos; lastPlate = plate.Index;
                    redirected = true;
                    break;
                }
                else
                {
                    bool shatter = v > ShatterSpeed(p, plate);
                    var e = new ReplayEvent(shatter ? EventKind.Shatter : EventKind.NonPenetration, _time, point, plate.Index, plate.Name,
                        imp.AngleDeg, imp.NominalMm, eff, pen, false, v, 0f, shatter ? "Shell shattered" : "Shell stopped by plate");
                    _replay.Events.Add(e);
                    SetFirstImpact(e, shatter ? ShotVerdict.Shattered : ShotVerdict.NonPenetration);
                    if (p.Warhead == WarheadType.APHE)
                    {
                        if (armed) ApheBurst(point - dir * 0.05f, dir, _time);
                        else if (external) HeBlast(point, plate, imp, _time, breachAllowed: true);
                    }
                    done = true;
                    break;
                }
            }

            if (done) break;
            if (!redirected)
            {
                // Nothing more to hit: fly off (an armed APHE still goes off out there).
                if (armed && !float.IsInfinity(fuseRemaining) && fuseRemaining < 30f)
                {
                    var bp = pos + dir * fuseRemaining;
                    Emit(bp, v);
                    ApheBurst(bp, dir, _time);
                }
                else Emit(pos + dir * 12f, MathF.Max(v, 1f));
                break;
            }
        }

        if (_replay.FirstImpact == null)
        {
            _replay.Events.Add(new ReplayEvent(EventKind.Miss, _time, pos, Note: "Missed the hull"));
            _replay.Verdict = ShotVerdict.Miss;
        }
        else if (exited && _replay.Verdict == ShotVerdict.Penetration && !_replay.Events.Exists(e => e.Kind == EventKind.ApheBurst))
        {
            _replay.Verdict = ShotVerdict.Overpenetration;
        }
    }

    /// <summary>When the centre ray misses, check the shell's rim: a grazing hit on a hull edge.</summary>
    private bool TryEdgeGraze(ref Vector3 pos, Vector3 dir)
    {
        var (u, w) = Basis(dir);
        float r = _p.CalibreMm / 2000f;
        RayHit? best = null;
        Vector3 bestOff = default;
        for (int k = 0; k < 8; k++)
        {
            float a = k * MathF.PI / 4f;
            var off = (u * MathF.Cos(a) + w * MathF.Sin(a)) * r;
            var h = _ship.Bvh.RaycastFirstPlate(pos + off, dir, 1e-4f, _ship.BoundingRadius * 2f + 40f);
            if (h != null && (best == null || h.Value.T < best.Value.T)) { best = h; bestOff = off; }
        }
        if (best == null) return false;
        pos += bestOff;
        _replay.VolumetricSeam = true;
        return true;
    }

    /// <summary>
    /// Volumetric shell: the centre ray plus 8 rim rays (shell radius) parallel to the trajectory. The shell "feels" the
    /// thickest line-of-sight armour touched within a short distance of the centre impact (seams, plate edges, kinks).
    /// </summary>
    private (float Eff, int Samples, bool Seam) VolumetricThickness(Vector3 pos, Vector3 dir, float centreT, PlateImpact centre, in Plate centrePlate)
    {
        var (u, w) = Basis(dir);
        float r = _p.CalibreMm / 2000f;
        float tol = MathF.Max(0.05f, _p.CalibreMm * 4f / 1000f);
        float maxEff = centre.EffectiveMm;
        int samples = 1;
        bool seam = false;
        for (int k = 0; k < 8; k++)
        {
            float a = k * MathF.PI / 4f;
            var off = (u * MathF.Cos(a) + w * MathF.Sin(a)) * r;
            var h = _ship.Bvh.RaycastFirstPlate(pos + off, dir, 1e-4f, centreT + tol);
            if (h == null || MathF.Abs(h.Value.T - centreT) > tol) continue;
            var pl = _ship.Plates[h.Value.Index];
            if (pl.Kind != PlateKind.Hull) continue;
            samples++;
            var imp = ComputeImpact(pl, dir, _p.CalibreMm);
            if (pl.Index != centrePlate.Index && (MathF.Abs(pl.ThicknessMm - centrePlate.ThicknessMm) > 0.01f || Vector3.Dot(pl.Normal, centrePlate.Normal) < 0.995f))
                seam = true;
            maxEff = MathF.Max(maxEff, imp.EffectiveMm);
        }
        return (maxEff, samples, seam);
    }

    private void KineticSpall(Vector3 origin, Vector3 axis, in Plate plate, float effMm, float vr, float time)
    {
        var p = _p;
        float c = p.CalibreMm, t = plate.ThicknessMm;
        float rel = Math.Clamp(t / c, 0f, 2f);
        float half = 15f + 12f * rel + (vr > 3000f ? 10f : 0f);
        float count = 4f + c / 6f * MathF.Sqrt(MathF.Max(vr, 1f) / 1000f) * (0.7f + MathF.Min(t / c, 1.5f));
        if (plate.Kind == PlateKind.Bulkhead) count *= 0.5f;
        bool custom = plate.CustomMaterial != null;
        if (custom) count *= plate.Props.SpallCountScale;
        int n = Math.Clamp((int)MathF.Round(count), 4, 48);
        float plug = MathF.PI * (c / 2000f) * (c / 2000f) * (t / 1000f) * plate.Props.DensityKgM3;
        float mass = (plug + 0.1f * p.MassKg) / n;
        float range = 5f + c / 15f;
        for (int i = 0; i < n; i++)
        {
            var d = ConeDir(axis, half);
            float speed = vr * _rng.Range(0.45f, 0.9f);
            float pen = MathF.Max(3f, 0.18f * c * MathF.Pow(speed / 1000f, 1.2f));
            if (custom) pen *= plate.Props.SpallPenetrationScale;
            TraceFragment(origin, d, speed, mass, pen, range, SegmentKind.Spall, time);
        }
        _replay.SpallFragmentCount += n;
    }

    // ---------------------------------------------------------------- hypervelocity debris cloud

    /// <summary>Clouds start on the plate they formed at; rays ignore hits closer than this (m) to skip that plate.</summary>
    private const float CloudTMin = 1e-3f;

    private readonly record struct Cloud(
        int Stage, Vector3 Origin, Vector3 Axis, float Time, int PlateIndex, DebrisRegime Regime, float HalfAngleDeg, int FragmentCount,
        float MassKg, float ProjectileMassKg, float LargestMm, float DensityKgM3, float Melt, float PressureGPa, float MeanSpeed,
        float MaxSpeed, float EnergyJ, float RefDiameterMm);

    /// <summary>
    /// One debris cloud: emits its record and event, traces representative fragment tracks (they damage modules and lose
    /// energy in them), then lets the whole cloud attack the first plate on its axis. The plate tears if either the spread
    /// load exceeds its rupture energy (K·σ·t²·R, R = loaded radius at that stand-off) or the largest solid fragment craters
    /// through it (k·P∞). A torn plate passes on a weaker, wider residual cloud.
    /// </summary>
    private void SolveDebrisCloud(in Cloud c)
    {
        string srcName = c.PlateIndex >= 0 ? _ship.Plates[c.PlateIndex].Name : "";
        _replay.Events.Add(new ReplayEvent(EventKind.DebrisCloud, c.Time, c.Origin, c.PlateIndex, srcName, 0f, 0f, 0f, 0f, false,
            c.MeanSpeed, c.MaxSpeed,
            $"Debris cloud ({c.Regime}): {c.FragmentCount} solid fragments, {c.MassKg * 1000f:F1} g, half-angle {c.HalfAngleDeg:F0}°"));

        float maxRange = _ship.BoundingRadius * 2f + 40f;
        var axial = _ship.Bvh.RaycastFirstPlate(c.Origin, c.Axis, CloudTMin, maxRange);

        int nRays = Math.Clamp((int)MathF.Round(8f + 6f * MathF.Log10(1f + c.EnergyJ / 1000f)), 8, 32);
        float eRay = c.EnergyJ / nRays;
        float fragPen = MathF.Max(1f, HypervelocityModel.FragmentPerforationLimitMm(MathF.Max(c.LargestMm, 0.2f), c.DensityKgM3,
            MaterialConstants.RhaReferenceShock, c.MeanSpeed));
        float delivered = 0f;
        for (int i = 0; i < nRays; i++)
        {
            var d = ConeDir(c.Axis, c.HalfAngleDeg);
            float speed = c.MeanSpeed * _rng.Range(0.8f, 1f);
            delivered += TraceCloudRay(c.Origin, d, speed, eRay, fragPen, c.Time, maxRange);
        }

        if (axial == null)
        {
            _replay.DebrisClouds.Add(Record(c, -1, 0f, 0f, 0f, 0f, 0f, 0f, DebrisCloudOutcome.FlewClear));
            return;
        }

        var plate = _ship.Plates[axial.Value.Index];
        float s = axial.Value.T;
        var point = c.Origin + c.Axis * s;
        float cosW = MathF.Max(MathF.Abs(Vector3.Dot(c.Axis, plate.Normal)), MinCos);
        float tan = MathF.Tan(c.HalfAngleDeg * MathF.PI / 180f);
        float radius = s * tan + c.RefDiameterMm / 2000f;
        float eN = delivered * cosW * cosW;
        var hm = plate.Props.Hypervelocity;
        float wr = HypervelocityModel.RuptureEnergyJ(hm, plate.ThicknessMm, radius);
        float vN = c.MeanSpeed * cosW;
        float fragLim = c.LargestMm > 0f && c.Melt < 1f
            ? HypervelocityModel.FragmentPerforationLimitMm(c.LargestMm, c.DensityKgM3, hm, vN)
            : 0f;
        bool byLoad = eN >= wr;
        bool byFrag = plate.ThicknessMm <= fragLim;
        bool perforated = byLoad || byFrag;
        float tW = c.Time + s / MathF.Max(c.MeanSpeed, 1f);
        _state.PlateHits[plate.Index]++;

        // Report as an equivalent thickness: what the cloud could tear / crater through (nominal mm → RHA, line of sight).
        float tLoad = MathF.Sqrt(MathF.Max(eN, 0f) / (HypervelocityModel.RuptureEnergyFactor * hm.YieldMPa * 1e6f * radius)) * 1000f;
        float cap = MathF.Max(tLoad, fragLim);
        float rhaK = plate.Props.RhaFactor;
        bool fromInside = plate.Kind == PlateKind.Hull && Vector3.Dot(c.Axis, plate.Normal) > 0f;
        var outcome = !perforated ? DebrisCloudOutcome.Stopped : byLoad ? DebrisCloudOutcome.PerforatedByLoading : DebrisCloudOutcome.PerforatedByFragment;
        _replay.DebrisClouds.Add(Record(c, plate.Index, s, radius, eN, wr, fragLim, plate.ThicknessMm, outcome));

        float effMm = plate.RhaThicknessMm / cosW, capMm = cap * rhaK / cosW;
        float angle = MathF.Acos(Math.Clamp(cosW, 0f, 1f)) * 180f / MathF.PI;
        if (!perforated)
        {
            _replay.Events.Add(new ReplayEvent(EventKind.NonPenetration, tW, point, plate.Index, plate.Name, angle, plate.ThicknessMm,
                effMm, capMm, false, c.MeanSpeed, 0f, "Debris cloud stopped"));
            return;
        }

        // Residual cloud: what is left after tearing the plate, wider and with smaller fragments.
        float eLeft = byLoad ? eN - wr : 0f;
        if (byFrag) eLeft = MathF.Max(eLeft, delivered * 0.25f * (1f - plate.ThicknessMm / MathF.Max(fragLim, 1e-3f)));
        float vLeft = c.MassKg > 0f ? MathF.Sqrt(2f * MathF.Max(eLeft, 0f) / c.MassKg) : 0f;
        _replay.Events.Add(new ReplayEvent(fromInside ? EventKind.Exit : EventKind.Perforation, tW, point, plate.Index, plate.Name, angle,
            plate.ThicknessMm, effMm, capMm, true, c.MeanSpeed, vLeft,
            byLoad ? "Debris cloud tore the plate" : "Debris fragment perforated the plate"));
        if (RecordBreaches)
        {
            float hole = MathF.Max(2f * c.LargestMm / 1000f, byLoad ? MathF.Min(radius, 0.5f) : 0f);
            PlateBreach(plate, point, c.Axis, MathF.Max(hole, c.RefDiameterMm / 1000f), SegmentKind.DebrisCloud);
        }
        if (c.Stage + 1 >= MaxDebrisCloudStages || eLeft < 1f || vLeft < 100f) return;
        SolveDebrisCloud(c with
        {
            Stage = c.Stage + 1, Origin = point, Time = tW, PlateIndex = plate.Index,
            HalfAngleDeg = MathF.Min(c.HalfAngleDeg + 10f, 60f), LargestMm = c.LargestMm * 0.7f, MeanSpeed = vLeft,
            MaxSpeed = MathF.Max(vLeft, c.MaxSpeed * vLeft / MathF.Max(c.MeanSpeed, 1f)), EnergyJ = eLeft,
        });
    }

    private static DebrisCloudRecord Record(in Cloud c, int target, float s, float radius, float eN, float wr, float fragLim, float t,
        DebrisCloudOutcome outcome) =>
        new(c.Stage, c.Time, c.Origin, c.Axis, c.PlateIndex, c.Regime, c.HalfAngleDeg, c.FragmentCount, c.MassKg, c.ProjectileMassKg,
            c.LargestMm, c.Melt, c.PressureGPa, c.MeanSpeed, c.MaxSpeed, c.EnergyJ, target, s, radius, eN, wr, fragLim, t, outcome);

    /// <summary>
    /// One representative debris track carrying <paramref name="energyJ"/>: damages and loses energy in modules, stops at the
    /// first plate. Returns the energy that reached a plate (0 if it flew clear or was absorbed).
    /// </summary>
    private float TraceCloudRay(Vector3 origin, Vector3 dir, float speed, float energyJ, float penMm, float time, float range)
    {
        _ship.Bvh.RaycastAll(origin, dir, CloudTMin, range, _fragHits);
        float pen = penMm, end = MathF.Min(range, 12f), reached = 0f;
        for (int i = 0; i < _fragHits.Count; i++)
        {
            var hit = _fragHits[i];
            if (hit.Kind == HitKind.Plate)
            {
                end = hit.T;
                reached = energyJ * pen / penMm;
                break;
            }
            var m = _ship.Modules[hit.Index];
            float path = hit.TExit - hit.T;
            float absorb = MathF.Min(m.RhaMmPerMetre * path, pen);
            float deposited = energyJ * absorb / penMm;
            DamageModule(hit.Index, MathF.Min(120f, 1f + 0.25f * deposited / 1000f + 0.02f * energyJ / 1000f), time + hit.T / speed, SegmentKind.DebrisCloud, origin + dir * hit.T);
            if (RecordBreaches) ModuleBreach(hit.Index, origin + dir * hit.T, 0.02f, SegmentKind.DebrisCloud);
            pen -= absorb;
            if (pen <= 1e-4f) { end = hit.T + path * 0.5f; break; }
            end = MathF.Max(end, hit.TExit);
        }
        _replay.Segments.Add(new ReplaySegment(SegmentKind.DebrisCloud, origin, origin + dir * end, time, time + end / MathF.Max(speed, 1f)));
        return reached;
    }

    // ---------------------------------------------------------------- APHE burst

    private void ApheBurst(Vector3 point, Vector3 dir, float time)
    {
        var p = _p;
        float tnt = MathF.Max(p.ExplosiveKg, 0.01f);
        float cr = MathF.Cbrt(tnt);
        int n = Math.Clamp((int)(40 + tnt * 400f), 40, 140);
        _replay.Events.Add(new ReplayEvent(EventKind.ApheBurst, time, point, Note: $"APHE burst: {n} fragments, {tnt * 1000f:F0} g filler"));
        float mass = 0.85f * p.MassKg / n;
        float range = 3.5f + 6f * cr;
        for (int i = 0; i < n; i++)
        {
            var d = _rng.NextFloat() < 0.7f ? SphereDir() : ConeDir(dir, 35f);
            float speed = _rng.Range(900f, 1700f);
            float pen = (5f + 12f * cr) * speed / 1300f;
            TraceFragment(point, d, speed, mass, pen, range, SegmentKind.BurstFragment, time);
        }
        _replay.BurstFragmentCount += n;
        Overpressure(point, 0.8f + 2.4f * cr, 25f + 70f * cr, time, SegmentKind.BurstFragment);
    }

    private void Overpressure(Vector3 point, float radius, float peakDamage, float time, SegmentKind source)
    {
        var mods = _ship.Modules;
        for (int i = 0; i < mods.Count; i++)
        {
            if (!Reach(mods[i], point, radius, out float d, out var near)) continue;
            float dmg = peakDamage * (1f - d / radius) * (1f - d / radius);
            if (d > 0f)
            {
                // Line of sight to the box centre (packed modules, as before) or to the solids' nearest point (placed).
                var c = mods[i].Solids is { Count: > 0 } ? near : mods[i].Box.Center;
                var to = c - point;
                float len = to.Length();
                if (len > 1e-4f && _ship.Bvh.RaycastFirstPlate(point, to / len, 1e-3f, len) != null) dmg *= 0.25f;
            }
            if (dmg > 0.5f) DamageModule(i, dmg, time, source, near);
            if (RecordBreaches && dmg > 15f) ModuleBreach(i, near, 0.05f + dmg / 300f, source);
        }
    }

    // ---------------------------------------------------------------- contact-fused (HEAT / HESH / HE)

    private void SolveContactFused(Vector3 pos, Vector3 dir)
    {
        var p = _p;
        float v = p.VelocityMs;
        _segStart = pos; _time = 0f; _segKind = SegmentKind.Shell;
        float maxRange = _ship.BoundingRadius * 2f + 40f;
        int lastPlate = -1;
        for (int bounce = 0; bounce <= MaxRicochets; bounce++)
        {
            var h = _ship.Bvh.RaycastFirstPlate(pos, dir, 1e-4f, maxRange);
            if (h == null && bounce == 0 && TryEdgeGraze(ref pos, dir))
            {
                _segStart = pos;
                h = _ship.Bvh.RaycastFirstPlate(pos, dir, 1e-4f, maxRange);
            }
            if (h == null || (h.Value.Index == lastPlate && h.Value.T < 0.01f))
            {
                Emit(pos + dir * 12f, v);
                break;
            }
            var plate = _ship.Plates[h.Value.Index];
            var point = pos + dir * h.Value.T;
            Emit(point, v);
            var imp = ComputeImpact(plate, dir, p.CalibreMm, allowOvermatch: false);
            _state.PlateHits[plate.Index]++;
            if (_replay.FirstImpact == null)
            {
                var (_, samples, seam) = VolumetricThickness(pos, dir, h.Value.T, imp, plate);
                _replay.VolumetricSamplesHit = samples; _replay.VolumetricSeam |= seam;
            }

            if (imp.FromOutside && bounce < MaxRicochets && _rng.NextFloat() < RicochetProbability(p, imp.AngleDeg, plate))
            {
                var n = plate.Normal;
                var refl = dir - 2f * Vector3.Dot(dir, n) * n;
                var newDir = Vector3.Normalize(refl - Vector3.Dot(refl, n) * n * 0.65f);
                float vNew = v * 0.75f;
                var e = new ReplayEvent(EventKind.Ricochet, _time, point, plate.Index, plate.Name, imp.AngleDeg, imp.NominalMm,
                    imp.EffectiveMm, 0f, false, v, vNew, $"Ricochet #{bounce + 1} (fuse did not function)");
                _replay.Events.Add(e);
                SetFirstImpact(e, ShotVerdict.Ricochet);
                dir = newDir; v = vNew; pos = point + dir * Eps; _segStart = pos; _segKind = SegmentKind.Ricochet; lastPlate = plate.Index;
                continue;
            }

            switch (p.Warhead)
            {
                case WarheadType.HEAT: HeatJet(point, dir, plate, imp, _time); break;
                case WarheadType.HESH: HeshImpact(point, dir, plate, imp, _time); break;
                default: HeBlast(point, plate, imp, _time, breachAllowed: true); break;
            }
            break;
        }

        if (_replay.FirstImpact == null)
        {
            _replay.Events.Add(new ReplayEvent(EventKind.Miss, _time, pos, Note: "Missed the hull"));
            _replay.Verdict = ShotVerdict.Miss;
        }
    }

    private void HeatJet(Vector3 point, Vector3 dir, in Plate firstPlate, PlateImpact firstImp, float time)
    {
        var p = _p;
        float jetPen = p.HeatPenetrationMm;
        float jetMax = 8f + p.CalibreMm / 50f;
        var start = point - dir * 0.002f;
        _ship.Bvh.RaycastAll(start, dir, 1e-4f, jetMax, _fragHits);
        _replay.Events.Add(new ReplayEvent(EventKind.HeatJet, time, point, firstPlate.Index, firstPlate.Name, firstImp.AngleDeg,
            firstImp.NominalMm, firstImp.EffectiveMm, jetPen, firstImp.EffectiveMm <= jetPen, p.VelocityMs, JetSpeed,
            $"Shaped-charge jet {jetPen:F0} mm"));

        float travelled = 0f;
        float end = jetMax;
        bool first = true;
        // Copy: fragment tracing below reuses _fragHits.
        var hits = _fragHits.ToArray();
        foreach (var hit in hits)
        {
            jetPen -= (MathF.Max(hit.T - travelled, 0f)) * 0.06f * p.HeatPenetrationMm;
            if (jetPen <= 0f) { end = travelled; break; }
            if (hit.Kind == HitKind.Plate)
            {
                var plate = _ship.Plates[hit.Index];
                var imp = ComputeImpact(plate, dir, p.CalibreMm, allowOvermatch: false);
                bool exit = plate.Kind == PlateKind.Hull && !imp.FromOutside;
                float tHit = time + hit.T / JetSpeed;
                var at = start + dir * hit.T;
                if (jetPen >= imp.EffectiveMm)
                {
                    float before = jetPen;
                    jetPen -= imp.EffectiveMm;
                    var e = new ReplayEvent(exit ? EventKind.Exit : EventKind.Perforation, tHit, at, plate.Index, plate.Name,
                        imp.AngleDeg, imp.NominalMm, imp.EffectiveMm, before, true, JetSpeed, JetSpeed, "HEAT jet perforation");
                    _replay.Events.Add(e);
                    if (RecordBreaches) PlateBreach(plate, at, dir, MathF.Max(0.012f, p.CalibreMm * 0.3f / 1000f), SegmentKind.HeatJet);
                    if (first)
                    {
                        SetFirstImpact(e, ShotVerdict.Penetration);
                        int n = Math.Clamp(6 + (int)(p.CalibreMm / 20f), 6, 16);
                        for (int i = 0; i < n; i++)
                        {
                            var d = ConeDir(dir, 10f);
                            TraceFragment(at + dir * 0.01f, d, _rng.Range(800f, 1500f), 0.02f, 6f + jetPen * 0.02f, 5f, SegmentKind.Spall, tHit);
                        }
                        _replay.SpallFragmentCount += n;
                    }
                    if (exit) { end = hit.T; first = false; travelled = hit.T; break; }
                }
                else
                {
                    var e = new ReplayEvent(EventKind.NonPenetration, tHit, at, plate.Index, plate.Name, imp.AngleDeg, imp.NominalMm,
                        imp.EffectiveMm, jetPen, false, JetSpeed, 0f, "HEAT jet defeated");
                    _replay.Events.Add(e);
                    SetFirstImpact(e, ShotVerdict.NonPenetration);
                    end = hit.T; travelled = hit.T;
                    jetPen = 0f;
                    break;
                }
                first = false;
            }
            else
            {
                var m = _ship.Modules[hit.Index];
                float path = hit.TExit - hit.T;
                float absorb = m.RhaMmPerMetre * path;
                float dmg = 20f + 0.08f * jetPen + 4f * MathF.Min(path, 3f);
                DamageModule(hit.Index, dmg, time + hit.T / JetSpeed, SegmentKind.HeatJet, start + dir * hit.T);
                if (RecordBreaches)
                {
                    float jd = MathF.Max(0.02f, p.CalibreMm * 0.3f / 1000f);
                    ModuleBreach(hit.Index, start + dir * hit.T, jd, SegmentKind.HeatJet);
                    if (jetPen > absorb) ModuleBreach(hit.Index, start + dir * hit.TExit, jd, SegmentKind.HeatJet);
                }
                jetPen -= absorb;
                if (jetPen <= 0f) { end = hit.T + path * 0.5f; travelled = end; break; }
                travelled = hit.TExit;
                continue;
            }
            travelled = hit.T;
        }
        if (jetPen > 0f && end >= jetMax) end = MathF.Min(jetMax, MathF.Max(travelled, 0f) + jetPen / (0.06f * p.HeatPenetrationMm));
        end = MathF.Min(end, jetMax);
        if (end > 0.01f)
            _replay.Segments.Add(new ReplaySegment(SegmentKind.HeatJet, start, start + dir * end, time, time + end / JetSpeed));
        if (_replay.FirstImpact == null)
        {
            var e = new ReplayEvent(EventKind.NonPenetration, time, point, firstPlate.Index, firstPlate.Name, firstImp.AngleDeg,
                firstImp.NominalMm, firstImp.EffectiveMm, p.HeatPenetrationMm, false, p.VelocityMs, 0f, "HEAT jet dissipated");
            SetFirstImpact(e, ShotVerdict.NonPenetration);
        }
    }

    private void HeshImpact(Vector3 point, Vector3 dir, in Plate plate, PlateImpact imp, float time)
    {
        var p = _p;
        // A contact charge with its own fragments that overmatches the plate blows it in, like HE (docs/contact-bursts.md).
        if (p.Fragments != null && imp.FromOutside && p.HeBlastPenetrationMm >= imp.RhaMm)
        {
            HeBlast(point, plate, imp, time, breachAllowed: true);
            return;
        }
        float tnt = MathF.Max(p.ExplosiveKg, 0.05f);
        // HESH is only mildly angle-sensitive: the charge squashes onto the face.
        float eff = imp.RhaMm / MathF.Pow(MathF.Max(imp.CosAngle, MinCos), 0.35f);
        bool spall = imp.FromOutside && p.HeshPenetrationMm >= eff;
        var e = new ReplayEvent(EventKind.HeshSpall, time, point, plate.Index, plate.Name, imp.AngleDeg, imp.NominalMm, eff,
            p.HeshPenetrationMm, spall, p.VelocityMs, 0f, spall ? "Inner-face scab spall" : "Plate too thick for HESH");
        _replay.Events.Add(e);
        SetFirstImpact(e, spall ? ShotVerdict.HeshSpall : ShotVerdict.NonPenetration);
        if (spall)
        {
            var nOut = plate.Normal;
            var inner = point - nOut * (plate.ThicknessMm / 1000f + 0.01f);
            int n = Math.Clamp((int)(16 + 6 * tnt), 16, 64);
            float scab = MathF.PI * MathF.Pow(p.CalibreMm * 0.75f / 1000f, 2) * (plate.ThicknessMm / 1000f) * 0.3f *
                         plate.Props.DensityKgM3;
            float mass = MathF.Max(scab / n, 0.005f);
            for (int i = 0; i < n; i++)
            {
                var d = ConeDir(-nOut, 45f);
                TraceFragment(inner, d, _rng.Range(500f, 1100f), mass, 5f + 0.08f * plate.ThicknessMm, 5f, SegmentKind.HeshSpall, time);
            }
            _replay.SpallFragmentCount += n;
        }
        if (p.Fragments is { } frags) WarheadFragments(point, plate, imp, breached: false, frags, time);
        ExternalBlast(point, plate.Normal, tnt * 0.5f, time);
    }

    private void HeBlast(Vector3 point, in Plate plate, PlateImpact imp, float time, bool breachAllowed)
    {
        var p = _p;
        float tnt = MathF.Max(p.ExplosiveKg, 0.01f);
        float cr = MathF.Cbrt(tnt);
        float hePen = p.HeBlastPenetrationMm;
        bool breach = breachAllowed && imp.FromOutside && hePen >= imp.RhaMm;
        var e = new ReplayEvent(EventKind.HeBlast, time, point, plate.Index, plate.Name, imp.AngleDeg, imp.NominalMm, imp.RhaMm, hePen,
            breach, p.VelocityMs, 0f, breach ? (p.Warhead == WarheadType.HE ? "HE breached the plate" : "Contact charge breached the plate")
                : "HE detonated on the outer plate");
        _replay.Events.Add(e);
        if (p.Warhead is WarheadType.HE or WarheadType.HESH) SetFirstImpact(e, breach ? ShotVerdict.HeBreach : ShotVerdict.HeExternal);
        if (p.Fragments is { } frags)
        {
            // The caller's warhead: its own fragments instead of the solver's pattern, and the blast inside through the hole.
            if (breach)
            {
                if (RecordBreaches) PlateBreach(plate, point, -plate.Normal, 0.2f + 0.35f * cr, SegmentKind.BurstFragment);
                Overpressure(point - plate.Normal * 0.3f, 0.8f + 1.4f * cr, 20f + 45f * cr, time, SegmentKind.BurstFragment);
            }
            WarheadFragments(point, plate, imp, breach, frags, time);
        }
        else if (breach)
        {
            if (RecordBreaches) PlateBreach(plate, point, -plate.Normal, 0.2f + 0.35f * cr, SegmentKind.BurstFragment);
            var nIn = -plate.Normal;
            var inner = point + nIn * 0.05f;
            int n = Math.Clamp((int)(20 + 6 * tnt), 20, 90);
            float mass = 0.6f * p.MassKg / n;
            for (int i = 0; i < n; i++)
            {
                var d = ConeDir(nIn, 75f);
                float speed = _rng.Range(800f, 1500f);
                TraceFragment(inner, d, speed, mass, (4f + 2f * cr) * speed / 1150f, 3f + 2f * cr, SegmentKind.BurstFragment, time);
            }
            _replay.BurstFragmentCount += n;
            Overpressure(point + nIn * 0.3f, 0.8f + 1.4f * cr, 20f + 45f * cr, time, SegmentKind.BurstFragment);
        }
        ExternalBlast(point, plate.Normal, tnt, time);
    }

    /// <summary>
    /// The caller's warhead fragments (<see cref="ProjectileSpec.Fragments"/>) from a burst at <paramref name="point"/> on
    /// <paramref name="plate"/>: evenly in all directions; those heading outward leave; those heading in go through the hole
    /// when <paramref name="breached"/>, else must perforate the plate (t_RHA / cos θ) with their own penetration. Inside they
    /// fly until stopped (<see cref="TraceFragment"/>), up to the ship's diameter. At most <see cref="WarheadFragmentsSpec.MaxTraced"/>
    /// rays; each carries Count / rays of the fragments' mass for damage.
    /// </summary>
    private void WarheadFragments(Vector3 point, in Plate plate, PlateImpact imp, bool breached, WarheadFragmentsSpec f, float time)
    {
        int n = Math.Min(f.Count, WarheadFragmentsSpec.MaxTraced);
        float bundle = (float)f.Count / n;
        var nIn = imp.FromOutside || plate.Kind != PlateKind.Hull ? -plate.Normal : plate.Normal;
        float pen0 = f.PenetrationMm(f.SpeedMs);
        float range = 2f * _ship.BoundingRadius + 2f;
        var inner = point + nIn * 0.02f;
        for (int i = 0; i < n; i++)
        {
            var d = SphereDir();
            float cos = Vector3.Dot(d, nIn);
            if (cos <= 0.02f)
            {
                float len = 3f;
                _replay.Segments.Add(new ReplaySegment(SegmentKind.HeFragment, point, point + d * len, time, time + len / f.SpeedMs));
                continue;
            }
            float pen = pen0;
            if (!breached)
            {
                float eff = plate.RhaThicknessMm / MathF.Max(cos, MinCos);
                if (pen < eff) continue;   // stopped by the plate
                if (RecordBreaches) PlateBreach(plate, point, d, 0.02f, SegmentKind.BurstFragment);
                pen -= eff;
            }
            float speed = f.SpeedMs * MathF.Sqrt(MathF.Max(pen / MathF.Max(pen0, 1e-6f), 0f));
            TraceFragment(inner, d, speed, f.MassKg * bundle, pen, range, SegmentKind.BurstFragment, time);
        }
        _replay.BurstFragmentCount += f.Count;
    }

    /// <summary>Blast and fragments outside the hull: damages exposed mounts (weapons, sensors) near the burst.</summary>
    private void ExternalBlast(Vector3 point, Vector3 outward, float tnt, float time)
    {
        float cr = MathF.Cbrt(MathF.Max(tnt, 0.01f));
        int n = 24;
        for (int i = 0; i < n; i++)
        {
            var d = ConeDir(outward, 80f);
            float len = _rng.Range(1.5f, 3.5f) * cr;
            float speed = _rng.Range(900f, 1600f);
            _replay.Segments.Add(new ReplaySegment(SegmentKind.HeFragment, point, point + d * len, time, time + len / speed));
        }
        float radius = 1f + 3f * cr;
        var mods = _ship.Modules;
        for (int i = 0; i < mods.Count; i++)
        {
            if (mods[i].Category is not (ComponentCategory.Weapon or ComponentCategory.Sensor)) continue;
            if (!Reach(mods[i], point, radius, out float d, out var near)) continue;
            DamageModule(i, 30f * cr * (1f - d / radius), time, SegmentKind.HeFragment, near);
            if (RecordBreaches) ModuleBreach(i, near, 0.05f, SegmentKind.HeFragment);
        }
    }

    /// <summary>
    /// Blast / fragment reach: true when the module is within <paramref name="radius"/> of <paramref name="point"/>, with the
    /// distance and nearest point. The box is a cheap first cull (it never overstates the distance); a placed module then uses
    /// its exact solids (with hollows), a packed one the box.
    /// </summary>
    private static bool Reach(Module m, Vector3 point, float radius, out float d, out Vector3 near)
    {
        d = m.Box.DistanceTo(point);
        near = Vector3.Clamp(point, m.Box.Min, m.Box.Max);
        if (d >= radius) return false;
        if (m.Solids is { Count: > 0 } && !BoxReachForTiming) d = m.DistanceTo(point, out near);
        return d < radius;
    }

    /// <summary>Timing comparison only (tests): blast and fragment reach use the solids' bounding box, as before exact solids. Per thread.</summary>
    [ThreadStatic] internal static bool BoxReachForTiming;

    // ---------------------------------------------------------------- fragments

    /// <summary>
    /// One fragment ray: perforates plates while it has penetration, loses penetration in modules (and damages them), stops
    /// after <paramref name="range"/> m or on leaving the hull.
    /// </summary>
    private void TraceFragment(Vector3 origin, Vector3 dir, float speed, float massKg, float penMm, float range, SegmentKind kind, float time)
    {
        _ship.Bvh.RaycastAll(origin, dir, 1e-4f, range, _fragHits);
        float pen = penMm, end = range;
        for (int i = 0; i < _fragHits.Count; i++)
        {
            var hit = _fragHits[i];
            if (hit.Kind == HitKind.Plate)
            {
                var plate = _ship.Plates[hit.Index];
                float cos = MathF.Max(MathF.Abs(Vector3.Dot(dir, plate.Normal)), MinCos);
                float eff = plate.RhaThicknessMm / cos;
                if (plate.Kind == PlateKind.Hull || pen < eff) { end = hit.T; break; }
                if (RecordBreaches) PlateBreach(plate, origin + dir * hit.T, dir, 0.02f, kind);
                pen -= eff;
            }
            else
            {
                var m = _ship.Modules[hit.Index];
                float path = hit.TExit - hit.T;
                float vEff = speed * MathF.Sqrt(MathF.Max(pen / penMm, 0f));
                float ke = 0.5f * massKg * vEff * vEff / 1000f;
                DamageModule(hit.Index, 1f + 0.25f * ke, time + hit.T / speed, kind, origin + dir * hit.T);
                if (RecordBreaches) ModuleBreach(hit.Index, origin + dir * hit.T, 0.02f, kind);
                float absorb = m.RhaMmPerMetre * path;
                if (absorb >= pen) { end = hit.T + path * (pen / MathF.Max(absorb, 1e-6f)); pen = 0f; break; }
                pen -= absorb;
            }
        }
        _replay.Segments.Add(new ReplaySegment(kind, origin, origin + dir * end, time, time + end / MathF.Max(speed, 1f)));
    }

    // ---------------------------------------------------------------- breach recording (adaptive gas / fire sim)

    private void PlateBreach(in Plate plate, Vector3 point, Vector3 dir, float diameterM, SegmentKind source)
    {
        // A bumper (outer layer of a layered zone) has empty space behind it: only the layer that seals the hull opens a hole.
        if (plate.SpacedOuterLayer) return;
        bool hull = plate.Kind == PlateKind.Hull;
        var n = hull ? plate.Normal : (dir.X >= 0f ? Vector3.UnitX : -Vector3.UnitX);
        _replay.Breaches.Add(new BreachRecord(hull ? BreachKind.Hull : BreachKind.Bulkhead, point, n, diameterM, plate.Index, -1, false,
            source, _time));
    }

    private void ModuleBreach(int index, Vector3 at, float diameterM, SegmentKind source)
    {
        var box = _ship.Modules[index].Box;
        var (p, n) = NearestFace(box, at);
        _replay.Breaches.Add(new BreachRecord(BreachKind.ModuleWall, p, n, diameterM, -1, index, _state.Hp[index] <= 0f, source, _time));
    }

    /// <summary>The box face nearest to <paramref name="at"/>: the point snapped onto it and its outward normal.</summary>
    public static (Vector3 Point, Vector3 Normal) NearestFace(Aabb box, Vector3 at)
    {
        var c = Vector3.Clamp(at, box.Min, box.Max);
        Span<float> d = stackalloc float[6];
        d[0] = c.X - box.Min.X; d[1] = box.Max.X - c.X;
        d[2] = c.Y - box.Min.Y; d[3] = box.Max.Y - c.Y;
        d[4] = c.Z - box.Min.Z; d[5] = box.Max.Z - c.Z;
        int best = 0;
        for (int i = 1; i < 6; i++) if (d[i] < d[best]) best = i;
        return best switch
        {
            0 => (c with { X = box.Min.X }, -Vector3.UnitX),
            1 => (c with { X = box.Max.X }, Vector3.UnitX),
            2 => (c with { Y = box.Min.Y }, -Vector3.UnitY),
            3 => (c with { Y = box.Max.Y }, Vector3.UnitY),
            4 => (c with { Z = box.Min.Z }, -Vector3.UnitZ),
            _ => (c with { Z = box.Max.Z }, Vector3.UnitZ),
        };
    }

    // ---------------------------------------------------------------- module damage & hazards

    private void DamageModule(int index, float damage, float time, SegmentKind source, Vector3? at = null)
    {
        float before = _state.Hp[index];
        if (before <= 0f || damage <= 0f) return;
        var m = _ship.Modules[index];
        float after = MathF.Max(0f, before - damage);
        _state.Hp[index] = after;
        bool destroyed = after <= 0f;
        _replay.ModuleHits.Add(new ModuleHit(index, m.Id, time, before, after, destroyed, source));
        float frac = damage / MathF.Max(m.MaxHp, 1f);
        var c = m.Box.Center;
        switch (m.Category)
        {
            case ComponentCategory.FuelTank:
                if (!_state.Leaking[index])
                {
                    _state.Leaking[index] = true;
                    _replay.Events.Add(new ReplayEvent(EventKind.FuelLeak, time, c, Note: $"{m.Name} leaking"));
                }
                float fireChance = 0.15f + 0.6f * frac + (source is SegmentKind.Shell or SegmentKind.Spall ? 0f : 0.2f);
                if (!_state.OnFire[index] && _rng.NextFloat() < fireChance)
                {
                    _state.OnFire[index] = true;
                    _replay.Events.Add(new ReplayEvent(EventKind.FuelFire, time, c, Note: $"{m.Name} on fire"));
                }
                break;
            case ComponentCategory.Magazine:
                if (!_state.Detonated[index])
                {
                    float worn = 1f - after / MathF.Max(m.MaxHp, 1f);
                    float chance = destroyed ? 0.8f : frac >= 0.3f ? 0.3f + frac : worn > 0.5f ? 0.1f + 0.3f * frac : 0f;
                    if (chance > 0f && _rng.NextFloat() < chance)
                    {
                        _state.Detonated[index] = true;
                        _detonations.Enqueue((index, time + 0.002f));
                    }
                }
                break;
            case ComponentCategory.Reactor:
                if (destroyed)
                    _replay.Events.Add(new ReplayEvent(EventKind.ReactorBreach, time, c, Note: $"{m.Name} breached — containment lost"));
                break;
        }
        // Phase 7 (ships with contents blocks or burnable structure only; no random draws, so nothing else changes).
        if (_state.ContentsKg != null) ContentsHit(index, damage, destroyed, at ?? c, time);
    }

    /// <summary>Phase 7: share of a contents block's remaining mass lost when it is first breached, on top of the hit's share of the module's HP.</summary>
    public const float ContentsLossOnBreach = 0.05f;

    /// <summary>Phase 7: share of a module's HP one hit must take to light its burnable structure (a hit on a burning or destroyed module always does).</summary>
    public const float MetalIgnitionHpShare = 0.25f;

    /// <summary>
    /// Phase 7: contents and structure lost at the hit. The breached block is the one whose solid holds <paramref name="at"/>
    /// (else the nearest); a destroyed module breaches every block. A block loses (remaining) × min(1, the hit's share of the module's
    /// HP, plus <see cref="ContentsLossOnBreach"/> on its first breach), all of it when the module is destroyed. Records are summed
    /// per module and block over the shot. Of that, when the module is on fire, the
    /// self-oxidised share burns; the rest is vented (a gas or a cryogen: density below 100 kg/m³ or boiling point below 250 K)
    /// or spilled. Burnable structure lights when the hit takes <see cref="MetalIgnitionHpShare"/> of the HP, the module is on
    /// fire or destroyed. None of it burns at the hit: a lit structure burns over elapsed time (docs/fire.md). The hit that
    /// lights it adds a record with block -1 and 0 kg.
    /// </summary>
    private void ContentsHit(int index, float damage, bool destroyed, Vector3 at, float time)
    {
        var m = _ship.Modules[index];
        float frac = destroyed ? 1f : Math.Clamp(damage / MathF.Max(m.MaxHp, 1f), 0f, 1f);
        float sof = m.Spec.SelfOxidisedFraction ?? 0f;
        var kg = _state.ContentsKg!;
        if (m.ContentsBlocks is { Count: > 0 } blocks)
        {
            ContentsBlock? only = null;
            if (!destroyed)
            {
                float best = float.MaxValue;
                foreach (var b in blocks)
                {
                    float d = b.Solid.Contains(at) ? -1f : (float)SolidGeometry.Distance(b.Solid, at);
                    if (d < best) { best = d; only = b; }
                }
            }
            foreach (var b in blocks)
            {
                if (only != null && !ReferenceEquals(b, only)) continue;
                float rem = kg[b.Index];
                bool first = !_state.BlockBreached![b.Index];
                _state.BlockBreached[b.Index] = true;
                if (rem <= 0f) continue;
                float lost = destroyed ? rem : rem * MathF.Min(1f, frac + (first ? ContentsLossOnBreach : 0f));
                kg[b.Index] = rem - lost;
                var mat = b.Material;
                bool combustible = mat is { } cm ? double.IsFinite(cm.HeatOfCombustionJKg) && cm.HeatOfCombustionJKg > 0 : m.Category == ComponentCategory.FuelTank;
                bool volatileGas = mat is { } vm && (vm.DensityKgM3 < 100 || (double.IsFinite(vm.BoilingPointK) && vm.BoilingPointK < 250));
                float burned = _state.OnFire[index] && combustible ? lost * sof : 0f;
                float vented = volatileGas ? lost - burned : 0f;
                float spilled = volatileGas ? 0f : lost - burned;
                ContentsLostAdd(new ContentsLossRecord(index, m.Id, b.Index, b.MaterialKey ?? "", spilled, vented, burned, time));
            }
        }
        if (_state.BurnableKg![index] > 0f)
        {
            bool lit = _state.MetalFire![index] || destroyed || _state.OnFire[index] || frac >= MetalIgnitionHpShare;
            if (lit)
            {
                if (!_state.MetalFire[index])
                {
                    // Lit, not burned: the structure burns over elapsed time (GasFireSim, or DamageSession with the gas sim off).
                    // The record (all kg 0) marks the ignition for callers and for a gas sim fed without a damage state.
                    _state.MetalFire[index] = true;
                    _replay.Events.Add(new ReplayEvent(EventKind.MetalFire, time, m.Box.Center, Note: $"{m.Name} structure burning"));
                    ContentsLostAdd(new ContentsLossRecord(index, m.Id, -1, m.BurnableMaterialKey ?? "", 0f, 0f, 0f, time));
                }
            }
        }
        if (m.BurnableBlocks is { } bbs)
        {
            // Burnable material blocks (ComponentSpec.Burnables): each lights by the same rule and burns as its own species.
            // Its ignition record has BlockIndex = BurnableBlockRecordIndex(block) (−2 − the block's ship-wide index) and 0 kg.
            var bkg = _state.BurnableBlockKg!;
            var bfire = _state.BurnableBlockFire!;
            bool lit = destroyed || _state.OnFire[index] || frac >= MetalIgnitionHpShare;
            foreach (var bb in bbs)
            {
                if (bkg[bb.Index] <= 0f || bfire[bb.Index] || !(lit || AnyBlockBurning(bbs, bfire))) continue;
                bfire[bb.Index] = true;
                _replay.Events.Add(new ReplayEvent(EventKind.MetalFire, time, m.Box.Center, Note: $"{m.Name} {bb.MaterialKey} burning"));
                ContentsLostAdd(new ContentsLossRecord(index, m.Id, BurnableBlockRecordIndex(bb.Index), bb.MaterialKey ?? "", 0f, 0f, 0f, time));
            }
        }

        static bool AnyBlockBurning(IReadOnlyList<BurnableBlock> blocks, bool[] fire)
        {
            foreach (var b in blocks) if (fire[b.Index]) return true;
            return false;
        }
    }

    /// <summary>
    /// <see cref="ContentsLossRecord.BlockIndex"/> of a burnable material block's ignition record: −2 − the block's ship-wide
    /// index (−1 stays the module's single <see cref="ComponentSpec.BurnableMassKg"/> structure; ≥ 0 are contents blocks).
    /// </summary>
    public static int BurnableBlockRecordIndex(int burnableBlock) => -2 - burnableBlock;

    /// <summary>The burnable block of an ignition record (<see cref="BurnableBlockRecordIndex"/>), or -1 when the record is not one.</summary>
    public static int BurnableBlockOfRecord(int blockIndex) => blockIndex <= -2 ? -2 - blockIndex : -1;

    /// <summary>Adds to the shot's record for the same module and block (one record each per shot), else appends.</summary>
    private void ContentsLostAdd(ContentsLossRecord r)
    {
        var list = _replay.ContentsLost;
        for (int i = 0; i < list.Count; i++)
        {
            var o = list[i];
            if (o.ModuleIndex != r.ModuleIndex || o.BlockIndex != r.BlockIndex) continue;
            list[i] = o with { SpilledKg = o.SpilledKg + r.SpilledKg, VentedKg = o.VentedKg + r.VentedKg, BurnedKg = o.BurnedKg + r.BurnedKg };
            return;
        }
        list.Add(r);
    }

    private void ProcessDetonations()
    {
        int guard = 0;
        while (_detonations.Count > 0 && guard++ < 64)
        {
            var (idx, time) = _detonations.Dequeue();
            var m = _ship.Modules[idx];
            var c = m.Box.Center;
            float radius = 2.5f + 1.2f * MathF.Cbrt(MathF.Max(m.Spec.MassKg / 1000f, 0.1f));
            _replay.Events.Add(new ReplayEvent(EventKind.AmmoDetonation, time, c, Note: $"{m.Name} ammunition detonated (r = {radius:F1} m)"));
            if (_state.Hp[idx] > 0f) DamageModule(idx, _state.Hp[idx], time, SegmentKind.Detonation);
            if (RecordBreaches) ModuleBreach(idx, c, 1.0f, SegmentKind.Detonation);
            for (int i = 0; i < 24; i++)
            {
                var d = SphereDir();
                var h = _ship.Bvh.RaycastFirstPlate(c, d, 1e-3f, radius);
                float len = h?.T ?? radius;
                _replay.Segments.Add(new ReplaySegment(SegmentKind.Detonation, c, c + d * len, time, time + len / 1200f));
            }
            Overpressure(c, radius, 160f, time, SegmentKind.Detonation);
        }
    }

    // ---------------------------------------------------------------- sampling helpers

    private static (Vector3 U, Vector3 W) Basis(Vector3 axis)
    {
        var helper = MathF.Abs(axis.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(axis, helper));
        var w = Vector3.Cross(axis, u);
        return (u, w);
    }

    private Vector3 ConeDir(Vector3 axis, float halfAngleDeg)
    {
        var (u, w) = Basis(axis);
        float cosMax = MathF.Cos(halfAngleDeg * MathF.PI / 180f);
        float cosT = 1f - _rng.NextFloat() * (1f - cosMax);
        float sinT = MathF.Sqrt(MathF.Max(0f, 1f - cosT * cosT));
        float phi = _rng.NextFloat() * 2f * MathF.PI;
        return Vector3.Normalize(u * (MathF.Cos(phi) * sinT) + w * (MathF.Sin(phi) * sinT) + axis * cosT);
    }

    private Vector3 SphereDir()
    {
        float z = _rng.Range(-1f, 1f);
        float phi = _rng.NextFloat() * 2f * MathF.PI;
        float s = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
        return new Vector3(s * MathF.Cos(phi), s * MathF.Sin(phi), z);
    }
}
