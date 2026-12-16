using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>One hit kept for animation in <see cref="DamageSession.RecentHits"/> (not part of the damage state).</summary>
public readonly record struct RecentHit(double GameTimeS, HitReplay3D Replay);

/// <summary>
/// One ship under fire: the ballistic solver, the cumulative damage state and (optionally) the adaptive gas / fire
/// simulation. With <see cref="AdaptiveEnabled"/> off this is exactly the classic model: fuel fires are one-shot events
/// from the solver and nothing moves between shots. With it on, the solver records breaches, the gas sim vents, spreads
/// and burns between shots, applies fire damage over time and owns the <see cref="ShipDamageState.OnFire"/> flags.
///
/// <para><b>Elapsed time.</b> No regular tick is needed: <see cref="AdvanceTo"/> brings the ship up to a game time in one
/// call (fires burn on or out, gas vents, modules take fire damage), and <see cref="Fire(ShotRequest, double)"/> catches up
/// to the hit time before applying the hit. The result does not depend on how often the ship was looked at in between
/// (see docs/gasfire.md, "Elapsed-time catch-up").</para>
///
/// <para><b>Snapshots.</b> <see cref="SaveSnapshot"/> / <see cref="TryLoadSnapshot"/> store and restore the full damage
/// state exactly (docs/snapshots.md); no hit log is needed to rebuild a ship.</para>
/// </summary>
public sealed class DamageSession
{
    private readonly BallisticSolver3D _solver = new();
    private readonly GasFireConfig _config;
    private RecentHit[] _recent;
    private int _recentStart, _recentCount;

    public ShipModel Ship { get; }
    public ShipDamageState State { get; private set; }
    public GasFireSim? Gas { get; private set; }
    public bool AdaptiveEnabled => Gas != null;

    /// <summary>Game time (s) the session has been brought up to by <see cref="AdvanceTo"/> / timed <see cref="Fire(ShotRequest, double)"/>.</summary>
    public double LastUpdatedS { get; private set; }

    /// <summary>Game time (s) of gas-sim tick 0 (set when the session, its atmosphere or the adaptive model starts).</summary>
    public double ClockOriginS { get; private set; }

    public DamageSession(ShipModel ship, bool adaptive = true, GasFireConfig? config = null)
    {
        Ship = ship;
        _config = config ?? new GasFireConfig();
        State = new ShipDamageState(ship);
        if (adaptive) Gas = new GasFireSim(ship, _config);
        _recent = new RecentHit[16];
    }

    /// <summary>
    /// Builds the ship from <paramref name="spec"/> with its materials resolved through <paramref name="materials"/> (required;
    /// <see cref="MaterialDatabase.Empty"/> when the ship's own table holds everything) and starts a session on it. Projectiles
    /// fired at it are resolved through
    /// the same table and database. For snapshots, rebuild the same way and use
    /// <see cref="TryLoadSnapshot(ShipModel, ReadOnlySpan{byte}, GasFireConfig?, out DamageSession?, out string)"/>.
    /// </summary>
    public static DamageSession Create(ShipSpec spec, MaterialDatabase materials, bool adaptive = true, GasFireConfig? config = null,
        double gameTimeS = 0) =>
        new(ShipLayout3DBuilder.Build(spec, materials ?? throw new ArgumentNullException(nameof(materials))), adaptive, config, gameTimeS);

    /// <summary>Starts the session's game clock at <paramref name="gameTimeS"/> (the time the ship was last intact).</summary>
    public DamageSession(ShipModel ship, bool adaptive, GasFireConfig? config, double gameTimeS) : this(ship, adaptive, config)
    {
        LastUpdatedS = ClockOriginS = gameTimeS;
    }

    /// <summary>Turns the adaptive model on or off. Turning it on starts from a fresh atmosphere; off discards it.</summary>
    public void SetAdaptive(bool on)
    {
        if (on == AdaptiveEnabled) return;
        Gas = on ? new GasFireSim(Ship, _config) : null;
        ClockOriginS = LastUpdatedS;
    }

    public HitReplay3D Fire(ShotRequest shot)
    {
        _solver.RecordBreaches = Gas != null;
        var r = _solver.Fire(Ship, State, shot);
        Gas?.ApplyShot(r, State);
        PushRecent(new RecentHit(LastUpdatedS, r));
        return r;
    }

    /// <summary>
    /// An explosive detonation inside the hull at a module (<see cref="InternalDetonationSpec"/>, e.g. a magazine cook-off),
    /// applied like a hit: damage state, gas / fire (breaches, fires), recent-hits buffer and snapshots.
    /// </summary>
    public HitReplay3D Detonate(InternalDetonationSpec detonation)
    {
        _solver.RecordBreaches = Gas != null;
        var r = _solver.Detonate(Ship, State, detonation);
        Gas?.ApplyShot(r, State);
        PushRecent(new RecentHit(LastUpdatedS, r));
        return r;
    }

