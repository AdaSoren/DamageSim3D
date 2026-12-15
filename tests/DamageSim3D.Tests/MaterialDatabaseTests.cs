using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DamageSim3D.Core.Ballistics;
using DamageSim3D.Core.GasFire;
using DamageSim3D.Core.Model;
using Xunit.Abstractions;

namespace DamageSim3D.Tests;

/// <summary>The "Filling a ship from an external builder" example of docs/materials.md, as code the tests run.</summary>
internal static class ExternalBuilderExample
{
    /// <summary>The ship's material table, as an external builder fills it from Pulsar4X MaterialProfiles (keys as Pulsar makes them).</summary>
    public static Dictionary<string, MaterialSpec> Table() => new(StringComparer.Ordinal)
    {
        ["armor:stainless-steel"] = new("armor:stainless-steel", 7900, 500, 16.3, 1673, 215e6, 505e6, 201, 0.6),
        ["armor:aluminium"] = new("armor:aluminium", 2700, 900, 167, 925, 276e6, 310e6, 95, 0.9),
        ["ceramic"] = new("ceramic", 3950, 880, 30, 2345, 300e6, 300e6, 1400),
        ["steel"] = new("steel", 7850, 486, 50, 1723, 250e6, 400e6, 116),
        ["plastic"] = new("plastic", 1175, 1500, 0.2, 430, 50e6, 65e6, 20, 0.05),
        ["rp-1"] = new("rp-1", 810, 2010, 0.15, 225, 0, 0, 0) { HeatOfCombustionJKg = 43e6, IgnitionTemperatureK = 600, StoichO2PerKg = 3.4 },
        ["tungsten"] = new("tungsten", 19250, 134, 173, 3695, 750e6, 980e6, 294),
    };

    public static ShipSpec Spec(IReadOnlyDictionary<string, MaterialSpec>? table = null)
    {
        var belt = ZoneArmour.Layered(
            ArmourLayer.Ref("armor:aluminium", 3f),                 // bumper
            ArmourLayer.Ref("ceramic", 20f, gapBeforeM: 0.3f),       // strike face, 30 cm behind the bumper
            ArmourLayer.Ref("armor:stainless-steel", 60f));          // backing plate
        var skin = ZoneArmour.Of("armor:stainless-steel", 25f);
        return new ShipSpec("frigate-1", "Frigate", "built by an external builder", 52f, 9.5f, 8.5f,
            new ArmourSpec(Bow: skin, Broadside: belt, Dorsal: skin, Ventral: skin, Stern: ZoneArmour.Of("armor:aluminium", 10f)),
            new[]
            {
                new ComponentSpec("sensor-1", "Sensor suite", ComponentCategory.Sensor, 4_000, 12, 20) { MaterialKey = "plastic" },
                new ComponentSpec("bridge", "Bridge", ComponentCategory.Bridge, 12_000, 40, 35) { MaterialKey = "plastic" },
                new ComponentSpec("gun-1", "Railgun", ComponentCategory.Weapon, 15_000, 30, 40) { MaterialKey = "steel" },
                new ComponentSpec("mag-1", "Magazine", ComponentCategory.Magazine, 60_000, 60, 45) { MaterialKey = "steel" },
                new ComponentSpec("tank-1", "Fuel tank", ComponentCategory.FuelTank, 75_000, 90, 40) { MaterialKey = "armor:aluminium", ContentsKey = "rp-1" },
                new ComponentSpec("reactor-1", "Fusion reactor", ComponentCategory.Reactor, 120_000, 50, 90) { MaterialKey = "steel" },
                new ComponentSpec("drive-1", "Main drive", ComponentCategory.Engine, 90_000, 70, 80) { MaterialKey = "steel" },
            })
        {
            Materials = table ?? Table(),
            BulkheadMaterialKey = "steel",
        };
    }
}

public class MaterialDatabaseTests(ITestOutputHelper output)
{
    private static MaterialDatabase Mod(string json, string name = "mod.json") => SampleMaterials.Db.Overlay(MaterialDatabase.Parse(json, name));

    [Fact]
    public void SampleFile_ReproducesTheOldBuiltInTablesExactly()
    {
        var db = SampleMaterials.Db;
        Assert.Equal(new[] { "aluminium", "composite", "rha", "stainless-steel", "structural-steel", "titanium", "tungsten" }, db.Entries.Select(e => e.Id));
        Assert.Empty(db.Warnings);
        Assert.Equal(("structural-steel", "steel"), (db.DefaultBulkheadKey, db.DefaultProjectileKey));
        foreach (var m in MaterialRegressionReference.AllMaterials)
        {
            // By key alone (built from the entry's profile) and from the raw profile: every number equals the old built-in
            // table (LegacyFingerprints holds hashes taken from main 23d2fcf's tables).
            var byKey = db.Resolve(LegacyMaterialKeys.KeyOf(m));
            var byProfile = db.Resolve(SampleMaterials.Profile(m));
            Assert.Equal(m, LegacyFingerprints.ArmourOf(byKey));
            Assert.Equal(m, LegacyFingerprints.ArmourOf(byProfile));
            Assert.Equal(byKey.Derived, byProfile.Derived);
            Assert.Equal(MaterialSource.File, byProfile.Resolution!.SourceFor(MaterialRole.Armour));
            Assert.Equal(MaterialSource.File, byProfile.Resolution.SourceFor(MaterialRole.Structure));
            // The raw profile alone is derived: not the old table.
            Assert.Null(LegacyFingerprints.ArmourOf(SampleMaterials.Profile(m)));
        }
        // The built-in rounds: every number the solver uses equals the fixed rows.
        foreach (var m in new[] { ProjectileMaterial.Steel, ProjectileMaterial.Tungsten, ProjectileMaterial.Aluminium })
        {
            var want = SampleMaterials.OldRow(m);
            var got = db.Resolve(ProjectileMaterialData.DefaultKey(m), MaterialRole.Projectile).Projectile;
            Assert.Equal((want.DensityKgM3, want.DeMarreK, want.ShatterVelocityMs, want.Normalises, want.HasFastRicochetWindow),
                (got.DensityKgM3, got.DeMarreK, got.ShatterVelocityMs, got.Normalises, got.HasFastRicochetWindow));
            if (want.HasFastRicochetWindow) Assert.Equal((want.FastRicochetMinDeg, want.FastRicochetMaxDeg), (got.FastRicochetMinDeg, got.FastRicochetMaxDeg));
            Assert.Equal((want.Shock.DensityKgM3, want.Shock.HugoniotC0KmS, want.Shock.HugoniotS, want.Shock.MeltOnsetGPa, want.Shock.MeltCompleteGPa),
                (got.Shock.DensityKgM3, got.Shock.HugoniotC0KmS, got.Shock.HugoniotS, got.Shock.MeltOnsetGPa, got.Shock.MeltCompleteGPa));
            Assert.Equal(m, LegacyFingerprints.RoundOf(got));
        }
        Assert.True(File.Exists(SampleMaterials.Path), SampleMaterials.Path);
    }

