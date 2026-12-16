using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>
/// Leaked oxidiser and metal fires (docs/fire.md).
/// <list type="bullet">
/// <item>Oxidiser lost from a contents block (<see cref="HitReplay3D.ContentsLost"/>) whose material has an
/// <see cref="Model.MaterialSpec.OxidiserFraction"/> enters its module's space as O₂ (and inert gas for the rest), unless the
/// space is already open to vacuum.</item>
/// <item>Burnable structure (<see cref="Model.Module.BurnableMassKg"/>) is a second fuel species: once lit, it burns over time
/// in its module's space, using that space's O₂ and the oxygen burn factor; its self-oxidised share burns without air.</item>
/// </list>
/// </summary>
public sealed partial class GasFireSim
{
    // Burnable fuel slots: slot m < module count is module m's single burnable structure (ComponentSpec.BurnableMassKg);
    // slot module count + k is burnable material block k (ShipModel.BurnableBlocks). Without blocks the arrays are exactly the
    // per-module arrays of before (same snapshot bytes).
    private long[] _metal = Array.Empty<long>();
    private bool[] _metalLit = Array.Empty<bool>();
    private int _metalLitCount;
    private bool _hasMetal;

    /// <summary>Burnable structure still held by the sim for a module (kg; its <see cref="ComponentSpec.BurnableMassKg"/> structure).</summary>
    public double MetalKg(int module) => GasUnits.ToKg(_metal[module]);

    /// <summary>True while a module's structure is burning in the sim.</summary>
    public bool MetalBurning(int module) => _metalLit[module];

    /// <summary>kg still held by the sim of a burnable material block (<see cref="ShipModel.BurnableBlocks"/>).</summary>
    public double BurnableBlockKg(int block) => GasUnits.ToKg(_metal[Ship.Modules.Count + block]);

    /// <summary>True while a burnable material block is burning in the sim.</summary>
    public bool BurnableBlockBurning(int block) => _metalLit[Ship.Modules.Count + block];

    /// <summary>The module a fuel slot belongs to.</summary>
    private int SlotModule(int j) => j < Ship.Modules.Count ? j : Ship.BurnableBlocks[j - Ship.Modules.Count].ModuleIndex;

    /// <summary>The material of a fuel slot (null: none given).</summary>
    private MaterialSpec? SlotMaterial(int j) => j < Ship.Modules.Count ? Ship.Modules[j].BurnableMaterial : Ship.BurnableBlocks[j - Ship.Modules.Count].Material;

    /// <summary>kg that can burn in a fuel slot at the start.</summary>
    private float SlotMassKg(int j) => j < Ship.Modules.Count ? Ship.Modules[j].BurnableMassKg : Ship.BurnableBlocks[j - Ship.Modules.Count].MassKg;

    private void InitMetal()
    {
        int n = Ship.Modules.Count + Ship.BurnableBlocks.Count;
        _metal = new long[n];
        _metalLit = new bool[n];
        for (int m = 0; m < n; m++)
        {
            _metal[m] = GasUnits.ToUnits(SlotMassKg(m));
            Ledger.InitialMetal += _metal[m];
            if (_metal[m] > 0) _hasMetal = true;
        }
    }

    private void SetMetalLit(int j, bool on, string why)
    {
        if (_metalLit[j] == on) return;
        _metalLit[j] = on;
        _metalLitCount += on ? 1 : -1;
        int m = SlotModule(j);
        var mod = Ship.Modules[m];
        var b = SpaceBlock(mod.Space);
        if (on) Touch(b);
        string what = j < Ship.Modules.Count ? "structure" : (Ship.BurnableBlocks[j - Ship.Modules.Count].MaterialKey ?? "structure");
        AddEvent(on ? GasFireEventKind.MetalFireLit : GasFireEventKind.MetalFireOut, SpaceCount + m, mod.Box.Center,
            on ? $"{mod.Name} {what} burning" : $"{mod.Name} {what} fire {why}");
    }

