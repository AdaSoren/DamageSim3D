namespace DamageSim3D.Core.Planet;

public enum PlanetMaterial : byte { Core = 0, Mantle, Crust, Sediment, Water, Impactor }

/// <summary>
/// Equation-of-state constants for one material. Cold pressure is a Tait/Murnaghan curve around the resting state,
/// p = P_rest + (P_rest + K/n)(φⁿ − 1), clamped at zero (no tension); heat adds Γ·E_th/V.
/// </summary>
public readonly record struct MaterialProps(string Name, double Density, double BulkModulus, double TaitN, double Gruneisen, bool Solid);

public static class PlanetMaterials
{
    public const int Count = 6;

    /// <summary><see cref="MaterialProps.Density"/> converts mass into "natural volume" near the surface (the dynamic zone).</summary>
    public static readonly MaterialProps[] Props =
    [
        new("core", 10_900, 3.0e11, 4, 1.0, true),
        new("mantle", 3_400, 1.3e11, 4, 0.8, true),
        new("crust", 2_900, 5.0e10, 4, 0.6, true),
        new("sediment", 2_000, 1.0e10, 4, 0.6, true),
        new("water", 1_025, 2.2e9, 7, 0.4, false),
        new("impactor", 2_865, 5.0e10, 4, 0.6, true),
    ];

    public static string Name(int k) => Props[k].Name;
}

/// <summary>Integer units of the two exact ledgers.</summary>
public static class PlanetUnits
{
    /// <summary>One mass unit = 1 tonne. A long holds a 400 km core block (≈9e17 t); planet totals use Int128.</summary>
    public const double KgPerMassUnit = 1_000;
    /// <summary>One energy unit = 1 kJ. The impact is ≈2.17e17 units.</summary>
    public const double JPerEnergyUnit = 1_000;

    public static long EnergyUnits(double joules) => (long)Math.Round(joules / JPerEnergyUnit);
}

public readonly record struct PlanetLayer(string Name, double InnerR, double OuterR, double Density, PlanetMaterial Material);

/// <summary>
/// A spherically layered Earth at rest: core, lower and upper mantle, oceanic crust, sediment and a 4 km ocean.
/// Gravity, potential and hydrostatic pressure are tabulated against radius; block masses come from exact
/// cube ∩ shell volumes.
/// </summary>
public sealed class PlanetModel
{
    public const double G = 6.674_30e-11;
    public const double TargetMassKg = 5.972e24;

    public readonly PlanetLayer[] Layers;
    /// <summary>Sea level radius (m).</summary>
    public readonly double R;
    public readonly double SeaFloorR;
    public readonly double TotalMassKg;
    public double GM => G * TotalMassKg;

    // Tables: fine (5 m) over the top 150 km, coarse (500 m) below.
    private const double FineSpan = 150_000, FineStep = 5, CoarseStep = 500;
    private readonly double _fineStart;
    private readonly double[] _pFine, _phiFine, _gFine, _pCoarse, _phiCoarse, _gCoarse;
    private readonly double _phiSea;

