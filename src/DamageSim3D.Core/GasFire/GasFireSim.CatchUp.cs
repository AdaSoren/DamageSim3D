using System.Diagnostics;
using DamageSim3D.Core.Ballistics;

namespace DamageSim3D.Core.GasFire;

/// <summary>What one elapsed-time catch-up did.</summary>
/// <param name="TicksAdvanced">Simulated time covered, in <see cref="GasFireConfig.Dt"/> ticks.</param>
/// <param name="FineSteps">Fixed <see cref="GasFireSim.Step"/> calls (ignition, fast flows, fine blocks, plumes, fire sampling).</param>
/// <param name="MacroSteps">Big coarse steps (quiet leaks and cooling, nothing burning).</param>
/// <param name="FireMacroSteps">Big steady-fire steps (sampled burn and damage rates extrapolated).</param>
/// <param name="SkippedIdle">The rest of the gap was skipped because nothing could change any more.</param>
/// <param name="PendingTicks">Ticks not yet simulated (less than one big step), carried into the next catch-up.</param>
/// <param name="WallMilliseconds">Wall-clock cost (not part of the deterministic state).</param>
public readonly record struct CatchUpResult(long TicksAdvanced, int FineSteps, int MacroSteps, int FireMacroSteps, bool SkippedIdle,
    long PendingTicks, double WallMilliseconds);

public sealed partial class GasFireSim
{
    private double[] _blockRate = Array.Empty<double>();

    // Fire-rate sampling window (part of the state: saved in snapshots).
    private int _winTicks;
    private readonly double[] _winDamage;
    private double _lastShotTime = double.NegativeInfinity;