    /// <summary>Phase 7 records of one shot: oxidiser leaks into the air, and metal burned at the hit / metal fires lit.</summary>
    private void ApplyContents(HitReplay3D replay, ShipDamageState? state)
    {
        if (replay.HasContentsLost)
        {
            foreach (var rec in replay.ContentsLost)
            {
                if (rec.BlockIndex >= 0) LeakOxidiser(rec);
                else if (_hasMetal && state?.BurnableKg == null && rec.ModuleIndex >= 0 && rec.ModuleIndex < Ship.Modules.Count)
                {
                    // No damage state: follow the records. A structure record (block -1, or −2 − k for burnable block k) means
                    // the fire is lit; the solver burns nothing at the hit, but a record that says it did (an older or hand-made
                    // one) is taken off first.
                    int bb = BallisticSolver3D.BurnableBlockOfRecord(rec.BlockIndex);
                    int m = bb >= 0 ? Ship.Modules.Count + bb : rec.ModuleIndex;
                    if (m >= _metal.Length) continue;
                    long u = Math.Min(_metal[m], GasUnits.ToUnits(rec.BurnedKg));
                    _metal[m] -= u; Ledger.InitialMetal -= u;
                    if (_metal[m] > 0) SetMetalLit(m, true, "");
                }
            }
        }
        if (!_hasMetal || state?.BurnableKg is not { } kg || state.MetalFire is not { } lit) return;
        int nm = Ship.Modules.Count;
        for (int m = 0; m < _metal.Length; m++)
        {
            // The damage state is the source of truth after a hit (the caller may also have changed it).
            float kgNow = m < nm ? kg[m] : state.BurnableBlockKg![m - nm];
            bool litNow = m < nm ? lit[m] : state.BurnableBlockFire![m - nm];
            long u = GasUnits.ToUnits(kgNow);
            if (u < _metal[m] && (_metal[m] - u) > _metal[m] * 1e-5 + 1000)
            {
                Ledger.InitialMetal -= _metal[m] - u;
                _metal[m] = u;
            }
            if (litNow && _metal[m] > 0) SetMetalLit(m, true, "");
        }
    }

    /// <summary>
    /// Oxidiser lost from a contents block enters its module's space. A space below <see cref="GasFireConfig.LeakVentBelowPressure"/>
    /// is open to vacuum: the leak goes overboard. Otherwise the space takes it up to <see cref="GasFireConfig.LeakMaxPressure"/>
    /// and the rest boils off overboard. Either way the ledger books it as injected (initial) and, for the part that goes
    /// overboard, vented.
    /// </summary>
    private void LeakOxidiser(ContentsLossRecord rec)
    {
        var blocks = Ship.ContentsBlocks;
        if (rec.BlockIndex >= blocks.Count) return;
        double frac = blocks[rec.BlockIndex].Material?.OxidiserFraction ?? double.NaN;
        if (!(frac > 0)) return;
        frac = Math.Min(1, frac);
        double kg = rec.VentedKg + rec.SpilledKg;
        if (!(kg > 0)) return;
        var mod = Ship.Modules[rec.ModuleIndex];
        var b = SpaceBlock(mod.Space);
        Refresh(b);
        var cfg = Config;
        double tAmb = cfg.AmbientTemperature;
        double take = 0;
        if (b.Pressure >= cfg.LeakVentBelowPressure)
        {
            double room = cfg.LeakMaxPressure * b.GasVolume / (GasUnits.R * Math.Max(b.MeanTemperature, 1)) - GasUnits.ToKg(b.TotalGas);
            take = Math.Clamp(room, 0, kg);
        }
        long o2In = GasUnits.ToUnits(take * frac), inertIn = GasUnits.ToUnits(take) - o2In;
        long o2Out = GasUnits.ToUnits((kg - take) * frac), inertOut = GasUnits.ToUnits(kg - take) - o2Out;
        Ledger.InitialO2 += o2In + o2Out; Ledger.InitialInert += inertIn + inertOut;
        Ledger.VentedO2 += o2Out; Ledger.VentedInert += inertOut;
        if (o2Out + inertOut > 0)
            AddEvent(GasFireEventKind.OxidiserVented, b.Index, mod.Box.Center, $"{GasUnits.ToKg(o2Out + inertOut):F1} kg oxidiser from {mod.Name} vented overboard");
        if (o2In + inertIn <= 0) return;
        var pkt = new GasPacket { O2 = o2In, Inert = inertIn, HeatW = (double)(o2In + inertIn) * tAmb };
        InjectGas(b, ref pkt);
        Touch(b);
        Refresh(b);
        AddEvent(GasFireEventKind.OxidiserLeak, b.Index, mod.Box.Center, $"{GasUnits.ToKg(o2In):F1} kg O2 from {mod.Name} into {b.Name}");
    }