    public PlanetModel()
    {
        const double rCore = 3_480_000, rLm = 5_701_000, rUm = 6_359_500, rCrust = 6_366_500, rSed = 6_367_000, rSea = 6_371_000;
        double core = 10_900, um = 3_400, crust = 2_900, sed = 2_000, water = 1_025;
        double Vb(double r) => 4.0 / 3.0 * Math.PI * r * r * r;
        double known = core * Vb(rCore) + um * (Vb(rUm) - Vb(rLm)) + crust * (Vb(rCrust) - Vb(rUm)) + sed * (Vb(rSed) - Vb(rCrust))
                       + water * (Vb(rSea) - Vb(rSed));
        double lm = (TargetMassKg - known) / (Vb(rLm) - Vb(rCore));
        Layers =
        [
            new("core", 0, rCore, core, PlanetMaterial.Core),
            new("lower mantle", rCore, rLm, lm, PlanetMaterial.Mantle),
            new("upper mantle", rLm, rUm, um, PlanetMaterial.Mantle),
            new("crust", rUm, rCrust, crust, PlanetMaterial.Crust),
            new("sediment", rCrust, rSed, sed, PlanetMaterial.Sediment),
            new("ocean", rSed, rSea, water, PlanetMaterial.Water),
        ];
        R = rSea;
        SeaFloorR = rSed;
        TotalMassKg = Layers.Sum(l => l.Density * (Vb(l.OuterR) - Vb(l.InnerR)));

        _fineStart = R - FineSpan;
        int nf = (int)(FineSpan / FineStep) + 1, nc = (int)(_fineStart / CoarseStep) + 2;
        _pFine = new double[nf]; _phiFine = new double[nf]; _gFine = new double[nf];
        _pCoarse = new double[nc]; _phiCoarse = new double[nc]; _gCoarse = new double[nc];

        // Integrate inward from the surface: dP/dr = −ρg, dΦ/dr = g, with 1 m (fine) / 50 m (coarse) midpoint sub-steps.
        double p = 0, phi = -GM / R;
        _phiSea = phi;
        double r = R;
        _pFine[nf - 1] = 0; _phiFine[nf - 1] = phi; _gFine[nf - 1] = GravityExact(R);
        for (int i = nf - 2; i >= 0; i--)
        {
            double target = _fineStart + i * FineStep;
            Integrate(ref r, ref p, ref phi, target, 1.0);
            _pFine[i] = p; _phiFine[i] = phi; _gFine[i] = GravityExact(r);
        }
        // Coarse table from _fineStart down to 0 (index j ↔ radius j·CoarseStep).
        double rc = r, pc = p, phic = phi;
        int top = (int)Math.Floor(_fineStart / CoarseStep);
        for (int j = nc - 1; j > top; j--) { _pCoarse[j] = p; _phiCoarse[j] = phi; _gCoarse[j] = GravityExact(_fineStart); }
        for (int j = top; j >= 0; j--)
        {
            Integrate(ref rc, ref pc, ref phic, j * CoarseStep, 50.0);
            _pCoarse[j] = pc; _phiCoarse[j] = phic; _gCoarse[j] = GravityExact(Math.Max(rc, 1));
        }
    }

    private void Integrate(ref double r, ref double p, ref double phi, double target, double sub)
    {
        while (r > target + 1e-9)
        {
            double step = Math.Min(sub, r - target);
            double mid = r - 0.5 * step;
            double g = GravityExact(mid);
            p += DensityAt(mid) * g * step;
            phi -= g * step;
            r -= step;
        }
    }

    public double DensityAt(double r)
    {
        foreach (var l in Layers)
            if (r < l.OuterR) return l.Density;
        return 0;
    }

    public PlanetMaterial MaterialAt(double r)
    {
        foreach (var l in Layers)
            if (r < l.OuterR) return l.Material;
        return PlanetMaterial.Water;
    }

    public double MassInside(double r)
    {
        double m = 0;
        foreach (var l in Layers)
        {
            if (r <= l.InnerR) break;
            double ro = Math.Min(r, l.OuterR);
            m += l.Density * 4.0 / 3.0 * Math.PI * (ro * ro * ro - l.InnerR * l.InnerR * l.InnerR);
        }
        return m;
    }

    /// <summary>Gravity magnitude (m/s²) at radius r, from the enclosed mass.</summary>
    public double GravityExact(double r) => r <= 0 ? 0 : G * MassInside(r) / (r * r);

    /// <summary>Gravity magnitude from the tables (outside: GM/r²).</summary>
    public double Gravity(double r)
    {
        if (r >= R) return GM / (r * r);
        return Lookup(r, _gFine, _gCoarse);
    }

    /// <summary>Hydrostatic pressure of the resting planet (Pa); zero above sea level.</summary>
    public double RestPressure(double r) => r >= R ? 0 : Lookup(r, _pFine, _pCoarse);

