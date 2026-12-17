using DamageSim3D.Core.Planet;

namespace DamageSim3D.Core.Bodies;

/// <summary>What a cell of an <see cref="ImpactCrossSection"/> shows.</summary>
public enum SectionCell : byte
{
    /// <summary>Air outside the fireball and the drawn blast.</summary>
    Air,
    /// <summary>Inside the fireball (the surface fireball, or the air burst's).</summary>
    Fireball,
    /// <summary>Air inside the blast dome (overpressure ≥ <see cref="CrossSectionOptions.BlastLevelPa"/>).</summary>
    Blast,
    /// <summary>Water over the target: in the transient water cavity and its rim wave by default, or up to the original water surface when refilled.</summary>
    Water,
    /// <summary>Ejecta deposit outside the crater rim.</summary>
    Ejecta,
    /// <summary>Fallback breccia inside the crater.</summary>
    Fallback,
    /// <summary>Impact melt.</summary>
    Melt,
    /// <summary>Rock fractured under the crater.</summary>
    Fractured,
    /// <summary>Undisturbed rock.</summary>
    Bedrock,
}

/// <summary>Size and content of an <see cref="ImpactCrossSection"/>. NaN extents are chosen from the crater and fireball.</summary>
public sealed record CrossSectionOptions
{
    public static readonly CrossSectionOptions Default = new();

    /// <summary>Cells across (default 256) and down (default 128), each at least 2. Cells need not be square.</summary>
    public int Columns { get; init; } = 256;
    /// <inheritdoc cref="Columns"/>
    public int Rows { get; init; } = 128;
    /// <summary>Half width (m) each side of the impact point; NaN = 3 final crater radii (at least 1.5 fireball radii, 100 m).</summary>
    public double HalfWidthM { get; init; } = double.NaN;
    /// <summary>Height (m) above the original ground; NaN = 1.2 × the top of the fireball, at least a quarter of the half width.</summary>
    public double HeightAboveM { get; init; } = double.NaN;
    /// <summary>Depth (m) below the original ground; NaN = 1.5 × (final floor + fallback + melt + fractured zone), at least a quarter of the half width.</summary>
    public double DepthBelowM { get; init; } = double.NaN;
    /// <summary>Overpressure (Pa) whose reach is drawn as the blast dome; default 24 kPa (light structures half destroyed). 0 or NaN: no dome.</summary>
    public double BlastLevelPa { get; init; } = 24_000;
    /// <summary>Draw the fireball (default true). It is drawn over everything above the surface, the crater bowl included.</summary>
    public bool ShowFireball { get; init; } = true;
    /// <summary>Compass bearing (degrees) the section's +x points to; null = downrange when the impactor has a heading, else north.</summary>
    public double? BearingDeg { get; init; }
    /// <summary>
    /// With water, draw the transient water cavity (opened below the original water surface) and the raised rim wave outside
    /// it (default true). False: the earlier picture, with the water filled flat up to its original surface.
    /// </summary>
    public bool ShowTransientWaterCavity { get; init; } = true;
}

/// <summary>
/// A vertical section through the impact point, for show only (the colony damage model does the damage): a grid of
/// <see cref="SectionCell"/>s, row 0 at the top, x from <see cref="XMinM"/> (column 0) to <see cref="XMaxM"/>, z (up) from
/// <see cref="ZMaxM"/> (row 0) to <see cref="ZMinM"/>, z = 0 the original ground. Also the surface line and the blast and
/// fireball sizes, so a game can draw it as cells or as lines. Built in well under a millisecond. See docs/body-scenes.md, "Scene 3".
/// </summary>
public sealed record ImpactCrossSection
{
    public required GroundImpactResult Ground { get; init; }
    public int Columns { get; init; }
    public int Rows { get; init; }
    public double XMinM { get; init; }
    public double XMaxM { get; init; }
    public double ZMinM { get; init; }
    public double ZMaxM { get; init; }
    public double CellWidthM => (XMaxM - XMinM) / Columns;
    public double CellHeightM => (ZMaxM - ZMinM) / Rows;
    /// <summary>Compass bearing (degrees) of +x.</summary>
    public double BearingDeg { get; init; }
    /// <summary>Cells, row-major (index row × Columns + column).</summary>
    public required SectionCell[] Cells { get; init; }
    /// <summary>Elevation of the solid surface (m) at each column's centre.</summary>
    public required double[] SurfaceM { get; init; }
    /// <summary>
    /// Elevation of the top of the water (m, above the sea floor) at each column's centre: the cavity floor, the rim wave, or the
    /// rock surface where the cavity has emptied the water. Equal to <see cref="SurfaceM"/> where there is no water. Null for
    /// sections built before this was added.
    /// </summary>
    public double[]? WaterSurfaceM { get; init; }
    /// <summary>Fireball: centre (x, z) and radius (m); radius 0 when there is none.</summary>
    public double FireballCentreXM { get; init; }
    public double FireballCentreZM { get; init; }
    public double FireballRadiusM { get; init; }
    /// <summary>Ground reach (m) of <see cref="CrossSectionOptions.BlastLevelPa"/> towards +x and −x (NaN when not reached).</summary>
    public double BlastReachPlusXM { get; init; }
    public double BlastReachMinusXM { get; init; }

