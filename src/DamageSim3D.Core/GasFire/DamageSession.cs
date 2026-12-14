using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>
/// One ship under fire: the ballistic solver, the cumulative damage state and (optionally) the adaptive gas / fire
/// simulation. With <see cref="AdaptiveEnabled"/> off this is exactly the classic model: fuel fires are one-shot events
/// from the solver and nothing moves between shots. With it on, the solver records breaches, the gas sim vents, spreads
/// and burns between shots, applies fire damage over time and owns the <see cref="ShipDamageState.OnFire"/> flags.
/// </summary>
public sealed class DamageSession
{
    private readonly BallisticSolver3D _solver = new();
    private readonly GasFireConfig _config;

    public ShipModel Ship { get; }
    public ShipDamageState State { get; private set; }
    public GasFireSim? Gas { get; private set; }
    public bool AdaptiveEnabled => Gas != null;

    public DamageSession(ShipModel ship, bool adaptive = true, GasFireConfig? config = null)
    {
        Ship = ship;
        _config = config ?? new GasFireConfig();
        State = new ShipDamageState(ship);
        if (adaptive) Gas = new GasFireSim(ship, _config);
    }

    /// <summary>Turns the adaptive model on or off. Turning it on starts from a fresh atmosphere; off discards it.</summary>
    public void SetAdaptive(bool on)
    {
        if (on == AdaptiveEnabled) return;
        Gas = on ? new GasFireSim(Ship, _config) : null;
    }

    public HitReplay3D Fire(ShotRequest shot)
    {
        _solver.RecordBreaches = Gas != null;
        var r = _solver.Fire(Ship, State, shot);
        Gas?.ApplyShot(r, State);
        return r;
    }

    /// <summary>One gas / fire step (no-op when the adaptive model is off).</summary>
    public void Step() => Gas?.Step(State);

    /// <summary>Advances the gas / fire simulation by about <paramref name="seconds"/>. Returns the number of steps.</summary>
    public int Advance(double seconds)
    {
        if (Gas == null) return 0;
        int n = (int)Math.Round(seconds / Gas.Config.Dt);
        for (int i = 0; i < n; i++) Gas.Step(State);
        return n;
    }

    /// <summary>Repairs the ship and restores a fresh atmosphere.</summary>
    public void Reset()
    {
        State = new ShipDamageState(Ship);
        if (Gas != null) Gas = new GasFireSim(Ship, _config);
    }
}
