using System.Globalization;
using DamageSim3D.Core.Bodies;
using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Water-layer drag (Collins et al. 2005, eq. 65*) and the transient water cavity and rim wave.</summary>
public class SeaDragWaterCavityTests(ITestOutputHelper output)
{
    /// <summary>A 1 km rubble pile, porosity 0.3: 2,000 kg/m³ (test input), at 20 km/s.</summary>
    internal static ImpactorSpec Rubble1km(double angle, double rho = 2000)
    {
        double r = 500;
        return new ImpactorSpec(rho * 4.0 / 3 * Math.PI * r * r * r, r, 20_000, angle);
    }

    private static readonly GroundTargetSpec Sea4km = GroundTargetSpec.EarthLike(2500) with { WaterDepthM = 4000 };

    [Theory]
    [InlineData(45)]
    [InlineData(90)]
    public void RubblePile_OnFourKmOfSea_KeepsKilometresPerSecond_AndOpensAWaterCavity(double angle)
    {
        var g = GroundImpact.Resolve(Rubble1km(angle), Sea4km);
        double sinT = Math.Sin(angle * Math.PI / 180);
        // Old code: the atmospheric drag coefficient 2 gave about 46 m/s (90°) and 9 m/s (45°).
        double expected = 20_000 * Math.Exp(-1.5 * 1000 * 0.877 * 4000 / (2000 * 1000 * sinT));
        Assert.Equal(expected, g.RockImpactSpeedMs, 6);
        Assert.True(g.RockImpactSpeedMs > 300, $"sea-floor speed {g.RockImpactSpeedMs}");
        Assert.Equal(20_000, g.WaterSurfaceSpeedMs, 6);
        // Water crater: 1.365 (ρi/ρw)^⅓ ..., about 15–18 km.
        double dw = 1.365 * Math.Cbrt(2000.0 / 1000) * Math.Pow(1000, 0.78) * Math.Pow(20_000, 0.44) * Math.Pow(9.81, -0.22) * Math.Cbrt(sinT);
        Assert.Equal(dw, g.WaterTransientDiameterM, 6);
        Assert.Equal(dw / (2 * Math.Sqrt(2)), g.WaterTransientDepthM, 6);
        Assert.True(g.WaterCavityReachesSeaFloor);
        Assert.Equal(Math.Min(dw / 14.1, 4000), g.RimWaveAmplitudeM, 6);
        Assert.Equal(0.75 * dw, g.RimWavePeakRadiusM, 6);
        Assert.Equal(0.06 * 4000, g.CollapseWaveAmplitudeM, 6);   // 4 km > 2 km
        Assert.True(g.TransientDiameterM > 1000, "a rock crater is still made");

        var s = ImpactCrossSection.Build(g);
        Assert.NotNull(s.WaterSurfaceM);
        int cavityCols = 0, waveCols = 0, airInCavity = 0;
        for (int c = 0; c < s.Columns; c++)
        {
            double r = Math.Abs(s.ColumnX(c));
            if (r < 0.3 * dw / 2 && s.WaterSurfaceM![c] <= s.SurfaceM[c] + 1e-9) cavityCols++;
            if (r > dw / 2 && r < g.RimWavePeakRadiusM && s.WaterSurfaceM![c] > 4000 + 0.5 * g.RimWaveAmplitudeM) waveCols++;
        }
        for (int row = 0; row < s.Rows; row++)
        {
            double z = s.RowZ(row);
            if (z > 500 && z < 3500 && s.At(s.Columns / 2, row) is SectionCell.Air or SectionCell.Fireball) airInCavity++;
        }
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{angle}°: sea-floor speed {g.RockImpactSpeedMs:F0} m/s; rock transient {g.TransientDiameterM:F0} m, final {g.FinalDiameterM:F0} m, depth {g.FinalDepthM:F0} m; " +
            $"water crater {g.WaterTransientDiameterM:F0} m across, {g.WaterTransientDepthM:F0} m deep (reaches floor {g.WaterCavityReachesSeaFloor}); " +
            $"rim wave {g.RimWaveAmplitudeM:F0} m at {g.RimWavePeakRadiusM:F0} m; collapse wave {g.CollapseWaveAmplitudeM:F0} m; " +
            $"section {s.Columns}×{s.Rows}, x ±{s.XMaxM:F0} m, z {s.ZMinM:F0}..{s.ZMaxM:F0}; cavity cols {cavityCols}, wave cols {waveCols}, air cells in cavity {airInCavity}"));
        Assert.True(cavityCols > 0, "the cavity is drawn emptied");
        Assert.True(waveCols > 0, "the rim wave is drawn above the still water level");
        Assert.True(airInCavity > 0, "air (or fireball) inside the cavity");
        Assert.True(s.XMaxM >= 2 * g.RimWavePeakRadiusM - 1e-6);
    }

    [Fact]
    public void OldDragCoefficient_CanBeRestored_AndDensityRange()
    {
        var old = GroundImpact.Resolve(Rubble1km(90), Sea4km, GroundImpactOptions.Default with { WaterDragCoefficient = 2 });
        Assert.InRange(old.RockImpactSpeedMs, 40, 55);
        foreach (double rho in new[] { 1800.0, 1900, 2100 })
        {
            var g = GroundImpact.Resolve(Rubble1km(90, rho), Sea4km);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"density {rho}: sea-floor speed {g.RockImpactSpeedMs:F0} m/s, 45° {GroundImpact.Resolve(Rubble1km(45, rho), Sea4km).RockImpactSpeedMs:F0} m/s"));
        }
        var online = GroundImpact.Resolve(Rubble1km(90), Sea4km);
        // The online Earth Impact Effects Program gives a 3.4 km transient sea-floor crater and an 18 km water crater for 2,000 kg/m³, 90°.
        Assert.InRange(online.TransientDiameterM, 3200, 3600);
        Assert.InRange(online.WaterTransientDiameterM, 17_000, 18_600);
    }

    [Fact]
    public void ShallowWater_DeepWater_AndNoWater()
    {
        var dry = GroundImpact.Resolve(Rubble1km(45), GroundTargetSpec.EarthLike(2500));
        Assert.Equal(20_000, dry.RockImpactSpeedMs);
        Assert.Equal(0, dry.WaterTransientDiameterM);
        Assert.Equal(0, dry.RimWaveAmplitudeM);
        Assert.Equal(0, dry.WaterSurfaceAt(100));
        var drySection = ImpactCrossSection.Build(dry);
        Assert.All(Enumerable.Range(0, drySection.Columns), c => Assert.Equal(drySection.SurfaceM[c], drySection.WaterSurfaceM![c]));

        // Shallow: 200 m of water over a 1 km body. Less slowing, the rim wave is capped at the water depth, no collapse wave.
        var shallow = GroundImpact.Resolve(Rubble1km(45), Sea4km with { WaterDepthM = 200 });
        Assert.True(shallow.RockImpactSpeedMs > GroundImpact.Resolve(Rubble1km(45), Sea4km).RockImpactSpeedMs);
        Assert.True(shallow.RockImpactSpeedMs < 20_000);
        Assert.Equal(200, shallow.RimWaveAmplitudeM, 9);
        Assert.Equal(0, shallow.CollapseWaveAmplitudeM);
        Assert.True(double.IsNaN(shallow.CollapseWaveRadiusM));
        Assert.True(shallow.WaterCavityReachesSeaFloor);

        // Deep water, small body: a 100 m rock into 4 km. Slowed strongly, and the cavity may not reach the floor.
        double r = 50;
        var small = GroundImpact.Resolve(new ImpactorSpec(2000 * 4.0 / 3 * Math.PI * r * r * r, r, 20_000, 90), Sea4km);
        Assert.True(small.RockImpactSpeedMs < 100);
        Assert.True(small.CollapseWaveAmplitudeM > 0);
        var s = ImpactCrossSection.Build(small);
        Assert.True(Count(s, SectionCell.Water) > 0);

        // Refilled picture on request.
        var flat = ImpactCrossSection.Build(GroundImpact.Resolve(Rubble1km(90), Sea4km), new CrossSectionOptions { ShowTransientWaterCavity = false });
        Assert.True(Count(flat, SectionCell.Water) > 0);
    }

    private static int Count(ImpactCrossSection s, SectionCell k) => s.Cells.Count(c => c == k);
}