    public SectionCell At(int column, int row) => Cells[row * Columns + column];
    /// <summary>x (m) of a column's centre and z (m) of a row's centre.</summary>
    public double ColumnX(int column) => XMinM + (column + 0.5) * CellWidthM;
    public double RowZ(int row) => ZMaxM - (row + 0.5) * CellHeightM;

    /// <summary>The section of a ground impact.</summary>
    public static ImpactCrossSection Build(GroundImpactResult ground, CrossSectionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(ground);
        var o = options ?? CrossSectionOptions.Default;
        if (o.Columns < 2 || o.Rows < 2) throw new ArgumentOutOfRangeException(nameof(options), $"{o.Columns} × {o.Rows}", "at least 2 × 2 cells");
        if ((long)o.Columns * o.Rows > 16_000_000) throw new ArgumentOutOfRangeException(nameof(options), $"{o.Columns} × {o.Rows}", "at most 16 million cells");
        static void Extent(double v, string n) { if (!double.IsNaN(v) && !(double.IsFinite(v) && v > 0)) throw new ArgumentOutOfRangeException(n, v, $"{n} must be NaN or a finite number > 0"); }
        Extent(o.HalfWidthM, nameof(o.HalfWidthM)); Extent(o.HeightAboveM, nameof(o.HeightAboveM)); Extent(o.DepthBelowM, nameof(o.DepthBelowM));
        if (o.BearingDeg is { } bd && !double.IsFinite(bd)) throw new ArgumentOutOfRangeException(nameof(o.BearingDeg), bd, "bearing must be finite");

        var fx = ground.Effects;
        double bearing = Compass.Normalize(o.BearingDeg ?? (fx.IsOriented ? fx.DownrangeBearingDeg : 0));

        // Fireball: the air burst's when there is one (centre at its height, over ground zero), else the surface fireball.
        double fbR, fbX = 0, fbZ = 0;
        if (fx.HasAirBurst && fx.AirBurstEnergyJ > 0 && (fx.GroundImpactor is null || fx.AirBurstFireballRadiusM >= fx.FireballRadiusM))
        {
            fbR = fx.AirBurstFireballRadiusM;
            fbZ = fx.AirBurstHeightM;
            if (fx.AirBurstGroundZeroOffsetM > 0)
                fbX = fx.AirBurstGroundZeroOffsetM * Math.Cos(Compass.Difference(bearing, fx.Impactor.ComesFromDeg!.Value) * Math.PI / 180);
        }
        else fbR = fx.EnergyJ > 0 ? fx.FireballRadiusM : 0;

        double rf = ground.FinalRadiusM;
        double half = !double.IsNaN(o.HalfWidthM) ? o.HalfWidthM : Math.Max(Math.Max(3 * rf, 1.5 * (fbR + Math.Abs(fbX))), 100);
        double fireTop = fbR > 0 ? fbZ + fbR : 0;
        double above = !double.IsNaN(o.HeightAboveM) ? o.HeightAboveM : Math.Max(Math.Max(1.2 * fireTop, 0.25 * half), 1.5 * ground.RimHeightM);
        double water = ground.Target.WaterDepthM;
        bool cavity = water > 0 && o.ShowTransientWaterCavity && ground.WaterTransientDiameterM > 0;
        if (cavity)
        {
            // Frame the water cavity and its rim wave: out to twice the rim-wave peak, up to the wave top.
            if (double.IsNaN(o.HalfWidthM)) half = Math.Max(half, 2 * ground.RimWavePeakRadiusM);
            if (double.IsNaN(o.HeightAboveM)) above = Math.Max(above, 1.1 * (water + ground.RimWaveAmplitudeM));
        }
        double fracture = ground.Options.FractureDepthFactor * ground.TransientDepthM;
        var centre = ground.ProfileAt(0);
        double deepest = Math.Max(0, -centre.BedrockTopM) + fracture;
        double below = !double.IsNaN(o.DepthBelowM) ? o.DepthBelowM : Math.Max(1.5 * deepest, 0.25 * half);

        // Blast reach along ±x (the surface burst and any air burst, with the heading's stretch).
        double level = o.BlastLevelPa;
        double reachPlus = double.NaN, reachMinus = double.NaN;
        if (double.IsFinite(level) && level > 0)
        {
            reachPlus = BlastReach(fx, bearing, level);
            reachMinus = BlastReach(fx, bearing + 180, level);
        }

        int nc = o.Columns, nr = o.Rows;
        double dx = 2 * half / nc, dz = (above + below) / nr;
        var cells = new SectionCell[nc * nr];
        var surf = new double[nc];
        double rimR = rf;
        var waterTop = new double[nc];
        for (int c = 0; c < nc; c++)
        {
            double x = -half + (c + 0.5) * dx, r = Math.Abs(x);
            var p = ground.ProfileAt(r);
            surf[c] = p.SurfaceM;
            double wTop = cavity ? Math.Max(ground.WaterSurfaceAt(r, p.SurfaceM), p.SurfaceM) : water;
            waterTop[c] = water > 0 ? Math.Max(wTop, p.SurfaceM) : p.SurfaceM;
            double reach = x >= 0 ? reachPlus : reachMinus;
            double fracBottom = rimR > 0 && r < rimR ? p.BedrockTopM - fracture * (1 - r * r / (rimR * rimR)) : p.BedrockTopM;
            for (int row = 0; row < nr; row++)
            {
                double z = above - (row + 0.5) * dz;
                SectionCell k;
                if (z > p.SurfaceM)
                {
                    double ddx = x - fbX, ddz = z - fbZ;
                    if (o.ShowFireball && fbR > 0 && ddx * ddx + ddz * ddz <= fbR * fbR) k = SectionCell.Fireball;
                    else if (water > 0 && z <= wTop) k = SectionCell.Water;
                    else if (reach > 0 && x * x + z * z <= reach * reach) k = SectionCell.Blast;
                    else k = SectionCell.Air;
                }
                else if (z > p.BedrockTopM)
                {
                    if (r >= rimR) k = SectionCell.Ejecta;
                    else if (z > p.BedrockTopM + p.MeltThicknessM) k = SectionCell.Fallback;
                    else k = SectionCell.Melt;
                }
                else k = z > fracBottom ? SectionCell.Fractured : SectionCell.Bedrock;
                cells[row * nc + c] = k;
            }
        }
        return new ImpactCrossSection
        {
            Ground = ground, Columns = nc, Rows = nr, XMinM = -half, XMaxM = half, ZMinM = -below, ZMaxM = above, BearingDeg = bearing,
            Cells = cells, SurfaceM = surf, WaterSurfaceM = waterTop, FireballCentreXM = fbX, FireballCentreZM = fbZ, FireballRadiusM = fbR,
            BlastReachPlusXM = reachPlus, BlastReachMinusXM = reachMinus,
        };
    }

    /// <summary>The section through the impact of a colony assessment (closed form or from a planet run), on <paramref name="target"/>.</summary>
    public static ImpactCrossSection ForColonyContext(ColonyImpactContext context, GroundTargetSpec target, CrossSectionOptions? options = null, GroundImpactOptions? groundOptions = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Build(GroundImpact.FromEffects(context.Effects, target, groundOptions), options);
    }

    /// <summary>Ground distance (m) out to which the overpressure is at least <paramref name="level"/> in direction <paramref name="bearing"/>.</summary>
    private static double BlastReach(ImpactEffects fx, double bearing, double level)
    {
        double stretch = fx.ReachFactor(DamageMechanism.Airblast, bearing);
        double surface = fx.EnergyJ > 0 ? fx.RadiusWhere(fx.SurfaceBurstOverpressurePa, level) * stretch : double.NaN;
        double air = fx.HasAirBurst && fx.AirBurstEnergyJ > 0 ? fx.RadiusWhere(fx.AirBurstOverpressurePa, level) : double.NaN;
        if (double.IsNaN(surface)) return air;
        if (double.IsNaN(air)) return surface;
        return Math.Max(surface, air);
    }
}
