using System.Numerics;
using System.Text;

namespace DamageSim3D.Core.Ballistics;

public enum SegmentKind : byte
{
    Shell,
    Ricochet,
    Spall,
    BurstFragment,
    HeatJet,
    HeshSpall,
    HeFragment,
    Detonation,
    /// <summary>A representative track of a hypervelocity debris cloud (see <see cref="HitReplay3D.DebrisClouds"/>).</summary>
    DebrisCloud,
}

public enum EventKind : byte
{
    Perforation,
    Ricochet,
    Shatter,
    NonPenetration,
    Exit,
    ShellStopped,
    FuseArmed,
    ApheBurst,
    HeatJet,
    HeshSpall,
    HeBlast,
    AmmoDetonation,
    FuelFire,
    FuelLeak,
    ReactorBreach,
    Miss,
    /// <summary>
    /// The projectile (or an earlier cloud) broke up into an expanding debris cloud. Position = cloud origin, PlateIndex = plate
    /// it formed at, VelocityBefore / VelocityAfter = mean / max debris speed. Full data in <see cref="HitReplay3D.DebrisClouds"/>.
    /// </summary>
    DebrisCloud,
    /// <summary>
    /// A hard, brittle plate of a caller-supplied material (ceramic and the like) cracked under a kinetic hit; it is worth less
    /// on later hits. Penetrated = whether the round got through.
    /// </summary>
    PlateFractured,
    /// <summary>Phase 7: a module's burnable structure (a metal: magnesium, aluminium, titanium) caught fire. Full data in <see cref="HitReplay3D.ContentsLost"/>.</summary>
    MetalFire,
    /// <summary>
    /// An explosive detonation inside the hull at a module (<see cref="InternalDetonationSpec"/>, e.g. a magazine cook-off).
    /// Position = the burst point; Penetration = the charge's plate-breach capability (mm RHA) at contact.
    /// </summary>
    InternalDetonation,
}

/// <summary>
/// Phase 7: what one module lost at the hit, per contents block and material (docs/placed-ship.md, "Contents loss"). Kilograms.
/// <see cref="BlockIndex"/> is the ship-wide contents block (<see cref="Model.ShipModel.ContentsBlocks"/>), or -1 for the
/// module's burnable structure (a metal fire; then <see cref="MaterialKey"/> is the structure's key).
/// </summary>
/// <param name="ModuleIndex">The module.</param>
/// <param name="ModuleId">The module's component id.</param>
/// <param name="BlockIndex">Ship-wide contents block index, or -1 for burnable structure.</param>
/// <param name="MaterialKey">The block's (or structure's) material key; "" when none was given.</param>
/// <param name="SpilledKg">Liquid or solid contents that left the block (into the ship or space).</param>
/// <param name="VentedKg">Gaseous or cryogenic contents that boiled or vented out.</param>
/// <param name="BurnedKg">Contents (self-oxidised share) or structure burned at the hit.</param>
/// <param name="Time">Shot time, seconds.</param>
public readonly record struct ContentsLossRecord(int ModuleIndex, string ModuleId, int BlockIndex, string MaterialKey, float SpilledKg,
    float VentedKg, float BurnedKg, float Time)
{
    /// <summary>Spilled + vented + burned.</summary>
    public float TotalKg => SpilledKg + VentedKg + BurnedKg;
}

public enum ShotVerdict : byte
{
    Miss,
    Ricochet,
    NonPenetration,
    Shattered,
    Penetration,
    Overpenetration,
    HeshSpall,
    HeBreach,
    HeExternal,
    /// <summary>The replay of an internal detonation (<see cref="BallisticSolver3D.Detonate"/>), not a shot.</summary>
    InternalDetonation,
}

/// <summary>A timed straight segment (shell path, fragment ray, jet...). Times in seconds from the start of the shot.</summary>
public readonly record struct ReplaySegment(SegmentKind Kind, Vector3 Start, Vector3 End, float T0, float T1)
{
    public float Length => Vector3.Distance(Start, End);
}

/// <summary>An impact/fuse/hazard event with its armour data (plate fields are -1 / empty when not applicable).</summary>
public sealed record ReplayEvent(
    EventKind Kind,
    float Time,
    Vector3 Position,
    int PlateIndex = -1,
    string PlateName = "",
    float AngleDeg = 0f,
    float NominalMm = 0f,
    float EffectiveMm = 0f,
    float PenetrationMm = 0f,
    bool Penetrated = false,
    float VelocityBefore = 0f,
    float VelocityAfter = 0f,
    string Note = "");

/// <summary>What kind of wall a breach opened.</summary>
public enum BreachKind : byte
{
    /// <summary>Outer hull plate: the compartment behind it now vents to vacuum.</summary>
    Hull,
    /// <summary>Transverse bulkhead: the two compartments either side are now connected.</summary>
    Bulkhead,
    /// <summary>A module's outer wall: the module is connected to the compartment around it.</summary>
    ModuleWall,
}