    /// <summary>Spreads a gas packet over a block's fine cells and remainder in proportion to their gas volume (exact).</summary>
    private void InjectGas(CoarseBlock b, ref GasPacket pkt)
    {
        var p = b.Patch;
        if (p != null && p.Count > 0)
        {
            long wc = Math.Max(1, (long)Math.Round(b.CellGasVolume * 1e6));
            long wr = Math.Max(1, (long)Math.Round(RemainderVolume(b) * 1e6));
            long total = wc * p.Count + wr;
            for (int i = 0; i < p.Count; i++)
            {
                var part = pkt.TakeShare(wc, total);
                total -= wc;
                ref var c = ref p.Cells[i];
                GasOps.Put(ref c.O2, ref c.Inert, ref c.T, part);
            }
        }
        GasOps.Put(ref b.O2, ref b.Inert, ref b.T, pkt);
        pkt = default;
    }

    /// <summary>
    /// Burns every lit metal fire for <paramref name="dt"/> seconds in its module's space (coarse remainder):
    /// rate = MetalBurnRate × burnRateScale × ((1 − s)·φ + s), with s the self-oxidised share and φ the oxygen factor of the
    /// space's air (0 below <see cref="GasFireConfig.MetalMinO2Fraction"/> or <see cref="GasFireConfig.MinBurnPressure"/>).
    /// The air-fed part binds StoichO2 × kg of the space's O₂ into oxide. Heat warms the space; damage goes to the module.
    /// A fire with rate 0 goes out (starved); one with no metal left burns out.
    /// </summary>
    private void BurnMetal(double dt, ShipDamageState? state)
    {
        if (_metalLitCount == 0) return;
        var cfg = Config;
        for (int j = 0; j < _metal.Length; j++)
        {
            if (!_metalLit[j]) continue;
            int m = SlotModule(j);
            var mod = Ship.Modules[m];
            if (_metal[j] <= 0) { SetMetalLit(j, false, "burned out"); continue; }
            var b = SpaceBlock(mod.Space);
            var (rate, airShare, o2f) = MetalRate(j, b);
            if (rate <= 0) { SetMetalLit(j, false, "starved of oxygen"); continue; }
            long mb = Math.Min(_metal[j], Math.Max(1, (long)(rate * dt * GasUnits.UnitsPerKg)));
            double stoich = MetalStoich(j);
            long air = (long)(mb * airShare);
            long o2n = (long)Math.Round(air * stoich);
            if (o2n > b.O2)
            {
                long airMax = (long)(b.O2 / stoich);
                mb -= air - airMax;
                air = airMax;
                o2n = Math.Min(b.O2, (long)Math.Round(air * stoich));
            }
            if (mb <= 0) { SetMetalLit(j, false, "starved of oxygen"); continue; }
            _metal[j] -= mb; b.O2 -= o2n;
            Ledger.BurnedMetal += mb; Ledger.BoundO2 += o2n;
            double kg = GasUnits.ToKg(mb);
            double gkg = GasUnits.ToKg(b.O2 + b.Inert);
            double hoc = SlotMaterial(j) is { } mat && double.IsFinite(mat.HeatOfCombustionJKg) && mat.HeatOfCombustionJKg > 0
                ? mat.HeatOfCombustionJKg : cfg.FuelHeatOfCombustion;
            if (gkg > 0)
            {
                double t = b.T + kg * hoc * cfg.HeatRetainedFraction / (gkg * GasUnits.Cv);
                b.T = Math.Max(b.T, Math.Min(FlameCapAt(o2f), t));
            }
            _moduleBurning[m] = true;
            double dmg = kg * cfg.FireDamagePerKgFuel * _fireVulnerability[m];
            if (state != null && cfg.FireDamagesModules && dmg > 0 && state.Hp[m] > 0f)
            {
                float before = state.Hp[m], after = MathF.Max(0f, before - (float)dmg);
                state.Hp[m] = after;
                Stats.FireDamageHp += before - after;
                if (after <= 0f) AddEvent(GasFireEventKind.ModuleDestroyedByFire, SpaceCount + m, mod.Box.Center, $"{mod.Name} destroyed by fire");
            }
            Refresh(b);
            if (_metal[j] <= 0) SetMetalLit(j, false, "burned out");
        }
    }

