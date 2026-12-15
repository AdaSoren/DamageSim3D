using System.Numerics;
using System.Reflection;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>
/// DamageSim3D.Core ships no materials: no embedded file, no preset tables, no default database. Everything comes from the
/// caller (a ship's material table, or a database the caller loads, such as the viewer's sample file).
/// </summary>
public class NoBuiltInMaterialsTests(ITestOutputHelper output)
{
    private static readonly Assembly Core = typeof(MaterialSpec).Assembly;

    [Fact]
    public void CoreAssembly_HasNoEmbeddedMaterialsAndNoPresetTables()
    {
        Assert.DoesNotContain(Core.GetManifestResourceNames(), n => n.Contains("material", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Core.GetManifestResourceNames(), n => n.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        // No MaterialSpec instances or lists of them held by MaterialSpec itself (the old Rha, StainlessSteel, ... presets).
        Assert.DoesNotContain(typeof(MaterialSpec).GetFields(all), f => typeof(MaterialSpec).IsAssignableFrom(f.FieldType)
            || typeof(IEnumerable<MaterialSpec>).IsAssignableFrom(f.FieldType));
        Assert.DoesNotContain(typeof(MaterialSpec).GetProperties(all), p => typeof(MaterialSpec).IsAssignableFrom(p.PropertyType)
            || typeof(IEnumerable<MaterialSpec>).IsAssignableFrom(p.PropertyType));
        foreach (string gone in new[] { "FromPreset", "Presets", "BuiltInPreset", "IsBuiltIn", "NearestPreset" })
            Assert.Empty(typeof(MaterialSpec).GetMember(gone, all | BindingFlags.Instance));
        // No built-in solver tables.
        Assert.DoesNotContain(typeof(MaterialDerivation).GetFields(all), f => f.FieldType == typeof(DerivedMaterial[]));
        Assert.Empty(typeof(MaterialDerivation).GetMember("OfPreset", all));
        Assert.Null(Core.GetType("DamageSim3D.Core.Model.Materials"));
        Assert.Null(Core.GetType("DamageSim3D.Core.Model.MaterialInfo"));
        Assert.DoesNotContain(typeof(HypervelocityMaterials).GetMethods(all),
            m => m.GetParameters().Any(p => p.ParameterType == typeof(ArmourMaterial) || p.ParameterType == typeof(ProjectileMaterial)));
        Assert.DoesNotContain(typeof(HypervelocityModel).GetMethods(all), m => m.GetParameters().Any(p => p.ParameterType == typeof(ArmourMaterial)));
        Assert.Empty(typeof(ProjectileMaterialData).GetMember("Of", all));
        Assert.DoesNotContain(typeof(ProjectileMaterialData).GetFields(all), f => f.FieldType == typeof(ProjectileMaterialData));
        // No default database.
        foreach (string gone in new[] { "Default", "DefaultFileText", "DefaultFileName", "ResourceName" })
            Assert.Empty(typeof(MaterialDatabase).GetMember(gone, all));
        Assert.True(MaterialDatabase.Empty.IsEmpty);
        Assert.Null(MaterialDatabase.Empty.DefaultBulkheadKey);
        Assert.Null(MaterialDatabase.Empty.DefaultProjectileKey);
        Assert.Empty(new MaterialRegistry().All);
    }

    [Fact]
    public void EmptyDatabase_AndTheShipsOwnTable_RunEndToEnd()
    {
        var db = MaterialDatabase.Empty;
        var spec = ExternalBuilderExample.Spec(); // every material is a FromProfile-style spec in the ship's table
        var ship = ShipLayout3DBuilder.Build(spec, db);
        Assert.All(ship.Plates, p => Assert.NotNull(p.CustomMaterial));
        Assert.All(ship.Plates, p => Assert.Equal(ArmourMaterial.Custom, p.Material));
        Assert.Contains(ship.Plates, p => p.Kind == PlateKind.Bulkhead && p.CustomMaterial!.Key == "steel");
        Assert.All(ship.MaterialReport.Uses, u => Assert.Equal(MaterialSource.Derived, u.Source));

        var s = DamageSession.Create(spec, db, adaptive: true, config: null, gameTimeS: 0);
        // Kinetic hit: a tungsten round named by key (the ship's table).
        var kinetic = new ProjectileSpec("40 mm W AP", WarheadType.AP, 40f, 2.2f, 1200f) { MaterialKey = "tungsten" };
        var k = s.Fire(new ShotRequest(kinetic, 90f, 0f, Vector3.Zero, 1), 0);
        Assert.NotEqual(ShotVerdict.Miss, k.Verdict);
        Assert.NotEqual(0UL, k.ProjectileMaterialHash);
        // Hypervelocity hit: an aluminium sphere at 6 km/s by key.
        var hv = new ProjectileSpec("Al sphere", WarheadType.AP, 8f, 0.0007f, 6000f, 1f) { MaterialKey = "armor:aluminium" };
        var h = s.Fire(new ShotRequest(hv, 90f, 0f, Vector3.Zero, 2), 0.1);
        Assert.NotEqual(ShotVerdict.Miss, h.Verdict);
        // Fire: a HEAT round (material by key) at the fuel tank, then fixed steps and an elapsed-time catch-up.
        var heat = WeaponPresets.Heat with { MaterialKey = "steel" };
        s.Fire(GasFireBenchmark.FuelTankShot(s.Ship, heat, 42), 0.2);
        s.Advance(1.0);
        s.AdvanceTo(30);
        Assert.Equal("", s.Gas!.CheckConservation());
        output.WriteLine($"kinetic {k.Verdict}, hypervelocity {h.Verdict}, holes {s.Gas.Holes.Count}");
        // Snapshot round trip into a separately built ship (same table, same empty database).
        var data = s.SaveSnapshot();
        Assert.True(DamageSession.TryLoadSnapshot(ShipLayout3DBuilder.Build(ExternalBuilderExample.Spec(), MaterialDatabase.Empty), data, null,
            out var back, out string err), err);
        Assert.Equal(s.State.Hp, back!.State.Hp);
        // A changed table entry is a different model.
        var t2 = ExternalBuilderExample.Table();
        t2["steel"] = t2["steel"] with { HardnessBrinell = 130 };
        Assert.False(DamageSession.TryLoadSnapshot(ShipLayout3DBuilder.Build(ExternalBuilderExample.Spec(t2), MaterialDatabase.Empty), data, null, out _, out _));
    }

    [Fact]
    public void MissingDefaults_ThrowAClearError_AndTheDefaultKeyOrTheShipKeyFixesIt()
    {
        var noBulkhead = ExternalBuilderExample.Spec() with { BulkheadMaterialKey = null };
        var e = Assert.Throws<MaterialDefaultMissingException>(() => ShipLayout3DBuilder.Build(noBulkhead, MaterialDatabase.Empty));
        output.WriteLine(e.Message);
        Assert.Equal("bulkhead", e.Setting);
        Assert.Contains("frigate-1", e.Message);
        Assert.Contains("BulkheadMaterialKey", e.Message);
        Assert.Contains("WithDefaultKeys", e.Message);
        Assert.Contains("\"defaults\"", e.Message);
        // A database default (in code or in a file) or the ship's own key fixes it.
        var withDefault = ShipLayout3DBuilder.Build(noBulkhead, MaterialDatabase.Empty.WithDefaultKeys(bulkheadKey: "steel", projectileKey: null));
        Assert.All(withDefault.Plates.Where(p => p.Kind == PlateKind.Bulkhead), p => Assert.Equal("steel", p.CustomMaterial!.Key));
        var fileDefaults = MaterialDatabase.Parse("""{"schema":1,"defaults":{"bulkhead":"plastic","projectile":"tungsten"},"materials":[]}""", "defaults.json");
        Assert.Equal(("plastic", "tungsten"), (fileDefaults.DefaultBulkheadKey, fileDefaults.DefaultProjectileKey));
        Assert.All(ShipLayout3DBuilder.Build(noBulkhead, fileDefaults).Plates.Where(p => p.Kind == PlateKind.Bulkhead),
            p => Assert.Equal("plastic", p.CustomMaterial!.Key));
        Assert.All(ShipLayout3DBuilder.Build(noBulkhead with { BulkheadMaterialKey = "armor:stainless-steel" }, MaterialDatabase.Empty).Plates
            .Where(p => p.Kind == PlateKind.Bulkhead), p => Assert.Equal("armor:stainless-steel", p.CustomMaterial!.Key));
        // Overlay: a later file's default wins, an unset one keeps the earlier.
        var over = fileDefaults.Overlay(MaterialDatabase.Parse("""{"schema":1,"defaults":{"projectile":"steel"},"materials":[]}"""));
        Assert.Equal(("plastic", "steel"), (over.DefaultBulkheadKey, over.DefaultProjectileKey));
        Assert.Equal("defaults.bulkhead", Assert.Throws<MaterialFileException>(() =>
            MaterialDatabase.Parse("""{"schema":1,"defaults":{"bulkhead":3},"materials":[]}""")).Field);

        // A round that names no material: needs the database default.
        var ship = ShipLayout3DBuilder.Build(ExternalBuilderExample.Spec(), MaterialDatabase.Empty);
        var plain = WeaponPresets.AutocannonAp; // no CustomMaterial, MaterialKey or Material
        Assert.Null(plain.Material);
        var pe = Assert.Throws<MaterialDefaultMissingException>(() => TestMaterials.Shoot(ship, plain, az: 90f));
        output.WriteLine(pe.Message);
        Assert.Equal("projectile", pe.Setting);
        Assert.Contains("MaterialKey", pe.Message);
        Assert.Contains("projectileKey", pe.Message);
        // Setting the default projectile key, or naming the material on the round, fixes it.
        var shipWithDefault = ShipLayout3DBuilder.Build(ExternalBuilderExample.Spec(), MaterialDatabase.Empty.WithDefaultKeys(null, "tungsten"));
        var r1 = TestMaterials.Shoot(shipWithDefault, plain, az: 90f);
        var r2 = TestMaterials.Shoot(ship, plain with { MaterialKey = "tungsten" }, az: 90f);
        Assert.Equal(r1.ToDeterministicBytes(includeProjectileMaterial: false), r2.ToDeterministicBytes(includeProjectileMaterial: false));
        // An unresolved round has no material numbers.
        Assert.Throws<InvalidOperationException>(() => plain.DeMarreK);
    }

    [Fact]
    public void EnumMaterials_ThrowWithoutSampleData_AndGiveTheOldResultsWithIt()
    {
        // Enum ship, no sample data: the enum is only a key, and nothing knows it.
        var x = ShipPresets.Xerxes();
        var e = Assert.Throws<MaterialKeyNotFoundException>(() => ShipLayout3DBuilder.Build(x, MaterialDatabase.Empty));
        output.WriteLine(e.Message);
        Assert.Contains("ArmourMaterial.", e.Where);
        Assert.Throws<MaterialKeyNotFoundException>(() => ShipLayout3DBuilder.Build(x));
        Assert.Throws<MaterialKeyNotFoundException>(() => PlateTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Rha, 20f, 0f) }));
        // Enum round at a caller-only ship whose table has no "tungsten"-free fallback: the enum key must be in the table.
        var table = ExternalBuilderExample.Table();
        table.Remove("tungsten");
        var ship = ShipLayout3DBuilder.Build(ExternalBuilderExample.Spec(table), MaterialDatabase.Empty);
        var re = Assert.Throws<MaterialKeyNotFoundException>(() => TestMaterials.Shoot(ship, WeaponPresets.RailgunAp, az: 90f));
        Assert.Equal("tungsten", re.Key);
        Assert.Contains("ProjectileMaterial.Tungsten", re.Where);
        // A table entry under the enum's key is enough (here the caller's own tungsten).
        Assert.NotEqual(ShotVerdict.Miss, TestMaterials.Shoot(ShipLayout3DBuilder.Build(ExternalBuilderExample.Spec(), MaterialDatabase.Empty),
            WeaponPresets.RailgunAp, az: 90f).Verdict);