/// <summary>
/// A hole made by the shot, recorded only when <see cref="BallisticSolver3D.RecordBreaches"/> is on (it feeds the adaptive
/// gas / fire simulation). <see cref="Normal"/> points out of the breached volume (outward for hull and module walls, along
/// the shell's travel for bulkheads). <see cref="DiameterM"/> is the equivalent hole diameter.
/// </summary>
public readonly record struct BreachRecord(
    BreachKind Kind, Vector3 Position, Vector3 Normal, float DiameterM, int PlateIndex, int ModuleIndex, bool ModuleDestroyed,
    SegmentKind Source, float Time);

/// <summary>
/// One hypervelocity debris cloud: where it formed, its shape and contents, and what it did to the next plate on its axis.
/// <see cref="Stage"/> 0 = formed by the projectile at a plate; 1, 2… = residual cloud behind a plate the cloud tore through.
/// Target fields are -1 / 0 when <see cref="Outcome"/> is <see cref="DebrisCloudOutcome.FlewClear"/>.
/// </summary>
public readonly record struct DebrisCloudRecord(
    int Stage,
    float Time,
    Vector3 Origin,
    Vector3 Axis,
    int PlateIndex,
    DebrisRegime Regime,
    float HalfAngleDeg,
    int FragmentCount,
    float TotalMassKg,
    float ProjectileMassKg,
    float LargestFragmentMm,
    float MeltFraction,
    float ShockPressureGPa,
    float MeanSpeedMs,
    float MaxSpeedMs,
    float KineticEnergyJ,
    int TargetPlateIndex,
    float StandOffM,
    float LoadRadiusM,
    float EnergyAtTargetJ,
    float RuptureEnergyJ,
    float FragmentLimitMm,
    float TargetThicknessMm,
    DebrisCloudOutcome Outcome);

public readonly record struct ModuleHit(int ModuleIndex, string ModuleId, float Time, float HpBefore, float HpAfter, bool Destroyed, SegmentKind Source);

/// <summary>Everything one shot did, with timestamps for slow-motion playback.</summary>
public sealed class HitReplay3D
{
    public ulong Seed { get; init; }
    public string ProjectileName { get; init; } = "";
    public WarheadType Warhead { get; init; }
    public Vector3 Origin { get; init; }
    public Vector3 Direction { get; init; }

    /// <summary>
    /// <see cref="Model.MaterialSpec.ContentHash"/> of the round's caller material (its materials-file entry and resolved numbers
    /// included), 0 for a built-in <see cref="ProjectileMaterial"/>. Written by <see cref="ToDeterministicBytes()"/> when not 0, so a
    /// replayed or logged shot with a different projectile material (or a mod that changed its entry) does not compare equal.
    /// </summary>
    public ulong ProjectileMaterialHash { get; init; }

    public List<ReplaySegment> Segments { get; } = new();
    public List<ReplayEvent> Events { get; } = new();
    public List<ModuleHit> ModuleHits { get; } = new();

    private List<BreachRecord>? _breaches;

    /// <summary>
    /// Holes the shot made (hull, bulkhead, module walls). Empty unless the solver had
    /// <see cref="BallisticSolver3D.RecordBreaches"/> on. Not part of <see cref="ToDeterministicBytes"/>, so recording breaches
    /// never changes the classic replay.
    /// </summary>
    public List<BreachRecord> Breaches => _breaches ??= new List<BreachRecord>();
    public bool HasBreaches => _breaches is { Count: > 0 };

    private List<DebrisCloudRecord>? _clouds;

    private List<ContentsLossRecord>? _contentsLost;

    /// <summary>
    /// Phase 7: kg lost per module and contents material at the hit (spilled, vented, burned), and burned structure of metal
    /// fires. Filled whether or not the gas sim runs; empty for ships without contents blocks or burnable structure. Written by
    /// <see cref="ToDeterministicBytes()"/> only when not empty, so other replays keep their bytes.
    /// </summary>
    public List<ContentsLossRecord> ContentsLost => _contentsLost ??= new List<ContentsLossRecord>();

    /// <summary>True when <see cref="ContentsLost"/> has records.</summary>
    public bool HasContentsLost => _contentsLost is { Count: > 0 };

    /// <summary>Hypervelocity debris clouds (empty below ~2.5 km/s or when the solver's hypervelocity model is off).</summary>
    public List<DebrisCloudRecord> DebrisClouds => _clouds ??= new List<DebrisCloudRecord>();
    public bool HasDebrisClouds => _clouds is { Count: > 0 };

    public ShotVerdict Verdict { get; set; } = ShotVerdict.Miss;