    /// <summary>
    /// Metal fires with the gas sim off (<see cref="DamageSession"/> without the adaptive model): every lit structure
    /// (<see cref="ShipDamageState.MetalFire"/>) burns for <paramref name="seconds"/> in normal air, at
    /// <see cref="GasFireConfig.MetalBurnRate"/> × the material's fire.burnRateScale (the oxygen factor of normal air is 1, so
    /// the self-oxidised share makes no difference). There is no air to use up, so it burns until it burns out; it does no
    /// fire damage (the gas-off model has none). Returns the kg burned. A no-op for a ship without burnable structure.
    /// </summary>
    public static double BurnMetalWithoutGas(ShipModel ship, ShipDamageState state, GasFireConfig config, double seconds)
    {
        if (!(seconds > 0) || state.BurnableKg is not { } kg || state.MetalFire is not { } lit) return 0;
        double total = 0;
        for (int m = 0; m < kg.Length; m++)
        {
            if (!lit[m]) continue;
            if (kg[m] <= 0f) { lit[m] = false; continue; }
            var mod = ship.Modules[m];
            total += BurnWithoutGas(ref kg[m], ref lit[m], mod.BurnableMaterial, config, seconds);
        }
        if (state.BurnableBlockKg is { } bkg && state.BurnableBlockFire is { } blit)
            for (int k = 0; k < bkg.Length; k++)
            {
                if (!blit[k]) continue;
                if (bkg[k] <= 0f) { blit[k] = false; continue; }
                total += BurnWithoutGas(ref bkg[k], ref blit[k], ship.BurnableBlocks[k].Material, config, seconds);
            }
        return total;
    }

    private static double BurnWithoutGas(ref float kg, ref bool lit, MaterialSpec? material, GasFireConfig config, double seconds)
    {
        double scale = material?.Resolution is { } r && double.IsFinite(r.BurnRateScale) && r.BurnRateScale > 0 ? r.BurnRateScale : 1;
        double burn = Math.Min(kg, config.MetalBurnRate * scale * seconds);
        float left = (float)(kg - burn);
        double done = kg - left;
        kg = left > 0f ? left : 0f;
        if (kg <= 0f) lit = false;
        return done;
    }

    private double MetalStoich(int j) =>
        SlotMaterial(j) is { } mat && double.IsFinite(mat.StoichO2PerKg) && mat.StoichO2PerKg > 0
            ? Math.Max(0.01, mat.StoichO2PerKg) : Config.MetalStoichO2PerKg;