    [Fact]
    public void DefaultDatabase_PresetShipsAreByteIdenticalToTheReferenceRun()
    {
        string h = MaterialRegressionReference.Run(build: s => TestTargets.Build(s, SampleMaterials.Db));
        Assert.Equal(MaterialRegressionReference.GoldenSha256, h);
        foreach (var spec in ShipPresets.All)
            Assert.All(TestTargets.Build(spec, SampleMaterials.Db).Plates, p => Assert.True(p.LegacyFingerprint && p.CustomMaterial != null));
    }

    [Fact]
    public void LookupOrder_ExactAliasPrefixesAndDominantPart()
    {
        var db = SampleMaterials.Db;
        (string? Id, MaterialMatch How) F(string k) { var e = db.Find(k, out var m); return (e?.Id, m); }
        Assert.Equal(("rha", MaterialMatch.Id), F("rha"));
        Assert.Equal(("rha", MaterialMatch.Id), F("RHA"));
        Assert.Equal(("aluminium", MaterialMatch.Alias), F("aluminum"));
        Assert.Equal(("structural-steel", MaterialMatch.Alias), F("steel"));
        Assert.Equal(("stainless-steel", MaterialMatch.ArmourPrefix), F("armor:stainless-steel"));
        Assert.Equal(("structural-steel", MaterialMatch.ContentsPrefix), F("contents:iron"));
        Assert.Equal(("stainless-steel", MaterialMatch.CompositeDominant), F("composite:copper=0.300|stainless-steel=0.700"));
        Assert.Equal((null, MaterialMatch.None), F("composite:copper=0.5|stainless-steel=0.5")); // tie: the smaller id (copper) wins, no entry
        Assert.Equal((null, MaterialMatch.None), F("component:design-7"));
        Assert.Equal((null, MaterialMatch.None), F("plastic"));
        // An exact "armor:" entry in a mod wins over the prefix rule.
        var mod = Mod("""{"schema":1,"materials":[{"id":"armor:stainless-steel","armour":{"rhaFactor":1.1}}]}""");
        Assert.Equal("armor:stainless-steel", mod.Find("armor:stainless-steel", out var how)!.Id);
        Assert.Equal(MaterialMatch.Id, how);
    }

    [Fact]
    public void EntryOverridesDerivation_AndMissingFieldsAreDerivedOneByOne()
    {
        var steel = TestMaterials.Steel; // Pulsar's stainless armour profile, key "armor:stainless-steel"
        Assert.Equal(0.858f, steel.Derived.RhaFactor, 2);                       // derived (no database)
        var r = SampleMaterials.Db.Resolve(steel);
        Assert.Equal(0.90f, r.Derived.RhaFactor);                                // the entry wins
        Assert.Equal(4.58f, r.Derived.Hypervelocity.HugoniotC0KmS);
        Assert.Equal(7900f, r.Derived.DensityKgM3);                              // the profile is the authority for density
        Assert.Equal(215f, r.Derived.Hypervelocity.YieldMPa);

        // A mod entry with only an RHA factor: that one number from the file, everything else derived (and logged).
        var log = new List<MaterialLogMessage>();
        var db = Mod("""{"schema":1,"materials":[{"id":"testium","armour":{"rhaFactor":2.0}}]}""").WithLog(log.Add);
        var spec = TestMaterials.ArmourSteel with { Key = "testium" };
        var t = db.Resolve(spec);
        var derived = (TestMaterials.ArmourSteel with { Key = "testium" }).Derived;
        Assert.Equal(2.0f, t.Derived.RhaFactor);
        Assert.Equal(derived.Brittleness, t.Derived.Brittleness);
        Assert.Equal(derived.Hypervelocity.HugoniotC0KmS, t.Derived.Hypervelocity.HugoniotC0KmS);
        Assert.Equal(derived.Hypervelocity.MeltOnsetGPa, t.Derived.Hypervelocity.MeltOnsetGPa);
        Assert.Equal(derived.FireVulnerability, t.Derived.FireVulnerability);
        Assert.Equal(MaterialSource.FileAndDerived, t.Resolution!.SourceFor(MaterialRole.Armour));
        Assert.Contains("shock.c0KmS", t.Resolution.DerivedFieldsFor(MaterialRole.Armour));
        Assert.DoesNotContain("armour.rhaFactor", t.Resolution.DerivedFieldsFor(MaterialRole.Armour));
        var w = Assert.Single(log, m => m.Level == MaterialLogLevel.Warning);
        output.WriteLine(w.ToString());
        Assert.Contains("testium", w.Message);
        Assert.Contains("shock.c0KmS", w.Message);
    }