    /// <summary>Gravitational potential relative to sea level (J/kg): Φ(r) − Φ(R). Negative below the surface.</summary>
    public double PhiRel(double r) => r >= R ? GM / R - GM / r : Lookup(r, _phiFine, _phiCoarse) - _phiSea;

    /// <summary>Absolute potential (zero at infinity), for escape checks.</summary>
    public double PhiAbs(double r) => r >= R ? -GM / r : Lookup(r, _phiFine, _phiCoarse);

    private double Lookup(double r, double[] fine, double[] coarse)
    {
        if (r >= _fineStart)
        {
            double x = (r - _fineStart) / FineStep;
            int i = Math.Min((int)x, fine.Length - 2);
            double f = x - i;
            return fine[i] + (fine[i + 1] - fine[i]) * f;
        }
        else
        {
            double x = Math.Max(r, 0) / CoarseStep;
            int i = Math.Min((int)x, coarse.Length - 2);
            double f = x - i;
            return coarse[i] + (coarse[i + 1] - coarse[i]) * f;
        }
    }

    /// <summary>Mass (kg) of each material inside an axis-aligned cube (centre, edge h) of the resting planet.</summary>
    public void CubeMasses(double cx, double cy, double cz, double h, Span<double> massKg)
    {
        massKg.Clear();
        double hh = 0.5 * h;
        double dx = Math.Max(0, Math.Abs(cx) - hh), dy = Math.Max(0, Math.Abs(cy) - hh), dz = Math.Max(0, Math.Abs(cz) - hh);
        double rmin = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        double ax = Math.Abs(cx) + hh, ay = Math.Abs(cy) + hh, az = Math.Abs(cz) + hh;
        double rmax = Math.Sqrt(ax * ax + ay * ay + az * az);
        if (rmin >= R) return;
        double vol = h * h * h;
        // Single layer: exact.
        foreach (var l in Layers)
        {
            if (rmin >= l.InnerR && rmax <= l.OuterR)
            {
                massKg[(int)l.Material] += l.Density * vol;
                return;
            }
        }
        int n = h > 50_000 ? 48 : 24;
        double below = 0; // volume inside the previous boundary
        foreach (var l in Layers)
        {
            double inside = l.OuterR <= rmin ? 0 : l.OuterR >= rmax ? vol : CubeBallVolume(cx, cy, cz, h, l.OuterR, n);
            double v = Math.Max(0, inside - below);
            massKg[(int)l.Material] += l.Density * v;
            below = Math.Max(below, inside);
            if (l.OuterR >= rmax) break;
        }
    }

    /// <summary>
    /// Volume of cube ∩ ball(0, radius). Integrates over the two axes across the dominant direction of the cube centre, where
    /// the sphere is a smooth graph, with the extent along the dominant axis exact.
    /// </summary>
    public static double CubeBallVolume(double cx, double cy, double cz, double h, double radius, int n)
    {
        double hh = 0.5 * h, r2 = radius * radius;
        // Put the dominant axis in 'a'.
        double a = cx, u = cy, w = cz;
        if (Math.Abs(cy) >= Math.Abs(a) && Math.Abs(cy) >= Math.Abs(cz)) { a = cy; u = cx; w = cz; }
        else if (Math.Abs(cz) >= Math.Abs(a) && Math.Abs(cz) >= Math.Abs(cy)) { a = cz; u = cx; w = cy; }
        double d = h / n, sum = 0;
        for (int i = 0; i < n; i++)
        {
            double uu = u - hh + (i + 0.5) * d;
            double u2 = uu * uu;
            for (int j = 0; j < n; j++)
            {
                double ww = w - hh + (j + 0.5) * d;
                double s2 = r2 - u2 - ww * ww;
                if (s2 <= 0) continue;
                double s = Math.Sqrt(s2);
                double lo = Math.Max(a - hh, -s), hi = Math.Min(a + hh, s);
                if (hi > lo) sum += hi - lo;
            }
        }
        return sum * d * d;
    }
}
