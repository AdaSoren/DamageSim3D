using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>ComponentSpec.Burnables: several burnable materials per module, each its own fuel species (docs/fire.md).</summary>
[Collection(HeavySimCollection.Name)]
public class BurnableBlocksTests(ITestOutputHelper output)
{
    private static readonly ArmourSpec Armour = ArmourSpec.FromBelt(ArmourMaterial.Aluminium, 20f);
    private static readonly MaterialSpec Magnesium = new("magnesium", 1740, 1020, 156, 923, 90e6, 200e6, 35) { HeatOfCombustionJKg = 24.7e6 };
    private static readonly MaterialSpec Polymer = new("hdpe", 950, 1900, 0.5, 400, 25e6, 30e6, 6) { HeatOfCombustionJKg = 43e6, StoichO2PerKg = 3.4 };
    private static readonly MaterialSpec Glass = new("glass", 2500, 840, 1, 1700, 50e6, 50e6, 500);

    private const float PolymerKg = 600f, MetalKg = 2_000f;

    private static ShipSpec Hull(params ComponentSpec[] comps) => new("hull", "Hull", "test", 0f, 0f, 0f, Armour, comps)
    {
        Stations = new[] { new HullStationSpec(-12f, -8f, 8f, 8f), new HullStationSpec(12f, -8f, 8f, 8f) },
        BulkheadX = new[] { -6f, 6f },
        Materials = new Dictionary<string, MaterialSpec> { ["magnesium"] = Magnesium, ["hdpe"] = Polymer, ["glass"] = Glass },
    };

    /// <summary>A magazine-like module (little HP) with a polymer shell, a magnesium frame and a glass (non-burning) panel.</summary>
    internal static ShipSpec Mixed(IReadOnlyList<BurnableSpec>? burnables = null)
    {
        var shell = new SolidSpec(SolidShape.Box, Vector3.Zero, Vector2.UnitX, 6f, 4f, 4f) { MaterialKey = "magnesium" };
        var comp = new ComponentSpec("mag", "mag", ComponentCategory.Magazine, 45_000f, 90f, 5f)
        {
            Solids = new[] { shell },
            Burnables = burnables ?? new[] { new BurnableSpec("hdpe", PolymerKg), new BurnableSpec("magnesium", MetalKg), new BurnableSpec("glass", 300f) },
        };
        return Hull(comp);
    }

    private static (HitReplay3D Replay, int Mag) Destroy(DamageSession s)
    {
        int mag = s.Ship.Modules.Single(m => m.Id == "mag").Index;
        for (ulong seed = 1; seed < 60; seed++)
        {
            var r = s.Fire(new ShotRequest(WeaponPresets.Heat, 90f, 0f, Vector3.Zero, seed), s.LastUpdatedS);
            if (s.State.Hp[mag] <= 0f) return (r, mag);
        }
        throw new Xunit.Sdk.XunitException("no shot destroyed the module");
    }

    [Fact]
    public void Model_HasOneBlockPerMaterial_NonBurningMaterialHasNoFuel()
    {
        var model = TestTargets.Build(Mixed());
        Assert.Equal(3, model.BurnableBlocks.Count);
        Assert.Equal(new[] { "hdpe", "magnesium", "glass" }, model.BurnableBlocks.Select(b => b.MaterialKey));
        Assert.Equal(new[] { PolymerKg, MetalKg, 0f }, model.BurnableBlocks.Select(b => b.MassKg));
        Assert.True(model.HasContentsState);
        var st = new ShipDamageState(model);
        Assert.Equal(new[] { PolymerKg, MetalKg, 0f }, st.BurnableBlockKg);
        Assert.Equal(0f, st.BurnableKg![0]);
    }