    /// <summary>Catches the ship up to <paramref name="gameTimeS"/> (exactly, as for a timed hit), then applies the detonation.</summary>
    public HitReplay3D Detonate(InternalDetonationSpec detonation, double gameTimeS)
    {
        AdvanceTo(gameTimeS, exact: true);
        return Detonate(detonation);
    }

    /// <summary>
    /// Catches the ship up to <paramref name="gameTimeS"/> (exactly, to the 20 ms tick), then applies the hit. A hit time
    /// earlier than <see cref="LastUpdatedS"/> is applied at <see cref="LastUpdatedS"/> (no time travel).
    /// </summary>
    public HitReplay3D Fire(ShotRequest shot, double gameTimeS)
    {
        AdvanceTo(gameTimeS, exact: true);
        return Fire(shot);
    }

    /// <summary>One gas / fire step (no-op when the adaptive model is off). Does not move <see cref="LastUpdatedS"/>.</summary>
    public void Step() => Gas?.Step(State);

    /// <summary>
    /// Advances the gas / fire simulation by about <paramref name="seconds"/>. Returns the number of steps. With the gas sim
    /// off, lit metal fires burn for <paramref name="seconds"/> (<see cref="GasFireSim.BurnMetalWithoutGas"/>) and 0 is returned.
    /// </summary>
    public int Advance(double seconds)
    {
        if (Gas == null) { GasFireSim.BurnMetalWithoutGas(Ship, State, _config, seconds); return 0; }
        int n = (int)Math.Round(seconds / Gas.Config.Dt);
        for (int i = 0; i < n; i++) Gas.Step(State);
        return n;
    }

    /// <summary>Gas-sim tick that corresponds to a game time (20 ms ticks counted from <see cref="ClockOriginS"/>).</summary>
    public long TickAt(double gameTimeS) => (long)Math.Floor((gameTimeS - ClockOriginS) / _config.Dt + 1e-6);

    /// <summary>
    /// Brings the ship up to <paramref name="gameTimeS"/> in one call: fires burn, spread and go out, gas vents, modules
    /// take fire damage, all over the elapsed game time. Cheap for long gaps (big coarse steps once things are quiet, and
    /// an early exit once nothing can change). The result is independent of how often this is called; the gas state may
    /// lag the target by less than one big step (<see cref="CatchUpResult.PendingTicks"/>, at most
    /// <see cref="GasFireConfig.CatchUpMaxStepTicks"/> ticks and only while just a slow coarse leak is running), which the
    /// next call picks up. Times at or before <see cref="LastUpdatedS"/> do nothing.
    /// </summary>
    public CatchUpResult AdvanceTo(double gameTimeS) => AdvanceTo(gameTimeS, exact: false);

    /// <summary>Same as <see cref="AdvanceTo(double)"/> by an elapsed time: <c>AdvanceTo(LastUpdatedS + elapsedS)</c>.</summary>
    public CatchUpResult CatchUp(double elapsedS) => AdvanceTo(LastUpdatedS + elapsedS);

    private CatchUpResult AdvanceTo(double gameTimeS, bool exact)
    {
        double elapsed = gameTimeS - LastUpdatedS;
        if (gameTimeS > LastUpdatedS) LastUpdatedS = gameTimeS;
        else if (!exact) return default;
        // An exact catch-up (before a hit) also settles any remainder carried from an earlier query at the same time.
        if (Gas == null)
        {
            // Gas sim off: lit metal fires still burn over the elapsed time, in normal air.
            if (elapsed > 0) GasFireSim.BurnMetalWithoutGas(Ship, State, _config, elapsed);
            return default;
        }
        return Gas.CatchUpTo(TickAt(LastUpdatedS), State, exact);
    }

    /// <summary>Repairs the ship and restores a fresh atmosphere (at the current <see cref="LastUpdatedS"/>).</summary>
    public void Reset()
    {
        State = new ShipDamageState(Ship);
        if (Gas != null) Gas = new GasFireSim(Ship, _config);
        ClockOriginS = LastUpdatedS;
        ClearRecentHits();
    }

    /// <summary>Repairs the ship and restores a fresh atmosphere at game time <paramref name="gameTimeS"/>.</summary>
    public void Reset(double gameTimeS)
    {
        LastUpdatedS = gameTimeS;
        Reset();
    }

    // ---------------------------------------------------------------- recent hits (animation only)