    [Fact]
    public void WholeMaterialFallback_IsRecordedOnTheShipAndLogged()
    {
        var log = new List<MaterialLogMessage>();
        var x = ShipPresets.Xerxes();
        var ship = TestTargets.Build(x with { Armour = ArmourSpec.FromBelt(TestMaterials.Plastic, 45f) }, SampleMaterials.Db.WithLog(log.Add));
        var fb = Assert.Single(ship.MaterialReport.Fallbacks);
        output.WriteLine(fb.ToString());
        Assert.Equal(("armor:plastic", MaterialSource.Derived, MaterialRole.Armour), (fb.Key, fb.Source, fb.Role));
        Assert.Contains(log, m => m.Level == MaterialLogLevel.Warning && m.Message.Contains("armor:plastic") && m.Message.Contains("NO materials file entry"));
        // Derived numbers are the profile derivation; the bulkheads (structural steel preset) came from the file.
        Assert.Equal(TestMaterials.Plastic.Derived.RhaFactor, ship.Plates[0].Props.RhaFactor);
        Assert.Contains(ship.MaterialReport.Uses, u => u.Key == "structural-steel" && u.Source == MaterialSource.File);
    }

    [Fact]
    public void ModOverridingSteelResistance_ChangesAShotResult()
    {
        var p = SampleMaterials.Resolve(WeaponPresets.AutocannonAp);
        float mm = p.PenetrationAt(p.VelocityMs); // mild steel (0.70) is worth 0.7 of that: perforated; at 1.6 it stops the round
        var mild = TestMaterials.MildSteel; // key "steel"
        bool Perforates(MaterialDatabase db) =>
            Hv.Perforated(TestMaterials.Shoot(PlateTargets.Stack(new[] { TargetPlate.Of(mild, mm, 0f) }, db), p), 0);
        Assert.True(Perforates(SampleMaterials.Db));
        var mod = Mod("""{"schema":1,"materials":[{"id":"structural-steel","armour":{"rhaFactor":1.6}}]}""");
        Assert.Equal(1.6f, mod.Resolve(mild).Derived.RhaFactor);
        Assert.False(Perforates(mod));
        // The same mod reaches enum-built ships too: their structural-steel bulkheads become the modded material.
        var x = ShipPresets.Xerxes();
        var modded = TestTargets.Build(x, mod);
        Assert.All(modded.Plates.Where(q => q.Kind == PlateKind.Bulkhead), q => Assert.Equal(1.6f, q.Props.RhaFactor));
        Assert.NotEqual(DamageSnapshot.ModelFingerprint(TestUtil.Ship("xerxes")), DamageSnapshot.ModelFingerprint(modded));
    }

    [Fact]
    public void ModAddingANewMaterialId_WorksByKeyAlone()
    {
        var db = Mod("""
            { "schema": 1, "materials": [ {
                "id": "unobtainium", "aliases": ["armor:unobtainium"], "source": "test mod",
                "profile": { "densityKgM3": 5000, "heatCapacityJKgK": 600, "thermalConductivityWmK": 20, "meltingPointK": 2500,
                             "yieldStrengthPa": 2e9, "tensileStrengthPa": 2.4e9, "hardnessBrinell": 500 },
                "armour": { "rhaFactor": 5 } } ] }
            """);
        var x = ShipPresets.Xerxes();
        var ship = TestTargets.Build(x with { Armour = ArmourSpec.Uniform(ZoneArmour.Of("unobtainium", 30f)) }, db);
        Assert.All(ship.Plates.Where(q => q.Kind == PlateKind.Hull), q => Assert.Equal(5f, q.Props.RhaFactor));
        Assert.All(ship.Plates.Where(q => q.Kind == PlateKind.Hull), q => Assert.Equal(5000f, q.Props.DensityKgM3));
        // Without the mod the key is unknown.
        var e = Assert.Throws<MaterialKeyNotFoundException>(() =>
            TestTargets.Build(x with { Armour = ArmourSpec.Uniform(ZoneArmour.Of("unobtainium", 30f)) }, SampleMaterials.Db));
        output.WriteLine(e.Message);
    }