    [Fact]
    public void BadInputs_Throw()
    {
        var both = Mixed() with
        {
            Components = new[] { Mixed().Components[0] with { BurnableMassKg = 10f } },
        };
        Assert.Throws<ArgumentException>(() => TestTargets.Build(both));
        Assert.Throws<ArgumentException>(() => TestTargets.Build(Mixed(new[] { new BurnableSpec("hdpe", -1f) })));
        Assert.Throws<ArgumentException>(() => TestTargets.Build(Mixed(new[] { new BurnableSpec("hdpe", float.NaN) })));
        Assert.Throws<ArgumentException>(() => TestTargets.Build(Mixed(new[] { new BurnableSpec(null, 5f) })));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolymerAndMetal_BothLight_AndBurnAsTheirOwnSpecies(bool adaptive)
    {
        var model = TestTargets.Build(Mixed());
        var s = new DamageSession(model, adaptive, null, 0);
        var (r, mag) = Destroy(s);
        // Both burnable blocks lit at the hit, nothing burned; the glass panel never lights.
        Assert.Equal(new[] { true, true, false }, s.State.BurnableBlockFire);
        Assert.Equal(new[] { PolymerKg, MetalKg, 0f }, s.State.BurnableBlockKg);
        var recs = r.ContentsLost.Where(c => c.BlockIndex <= -2).ToList();
        Assert.Equal(new[] { -2, -3 }, recs.Select(c => c.BlockIndex));
        Assert.Equal(new[] { "hdpe", "magnesium" }, recs.Select(c => c.MaterialKey));
        Assert.All(recs, c => Assert.Equal(0f, c.TotalKg));
        Assert.Equal(1, BallisticSolver3D.BurnableBlockOfRecord(-3));
        Assert.Equal(-1, BallisticSolver3D.BurnableBlockOfRecord(-1));

        s.AdvanceTo(60);
        float poly = PolymerKg - s.State.BurnableBlockKg![0], metal = MetalKg - s.State.BurnableBlockKg[1];
        output.WriteLine($"adaptive {adaptive}: after 60 s polymer burned {poly:F3} kg, magnesium {metal:F3} kg" +
                         (adaptive ? $", O2 bound {GasUnits.ToKg(s.Gas!.Ledger.BoundO2):F3} kg" : ""));
        Assert.True(poly > 0f && metal > 0f, "both species burn");
        if (!adaptive)
        {
            var cfg = new GasFireConfig();
            Assert.Equal(cfg.MetalBurnRate * 60, poly, 2);
            Assert.Equal(cfg.MetalBurnRate * 60, metal, 2);
        }
        else
        {
            Assert.Equal((float)s.Gas!.BurnableBlockKg(0), s.State.BurnableBlockKg[0]);
            Assert.Equal((float)s.Gas.BurnableBlockKg(1), s.State.BurnableBlockKg[1]);
            // The ledger holds: initial = held + burned (polymer and metal together).
            var l = s.Gas.Ledger;
            long held = GasUnits.ToUnits(s.Gas.BurnableBlockKg(0)) + GasUnits.ToUnits(s.Gas.BurnableBlockKg(1));
            Assert.InRange(l.InitialMetal - (held + l.BurnedMetal), -4, 4);
            // The polymer takes about 3.4 kg of O2 per kg against magnesium's 0.66 (both at the same base rate here).
            Assert.True(l.BoundO2 > 0);
        }

        // Snapshot round trip: the blocks' kg and flags come back, and the two sessions continue identically.
        var bytes = s.SaveSnapshot();
        Assert.True(DamageSession.TryLoadSnapshot(model, bytes, null, out var b, out string err), err);
        Assert.Equal(s.State.BurnableBlockKg, b!.State.BurnableBlockKg);
        Assert.Equal(s.State.BurnableBlockFire, b.State.BurnableBlockFire);
        s.CatchUp(30); b.CatchUp(30);
        Assert.Equal(s.State.BurnableBlockKg, b.State.BurnableBlockKg);

        // A snapshot of the same ship without the blocks does not load into it (different model fingerprint).
        var plain = TestTargets.Build(Mixed(Array.Empty<BurnableSpec>()));
        Assert.False(DamageSession.TryLoadSnapshot(plain, bytes, null, out _, out _));
    }

    [Fact]
    public void GasSimWithoutState_LightsABlockFromItsRecord()
    {
        var model = TestTargets.Build(Mixed());
        var g = new GasFireSim(model);
        var replay = new HitReplay3D();
        replay.ContentsLost.Add(new ContentsLossRecord(0, "mag", BallisticSolver3D.BurnableBlockRecordIndex(1), "magnesium", 0f, 0f, 0f, 0f));
        g.ApplyShot(replay);
        Assert.False(g.BurnableBlockBurning(0));
        Assert.True(g.BurnableBlockBurning(1));
        Assert.Equal(MetalKg, g.BurnableBlockKg(1), 1);
    }
}
