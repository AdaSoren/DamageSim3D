using System.Numerics;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.Model;

namespace DamageSim3D.Tests;

public class ObliquityTests
{
    [Theory]
    [InlineData(50f, 0f, 50f)]
    [InlineData(50f, 60f, 100f)]
    [InlineData(40f, 45f, 56.5685f)]
    public void EffectiveThickness_IsTOverCosTheta(float t, float angle, float expected)
    {
        Assert.Equal(expected, BallisticSolver3D.EffectiveThickness(t, angle), 2);
    }

    [Fact]
    public void ComputeImpact_UsesObliquity_AndOvermatchRemovesSlope()
    {
        var plate = new Plate(0, Vector3.Zero, Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX, PlateKind.Hull, ArmourZone.Broadside,
            ArmourMaterial.Rha, 20f, "test") { CustomMaterial = SampleMaterials.Db.Resolve("rha") };
        var dir = Vector3.Normalize(new Vector3(-MathF.Cos(MathF.PI / 3), -MathF.Sin(MathF.PI / 3), 0)); // 60° off normal
        var small = BallisticSolver3D.ComputeImpact(plate, dir, 12.7f);
        Assert.Equal(60f, small.AngleDeg, 2);
        Assert.Equal(40f, small.EffectiveMm, 2);
        Assert.False(small.Overmatch);
        Assert.True(small.FromOutside);
        var big = BallisticSolver3D.ComputeImpact(plate, dir, 120f);
        Assert.True(big.Overmatch);
        Assert.Equal(20f, big.EffectiveMm, 2);
    }

    [Fact]
    public void BroadsideHitAt45Degrees_ReportsLineOfSightThickness()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 45f, 0f, new Vector3(0, TestUtil.HalfBeam(ship), 0));
        var fi = Assert.IsType<ReplayEvent>(r.FirstImpact);
        Assert.Equal(45f, fi.AngleDeg, 1);
        Assert.Equal(45f, fi.NominalMm, 2);
        Assert.Equal(45f * 0.9f / MathF.Cos(MathF.PI / 4), fi.EffectiveMm, 1);
        Assert.Equal(9, r.VolumetricSamplesHit);
    }

    [Fact]
    public void ShallowImpact_Ricochets_SteepImpact_Perforates()
    {
        var ship = TestUtil.Ship("xerxes");
        var belt = new Vector3(0, TestUtil.HalfBeam(ship), 0);
        var shallow = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 8f, 0f, belt);
        Assert.Equal(ShotVerdict.Ricochet, shallow.Verdict);
        Assert.Contains(shallow.Segments, s => s.Kind == SegmentKind.Ricochet);
        var ric = shallow.Events.First(e => e.Kind == EventKind.Ricochet);
        Assert.True(ric.AngleDeg > 80f);
        Assert.True(ric.VelocityAfter < ric.VelocityBefore);
        Assert.Equal(0, shallow.SpallFragmentCount);

        var steep = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.Penetration, steep.FirstImpact!.Kind == EventKind.Perforation ? ShotVerdict.Penetration : steep.Verdict);
        Assert.True(steep.FirstImpact.Penetrated);
        Assert.True(steep.FirstImpact.AngleDeg < 1f);
    }

    [Fact]
    public void OvermatchingShell_DoesNotRicochet_AtGrazingAngles()
    {
        var ship = TestUtil.Ship("xerxes");
        var deck = new Vector3(0, 0, ship.Spec.HeightM * 0.5f);
        var big = WeaponPresets.AutocannonAp with { Name = "120mm AP", CalibreMm = 120f, MassKg = 18f, VelocityMs = 900f };
        var r = TestUtil.Fire(ship, big, 0f, 5f, deck);
        Assert.NotEqual(ShotVerdict.Ricochet, r.Verdict);
        Assert.Contains("Overmatch", r.FirstImpact!.Note);

        var small = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 0f, 5f, deck);
        Assert.Equal(ShotVerdict.Ricochet, small.Verdict);
    }

    [Fact]
    public void ResidualVelocity_DropsAfterEachPlate()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.RailgunAp, 90f, 0f, Vector3.Zero);
        var perfs = r.Events.Where(e => e.Penetrated && e.Kind is EventKind.Perforation or EventKind.Exit).ToList();
        Assert.True(perfs.Count >= 2);
        Assert.All(perfs, e => Assert.True(e.VelocityAfter < e.VelocityBefore));
        for (int i = 1; i < perfs.Count; i++) Assert.True(perfs[i].VelocityBefore <= perfs[i - 1].VelocityAfter + 1e-3f);
    }

    [Fact]
    public void DenseModules_AbsorbMoreThanFuelOrCargo()
    {
        var ship = TestUtil.Ship("xerxes");
        var reactor = ship.Modules.First(m => m.Category == ComponentCategory.Reactor);
        var fuel = ship.Modules.First(m => m.Category == ComponentCategory.FuelTank);
        var cargo = ship.Modules.First(m => m.Category == ComponentCategory.Cargo);
        Assert.True(reactor.RhaMmPerMetre > 3 * fuel.RhaMmPerMetre);
        Assert.True(reactor.RhaMmPerMetre > 3 * cargo.RhaMmPerMetre);
    }
}