    [Fact]
    public void LoadDirectory_OverlaysInFileNameOrder_PerEntryAndPerField()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ds3d-mats-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "20-b.json"), """{"schema":1,"materials":[{"id":"structural-steel","armour":{"rhaFactor":1.3}}]}""");
            File.WriteAllText(Path.Combine(dir, "10-a.json"),
                """{"schema":1,"materials":[{"id":"structural-steel","armour":{"rhaFactor":1.1,"brittleness":0.2}},{"id":"newite","armour":{"rhaFactor":2}}]}""");
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a materials file");
            var mods = MaterialDatabase.LoadDirectory(dir);
            Assert.Equal(new[] { "10-a.json", "20-b.json" }, mods.Files.Select(Path.GetFileName));
            var db = MaterialDatabase.LoadWithMods(SampleMaterials.Path, dir);
            var steel = db.Find("steel", out _)!;
            Assert.Equal(1.3, steel.Number("armour.rhaFactor"));      // later file wins
            Assert.Equal(0.2, steel.Number("armour.brittleness"));    // field the later file does not set is kept
            Assert.Equal(1723, steel.Number("profile.meltingPointK")); // and the default file's fields too
            Assert.Equal(new[] { "iron", "steel" }, steel.Aliases);
            Assert.NotNull(db.Find("newite", out _));
            // A null field in a later file removes it again (back to the derivation).
            File.WriteAllText(Path.Combine(dir, "30-c.json"), """{"schema":1,"materials":[{"id":"structural-steel","armour":{"brittleness":null}}]}""");
            Assert.False(MaterialDatabase.LoadWithMods(SampleMaterials.Path, dir).Find("steel", out _)!.Has("armour.brittleness"));
            Assert.Same(MaterialDatabase.Empty, MaterialDatabase.LoadDirectory(Path.Combine(dir, "missing")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MalformedFiles_GiveClearErrors_UnknownFieldsWarn()
    {
        MaterialFileException Bad(string json) => Assert.Throws<MaterialFileException>(() => MaterialDatabase.Parse(json, "bad.json"));
        var e = Bad("""{"schema":1,"materials":[{"id":"x","armour":{"rhaFactor":"high"}}]}""");
        output.WriteLine(e.Message);
        Assert.Equal(("bad.json", "x", "armour.rhaFactor"), (e.File, e.EntryId, e.Field));
        Assert.Contains("bad.json", e.Message); Assert.Contains("'x'", e.Message); Assert.Contains("armour.rhaFactor", e.Message);
        Assert.Equal("profile.densityKgM3", Bad("""{"schema":1,"materials":[{"id":"x","profile":{"densityKgM3":-5}}]}""").Field);
        Assert.Equal("projectile.normalises", Bad("""{"schema":1,"materials":[{"id":"x","projectile":{"normalises":1}}]}""").Field);
        Assert.Equal("armour.class", Bad("""{"schema":1,"materials":[{"id":"x","armour":{"class":"wood"}}]}""").Field);
        Assert.Equal(("#1", "id"), (Bad("""{"schema":1,"materials":[{"id":"a"},{"name":"no id"}]}""").EntryId, "id"));
        Assert.Equal("id", Bad("""{"schema":1,"materials":[{"id":"a"},{"id":"A"}]}""").Field);
        Assert.Contains("version 2 is not supported", Bad("""{"schema":2,"materials":[]}""").Message);
        Assert.Equal("schema", Bad("""{"materials":[]}""").Field);
        Assert.Contains("not valid JSON", Bad("""{"schema":1,"materials":[{"id":"x",]""").Message);
        Assert.Contains("alias 'steel'", Bad("""{"schema":1,"materials":[{"id":"steel"},{"id":"b","aliases":["steel"]}]}""").Message);
        var alias = Assert.Throws<MaterialFileException>(() => Mod("""{"schema":1,"materials":[{"id":"mysteel","aliases":["steel"]}]}"""));
        Assert.Contains("structural-steel", alias.Message);

        var log = new List<MaterialLogMessage>();
        var db = MaterialDatabase.Parse("""{"schema":1,"extra":1,"materials":[{"id":"x","colour":"red","armour":{"rhaFactor":1,"hue":2}}]}""", "w.json").WithLog(log.Add);
        Assert.Equal(3, db.Warnings.Count);
        Assert.Equal(3, log.Count);
        Assert.Contains(log, m => m.Field == "armour.hue" && m.EntryId == "x" && m.File == "w.json");
        Assert.Equal(1.0, db.Entries[0].Number("armour.rhaFactor"));
        var io = Assert.Throws<MaterialFileException>(() => MaterialDatabase.Load("/nonexistent/materials.json"));
        Assert.Contains("/nonexistent/materials.json", io.Message);
    }

    [Fact]
    public void Parsing_IsCultureInvariant()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var db = MaterialDatabase.Parse(File.ReadAllText(SampleMaterials.Path));
            Assert.Equal(SampleMaterials.Db.ContentHash(), db.ContentHash());
            Assert.Equal(16.3, db.Find("stainless-steel", out _)!.Number("profile.thermalConductivityWmK"));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    /// <summary>The default file with the entry order reversed, every object's fields reversed, source notes changed, one unrelated entry added, other whitespace.</summary>
    internal static string ReformattedDefault(Action<JsonArray>? edit = null)
    {
        var root = JsonNode.Parse(File.ReadAllText(SampleMaterials.Path))!.AsObject();
        static JsonNode Rev(JsonNode n) => n is JsonObject o ? new JsonObject(o.Reverse().Select(kv => KeyValuePair.Create(kv.Key, kv.Value is null ? null : Rev(kv.Value.DeepClone())))) : n.DeepClone();
        var arr = new JsonArray();
        foreach (var e in root["materials"]!.AsArray().Reverse())
        {
            var o = (JsonObject)Rev(e!);
            o["source"] = "edited note";
            arr.Add(o);
        }
        arr.Add(JsonNode.Parse("""{"id":"unrelated-x","armour":{"rhaFactor":3}}"""));
        edit?.Invoke(arr);
        return new JsonObject { ["materials"] = arr, ["schema"] = 1 }.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }
}

[Collection(HeavySimCollection.Name)]
public class ExternalBuilderShipTests(ITestOutputHelper output)
{
    [Fact]
    public void ShipFromCallerMaterialsOnly_WorksEndToEnd()
    {
        var log = new List<string>();
        var db = SampleMaterials.Db.WithLog(m => log.Add(m.ToString()));
        var spec = ExternalBuilderExample.Spec();
        var session = DamageSession.Create(spec, db, adaptive: true, config: null, gameTimeS: 0);
        var ship = session.Ship;
        foreach (var l in ship.MaterialReport.Lines()) output.WriteLine(l);

        // No enum anywhere: every plate carries a caller material; the belt is three layers; modules keep name, role and HP.
        Assert.All(ship.Plates, p => Assert.NotNull(p.CustomMaterial));
        Assert.Equal(new[] { 0, 1, 2 }, ship.Plates.Where(p => p.Zone == ArmourZone.Broadside && p.Kind == PlateKind.Hull).Select(p => p.LayerIndex).Distinct().OrderBy(i => i));
        Assert.Equal(spec.Components.Count, ship.Modules.Count);
        foreach (var c in spec.Components)
        {
            var m = ship.Modules.Single(mm => mm.Id == c.Id);
            Assert.Equal((c.Name, c.Category, c.Hp), (m.Name, m.Category, m.MaxHp));
            Assert.NotNull(m.Spec.Material);
        }
        // Stainless armour used its file entry; ceramic and plastic have none and fell back (visible, not silent).
        Assert.Equal(0.90f, ship.Plates.First(p => p.Zone == ArmourZone.Bow).Props.RhaFactor);
        Assert.Contains(ship.MaterialReport.Fallbacks, u => u.Key == "ceramic" && u.Source == MaterialSource.Derived);
        Assert.Contains(ship.MaterialReport.Fallbacks, u => u.Key == "plastic" && u.Role == MaterialRole.Structure);
        Assert.Contains(log, l => l.Contains("fallback") && l.Contains("ceramic"));
        // Module material and fuel feed the gas / fire model.
        Assert.Equal(43e6, session.Gas!.Config.FuelHeatOfCombustion);
        Assert.Equal(810, session.Gas.Config.FuelDensity);

        // Kinetic hit with a tungsten round named by key (table profile + file entry); hypervelocity hit; a fuel fire.
        var round = new ProjectileSpec("40 mm W AP", WarheadType.AP, 40f, 2.2f, 1200f) { MaterialKey = "tungsten" };
        var kin = session.Fire(new ShotRequest(round, 90f, 0f, Vector3.Zero, 1), 1.0);
        output.WriteLine($"kinetic: {kin.Verdict}; " + string.Join("; ", kin.Events.Take(4).Select(e => $"{e.Kind} {e.PlateName}")));
        Assert.NotEqual(ShotVerdict.Miss, kin.Verdict);
        Assert.NotEqual(0UL, kin.ProjectileMaterialHash);
        Assert.Contains(ship.MaterialReport.Uses, u => u.Key == "tungsten" && u.Role == MaterialRole.Projectile && u.EntryId == "tungsten");
        var hv = session.Fire(new ShotRequest(WeaponPresets.RailgunAp, 90f, 0f, new Vector3(5f, 0f, 0f), 2), 2.0);
        Assert.True(hv.HasDebrisClouds);
        session.Fire(GasFireBenchmark.FuelTankShot(ship, WeaponPresets.Heat, 42), 3.0);
        session.AdvanceTo(8.0);
        output.WriteLine($"fuel burned {GasUnits.ToKg(session.Gas!.Ledger.BurnedFuel):F1} kg");
        Assert.True(session.Gas.Ledger.BurnedFuel > 0);

        // Snapshot round trip on a separately built ship; the table's insertion order does not matter.
        var data = session.SaveSnapshot();
        var reversed = new Dictionary<string, MaterialSpec>(ExternalBuilderExample.Table().Reverse(), StringComparer.Ordinal);
        var again = TestTargets.Build(ExternalBuilderExample.Spec(reversed), SampleMaterials.Db);
        Assert.Equal(DamageSnapshot.ModelFingerprint(ship), DamageSnapshot.ModelFingerprint(again));
        Assert.True(DamageSession.TryLoadSnapshot(again, data, null, out var loaded, out string err), err);
        Assert.Equal(data, loaded!.SaveSnapshot());
        session.AdvanceTo(10); loaded.AdvanceTo(10);
        Assert.Equal(session.SaveSnapshot(), loaded.SaveSnapshot());

        // The material table is in the fingerprint: an extra (even unused) material or a changed one is refused.
        var t2 = ExternalBuilderExample.Table();
        t2["spare"] = SampleMaterials.Aluminium;
        Assert.False(DamageSession.TryLoadSnapshot(TestTargets.Build(ExternalBuilderExample.Spec(t2), SampleMaterials.Db), data, null, out _, out _));
        var t3 = ExternalBuilderExample.Table();
        t3["plastic"] = t3["plastic"] with { MeltingPointK = 450 };
        Assert.False(DamageSession.TryLoadSnapshot(TestTargets.Build(ExternalBuilderExample.Spec(t3), SampleMaterials.Db), data, null, out _, out _));
    }

    [Fact]
    public void UnknownMaterialKey_IsAClearError()
    {
        var spec = ExternalBuilderExample.Spec();
        var bad = spec with { Armour = spec.Armour with { Dorsal = ZoneArmour.Of("armor:unobtainium", 20f) } };
        var e = Assert.Throws<MaterialKeyNotFoundException>(() => TestTargets.Build(bad, SampleMaterials.Db));
        output.WriteLine(e.Message);
        Assert.Equal(("armor:unobtainium", "zone Dorsal"), (e.Key, e.Where));
        Assert.Contains("armor:stainless-steel", e.Message); // lists the table's keys
        var badModule = spec with { Components = spec.Components.Select((c, i) => i == 0 ? c with { ContentsKey = "nothing" } : c).ToList() };
        Assert.Equal("module sensor-1 contents", Assert.Throws<MaterialKeyNotFoundException>(() => TestTargets.Build(badModule, SampleMaterials.Db)).Where);
        Assert.Throws<MaterialKeyNotFoundException>(() => spec.GetMaterial("nothing"));
        Assert.True(spec.TryGetMaterial("ceramic", out var cer) && cer.HardnessBrinell == 1400);
        // A projectile named by key that nothing knows.
        var s = DamageSession.Create(spec, SampleMaterials.Db);
        var p = WeaponPresets.AutocannonAp with { MaterialKey = "mithril" };
        Assert.Equal("projectile " + p.Name, Assert.Throws<MaterialKeyNotFoundException>(() => s.Fire(new ShotRequest(p, 90f, 0f, Vector3.Zero, 1))).Where);
        // A plate stack resolves through its database too: an unknown key throws there as well.
        Assert.Throws<MaterialKeyNotFoundException>(() => TestMaterials.Shoot(TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Rha, 50f, 0f) }), p));
    }

    [Fact]
    public void ShipMixingEnumsAndMaterialSpecs_Works()
    {
        var x = ShipPresets.Xerxes();
        var mixed = x with
        {
            Armour = x.Armour with
            {
                Broadside = ZoneArmour.Layered(new ArmourLayer(SampleMaterials.Aluminium, 3f), ArmourLayer.Ref("ceramic", 20f, 0.2f), new ArmourLayer(TestMaterials.Steel, 40f)),
                Dorsal = ZoneArmour.Of(TestMaterials.Plastic, 30f),
            },
            Components = x.Components.Select((c, i) => i % 3 == 0 ? c with { MaterialKey = "steel" } : i % 3 == 1 ? c with { Material = TestMaterials.Aluminium } : c).ToList(),
            Materials = new Dictionary<string, MaterialSpec> { ["ceramic"] = TestMaterials.Ceramic, ["steel"] = TestMaterials.MildSteel },
        };
        var ship = TestTargets.Build(mixed, SampleMaterials.Db);
        var plain = TestUtil.Ship("xerxes");
        // Enum zones are the plain preset plates (same as a preset-only ship); the others carry their materials.
        foreach (var z in new[] { ArmourZone.Bow, ArmourZone.Ventral, ArmourZone.Stern })
            Assert.Equal(plain.Plates.Where(p => p.Zone == z && p.Kind == PlateKind.Hull), ship.Plates.Where(p => p.Zone == z && p.Kind == PlateKind.Hull));
        Assert.All(ship.Plates.Where(p => p.Zone == ArmourZone.Dorsal && p.Kind == PlateKind.Hull), p => Assert.Equal("armor:plastic", p.CustomMaterial!.Key));
        var belt = ship.Plates.Where(p => p.Zone == ArmourZone.Broadside && p.Kind == PlateKind.Hull).ToList();
        Assert.All(belt.Where(p => p.LayerIndex == 0), p => Assert.Equal(ArmourMaterial.Aluminium, p.Material)); // preset layer stays the enum
        Assert.All(belt.Where(p => p.LayerIndex == 1), p => Assert.Equal("ceramic", p.CustomMaterial!.Key));
        Assert.All(belt.Where(p => p.LayerIndex == 2), p => Assert.Equal(0.90f, p.Props.RhaFactor));
        Assert.Null(ship.Modules[2].Spec.Material);
        Assert.Equal("steel", ship.Modules.First(m => m.Id == x.Components[0].Id).Spec.Material!.Key);
        // Shots work, and the same ship built twice is deterministic.
        var r1 = new BallisticSolver3D().Fire(ship, new ShipDamageState(ship), new ShotRequest(WeaponPresets.RailgunAp, 90f, 5f, Vector3.Zero, 4));
        var again = TestTargets.Build(mixed, SampleMaterials.Db);
        var r2 = new BallisticSolver3D().Fire(again, new ShipDamageState(again), new ShotRequest(WeaponPresets.RailgunAp, 90f, 5f, Vector3.Zero, 4));
        Assert.NotEqual(ShotVerdict.Miss, r1.Verdict);
        Assert.Equal(r1.ToDeterministicBytes(), r2.ToDeterministicBytes());
        Assert.Equal(DamageSnapshot.ModelFingerprint(ship), DamageSnapshot.ModelFingerprint(again));
    }

    [Fact]
    public void SnapshotFingerprint_RefusesChangedUsedEntries_IgnoresIrrelevantFileEdits()
    {
        var spec = ExternalBuilderExample.Spec();
        var s = DamageSession.Create(spec, SampleMaterials.Db, true, null, 0);
        s.Fire(GasFireBenchmark.FuelTankShot(s.Ship, WeaponPresets.Aphe, 7), 0);
        var data = s.SaveSnapshot();

        // Whitespace, entry and field order, source notes, an entry for a material the ship does not use: loads.
        var reformatted = MaterialDatabase.Parse(MaterialDatabaseTests.ReformattedDefault(), "reformatted.json");
        Assert.Equal(SampleMaterials.Db.Entries.Select(e => e.ContentHash()), reformatted.Entries.Where(e => e.Id != "unrelated-x").Select(e => e.ContentHash()));
        var ship2 = TestTargets.Build(spec, reformatted);
        Assert.True(DamageSession.TryLoadSnapshot(ship2, data, null, out _, out string err), err);
        // A changed entry the ship uses (structural steel: the bulkheads and module structures): refused.
        var changed = MaterialDatabase.Parse(MaterialDatabaseTests.ReformattedDefault(arr =>
        {
            var e = arr.First(n => (string?)n!["id"] == "structural-steel")!;
            e["shock"]!["meltOnsetGPa"] = 210;
        }), "changed.json");
        Assert.False(DamageSession.TryLoadSnapshot(TestTargets.Build(spec, changed), data, null, out _, out string why));
        Assert.Contains("different ship model", why);
        // A changed entry the ship does not use (titanium): loads.
        var other = SampleMaterials.Db.Overlay(MaterialDatabase.Parse("""{"schema":1,"materials":[{"id":"titanium","armour":{"rhaFactor":0.8}}]}"""));
        Assert.True(DamageSession.TryLoadSnapshot(TestTargets.Build(spec, other), data, null, out _, out err), err);
        // Fallback-derived numbers count too: the same table with no database (everything derived) is a different model.
        Assert.False(DamageSession.TryLoadSnapshot(ShipLayout3DBuilder.Build(spec, MaterialDatabase.Empty), data, null, out _, out _));
    }

    [Fact]
    public void FuelEntry_SetsTheShipsFuelAndBurnRate()
    {
        var db = SampleMaterials.Db.Overlay(MaterialDatabase.Parse("""
            {"schema":1,"materials":[{"id":"rp-1","fire":{"heatOfCombustionJKg":46e6,"ignitionTemperatureK":520,"burnRateScale":2}}]}
            """));
        var s = DamageSession.Create(ExternalBuilderExample.Spec(), db);
        var cfg = new GasFireConfig();
        Assert.Equal(46e6, s.Gas!.Config.FuelHeatOfCombustion);   // the entry wins over the caller's 43 MJ/kg
        Assert.Equal(520, s.Gas.Config.IgnitionTemperature);
        Assert.Equal(3.4, s.Gas.Config.StoichO2PerFuel);            // not in the entry: the caller's value
        Assert.Equal(cfg.BurnRateBase * 2, s.Gas.Config.BurnRateBase);
        // The entry gives two of the three fuel numbers: logged as a partial fallback naming the missing one.
        var use = Assert.Single(s.Ship.MaterialReport.Uses, u => u.Key == "rp-1" && u.Role == MaterialRole.Contents);
        Assert.Equal(MaterialSource.FileAndDerived, use.Source);
        Assert.Contains("fire.stoichO2PerKg", use.DerivedFields);
        Assert.DoesNotContain("fire.heatOfCombustionJKg", use.DerivedFields);
        Assert.Contains("profile.yieldStrengthPa", use.DerivedFields); // a liquid's profile has no strength: fallback value, also listed
    }
}