    private void ResetFireWindow()
    {
        _winTicks = 0;
        Array.Clear(_winDamage);
        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            var p = b.Patch;
            if (p == null) continue;
            p.WinFuel = p.WinO2 = 0;
            p.WinStartO2 = b.O2 + CellO2(p); // summed directly: no Refresh side effects on the fixed-step path
        }
    }

    /// <summary>
    /// Brings the simulation up to <paramref name="targetTick"/> in one call (elapsed-time catch-up, no regular tick needed).
    ///
    /// <para>The stepping is a pure function of the state. The next step is one of:</para>
    /// <list type="bullet">
    /// <item>one fixed <see cref="Step"/> while anything is igniting, venting fast, has fine blocks or plumes, or while a
    /// fire's rates are being sampled;</item>
    /// <item>one big steady-fire step: the burn and damage rates sampled over the last
    /// <see cref="GasFireConfig.CatchUpFireSampleTicks"/> fixed steps are extrapolated;</item>
    /// <item>one big coarse step (nothing burning, no fine blocks) whose length follows from the flow time constants.</item>
    /// </list>
    /// <para>Big steps are powers of two of ticks. When the next big step would pass the target it is not shortened: the
    /// catch-up stops and the remainder is carried (<see cref="CatchUpResult.PendingTicks"/>), so the result never depends
    /// on how a gap was chopped into catch-ups. Only with <paramref name="exact"/> (used before applying a hit at a known
    /// time) is the last step cut to land exactly on the target; a hit at the same game time does the same in every history.
    /// Once nothing can change any more (no active hole, fine block or plume) the rest of the gap is skipped.</para>
    /// </summary>
    public CatchUpResult CatchUpTo(long targetTick, ShipDamageState? state = null, bool exact = false)
    {
        long t0 = Stopwatch.GetTimestamp();
        long start = Tick;
        int fine = 0, macro = 0, fireMacro = 0;
        bool idle = false;
        var cfg = Config;
        while (Tick < targetTick)
        {
            ForceSettleForCatchUp();
            if (!IsActive)
            {
                Tick = targetTick;
                Time = Tick * cfg.Dt;
                idle = true;
                break;
            }
            long k;
            bool fire = AnyFire();
            if (fire)
            {
                k = PlanFireMacroTicks();
                if (k >= 2)
                {
                    if (Tick + k > targetTick)
                    {
                        if (!exact) break;
                        k = targetTick - Tick;
                    }
                    if (k >= 2)
                    {
                        FireMacroStep(k, state);
                        fireMacro++;
                        continue;
                    }
                }
            }
            else
            {
                if (_winTicks != 0) ResetFireWindow();
                k = PlanMacroTicks();
                if (k >= 2)
                {
                    if (Tick + k > targetTick)
                    {
                        if (!exact) break;
                        k = targetTick - Tick;
                    }
                    if (k >= 2)
                    {
                        MacroStep(k, state);
                        macro++;
                        continue;
                    }
                }
            }
            Step(state);
            Time = Tick * cfg.Dt;
            fine++;
        }
        UpdateStats();
        return new CatchUpResult(Tick - start, fine, macro, fireMacro, idle, Math.Max(0, targetTick - Tick),
            Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
    }

    /// <summary>
    /// A fire is in progress while any patch is burning or has burned and not yet been merged back (a smouldering fire
    /// flickers: cells starve and re-ignite as air mixes back in, so "burning right now" alone would keep restarting the
    /// rate sampling).
    /// </summary>
    private bool AnyFire()
    {
        if (_patchCount == 0) return false;
        foreach (int bi in _touched)
            if (_blocks[bi].Patch is { } p && (p.BurningCells > 0 || p.HadFire)) return true;
        return false;
    }

    /// <summary>
    /// Catch-up-only simplifications (pure functions of the state, so they do not depend on how a gap is chopped): old vent
    /// plumes are retired, and old fine patches with no fire, no kernel and nothing hot enough to re-ignite are merged.
    /// </summary>
    private void ForceSettleForCatchUp()
    {
        var cfg = Config;
        foreach (var h in _holes)
            if (h.Plume != null && Time - h.Plume.CreatedAt >= cfg.CatchUpPlumeMaxAge) RetirePlume(h);
        if (_patchCount == 0 || Tick % 25 != 0) return;
        foreach (int bi in _touched.ToArray())
        {
            var b = _blocks[bi];
            var p = b.Patch;
            if (p == null || p.BurningCells > 0 || Time - p.CreatedAt < cfg.CatchUpSettleAfter) continue;
            bool quiet = true;
            for (int i = 0; i < p.Count && quiet; i++)
            {
                ref var c = ref p.Cells[i];
                quiet = !c.Burning && c.Kernel <= 0f && c.T < cfg.IgnitionTemperature;
            }
            if (quiet) Merge(b);
        }
    }

    /// <summary>
    /// Shortest flow time constant over all holes with more than 2 kPa across them (mass to equalise ÷ flow, block mass ÷
    /// net flow, tank ullage and fuel ÷ liquid outflow), using the current block aggregates. Returns NaN when a flow is strong enough to open a vent plume
    /// (not quasi-steady).
    /// </summary>
    private double FlowTimeConstant()
    {
        var cfg = Config;
        if (_blockRate.Length < _blocks.Count) _blockRate = new double[_blocks.Count];
        Array.Clear(_blockRate);
        double minTau = double.PositiveInfinity;
        foreach (var h in _holes)
        {
            var a = _blocks[h.BlockA];
            var b = h.BlockB >= 0 ? _blocks[h.BlockB] : null;
            double pA = a.Pressure, pB = b?.Pressure ?? 0, dp = pA - pB;
            if (!h.Active && Math.Abs(dp) < cfg.HoleSettlePressure * 2) continue;
            // Nearly equalised holes do not limit the step: subsonic orifice flow goes as √Δp, so mass ÷ flow tends to zero,
            // but the exponential big-step form can at most equalise the two blocks, never overshoot.
            if (Math.Abs(dp) < cfg.HoleSettlePressure * 4) continue;
            var up = dp >= 0 ? a : b!;
            var down = dp >= 0 ? b : a;
            double pUp = Math.Max(pA, pB), pDown = Math.Min(pA, pB);
            double fl = up.IsFuelTank ? Math.Clamp(GasUnits.ToKg(up.TotalFuel) / cfg.FuelDensity / up.InternalVolume, 0, 0.95) : 0;
            double mdot = Orifice(cfg.Cd * h.Area * (1 - fl), pUp, up.MeanTemperature, pDown);
            double kU = GasUnits.R * up.MeanTemperature / up.GasVolume;
            double xEq = down == null ? GasUnits.ToKg(up.TotalGas) : (pUp - pDown) / (kU + GasUnits.R * down.MeanTemperature / down.GasVolume);
            if (mdot > 0 && xEq > 0) minTau = Math.Min(minTau, xEq / mdot);
            _blockRate[up.Index] += mdot;
            if (down != null) _blockRate[down.Index] += mdot;
            double fuelRate = 0;
            if (fl > 0 && pUp - pDown > 1000)
            {
                fuelRate = cfg.CdLiquid * h.Area * fl * Math.Sqrt(2 * cfg.FuelDensity * (pUp - pDown));
                if (fuelRate > 0)
                {
                    // Liquid leaving a tank grows its ullage (pressure drops) and empties it.
                    minTau = Math.Min(minTau, up.GasVolume * cfg.FuelDensity / fuelRate);
                    minTau = Math.Min(minTau, Math.Max(GasUnits.ToKg(up.TotalFuel), 1e-6) / fuelRate);
                }
            }
            if (h.Plume == null && !h.PlumeRetired && mdot + fuelRate >= cfg.PlumeMinFlow && mdot > 0 &&
                GasUnits.ToKg(up.TotalGas) / mdot < cfg.PlumeSlowTau) return double.NaN;
        }
        foreach (int bi in _touched)
        {
            double r = _blockRate[bi];
            if (r > 0) minTau = Math.Min(minTau, GasUnits.ToKg(Math.Max(_blocks[bi].TotalGas, 1)) / r);
        }
        return minTau;
    }

    /// <summary>Largest power of two of ticks, at most <paramref name="maxTicks"/>, not longer than <paramref name="maxSeconds"/>.</summary>
    private long PowerOfTwoTicks(double maxSeconds, int maxTicks)
    {
        long k = 1;
        while (k * 2 <= maxTicks) k *= 2;
        while (k > 1 && k * Config.Dt > maxSeconds) k >>= 1;
        return k;
    }

    /// <summary>
    /// Length of the next big coarse step in ticks, or 0 when the next step must be a fixed <see cref="Step"/>. Big steps
    /// are only taken with no fine blocks and no plume about to open, and are at most
    /// <see cref="GasFireConfig.CatchUpAccuracy"/> of the shortest flow time constant.
    /// </summary>
    private long PlanMacroTicks()
    {
        if (!IsSettled) return 0;
        foreach (int bi in _touched) Refresh(_blocks[bi]);
        double tau = FlowTimeConstant();
        if (double.IsNaN(tau)) return 0;
        double metalTau = MetalTimeConstant();
        long k = PowerOfTwoTicks(Math.Min(Config.CatchUpAccuracy * tau, Config.CatchUpFireAccuracy * metalTau), Config.CatchUpMaxStepTicks);
        return k >= 2 ? k : 0;
    }

    /// <summary>One big coarse step of <paramref name="ticks"/> ticks: hole flows (exponential form), coarse cooling.</summary>
    private void MacroStep(long ticks, ShipDamageState? state)
    {
        var cfg = Config;
        double dt = ticks * cfg.Dt;
        foreach (int bi in _touched) Refresh(_blocks[bi]);
        MacroFlows(dt);
        Array.Clear(_moduleBurning);
        CoolRemainders(dt);
        BurnMetal(dt, state);
        if (state != null) { ApplyFireDamage(state); SyncFireFlags(state); }
        else Array.Clear(_fireDamage);
        Tick += ticks;
        Time = Tick * cfg.Dt;
        Stats.MacroSteps++;
    }

    private void MacroFlows(double dt)
    {
        for (int i = 0; i < _holes.Count; i++)
        {
            var h = _holes[i];
            if (!h.Active)
            {
                double pa = _blocks[h.BlockA].Pressure, pb = h.BlockB >= 0 ? _blocks[h.BlockB].Pressure : 0;
                if (Math.Abs(pa - pb) < Config.HoleSettlePressure * 2) continue;
                SetActive(h, true);
            }
            FlowHole(h, dt, true);
        }
    }

    private void CoolRemainders(double dt)
    {
        double coarseCool = Math.Exp(-dt / Config.CoarseCoolingTimeConstant), tAmb = Config.AmbientTemperature;
        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            b.T = tAmb + (b.T - tAmb) * coarseCool;
        }
    }

    // ---------------------------------------------------------------- steady fire

    /// <summary>
    /// Length of the next steady-fire big step in ticks, or 0 to take a fixed step (sampling, or not steady). Steady means:
    /// no hit and no ignition for <see cref="GasFireConfig.CatchUpFireAfter"/> s (so no live kernel), no vent plume, quasi-steady hole
    /// flows and a full sampling window. The step is at most <see cref="GasFireConfig.CatchUpFireAccuracy"/> of the time
    /// any burning block's spare O₂ (above the starvation fraction) lasts at its net decline over the window (burning
    /// minus inflow), or the patch's fuel lasts at the sampled burn rate.
    /// </summary>
    private long PlanFireMacroTicks()
    {
        var cfg = Config;
        // Not steady yet: shortly after a hit or an ignition (also catches live ignition kernels), or while a plume vents.
        if (_plumeCount > 0 || Time - Math.Max(_lastShotTime, _ignitionTime) < Math.Max(cfg.CatchUpFireAfter, cfg.IgnitionKernelTime + cfg.Dt))
        {
            if (_winTicks != 0) ResetFireWindow();
            return 0;
        }
        if (_winTicks < cfg.CatchUpFireSampleTicks) return 0;
        double win = _winTicks * cfg.Dt;
        double minTau = double.PositiveInfinity;
        bool any = false;
        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            Refresh(b);
            var p = b.Patch;
            if (p == null || p.WinFuel <= 0) continue;
            any = true;
            // Net O₂ decline of the block over the window (burning minus what the holes bring in).
            double o2Decline = (p.WinStartO2 - (b.O2 + CellO2(p))) / win, fuelRate = p.WinFuel / win;
            double spareO2 = b.TotalO2 - cfg.MinO2Fraction * b.TotalGas;
            long cellFuel = 0;
            for (int i = 0; i < p.Count; i++) cellFuel += p.Cells[i].Fuel;
            if (spareO2 <= 0 || cellFuel <= 0) { minTau = 0; break; }
            if (o2Decline > 0) minTau = Math.Min(minTau, spareO2 / o2Decline);
            minTau = Math.Min(minTau, cellFuel / fuelRate);
        }
        if (!any) minTau = 0;
        double flowTau = minTau > 0 ? FlowTimeConstant() : 0;
        long k = 0;
        if (!double.IsNaN(flowTau) && minTau > 0)
        {
            k = PowerOfTwoTicks(Math.Min(cfg.CatchUpFireAccuracy * Math.Min(minTau, MetalTimeConstant()), cfg.CatchUpAccuracy * flowTau), cfg.CatchUpFireMaxStepTicks);
            // Not worth leaving the fixed steps for less than two sampling windows.
            if (k < 2L * cfg.CatchUpFireSampleTicks) k = 0;
        }
        // Either way the window restarts: after a big step, or to sample afresh when the fire is not steady enough.
        if (k == 0) ResetFireWindow();
        return k;
    }

    /// <summary>
    /// One steady-fire big step: each burning patch burns its sampled fuel and O₂ rates for the whole step (fuel from its
    /// cells in proportion to their fuel, O₂ from the whole block in proportion to where it is, products put where they
    /// were made), modules take their sampled fire damage rate, holes flow (exponential form) and remainders cool. Fine
    /// cell temperatures and the fire's shape are held (steady state). Exactly mass-conserving.
    /// </summary>
    private void FireMacroStep(long ticks, ShipDamageState? state)
    {
        var cfg = Config;
        double dt = ticks * cfg.Dt;
        double scale = dt / (_winTicks * cfg.Dt);
        foreach (int bi in _touched)
        {
            var b = _blocks[bi];
            var p = b.Patch;
            if (p == null || p.WinFuel <= 0) continue;
            BurnSteady(b, p, (long)(p.WinFuel * scale), (long)(p.WinO2 * scale));
        }
        foreach (int bi in _touched) Refresh(_blocks[bi]);
        MacroFlows(dt);
        CoolRemainders(dt);
        for (int m = 0; m < _fireDamage.Length; m++) _fireDamage[m] += _winDamage[m] * scale;
        BurnMetal(dt, state);
        if (state != null) { ApplyFireDamage(state); SyncFireFlags(state); }
        else Array.Clear(_fireDamage);
        Tick += ticks;
        Time = Tick * cfg.Dt;
        Stats.FireMacroSteps++;
        ResetFireWindow();
    }

    private void BurnSteady(CoarseBlock b, FinePatch p, long fuel, long o2)
    {
        var cells = p.Cells;
        int n = p.Count;
        // Fuel: from the patch cells in proportion to their fuel (then the remainder if the cells run dry). The flame
        // zone's gas is left as it is (steady state).
        long cellFuel = 0;
        for (int i = 0; i < n; i++) cellFuel += cells[i].Fuel;
        long fuelLeft = Math.Min(fuel, cellFuel + b.Fuel), burnedFuel = fuelLeft;
        if (cellFuel > 0)
        {
            double f = Math.Min(1.0, (double)fuelLeft / cellFuel);
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < n && fuelLeft > 0; i++)
                {
                    long t = Math.Min(fuelLeft, pass == 0 ? Math.Min(cells[i].Fuel, (long)(cells[i].Fuel * f)) : cells[i].Fuel);
                    cells[i].Fuel -= t; fuelLeft -= t;
                }
        }
        if (fuelLeft > 0) { b.Fuel -= fuelLeft; fuelLeft = 0; }
        // O₂: drawn from the compartment's air (the remainder), then from the cells if the remainder runs short. The
        // combustion products go into the remainder as inert gas.
        long o2Left = Math.Min(o2, b.O2 + CellO2(p));
        long burnedO2 = o2Left;
        long fromRem = Math.Min(o2Left, b.O2);
        b.O2 -= fromRem; o2Left -= fromRem;
        for (int i = 0; i < n && o2Left > 0; i++)
        {
            long t = Math.Min(o2Left, cells[i].O2);
            cells[i].O2 -= t; cells[i].Inert += t; o2Left -= t;
        }
        long toRemainder = burnedFuel + fromRem;
        b.Inert += toRemainder;
        Ledger.BurnedFuel += burnedFuel; Ledger.BurnedO2 += burnedO2; Ledger.ProducedInert += burnedFuel + burnedO2;
    }

    private static long CellO2(FinePatch p)
    {
        long s = 0;
        for (int i = 0; i < p.Count; i++) s += p.Cells[i].O2;
        return s;
    }
}