public class SpallTests
{
    private static readonly ProjectileSpec Weak = new("12.7mm AP", WarheadType.AP, 12.7f, 0.05f, 800f);

    [Fact]
    public void Perforation_SpawnsSpallCone_AlongShellPath()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 90f, 0f, Vector3.Zero);
        Assert.True(r.SpallFragmentCount >= 4);
        var first = r.FirstImpact!;
        var spall = r.Segments.Where(s => s.Kind == SegmentKind.Spall).ToList();
        Assert.NotEmpty(spall);
        // The outer-plate cone opens around the shell path (-Y) from the impact point.
        var nearImpact = spall.Where(s => Vector3.Distance(s.Start, first.Position) < 0.1f).ToList();
        Assert.True(nearImpact.Count >= 4);
        Assert.All(nearImpact, s =>
        {
            var d = Vector3.Normalize(s.End - s.Start);
            Assert.True(Vector3.Dot(d, -Vector3.UnitY) > MathF.Cos(50f * MathF.PI / 180f));
        });
        Assert.NotEmpty(r.ModuleHits);
    }

    [Fact]
    public void NonPenetration_HasNoInternalSpall()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, Weak, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.NonPenetration, r.Verdict);
        Assert.False(r.FirstImpact!.Penetrated);
        Assert.Equal(0, r.SpallFragmentCount);
        Assert.DoesNotContain(r.Segments, s => s.Kind == SegmentKind.Spall);
        Assert.Empty(r.ModuleHits);
    }

    [Fact]
    public void Ricochet_HasNoInternalSpall()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 8f, 0f, new Vector3(0, TestUtil.HalfBeam(ship), 0));
        Assert.Equal(ShotVerdict.Ricochet, r.Verdict);
        Assert.Equal(0, r.SpallFragmentCount);
        Assert.Empty(r.ModuleHits);
    }

    [Fact]
    public void FastSteelShell_ShattersOnThickPlate()
    {
        var ship = TestUtil.Ship("leonidas");
        var brittle = new ProjectileSpec("20mm AP-T", WarheadType.AP, 20f, 0.12f, 1300f);
        var r = TestUtil.Fire(ship, brittle, 0f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.Shattered, r.Verdict);
        Assert.Equal(0, r.SpallFragmentCount);
    }
}

