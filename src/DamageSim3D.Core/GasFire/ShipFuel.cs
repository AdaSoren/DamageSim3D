using DamageSim3D.Core.Model;

namespace DamageSim3D.Core.GasFire;

/// <summary>
/// Caller-supplied materials in the gas / fire simulation (docs/materials.md, "Fire and fuel"):
/// <list type="bullet">
/// <item>the ship's fuel, from the <see cref="ComponentSpec.Contents"/> of its fuel tanks;</item>
/// <item>per-module fire vulnerability and hot-gas threshold, from <see cref="ComponentSpec.Material"/>.</item>
/// </list>
/// With none given, the config is returned unchanged (the same instance) and every module gets factor 1 and the config's
/// threshold, so results are bit-identical to a ship without materials.
/// </summary>
public static class ShipFuel
{
    private static bool Ok(double x) => double.IsFinite(x) && x > 0;

    /// <summary>
    /// The gas sim treats fuel as one species. When fuel tanks carry <see cref="ComponentSpec.Contents"/>, the ship's fuel is
    /// their blend, weighted by tank mass: density and heat of combustion and O₂ demand are mass-weighted means of the values given,
    /// the ignition temperature the lowest given (the most volatile fuel lights first). Values a contents spec does not give fall
    /// back to the config. A materials-file entry's fire.burnRateScale (mass-weighted mean) multiplies the config's burn
    /// rates. Returns <paramref name="config"/> itself when no tank has contents.
    /// </summary>
    public static GasFireConfig Apply(ShipModel ship, GasFireConfig config)
    {
        double wRho = 0, sRho = 0, wHoc = 0, sHoc = 0, wO2 = 0, sO2 = 0, wBurn = 0, sBurn = 0, ign = double.PositiveInfinity;
        double wSof = 0, sSof = 0, wAll = 0;
        bool any = false;
        foreach (var m in ship.Modules)
        {
            if (m.Category == ComponentCategory.FuelTank)
            {
                // Phase 7: self-oxidised share, mass-weighted over every fuel tank (unset = 0).
                double wt = Math.Max(m.Spec.MassKg, 1e-3);
                wAll += wt;
                if (m.Spec.SelfOxidisedFraction is { } f) { wSof += wt; sSof += wt * f; }
            }
            if (m.Category != ComponentCategory.FuelTank || m.Spec.Contents is not { } c) continue;
            any = true;
            double w = Math.Max(m.Spec.MassKg, 1e-3);
            if (Ok(c.DensityKgM3)) { wRho += w; sRho += w * c.DensityKgM3; }
            if (Ok(c.HeatOfCombustionJKg)) { wHoc += w; sHoc += w * c.HeatOfCombustionJKg; }
            if (Ok(c.StoichO2PerKg)) { wO2 += w; sO2 += w * c.StoichO2PerKg; }
            if (Ok(c.IgnitionTemperatureK)) ign = Math.Min(ign, c.IgnitionTemperatureK);
            // Burn rate: only from a materials-file entry (fire.burnRateScale), never derived.
            if (c.Resolution is { } r && Ok(r.BurnRateScale)) { wBurn += w; sBurn += w * r.BurnRateScale; }
        }
        if (!any && wSof == 0) return config;
        var cfg = config.Clone();
        if (wRho > 0) cfg.FuelDensity = sRho / wRho;
        if (wHoc > 0) cfg.FuelHeatOfCombustion = sHoc / wHoc;
        if (wO2 > 0) cfg.StoichO2PerFuel = Math.Max(0.1, sO2 / wO2);
        if (double.IsFinite(ign)) cfg.IgnitionTemperature = ign;
        if (wSof > 0)
        {
            // Fuel that brings its own oxidiser needs that much less O₂ from the air (floor: 1% of the demand, never 0).
            double sof = sSof / wAll;
            cfg.StoichO2PerFuel = Math.Max(0.01 * cfg.StoichO2PerFuel, cfg.StoichO2PerFuel * (1 - sof));
        }
        if (wBurn > 0)
        {
            double k = sBurn / wBurn;
            cfg.BurnRateBase *= k;
            cfg.BurnRatePerKgFuel *= k;
            cfg.MaxCellBurnRate *= k;
        }
        return cfg;
    }

    /// <summary>
    /// Per module: the fire / hot-gas damage multiplier (<see cref="DerivedMaterial.FireVulnerability"/>) and the hot-gas damage
    /// threshold (config threshold × <see cref="DerivedMaterial.HotGasThresholdScale"/>, at least ambient + 20 K). Modules without
    /// a material: 1 and the config threshold.
    /// </summary>
    public static (double[] Vulnerability, double[] HotGasThreshold) ModuleFireData(ShipModel ship, GasFireConfig config)
    {
        int n = ship.Modules.Count;
        var v = new double[n];
        var t = new double[n];
        for (int i = 0; i < n; i++)
        {
            if (ship.Modules[i].Spec.Material is { } mat)
            {
                var d = mat.Derived;
                v[i] = d.FireVulnerability;
                t[i] = Math.Max(config.AmbientTemperature + 20, config.HotGasDamageThreshold * d.HotGasThresholdScale);
            }
            else
            {
                v[i] = 1.0;
                t[i] = config.HotGasDamageThreshold;
            }
        }
        return (v, t);
    }
}