    /// <summary>Metal burn rate (kg/s), the air-fed share of it, and the space's O₂ mass fraction (coarse remainder).</summary>
    private (double Rate, double AirShare, double O2f) MetalRate(int j, CoarseBlock b)
    {
        var cfg = Config;
        var mod = Ship.Modules[SlotModule(j)];
        long gas = b.O2 + b.Inert;
        double o2f = gas > 0 ? (double)b.O2 / gas : 0;
        double sof = Math.Clamp(mod.Spec.SelfOxidisedFraction ?? 0f, 0f, 1f);
        bool air = o2f >= cfg.MetalMinO2Fraction && b.Pressure >= cfg.MinBurnPressure && b.O2 > 0;
        double phi = air ? OxygenBurnFactor(o2f) : 0;
        double scale = SlotMaterial(j)?.Resolution is { } r && double.IsFinite(r.BurnRateScale) && r.BurnRateScale > 0 ? r.BurnRateScale : 1;
        double a = (1 - sof) * phi, k = a + sof;
        return (cfg.MetalBurnRate * scale * k, k > 0 ? a / k : 0, o2f);
    }

    /// <summary>
    /// For the catch-up: the shortest time (s) a lit metal fire's metal, or its space's spare O₂ (above
    /// <see cref="GasFireConfig.MetalMinO2Fraction"/>), lasts at the current rate. Infinity when none burns.
    /// </summary>
    private double MetalTimeConstant()
    {
        double tau = double.PositiveInfinity;
        if (_metalLitCount == 0) return tau;
        for (int j = 0; j < _metal.Length; j++)
        {
            if (!_metalLit[j]) continue;
            var b = SpaceBlock(Ship.Modules[SlotModule(j)].Space);
            var (rate, airShare, _) = MetalRate(j, b);
            if (rate <= 0) return 0;
            tau = Math.Min(tau, GasUnits.ToKg(_metal[j]) / rate);
            double o2Rate = rate * airShare * MetalStoich(j);
            if (o2Rate > 0)
            {
                double spare = GasUnits.ToKg(b.O2) - Config.MetalMinO2Fraction * GasUnits.ToKg(b.O2 + b.Inert);
                if (spare > 0) tau = Math.Min(tau, spare / o2Rate);
            }
        }
        return tau;
    }

    private void SyncMetal(ShipDamageState state)
    {
        if (!_hasMetal || state.BurnableKg is not { } kg || state.MetalFire is not { } lit) return;
        int nm = Ship.Modules.Count;
        for (int j = 0; j < _metal.Length; j++)
        {
            if (SlotMassKg(j) <= 0) continue;
            if (j < nm) { kg[j] = (float)GasUnits.ToKg(_metal[j]); lit[j] = _metalLit[j]; }
            else { state.BurnableBlockKg![j - nm] = (float)GasUnits.ToKg(_metal[j]); state.BurnableBlockFire![j - nm] = _metalLit[j]; }
            if (_metalLit[j]) state.OnFire[SlotModule(j)] = true;
        }
    }

    private void WriteMetal(BinaryWriter w)
    {
        if (!_hasMetal) return;
        var l = Ledger;
        SnapshotIO.WriteVarLong(w, l.InitialMetal); SnapshotIO.WriteVarLong(w, l.BurnedMetal); SnapshotIO.WriteVarLong(w, l.BoundO2);
        foreach (long u in _metal) SnapshotIO.WriteVarLong(w, u);
        SnapshotIO.WriteBits(w, _metalLit);
    }

    private void ReadMetal(BinaryReader r)
    {
        if (!_hasMetal) return;
        var l = Ledger;
        l.InitialMetal = SnapshotIO.ReadVarLong(r); l.BurnedMetal = SnapshotIO.ReadVarLong(r); l.BoundO2 = SnapshotIO.ReadVarLong(r);
        for (int m = 0; m < _metal.Length; m++) _metal[m] = SnapshotIO.ReadVarLong(r);
        SnapshotIO.ReadBits(r, _metalLit);
        _metalLitCount = _metalLit.Count(x => x);
    }
}