public class WarheadTests
{
    [Fact]
    public void Aphe_ArmsOnThickPlate_AndBurstsAfterFuseDelay()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.Aphe, 90f, 0f, Vector3.Zero);
        var armed = Assert.Single(r.Events, e => e.Kind == EventKind.FuseArmed);
        var burst = Assert.Single(r.Events, e => e.Kind == EventKind.ApheBurst);
        Assert.True(armed.EffectiveMm >= WeaponPresets.Aphe.FuseSensitivityMm);
        Assert.True(burst.Time > armed.Time);
        float travelled = Vector3.Distance(armed.Position, burst.Position);
        Assert.True(travelled <= WeaponPresets.Aphe.FuseDelayM + 0.05f, $"burst {travelled} m after arming");
        Assert.True(travelled > 0.2f);
        Assert.True(r.BurstFragmentCount >= 40);
        var frags = r.Segments.Where(s => s.Kind == SegmentKind.BurstFragment).ToList();
        Assert.Equal(r.BurstFragmentCount, frags.Count);
        Assert.All(frags, s => Assert.True(Vector3.Distance(s.Start, burst.Position) < 1e-3f));
        // Spherical: fragments in every octant around the burst.
        var octants = frags.Select(s => s.End - s.Start).Select(d => (d.X > 0 ? 1 : 0) | (d.Y > 0 ? 2 : 0) | (d.Z > 0 ? 4 : 0)).Distinct().Count();
        Assert.Equal(8, octants);
        Assert.Contains(r.ModuleHits, h => h.Source == SegmentKind.BurstFragment);
    }

    [Fact]
    public void Aphe_DoesNotArm_OnPlateThinnerThanFuseSensitivity()
    {
        // Tachi: 45 mm aluminium belt ≈ 14.9 mm RHA, under the 15 mm fuse sensitivity.
        var ship = TestUtil.Ship("tachi");
        var r = TestUtil.Fire(ship, WeaponPresets.Aphe, 90f, 0f, Vector3.Zero);
        Assert.True(r.FirstImpact!.Penetrated);
        Assert.DoesNotContain(r.Events, e => e.Kind == EventKind.FuseArmed);
        Assert.DoesNotContain(r.Events, e => e.Kind == EventKind.ApheBurst);
        Assert.Equal(ShotVerdict.Overpenetration, r.Verdict);
    }

    [Fact]
    public void Heat_FiresNarrowJet_AndTightSpallCone()
    {
        var ship = TestUtil.Ship("leonidas");
        var r = TestUtil.Fire(ship, WeaponPresets.Heat, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.Penetration, r.Verdict);
        var jet = Assert.Single(r.Segments, s => s.Kind == SegmentKind.HeatJet);
        var jd = Vector3.Normalize(jet.End - jet.Start);
        Assert.True(Vector3.Dot(jd, r.Direction) > 0.9999f, "jet follows the impact axis");
        Assert.True(jet.Length > 1f);
        var spall = r.Segments.Where(s => s.Kind == SegmentKind.Spall).ToList();
        Assert.InRange(spall.Count, 6, 16);
        Assert.All(spall, s => Assert.True(Vector3.Dot(Vector3.Normalize(s.End - s.Start), r.Direction) > MathF.Cos(10.5f * MathF.PI / 180f)));
        Assert.Contains(r.ModuleHits, h => h.Source == SegmentKind.HeatJet);
    }

    [Fact]
    public void Heat_DefeatedByPlateThickerThanJet()
    {
        var ship = TestUtil.Ship("leonidas");
        var weakHeat = WeaponPresets.Heat with { HeatPenetrationMm = 30f };
        var r = TestUtil.Fire(ship, weakHeat, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.NonPenetration, r.Verdict);
        Assert.Equal(0, r.SpallFragmentCount);
        Assert.Empty(r.ModuleHits);
    }

    [Fact]
    public void Hesh_SpallsInnerFace_WithoutPerforating()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.Hesh, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.HeshSpall, r.Verdict);
        Assert.DoesNotContain(r.Events, e => e.Kind == EventKind.Perforation);
        var plate = ship.Plates[r.FirstImpact!.PlateIndex];
        var spall = r.Segments.Where(s => s.Kind == SegmentKind.HeshSpall).ToList();
        Assert.True(spall.Count >= 16);
        Assert.All(spall, s =>
        {
            // Starts on the inner face and flies inward along the plate normal (45° cone).
            Assert.True(Vector3.Dot(s.Start - r.FirstImpact.Position, plate.Normal) < 0f);
            Assert.True(Vector3.Dot(Vector3.Normalize(s.End - s.Start), -plate.Normal) > MathF.Cos(46f * MathF.PI / 180f));
        });
        Assert.Contains(r.ModuleHits, h => h.Source == SegmentKind.HeshSpall);
        // No shell segment continues past the plate.
        Assert.All(r.Segments.Where(s => s.Kind == SegmentKind.Shell), s => Assert.True(s.End.Y >= r.FirstImpact.Position.Y - 1e-3f));
    }

    [Fact]
    public void Hesh_NoSpall_OnPlateThickerThanItsRating()
    {
        var ship = TestUtil.Ship("xerxes");
        var weak = WeaponPresets.Hesh with { HeshPenetrationMm = 20f };
        var r = TestUtil.Fire(ship, weak, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.NonPenetration, r.Verdict);
        Assert.Equal(0, r.SpallFragmentCount);
    }

    [Fact]
    public void He_BreachesThinAluminium_ButStaysOutsideThickSteel()
    {
        var thin = TestUtil.Fire(TestUtil.Ship("tachi"), WeaponPresets.He, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.HeBreach, thin.Verdict);
        Assert.True(thin.BurstFragmentCount > 0);

        var thick = TestUtil.Fire(TestUtil.Ship("leonidas"), WeaponPresets.He, 90f, 0f, Vector3.Zero);
        Assert.Equal(ShotVerdict.HeExternal, thick.Verdict);
        Assert.Equal(0, thick.BurstFragmentCount);
        Assert.Contains(thick.Segments, s => s.Kind == SegmentKind.HeFragment);
        Assert.All(thick.ModuleHits, h => Assert.Contains(TestUtil.Ship("leonidas").Modules[h.ModuleIndex].Category,
            new[] { ComponentCategory.Weapon, ComponentCategory.Sensor }));
    }

    [Fact]
    public void ShotThatMissesTheHull_IsAMiss()
    {
        var ship = TestUtil.Ship("xerxes");
        var r = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 90f, 0f, new Vector3(0, 0, 50f));
        Assert.Equal(ShotVerdict.Miss, r.Verdict);
        Assert.Null(r.FirstImpact);
    }
}

