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

public readonly record struct ModuleHit(int ModuleIndex, string ModuleId, float Time, float HpBefore, float HpAfter, bool Destroyed, SegmentKind Source);

/// <summary>Everything one shot did, with timestamps for slow-motion playback.</summary>
public sealed class HitReplay3D
{
    public ulong Seed { get; init; }
    public string ProjectileName { get; init; } = "";
    public WarheadType Warhead { get; init; }
    public Vector3 Origin { get; init; }
    public Vector3 Direction { get; init; }

    public List<ReplaySegment> Segments { get; } = new();
    public List<ReplayEvent> Events { get; } = new();
    public List<ModuleHit> ModuleHits { get; } = new();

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
    public byte[] ToDeterministicBytes()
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
        w.Flush();
        return ms.ToArray();

        static void W(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    }
}