    /// <summary>
    /// How many recent <see cref="HitReplay3D"/>s to keep for animation (default 16, 0 = off). This ring buffer is not part
    /// of the damage state and is not stored in snapshots.
    /// </summary>
    public int RecentHitsCapacity
    {
        get => _recent.Length;
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            var keep = RecentHits.Skip(Math.Max(0, _recentCount - value)).ToArray();
            _recent = new RecentHit[value];
            _recentStart = 0;
            _recentCount = 0;
            foreach (var h in keep) PushRecent(h);
        }
    }

    /// <summary>The most recent hits, oldest first.</summary>
    public IReadOnlyList<RecentHit> RecentHits
    {
        get
        {
            var list = new RecentHit[_recentCount];
            for (int i = 0; i < _recentCount; i++) list[i] = _recent[(_recentStart + i) % _recent.Length];
            return list;
        }
    }

    public void ClearRecentHits()
    {
        Array.Clear(_recent);
        _recentStart = _recentCount = 0;
    }

    private void PushRecent(RecentHit h)
    {
        int cap = _recent.Length;
        if (cap == 0) return;
        if (_recentCount < cap) _recent[(_recentStart + _recentCount++) % cap] = h;
        else
        {
            _recent[_recentStart] = h;
            _recentStart = (_recentStart + 1) % cap;
        }
    }

    // ---------------------------------------------------------------- snapshots

    /// <summary>
    /// Compact binary snapshot of the full damage state: module HP and flags, plate hit counters, the game clock and the
    /// whole gas / fire state (blocks, fine cells, holes, plumes, counters). Loading it reproduces the session exactly. The
    /// size depends on how much of the ship is damaged or active, never on the number of hits. Recent hits are not stored.
    /// </summary>
    public byte[] SaveSnapshot(SnapshotOptions? options = null)
    {
        options ??= SnapshotOptions.Default;
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(ClockOriginS);
            DamageSnapshot.WriteDamageState(w, Ship, State);
            Gas?.WriteState(w, options.IncludeGasEvents);
        }
        ushort flags = (ushort)((Gas != null ? DamageSnapshot.FlagAdaptive : 0) | (Gas != null && options.IncludeGasEvents ? DamageSnapshot.FlagGasEvents : 0));
        return DamageSnapshot.Wrap(flags, DamageSnapshot.ModelFingerprint(Ship), DamageSnapshot.ConfigFingerprint(_config), LastUpdatedS,
            ms.GetBuffer().AsSpan(0, (int)ms.Length));
    }

    /// <summary>
    /// Builds a session from a snapshot. The caller rebuilds <paramref name="ship"/> from its <see cref="ShipSpec"/> as usual
    /// and passes the same gas / fire config the snapshot was saved with. Never throws on bad data: returns false and a
    /// reason (bad magic, newer format version, corrupted bytes, a different ship or config, ...).
    /// </summary>
    public static bool TryLoadSnapshot(ShipModel ship, ReadOnlySpan<byte> data, GasFireConfig? config, out DamageSession? session, out string error)
    {
        session = null;
        if (!DamageSnapshot.TryReadInfo(data, out var info, out error)) return false;
        var s = new DamageSession(ship, info.Adaptive, config);
        if (!s.TryRestore(data, info, out error)) return false;
        session = s;
        return true;
    }

    /// <summary>
    /// Replaces this session's state with a snapshot (same ship and config). On failure the session is left unchanged and
    /// the reason is returned. <see cref="RecentHits"/> is cleared on success.
    /// </summary>
    public bool TryLoadSnapshot(ReadOnlySpan<byte> data, out string error)
    {
        if (!DamageSnapshot.TryReadInfo(data, out var info, out error)) return false;
        return TryRestore(data, info, out error);
    }

    private bool TryRestore(ReadOnlySpan<byte> data, SnapshotInfo info, out string error)
    {
        ulong model = DamageSnapshot.ModelFingerprint(Ship);
        if (info.ModelFingerprint != model)
        {
            error = $"snapshot is for a different ship model (fingerprint {info.ModelFingerprint:X16}, this ship {model:X16})";
            return false;
        }
        ulong cfg = DamageSnapshot.ConfigFingerprint(_config);
        if (info.Adaptive && info.ConfigFingerprint != cfg)
        {
            error = $"snapshot was saved with a different gas / fire config (fingerprint {info.ConfigFingerprint:X16}, this session {cfg:X16})";
            return false;
        }
        var state = new ShipDamageState(Ship);
        var gas = info.Adaptive ? new GasFireSim(Ship, _config) : null;
        double origin;
        try
        {
            using var ms = new MemoryStream(DamageSnapshot.Unwrap(data), writable: false);
            using var r = new BinaryReader(ms, System.Text.Encoding.UTF8);
            origin = r.ReadDouble();
            DamageSnapshot.ReadDamageState(r, state);
            gas?.ReadState(r, info.HasGasEvents);
            if (ms.Position != ms.Length) throw new SnapshotFormatException($"{ms.Length - ms.Position} unexpected trailing bytes");
        }
        catch (Exception e) when (e is SnapshotFormatException or EndOfStreamException or IOException or OverflowException
                                      or IndexOutOfRangeException or ArgumentException or InvalidOperationException
                                      or InvalidDataException)
        {
            error = e is EndOfStreamException ? "snapshot is truncated" : $"snapshot is malformed: {e.Message}";
            return false;
        }
        State = state;
        Gas = gas;
        LastUpdatedS = info.LastUpdatedS;
        ClockOriginS = origin;
        ClearRecentHits();
        error = "";
        return true;
    }
}