        // With the sample data loaded: the old numbers, the old fingerprints (the golden run is MaterialRegressionReferenceTests).
        var sample = ShipLayout3DBuilder.Build(x, SampleMaterials.Db);
        Assert.All(sample.Plates, p => Assert.True(p.LegacyFingerprint));
        Assert.Equal(ArmourMaterial.StainlessSteel, sample.Plates.First(p => p.Kind == PlateKind.Hull).Material);
        Assert.Equal(ArmourMaterial.StructuralSteel, sample.Plates.First(p => p.Kind == PlateKind.Bulkhead).Material); // the sample file's default bulkhead key
        Assert.Equal(0.9f, sample.Plates.First(p => p.Kind == PlateKind.Hull).Props.RhaFactor);
        var hit = TestMaterials.Shoot(sample, WeaponPresets.RailgunAp, az: 90f);
        Assert.Equal(0UL, hit.ProjectileMaterialHash); // the old tungsten row: the old shot bytes
        // A mod that changes a number gives the full material hash (no longer the old table).
        var mod = SampleMaterials.Db.Overlay(MaterialDatabase.Parse("""{"schema":1,"materials":[{"id":"stainless-steel","armour":{"rhaFactor":0.95}}]}"""));
        var modded = ShipLayout3DBuilder.Build(x, mod);
        Assert.False(modded.Plates.First(p => p.Kind == PlateKind.Hull).LegacyFingerprint);
        Assert.Equal(ArmourMaterial.Custom, modded.Plates.First(p => p.Kind == PlateKind.Hull).Material);
        Assert.NotEqual(DamageSnapshot.ModelFingerprint(sample), DamageSnapshot.ModelFingerprint(modded));
    }

    [Fact]
    public void ArmourClass_IsDerivedFromTheProfile_UnlessAFileEntryGivesIt()
    {
        // Pulsar's alumina-class numbers with a real hardness (HB 1400): ceramic, by the profile alone.
        var ceramic = MaterialSpec.FromProfile("ceramic", 3950, 880, 30, 2345, 300e6, 300e6, 1400);
        Assert.Equal(MaterialClass.Ceramic, ceramic.Derived.Class);
        Assert.True(ceramic.Derived.Brittleness >= 0.5f);
        Assert.Equal(MaterialClass.Ceramic, MaterialDatabase.Empty.Resolve(ceramic).Derived.Class);
        Assert.Equal(MaterialClass.Ceramic, SampleMaterials.Db.Resolve(ceramic).Derived.Class); // no entry: derived, logged
        Assert.Equal(MaterialClass.Metal, MaterialSpec.FromProfile("steel-ish", 7850, 486, 50, 1723, 250e6, 400e6, 120).Derived.Class);
        Assert.Equal(MaterialClass.Polymer, MaterialSpec.FromProfile("plastic", 1175, 1500, 0.2, 430, 50e6, 65e6, 20).Derived.Class);
        // No identity shortcut: a spec keyed "composite" with the old composite profile is classed by its profile (metal) ...
        var composite = SampleMaterials.Composite;
        Assert.Equal(MaterialClass.Metal, composite.Derived.Class);
        Assert.Equal(MaterialClass.Metal, MaterialDatabase.Empty.Resolve(composite).Derived.Class);
        // ... and only the sample file's entry ("armour.class": "ceramic") makes it ceramic.
        Assert.Equal(MaterialClass.Ceramic, SampleMaterials.Db.Resolve(composite).Derived.Class);
        // A spec can carry its own Hugoniot instead of the class's generic one.
        var given = ceramic with { BulkSoundSpeedMs = 8000, HugoniotSlope = 1.2 };
        Assert.Equal((8.0f, 1.2f), (given.Derived.Hypervelocity.HugoniotC0KmS, given.Derived.Hypervelocity.HugoniotS));
    }
}
