using System.Diagnostics;
using System.Text;
using DamageSim3D.Core.Bodies;
using DamageSim3D.Core.Planet;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>Body scene 3: the colony impact cross-section (for show only).</summary>
public class ImpactCrossSectionTests(ITestOutputHelper output)
{
    private static readonly GroundTargetSpec Rock = GroundTargetSpec.EarthLike(2500);

    private static string Ascii(ImpactCrossSection s)
    {
        var sb = new StringBuilder();
        for (int r = 0; r < s.Rows; r++)
        {
            for (int c = 0; c < s.Columns; c++)
                sb.Append(s.At(c, r) switch
                {
                    SectionCell.Air => ' ', SectionCell.Fireball => '@', SectionCell.Blast => '.', SectionCell.Water => '~',
                    SectionCell.Ejecta => 'e', SectionCell.Fallback => 'b', SectionCell.Melt => 'M', SectionCell.Fractured => 'x', _ => '#',
                });
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static int Count(ImpactCrossSection s, SectionCell k) => s.Cells.Count(c => c == k);

    [Fact]
    public void Stony300_HasEveryLayerWhereExpected()
    {
        var g = GroundImpact.Resolve(GroundImpactTests.Stony300(), Rock);
        var picture = ImpactCrossSection.Build(g, new CrossSectionOptions { Columns = 120, Rows = 40, BlastLevelPa = double.NaN });
        output.WriteLine($"x {picture.XMinM:F0}..{picture.XMaxM:F0} m, z {picture.ZMinM:F0}..{picture.ZMaxM:F0} m, fireball {picture.FireballRadiusM:F0} m");
        output.WriteLine(Ascii(picture));
        output.WriteLine(Ascii(ImpactCrossSection.Build(g, new CrossSectionOptions { Columns = 120, Rows = 40, BlastLevelPa = double.NaN, ShowFireball = false, HeightAboveM = 600, DepthBelowM = 3000 })));
        Assert.True(Count(picture, SectionCell.Fireball) > 0);
        // Fine enough rows to resolve the 16 m of melt; no fireball, so the bowl shows.
        var s = ImpactCrossSection.Build(g, new CrossSectionOptions { Columns = 120, Rows = 600, BlastLevelPa = double.NaN, ShowFireball = false });
        Assert.Equal(0, Count(s, SectionCell.Fireball));
        foreach (var k in new[] { SectionCell.Air, SectionCell.Ejecta, SectionCell.Fallback, SectionCell.Melt, SectionCell.Fractured, SectionCell.Bedrock })
            Assert.True(Count(s, k) > 0, k.ToString());
        Assert.Equal(0, Count(s, SectionCell.Water));
        Assert.Equal(0, Count(s, SectionCell.Blast));
        // Bottom row is rock, top corners air; the centre column goes fallback → melt → fractured → bedrock downwards.
        Assert.Equal(SectionCell.Bedrock, s.At(0, s.Rows - 1));
        Assert.Equal(SectionCell.Air, s.At(0, 0));
        int mid = s.Columns / 2;
        var column = Enumerable.Range(0, s.Rows).Select(r => s.At(mid, r)).Where(k => k != SectionCell.Air).Distinct().ToArray();
        Assert.Equal(new[] { SectionCell.Fallback, SectionCell.Melt, SectionCell.Fractured, SectionCell.Bedrock }, column);
        // The surface line is the profile; no heading → symmetric.
        for (int c = 0; c < s.Columns; c++)
        {
            Assert.Equal(g.ProfileAt(s.ColumnX(c)).SurfaceM, s.SurfaceM[c], 9);
            Assert.Equal(s.SurfaceM[c], s.SurfaceM[s.Columns - 1 - c], 6);
        }
        Assert.Equal(g.Effects.FireballRadiusM, picture.FireballRadiusM);
    }

    [Fact]
    public void Blast_IsStretchedDownrange_WithAHeading()
    {
        var imp = GroundImpactTests.Stony300(30) with { ComesFromDeg = 270 };
        var s = ImpactCrossSection.Build(GroundImpact.Resolve(imp, Rock), new CrossSectionOptions { Columns = 64, Rows = 32, HalfWidthM = 400_000 });
        Assert.Equal(90, s.BearingDeg, 9);
        Assert.True(s.BlastReachPlusXM > s.BlastReachMinusXM);
        Assert.True(Count(s, SectionCell.Blast) > 0);
        var circular = ImpactCrossSection.Build(GroundImpact.Resolve(GroundImpactTests.Stony300(30), Rock));
        Assert.Equal(circular.BlastReachPlusXM, circular.BlastReachMinusXM, 9);
        Assert.Equal(new ImpactEffects(GroundImpactTests.Stony300(30)).RadiusWhere(r => new ImpactEffects(GroundImpactTests.Stony300(30)).OverpressurePa(r), 24_000),
            circular.BlastReachPlusXM, 1);
    }

    [Fact]
    public void AirBurstOnly_NoCrater_FireballAloft()
    {
        var imp = GroundImpactTests.Stony300() with { AirBurst = AirBurstSpec.WithFraction(20_000, 1) };
        var s = ImpactCrossSection.Build(GroundImpact.Resolve(imp, Rock), new CrossSectionOptions { Columns = 80, Rows = 60 });
        Assert.Equal(20_000, s.FireballCentreZM);
        Assert.True(s.FireballRadiusM > 0);
        Assert.Equal(0, Count(s, SectionCell.Fallback) + Count(s, SectionCell.Melt) + Count(s, SectionCell.Ejecta) + Count(s, SectionCell.Fractured));
        Assert.True(Count(s, SectionCell.Fireball) > 0);
        Assert.All(s.SurfaceM, z => Assert.Equal(0, z));
    }

    [Fact]
    public void WaterTarget_And_ColonyContext()
    {
        var wet = ImpactCrossSection.Build(GroundImpact.Resolve(GroundImpactTests.Stony300(), Rock with { WaterDepthM = 500 }),
            new CrossSectionOptions { Columns = 60, Rows = 40, BlastLevelPa = 0 });
        Assert.True(Count(wet, SectionCell.Water) > 0);
        var ctx = ColonyImpactContext.ClosedForm(ImpactorSpec.Reference(45));
        var s = ImpactCrossSection.ForColonyContext(ctx, Rock, new CrossSectionOptions { Columns = 50, Rows = 20 });
        Assert.Equal(ctx.CraterRadiusM, s.Ground.FinalRadiusM, 6);
        Assert.Equal(3 * ctx.CraterRadiusM, s.XMaxM, 6);
    }

    [Fact]
    public void IsCheap_AndDeterministic()
    {
        var g = GroundImpact.Resolve(GroundImpactTests.Stony300(), Rock);
        var opt = new CrossSectionOptions { Columns = 177, Rows = 347 };
        ImpactCrossSection.Build(g, opt);
        var sw = Stopwatch.StartNew();
        const int n = 20;
        for (int i = 0; i < n; i++) ImpactCrossSection.Build(g, opt);
        double ms = sw.Elapsed.TotalMilliseconds / n;
        output.WriteLine($"177 × 347 section: {ms:F2} ms");
        Assert.True(ms < 50);
        Assert.Equal(ImpactCrossSection.Build(g, opt).Cells, ImpactCrossSection.Build(g, opt).Cells);
    }

    [Fact]
    public void BadInputs_Throw()
    {
        var g = GroundImpact.Resolve(GroundImpactTests.Stony300(), Rock);
        Assert.Throws<ArgumentNullException>(() => ImpactCrossSection.Build(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImpactCrossSection.Build(g, new CrossSectionOptions { Columns = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImpactCrossSection.Build(g, new CrossSectionOptions { Columns = 10_000, Rows = 10_000 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImpactCrossSection.Build(g, new CrossSectionOptions { HalfWidthM = -5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImpactCrossSection.Build(g, new CrossSectionOptions { DepthBelowM = double.PositiveInfinity }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImpactCrossSection.Build(g, new CrossSectionOptions { BearingDeg = double.NaN }));
        Assert.Throws<ArgumentNullException>(() => ImpactCrossSection.ForColonyContext(null!, Rock));
    }
}