    /// <summary>The first outer-hull impact (null on a miss).</summary>
    public ReplayEvent? FirstImpact { get; set; }

    /// <summary>Number of volumetric sample rays (of 9) that touched the struck plate region.</summary>
    public int VolumetricSamplesHit { get; set; }
    public bool VolumetricSeam { get; set; }

    public int SpallFragmentCount { get; set; }
    public int BurstFragmentCount { get; set; }
    public double SolveMicroseconds { get; set; }

    public float Duration => Segments.Count == 0 ? 0f : Segments.Max(s => s.T1);

    public IEnumerable<int> DestroyedModules => ModuleHits.Where(h => h.Destroyed).Select(h => h.ModuleIndex).Distinct();
    public IEnumerable<int> DamagedModules => ModuleHits.Select(h => h.ModuleIndex).Distinct();

    /// <summary>
    /// Serialises everything except the wall-clock solve time, so two runs with the same seed can be compared
    /// byte-for-byte.
    /// </summary>
    public byte[] ToDeterministicBytes() => ToDeterministicBytes(includeProjectileMaterial: true);

    /// <summary>
    /// <see cref="ToDeterministicBytes()"/>; with <paramref name="includeProjectileMaterial"/> false the
    /// <see cref="ProjectileMaterialHash"/> is left out (to compare only what the shot did).
    /// </summary>
    public byte[] ToDeterministicBytes(bool includeProjectileMaterial)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(Seed); w.Write(ProjectileName); w.Write((byte)Warhead); W(w, Origin); W(w, Direction);
        w.Write((byte)Verdict); w.Write(VolumetricSamplesHit); w.Write(VolumetricSeam);
        w.Write(SpallFragmentCount); w.Write(BurstFragmentCount);
        w.Write(Segments.Count);
        foreach (var s in Segments) { w.Write((byte)s.Kind); W(w, s.Start); W(w, s.End); w.Write(s.T0); w.Write(s.T1); }
        w.Write(Events.Count);
        foreach (var e in Events)
        {
            w.Write((byte)e.Kind); w.Write(e.Time); W(w, e.Position); w.Write(e.PlateIndex); w.Write(e.PlateName);
            w.Write(e.AngleDeg); w.Write(e.NominalMm); w.Write(e.EffectiveMm); w.Write(e.PenetrationMm); w.Write(e.Penetrated);
            w.Write(e.VelocityBefore); w.Write(e.VelocityAfter); w.Write(e.Note);
        }
        w.Write(ModuleHits.Count);
        foreach (var h in ModuleHits)
        {
            w.Write(h.ModuleIndex); w.Write(h.ModuleId); w.Write(h.Time); w.Write(h.HpBefore); w.Write(h.HpAfter); w.Write(h.Destroyed); w.Write((byte)h.Source);
        }
        if (HasDebrisClouds)
        {
            // Only written when present, so replays without clouds keep their pre-hypervelocity bytes.
            w.Write(_clouds!.Count);
            foreach (var c in _clouds)
            {
                w.Write(c.Stage); w.Write(c.Time); W(w, c.Origin); W(w, c.Axis); w.Write(c.PlateIndex); w.Write((byte)c.Regime);
                w.Write(c.HalfAngleDeg); w.Write(c.FragmentCount); w.Write(c.TotalMassKg); w.Write(c.ProjectileMassKg);
                w.Write(c.LargestFragmentMm); w.Write(c.MeltFraction); w.Write(c.ShockPressureGPa); w.Write(c.MeanSpeedMs);
                w.Write(c.MaxSpeedMs); w.Write(c.KineticEnergyJ); w.Write(c.TargetPlateIndex); w.Write(c.StandOffM);
                w.Write(c.LoadRadiusM); w.Write(c.EnergyAtTargetJ); w.Write(c.RuptureEnergyJ); w.Write(c.FragmentLimitMm);
                w.Write(c.TargetThicknessMm); w.Write((byte)c.Outcome);
            }
        }
        if (HasContentsLost)
        {
            // Phase 7 only (ships with contents blocks or burnable structure).
            w.Write((byte)0x43);
            w.Write(_contentsLost!.Count);
            foreach (var c in _contentsLost)
            {
                w.Write(c.ModuleIndex); w.Write(c.ModuleId); w.Write(c.BlockIndex); w.Write(c.MaterialKey);
                w.Write(c.SpilledKg); w.Write(c.VentedKg); w.Write(c.BurnedKg); w.Write(c.Time);
            }
        }
        if (includeProjectileMaterial && ProjectileMaterialHash != 0)
        {
            // Only for caller projectile materials, so built-in rounds keep their bytes.
            w.Write((byte)0x4D);
            w.Write(ProjectileMaterialHash);
        }
        w.Flush();
        return ms.ToArray();

        static void W(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    }
}