public class CumulativeAndDeterminismTests
{
    [Fact]
    public void Damage_AccumulatesAcrossShots()
    {
        var ship = TestUtil.Ship("xerxes");
        var state = new ShipDamageState(ship);
        var solver = new BallisticSolver3D();
        float total0 = state.Hp.Sum();
        float prev = total0;
        float afterFirst = 0f;
        for (int i = 0; i < 10; i++)
        {
            var r = solver.Fire(ship, state, new ShotRequest(WeaponPresets.Aphe, 90f, 0f, new Vector3(-8f, 0, 0), (ulong)i + 1));
            float total = state.Hp.Sum();
            Assert.True(total <= prev);
            foreach (var h in r.ModuleHits) Assert.True(h.HpAfter <= h.HpBefore);
            if (i == 0) afterFirst = total;
            prev = total;
        }
        Assert.Equal(10, state.ShotsFired);
        Assert.True(prev < afterFirst, "later shots keep removing HP");
        Assert.True(state.CountWhere(ModuleCondition.Destroyed) > 0);
        // Destroyed modules stay at 0 and are not "hit" again.
        Assert.All(Enumerable.Range(0, state.Hp.Length), i => Assert.True(state.Hp[i] >= 0f));
    }

    [Fact]
    public void SameSeed_GivesByteIdenticalReplays()
    {
        var ship = TestUtil.Ship("xerxes");
        byte[][] Run()
        {
            var state = new ShipDamageState(ship);
            var solver = new BallisticSolver3D();
            var list = new List<byte[]>();
            var rng = new Core.Geometry.DetRng(777);
            for (int i = 0; i < 40; i++)
            {
                var p = WeaponPresets.All[i % WeaponPresets.All.Count];
                var shot = new ShotRequest(p, rng.Range(0, 360), rng.Range(-30, 30),
                    new Vector3(rng.Range(-20, 20), rng.Range(-2, 2), rng.Range(-2, 2)), (ulong)(1000 + i));
                list.Add(solver.Fire(ship, state, shot).ToDeterministicBytes());
            }
            list.Add(state.Hp.SelectMany(BitConverter.GetBytes).ToArray());
            return list.ToArray();
        }
        var a = Run();
        var b = Run();
        Assert.Equal(a.Length, b.Length);
        for (int i = 0; i < a.Length; i++) Assert.Equal(a[i], b[i]);
    }

    [Fact]
    public void DifferentSeeds_GiveDifferentSpall()
    {
        var ship = TestUtil.Ship("xerxes");
        var a = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 90f, 0f, Vector3.Zero, seed: 1).ToDeterministicBytes();
        var b = TestUtil.Fire(ship, WeaponPresets.AutocannonAp, 90f, 0f, Vector3.Zero, seed: 2).ToDeterministicBytes();
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void MagazineHit_CanDetonate_AndHurtsNeighbours()
    {
        var ship = TestUtil.Ship("xerxes");
        var mag = ship.Modules.First(m => m.Category == ComponentCategory.Magazine);
        bool detonated = false;
        var state = new ShipDamageState(ship);
        var solver = new BallisticSolver3D();
        // A cumulative APHE salvo into the magazine's section until it cooks off.
        for (ulong seed = 1; seed <= 40 && !detonated; seed++)
        {
            var aim = mag.Box.Center with { X = mag.Box.Min.X + (mag.Box.Size.X * ((seed % 5) + 0.5f) / 5f) };
            var r = solver.Fire(ship, state, new ShotRequest(WeaponPresets.Aphe, 90f + (seed % 3) * 10f - 10f, 0f, aim, seed));
            if (r.Events.Any(e => e.Kind == EventKind.AmmoDetonation))
            {
                detonated = true;
                Assert.Equal(0f, state.Hp[mag.Index]);
                Assert.True(state.Detonated[mag.Index]);
                Assert.Contains(r.Segments, s => s.Kind == SegmentKind.Detonation);
                Assert.Contains(r.ModuleHits, h => h.Source == SegmentKind.Detonation && h.ModuleIndex != mag.Index);
            }
        }
        Assert.True(detonated);
    }
}