public class ProjectileMaterialTests(ITestOutputHelper output)
{
    private static ProjectileSpec ByKey(ProjectileSpec p) =>
        SampleMaterials.Db.Resolve(p with { MaterialKey = ProjectileMaterialData.DefaultKey(p.Material ?? ProjectileMaterial.Steel) });

    [Fact]
    public void EnumProjectile_AndTheDefaultDatabaseProjectile_GiveIdenticalResults()
    {
        var ship = TestUtil.Ship("xerxes");
        var whipple = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Aluminium, 1.6f, 0f), new TargetPlate(ArmourMaterial.Aluminium, 3.2f, 0.1f) });
        var triple = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Rha, 6f, 0f), new TargetPlate(ArmourMaterial.Rha, 20f, 0.3f), new TargetPlate(ArmourMaterial.Rha, 40f, 0.8f) });
        var rounds = new[]
        {
            WeaponPresets.AutocannonAp, WeaponPresets.RailgunAp, WeaponPresets.RailgunAp with { VelocityMs = 3000f }, WeaponPresets.Aphe,
            new ProjectileSpec("slow steel", WarheadType.AP, 76f, 6.8f, 1100f, 4f), Hv.AlSphere(3f, 7000f), Hv.AlSphere(1.2f, 4000f),
        };
        int n = 0;
        foreach (var p in rounds)
        {
            var q = ByKey(p);
            Assert.NotNull(q.CustomMaterial!.Resolution);
            foreach (var (target, az, el) in new[] { (ship, 90f, 0f), (ship, 30f, 10f), (ship, 200f, -5f), (whipple, 0f, 0f), (triple, 0f, 0f), (triple, 40f, 0f) })
            {
                var a = new BallisticSolver3D { RecordBreaches = true }.Fire(target, new ShipDamageState(target), new ShotRequest(p, az, el, Vector3.Zero, 11));
                var b = new BallisticSolver3D { RecordBreaches = true }.Fire(target, new ShipDamageState(target), new ShotRequest(q, az, el, Vector3.Zero, 11));
                Assert.Equal(a.ToDeterministicBytes(), b.ToDeterministicBytes(includeProjectileMaterial: false));
                // Both rounds have exactly the old built-in numbers, so both log projectile material hash 0 (LegacyFingerprints).
                Assert.Equal(a.ToDeterministicBytes(), b.ToDeterministicBytes());
                Assert.Equal(0UL, a.ProjectileMaterialHash);
                Assert.Equal(a.Breaches, b.Breaches);
                n++;
            }
        }
        output.WriteLine($"{n} shot pairs identical");
    }

    private static ProjectileSpec Round(MaterialSpec m, float v = 1000f, float calibreMm = 30f, float lengthCal = 4f)
    {
        float r = calibreMm / 2000f;
        float mass = (float)(MaterialDerivation.Sanitize(m).DensityKgM3 * Math.PI * r * r * (calibreMm * lengthCal / 1000f));
        return SampleMaterials.Db.Resolve(new ProjectileSpec($"{m.Key} round", WarheadType.AP, calibreMm, mass, v, lengthCal) { CustomMaterial = m });
    }

    [Fact]
    public void CallerProjectileMaterials_OrderSensibly_DenseHardBest_PlasticWorst()
    {
        var wAlloy = new MaterialSpec("w-alloy", 17600, 134, 75, 3695, 1100e6, 1200e6, 380);
        var hardSteel = TestMaterials.ArmourSteel with { Key = "hard-steel" };
        var plastic = TestMaterials.Plastic with { Key = "pom" };
        var limits = new[] { wAlloy, hardSteel, plastic }.Select(m => (m.Key, Mm: TestMaterials.LimitThicknessMm(SampleMaterials.Rha, Round(m)))).ToList();
        foreach (var (k, mm) in limits) output.WriteLine($"{k}: stopped by {mm:F1} mm RHA; K {Round(SampleMaterials.Db.Resolve(k == "w-alloy" ? wAlloy : k == "pom" ? plastic : hardSteel)).DeMarreK:F0}");
        Assert.True(limits[0].Mm > limits[1].Mm * 1.3f);
        Assert.True(limits[1].Mm > limits[2].Mm * 1.5f);
        // These have no entry: derived and logged as projectile fallbacks.
        var res = Round(wAlloy).CustomMaterial!.Resolution!;
        Assert.Equal(MaterialSource.Derived, res.SourceFor(MaterialRole.Projectile));
        Assert.True(Round(wAlloy).MaterialData.HasFastRicochetWindow);
        // Pulsar-like keys that do have entries use them: "tungsten" (K 1900) beats "steel" (K 2400).
        var w = Round(ExternalBuilderExample.Table()["tungsten"]);
        Assert.Equal(1900f, w.DeMarreK);
        Assert.Equal(19250f, w.DensityKgM3); // the profile's density, the entry's penetrator numbers
        Assert.Equal(2400f, Round(TestMaterials.MildSteel).DeMarreK);
    }

    [Fact]
    public void BrittleHardProjectile_ShattersAboveItsShatterVelocity()
    {
        var alumina = new MaterialSpec("alumina-shot", 3950, 880, 30, 2345, 300e6, 300e6, 1400);
        var ceramic = Round(alumina);
        float vs = ceramic.ShatterVelocityMs;
        output.WriteLine($"ceramic shot: shatter speed {vs:F0} m/s, K {ceramic.DeMarreK:F0}");
        Assert.InRange(vs, 500f, 800f);
        Assert.True(vs < Round(TestMaterials.ArmourSteel with { Key = "hard-steel" }).ShatterVelocityMs);
        var plate = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Rha, 300f, 0f) });
        ShotVerdict At(float v) => TestMaterials.Shoot(plate, Round(alumina, v)).Verdict;
        Assert.Equal(ShotVerdict.NonPenetration, At(vs * 0.9f));
        Assert.Equal(ShotVerdict.Shattered, At(vs * 1.1f));
        // A steel round at the same speed stays intact.
        Assert.Equal(ShotVerdict.NonPenetration, TestMaterials.Shoot(plate, Round(TestMaterials.MildSteel, vs * 1.1f)).Verdict);
    }

    [Fact]
    public void ProjectileHugoniotAndMelt_MoveTheHypervelocityResult()
    {
        var db = SampleMaterials.Db.Overlay(MaterialDatabase.Parse("""
            {"schema":1,"materials":[
              {"id":"proj-a","shock":{"c0KmS":5.35,"s":1.34,"meltOnsetGPa":65,"meltCompleteGPa":90}},
              {"id":"proj-b","shock":{"c0KmS":5.35,"s":1.34,"meltOnsetGPa":130,"meltCompleteGPa":180}},
              {"id":"proj-c","shock":{"c0KmS":7.5,"s":1.34,"meltOnsetGPa":65,"meltCompleteGPa":90}}]}
            """));
        var whipple = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Aluminium, 1.6f, 0f), new TargetPlate(ArmourMaterial.Aluminium, 3.2f, 0.1f) });
        DebrisCloudRecord Cloud(MaterialSpec m)
        {
            var p = db.Resolve(Hv.AlSphere(3f, 7000f) with { CustomMaterial = m });
            return Hv.Shoot(whipple, p).DebrisClouds.First(c => c.Stage == 0);
        }
        var al = SampleMaterials.Aluminium;
        var a = Cloud(al with { Key = "proj-a" });
        var b = Cloud(al with { Key = "proj-b" });
        var c = Cloud(al with { Key = "proj-c" });
        output.WriteLine($"melt a {a.MeltFraction:F3} b {b.MeltFraction:F3}; pressure a {a.ShockPressureGPa:F1} c {c.ShockPressureGPa:F1}");
        Assert.True(a.MeltFraction > b.MeltFraction);       // higher melt pressures: less melt
        Assert.True(c.ShockPressureGPa > a.ShockPressureGPa); // stiffer Hugoniot: higher shock pressure
        // Derived (no entry): a higher melting point raises the melt pressures and lowers the melt fraction.
        var low = Cloud(al with { Key = "al-low", MeltingPointK = 900 });
        var high = Cloud(al with { Key = "al-high", MeltingPointK = 1800 });
        Assert.True(low.MeltFraction > high.MeltFraction);
    }

    [Fact]
    public void ProjectileMaterial_IsPartOfTheShotFingerprint()
    {
        var target = TestTargets.Stack(new[] { new TargetPlate(ArmourMaterial.Rha, 30f, 0f) });
        var p = WeaponPresets.RailgunAp with { MaterialKey = "tungsten" };
        byte[] Shot(MaterialDatabase db) => TestMaterials.Shoot(target, db.Resolve(p)).ToDeterministicBytes();
        var reformatted = MaterialDatabase.Parse(MaterialDatabaseTests.ReformattedDefault(), "reformatted.json");
        Assert.Equal(Shot(SampleMaterials.Db), Shot(reformatted));
        Assert.Equal(SampleMaterials.Db.Resolve(p).Fingerprint(), reformatted.Resolve(p).Fingerprint());
        // A mod that changes the tungsten entry (even a number this shot's outcome does not depend on) changes the logged shot.
        var mod = SampleMaterials.Db.Overlay(MaterialDatabase.Parse("""{"schema":1,"materials":[{"id":"tungsten","projectile":{"shatterVelocityMs":2300}}]}"""));
        Assert.NotEqual(Shot(SampleMaterials.Db), Shot(mod));
        Assert.NotEqual(SampleMaterials.Db.Resolve(p).Fingerprint(), mod.Resolve(p).Fingerprint());
        // Built-in rounds keep their bytes and fingerprint no material.
        Assert.Equal(0UL, TestMaterials.Shoot(target, WeaponPresets.RailgunAp).ProjectileMaterialHash);
    }
}
