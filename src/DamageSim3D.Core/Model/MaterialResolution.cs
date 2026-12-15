using DamageSim3D.Core.Ballistics;

namespace DamageSim3D.Core.Model;

/// <summary>What a material is used as (decides which of its numbers matter, and what a fallback means).</summary>
public enum MaterialRole : byte
{
    /// <summary>Hull plate, armour layer or bulkhead.</summary>
    Armour,
    /// <summary>A module's structure (<see cref="ComponentSpec.Material"/>): absorption per metre, fire and hot-gas damage.</summary>
    Structure,
    /// <summary>What a tank or hold holds (<see cref="ComponentSpec.Contents"/>): the fuel numbers.</summary>
    Contents,
    /// <summary>The penetrator of a <see cref="ProjectileSpec"/>.</summary>
    Projectile,
}

/// <summary>Where the numbers of a resolved material came from.</summary>
public enum MaterialSource : byte
{
    /// <summary>A built-in preset's fixed tables (no entry in the database, or no database).</summary>
    BuiltIn,
    /// <summary>Every number this role uses came from a materials file entry.</summary>
    File,
    /// <summary>An entry exists, but some numbers this role uses are not in it and were derived from the profile (logged).</summary>
    FileAndDerived,
    /// <summary>No entry: every number derived from the profile (logged).</summary>
    Derived,
}

/// <summary>
/// The material of a projectile as the solver uses it. The built-in rounds (<see cref="ProjectileMaterial"/>) have fixed
/// rows (<see cref="Of(ProjectileMaterial)"/>); a caller material gets them from its materials-file entry or derives them
/// (docs/materials.md, "Projectile materials").
/// </summary>
/// <param name="DensityKgM3">Penetrator density (De Marre hydrodynamic cap, erosion, debris density).</param>
/// <param name="DeMarreK">De Marre K of the penetrator (lower = better).</param>
/// <param name="ShatterVelocityMs">A non-penetrating round faster than this shatters instead of stopping intact.</param>
/// <param name="Normalises">The round turns a few degrees towards the plate normal on perforation (capped steel AP).</param>
/// <param name="FastRicochetMinDeg">AP above 2.5 km/s: start of the ricochet window (0 with <paramref name="FastRicochetMaxDeg"/> 0: no special window).</param>
/// <param name="Shock">Hugoniot and melt data of the penetrator for the hypervelocity breakup (density = <paramref name="DensityKgM3"/>).</param>
public sealed record ProjectileMaterialData(string Name, float DensityKgM3, float DeMarreK, float ShatterVelocityMs, bool Normalises,
    float FastRicochetMinDeg, float FastRicochetMaxDeg, HypervelocityMaterial Shock)
{
    public bool HasFastRicochetWindow => FastRicochetMaxDeg > FastRicochetMinDeg && FastRicochetMinDeg > 0f;

    private static readonly ProjectileMaterialData SteelRow = new("Steel", 7850f, 2400f, 950f, true, 0f, 0f, HypervelocityMaterials.Of(ProjectileMaterial.Steel));
    private static readonly ProjectileMaterialData TungstenRow = new("Tungsten", 17500f, 1900f, 2200f, false, 78f, 86f, HypervelocityMaterials.Of(ProjectileMaterial.Tungsten));
    private static readonly ProjectileMaterialData AluminiumRow = new("Aluminium", 2700f, 3000f, 700f, false, 0f, 0f, HypervelocityMaterials.Of(ProjectileMaterial.Aluminium));

    /// <summary>The fixed row of a built-in round (the numbers <see cref="ProjectileSpec"/> always used).</summary>
    public static ProjectileMaterialData Of(ProjectileMaterial m) => m switch
    {
        ProjectileMaterial.Tungsten => TungstenRow,
        ProjectileMaterial.Aluminium => AluminiumRow,
        _ => SteelRow,
    };

    /// <summary>The materials-file id of a built-in round in <see cref="MaterialDatabase.Default"/> ("steel", "tungsten", "aluminium").</summary>
    public static string DefaultKey(ProjectileMaterial m) => m switch
    {
        ProjectileMaterial.Tungsten => "tungsten",
        ProjectileMaterial.Aluminium => "aluminium",
        _ => "steel",
    };
}

/// <summary>A material referred to by key that neither the ship's material table nor the materials database knows.</summary>
public sealed class MaterialKeyNotFoundException : KeyNotFoundException
{
    public string Key { get; }
    public string Where { get; }

    public MaterialKeyNotFoundException(string key, string where, string message) : base(message)
    {
        Key = key;
        Where = where;
    }
}

/// <summary>
/// The numbers a <see cref="MaterialSpec"/> was resolved to through a <see cref="MaterialDatabase"/> (attached to the resolved
/// spec as <see cref="MaterialSpec.Resolution"/>): the solver numbers, the projectile numbers, the entry used and which
/// numbers were derived because the entry did not give them. Equal resolutions have equal <see cref="Hash"/>.
/// </summary>
public sealed class ResolvedMaterial : IEquatable<ResolvedMaterial>
{
    /// <summary>The key the material was looked up by.</summary>
    public string Key { get; }
    /// <summary>The entry used (null: no entry, everything derived).</summary>
    public MaterialEntry? Entry { get; }
    public MaterialMatch Match { get; }
    /// <summary>Solver numbers (plates, modules, fire).</summary>
    public DerivedMaterial Material { get; }
    /// <summary>Penetrator numbers.</summary>
    public ProjectileMaterialData Projectile { get; }
    /// <summary>Fuel burn-rate multiplier from the entry (NaN: not given, the config's rates apply).</summary>
    public float BurnRateScale { get; }
    /// <summary>Solver fields (paths as in the file) the entry does not give, sorted; all of them when there is no entry.</summary>
    public IReadOnlyList<string> MissingFields { get; }
    /// <summary>Profile fields that were missing everywhere and took the documented fallback value ("profile.densityKgM3", ...).</summary>
    public IReadOnlyList<string> MissingProfileFields { get; }
    /// <summary><see cref="MaterialEntry.ContentHash"/> of the entry (0 without one).</summary>
    public ulong EntryHash { get; }
    /// <summary>Hash of the entry's canonical content and every resolved number (part of the model and shot fingerprints).</summary>
    public ulong Hash { get; }

    internal ResolvedMaterial(string key, MaterialEntry? entry, MaterialMatch match, DerivedMaterial material, ProjectileMaterialData projectile,
        float burnRateScale, IReadOnlyList<string> missing, IReadOnlyList<string> missingProfile)
    {
        Key = key;
        Entry = entry;
        Match = match;
        Material = material;
        Projectile = projectile;
        BurnRateScale = burnRateScale;
        MissingFields = missing;
        MissingProfileFields = missingProfile;
        EntryHash = entry?.ContentHash() ?? 0;
        var h = new Fnv64();
        h.Add("resolved");
        h.Add((long)EntryHash);
        var m = material;
        h.Add((int)m.Class); h.Add(m.RhaFactor); h.Add(m.DensityKgM3); Add(ref h, m.Hypervelocity); h.Add(m.Brittleness); h.Add(m.MultiHitLossPerHit);
        h.Add(m.MultiHitFloor); h.Add(m.ShatterSpeedScale); h.Add(m.RicochetShiftDeg); h.Add(m.SpallCountScale); h.Add(m.SpallPenetrationScale);
        h.Add(m.MassEfficiency); h.Add(m.FireVulnerability); h.Add(m.HotGasThresholdScale); h.Add(m.VaporisationOnsetGPa);
        var p = projectile;
        h.Add(p.DensityKgM3); h.Add(p.DeMarreK); h.Add(p.ShatterVelocityMs); h.Add(p.Normalises ? 1 : 0); h.Add(p.FastRicochetMinDeg);
        h.Add(p.FastRicochetMaxDeg); Add(ref h, p.Shock);
        h.Add(burnRateScale);
        Hash = h.Value;

        static void Add(ref Fnv64 h, in HypervelocityMaterial x)
        {
            h.Add(x.DensityKgM3); h.Add(x.HugoniotC0KmS); h.Add(x.HugoniotS); h.Add(x.YieldMPa); h.Add(x.BrinellHardness);
            h.Add(x.BarSoundSpeedKmS); h.Add(x.MeltOnsetGPa); h.Add(x.MeltCompleteGPa);
        }
    }

    /// <summary>Solver fields each role uses (the fallback log lists the ones the entry does not give).</summary>
    public static IReadOnlyList<string> FieldsOf(MaterialRole role) => role switch
    {
        MaterialRole.Structure => StructureFields,
        MaterialRole.Contents => ContentsFields,
        MaterialRole.Projectile => ProjectileFields,
        _ => ArmourFields,
    };

    internal static readonly string[] ArmourFields =
    {
        "armour.rhaFactor", "armour.brittleness", "armour.multiHitLossPerHit", "armour.multiHitFloor", "armour.shatterSpeedScale",
        "armour.ricochetShiftDeg", "armour.spallCountScale", "armour.spallPenetrationScale",
        "shock.c0KmS", "shock.s", "shock.barSoundSpeedKmS", "shock.meltOnsetGPa", "shock.meltCompleteGPa",
    };
    internal static readonly string[] StructureFields = { "armour.rhaFactor", "fire.fireVulnerability", "fire.hotGasThresholdScale" };
    internal static readonly string[] ContentsFields = { "fire.heatOfCombustionJKg", "fire.ignitionTemperatureK", "fire.stoichO2PerKg" };
    internal static readonly string[] ProjectileFields =
    {
        "projectile.deMarreK", "projectile.shatterVelocityMs", "projectile.normalises", "projectile.fastRicochetMinDeg",
        "projectile.fastRicochetMaxDeg", "shock.c0KmS", "shock.s", "shock.meltOnsetGPa", "shock.meltCompleteGPa",
    };

    internal static readonly string[] AllSolverFields = ArmourFields.Concat(StructureFields).Concat(ContentsFields).Concat(ProjectileFields)
        .Append("shock.vaporisationOnsetGPa").Distinct().OrderBy(f => f, StringComparer.Ordinal).ToArray();

    /// <summary>The fields of <paramref name="role"/> that were not in the entry (plus profile fields that took a fallback).</summary>
    public IReadOnlyList<string> DerivedFieldsFor(MaterialRole role)
    {
        var fields = FieldsOf(role);
        return MissingProfileFields.Concat(fields.Where(f => MissingFields.Contains(f))).ToArray();
    }

    public MaterialSource SourceFor(MaterialRole role) =>
        Entry == null ? MaterialSource.Derived : DerivedFieldsFor(role).Count == 0 ? MaterialSource.File : MaterialSource.FileAndDerived;

    public bool Equals(ResolvedMaterial? other) => other != null && other.Hash == Hash && other.Key == Key;
    public override bool Equals(object? obj) => Equals(obj as ResolvedMaterial);
    public override int GetHashCode() => Hash.GetHashCode();
    public override string ToString() => $"{Key} → {(Entry == null ? "derived" : Entry.Id)}";

    // ---------------------------------------------------------------- building

    private static bool Ok(double x) => double.IsFinite(x) && x > 0;

    /// <summary>Base fields: the entry's "profileOverride", else the caller's valid value, else the entry's "profile".</summary>
    internal static MaterialSpec Merge(MaterialSpec? caller, string key, MaterialEntry e)
    {
        bool has = caller != null;
        var c = caller ?? new MaterialSpec(key, 0, 0, 0, 0, 0, 0, 0, 0, 0.5);
        double P(string name, double callerVal, bool callerGiven)
        {
            if (e.Number(MaterialFields.ProfileOverride + "." + name) is { } o) return o;
            if (callerGiven) return callerVal;
            if (e.Number(MaterialFields.Profile + "." + name) is { } d) return d;
            return callerVal;
        }
        bool Pos(double x) => has && Ok(x);
        bool Fin(double x) => has && double.IsFinite(x);
        return c with
        {
            Key = caller?.Key is { Length: > 0 } k ? k : key,
            DensityKgM3 = P("densityKgM3", c.DensityKgM3, Pos(c.DensityKgM3)),
            HeatCapacityJKgK = P("heatCapacityJKgK", c.HeatCapacityJKgK, Pos(c.HeatCapacityJKgK)),
            ThermalConductivityWmK = P("thermalConductivityWmK", c.ThermalConductivityWmK, Pos(c.ThermalConductivityWmK)),
            MeltingPointK = P("meltingPointK", c.MeltingPointK, Pos(c.MeltingPointK)),
            YieldStrengthPa = P("yieldStrengthPa", c.YieldStrengthPa, Pos(c.YieldStrengthPa)),
            TensileStrengthPa = P("tensileStrengthPa", c.TensileStrengthPa, Pos(c.TensileStrengthPa)),
            HardnessBrinell = P("hardnessBrinell", c.HardnessBrinell, Pos(c.HardnessBrinell)),
            Reflectivity = P("reflectivity", c.Reflectivity, Fin(c.Reflectivity)),
            Elasticity = P("elasticity", c.Elasticity, Fin(c.Elasticity)),
            ReflectivityOnsetNm = P("reflectivityOnsetNm", c.ReflectivityOnsetNm, Fin(c.ReflectivityOnsetNm)),
            ReflectivityFullNm = P("reflectivityFullNm", c.ReflectivityFullNm, Fin(c.ReflectivityFullNm)),
            FractureStrain = P("fractureStrain", c.FractureStrain, Pos(c.FractureStrain)),
            YoungsModulusPa = P("youngsModulusPa", c.YoungsModulusPa, Pos(c.YoungsModulusPa)),
            LatentHeatFusionJKg = P("latentHeatFusionJKg", c.LatentHeatFusionJKg, Pos(c.LatentHeatFusionJKg)),
            BoilingPointK = P("boilingPointK", c.BoilingPointK, Pos(c.BoilingPointK)),
            LatentHeatVaporisationJKg = P("latentHeatVaporisationJKg", c.LatentHeatVaporisationJKg, Pos(c.LatentHeatVaporisationJKg)),
            // Fuel numbers: the entry wins over the caller's value.
            HeatOfCombustionJKg = e.Number("fire.heatOfCombustionJKg") ?? c.HeatOfCombustionJKg,
            IgnitionTemperatureK = e.Number("fire.ignitionTemperatureK") ?? c.IgnitionTemperatureK,
            StoichO2PerKg = e.Number("fire.stoichO2PerKg") ?? c.StoichO2PerKg,
            Resolution = null,
        };
    }

    private static readonly string[] PhysicalProfileFields =
        { "densityKgM3", "heatCapacityJKgK", "thermalConductivityWmK", "meltingPointK", "yieldStrengthPa", "tensileStrengthPa", "hardnessBrinell" };

    private static IReadOnlyList<string> MissingProfile(MaterialSpec m)
    {
        double[] v = { m.DensityKgM3, m.HeatCapacityJKgK, m.ThermalConductivityWmK, m.MeltingPointK, m.YieldStrengthPa, m.TensileStrengthPa, m.HardnessBrinell };
        var list = new List<string>();
        for (int i = 0; i < v.Length; i++) if (!Ok(v[i])) list.Add("profile." + PhysicalProfileFields[i]);
        return list;
    }

    /// <summary>No entry: every number derived from <paramref name="raw"/> (the same numbers as <see cref="MaterialSpec.Derived"/>).</summary>
    internal static ResolvedMaterial Derive(MaterialSpec raw, string key)
    {
        var d = MaterialDerivation.Derive(raw);
        var p = MaterialDerivation.DeriveProjectile(raw, d);
        return new ResolvedMaterial(key, null, MaterialMatch.None, d, p, float.NaN, AllSolverFields, MissingProfile(raw));
    }

    /// <summary>Entry numbers where given, the derivation from the merged profile elsewhere.</summary>
    internal static ResolvedMaterial FromEntry(MaterialSpec merged, string key, MaterialEntry e, MaterialMatch match)
    {
        MaterialClass? cls = e.Text("armour.class") switch
        {
            "metal" => MaterialClass.Metal,
            "ceramic" => MaterialClass.Ceramic,
            "polymer" => MaterialClass.Polymer,
            _ => null,
        };
        double c0 = e.Number("shock.c0KmS") ?? double.NaN, s = e.Number("shock.s") ?? double.NaN;
        var d = MaterialDerivation.Derive(merged, cls, c0, s);

        float F(string path, float derived) => e.Number(path) is { } v ? (float)v : derived;
        string name = e.Text("name") ?? d.Name;
        float rho = d.DensityKgM3;
        float rf = F("armour.rhaFactor", d.RhaFactor);
        float meltOnset = F("shock.meltOnsetGPa", d.Hypervelocity.MeltOnsetGPa);
        float meltComplete = F("shock.meltCompleteGPa", d.Hypervelocity.MeltCompleteGPa);
        if (meltComplete <= meltOnset) meltComplete = meltOnset * 1.0001f;
        var hv = d.Hypervelocity with
        {
            Name = e.Text("shock.name") ?? name,
            HugoniotC0KmS = F("shock.c0KmS", d.Hypervelocity.HugoniotC0KmS),
            HugoniotS = F("shock.s", d.Hypervelocity.HugoniotS),
            BarSoundSpeedKmS = F("shock.barSoundSpeedKmS", d.Hypervelocity.BarSoundSpeedKmS),
            MeltOnsetGPa = meltOnset,
            MeltCompleteGPa = meltComplete,
        };
        float massEff = e.Has("armour.rhaFactor")
            ? Math.Clamp(rf * 7850f / rho, (float)MaterialConstants.MinMassEfficiency, (float)MaterialConstants.MaxMassEfficiency)
            : d.MassEfficiency;
        var final = new DerivedMaterial(name, false, cls ?? d.Class, rf, rho, hv,
            F("armour.brittleness", d.Brittleness), F("armour.multiHitLossPerHit", d.MultiHitLossPerHit), F("armour.multiHitFloor", d.MultiHitFloor),
            F("armour.shatterSpeedScale", d.ShatterSpeedScale), F("armour.ricochetShiftDeg", d.RicochetShiftDeg),
            F("armour.spallCountScale", d.SpallCountScale), F("armour.spallPenetrationScale", d.SpallPenetrationScale), massEff,
            F("fire.fireVulnerability", d.FireVulnerability), F("fire.hotGasThresholdScale", d.HotGasThresholdScale),
            F("shock.vaporisationOnsetGPa", d.VaporisationOnsetGPa));

        var pd = MaterialDerivation.DeriveProjectile(merged, final, e.Number("projectile.densityKgM3") ?? double.NaN);
        var proj = pd with
        {
            Name = name,
            DeMarreK = F("projectile.deMarreK", pd.DeMarreK),
            ShatterVelocityMs = F("projectile.shatterVelocityMs", pd.ShatterVelocityMs),
            Normalises = e.Bool("projectile.normalises") ?? pd.Normalises,
            FastRicochetMinDeg = F("projectile.fastRicochetMinDeg", pd.FastRicochetMinDeg),
            FastRicochetMaxDeg = F("projectile.fastRicochetMaxDeg", pd.FastRicochetMaxDeg),
        };
        var missing = AllSolverFields.Where(f => !e.Has(f)).ToArray();
        return new ResolvedMaterial(key, e, match, final, proj, e.Number("fire.burnRateScale") is { } br ? (float)br : float.NaN, missing,
            MissingProfile(merged));
    }
}

/// <summary>How one material was resolved for one role: the entry used and the numbers that fell back to the derivation.</summary>
/// <param name="Key">The material's key.</param>
/// <param name="Where">First place it is used ("zone Bow layer 1", "module reactor-1 structure", "projectile 120 mm AP"...).</param>
/// <param name="DerivedFields">Fields this role uses that the entry does not give (derived from the profile; for contents: from the profile or the gas / fire config).</param>
public sealed record MaterialUse(string Key, MaterialRole Role, MaterialSource Source, string? EntryId, MaterialMatch Match,
    IReadOnlyList<string> DerivedFields, string Where)
{
    /// <summary>True when any number this role uses was derived rather than read from a file entry (or a built-in table).</summary>
    public bool FellBack => Source is MaterialSource.Derived or MaterialSource.FileAndDerived;

    private string At => Where.Length > 0 ? $"{Role}, {Where}" : $"{Role}";

    public override string ToString() => Source switch
    {
        MaterialSource.BuiltIn => $"material '{Key}' ({At}): built-in preset tables",
        MaterialSource.File => $"material '{Key}' ({At}): materials file entry '{EntryId}' ({Match})",
        MaterialSource.FileAndDerived =>
            $"material '{Key}' ({At}): entry '{EntryId}' ({Match}); derived from the profile because the entry does not give them: {string.Join(", ", DerivedFields)}",
        _ => $"material '{Key}' ({At}): NO materials file entry; every number derived from the profile" +
             (DerivedFields.Any(f => f.StartsWith("profile.", StringComparison.Ordinal))
                 ? $" (profile fields missing, fallback values used: {string.Join(", ", DerivedFields.Where(f => f.StartsWith("profile.", StringComparison.Ordinal)))})"
                 : ""),
    };
}

/// <summary>Every material a ship (and the projectiles fired at it) resolved, in first-use order, and the ones that fell back.</summary>
public sealed class MaterialReport
{
    public static MaterialReport Empty { get; } = new(Array.Empty<MaterialUse>());

    public MaterialReport(IReadOnlyList<MaterialUse> uses) => Uses = uses;

    public IReadOnlyList<MaterialUse> Uses { get; }

    /// <summary>The uses where some or all numbers were derived (no entry, or an incomplete one). Never hidden: also sent to the log sink.</summary>
    public IReadOnlyList<MaterialUse> Fallbacks => Uses.Where(u => u.FellBack).ToArray();

    /// <summary>One line per use (fallbacks marked).</summary>
    public IEnumerable<string> Lines() => Uses.Select(u => (u.FellBack ? "FALLBACK " : "") + u);
}

/// <summary>
/// Resolves the materials of one ship (its table, the database) and the projectiles fired at it. Caches per spec instance and
/// per key, records every (key, role) once in the report and sends it to the database's log sink. Thread-safe.
/// </summary>
internal sealed class MaterialResolver
{
    private readonly object _lock = new();
    private readonly Dictionary<MaterialSpec, MaterialSpec> _bySpec = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<MaterialSpec, MaterialSpec> _bySpecProjectile = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, MaterialSpec> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MaterialSpec> _byKeyProjectile = new(StringComparer.Ordinal);
    private readonly List<MaterialUse> _uses = new();
    private readonly HashSet<(string, MaterialRole)> _seen = new();

    public MaterialDatabase Database { get; }
    public IReadOnlyDictionary<string, MaterialSpec>? Table { get; }

    public MaterialResolver(MaterialDatabase database, IReadOnlyDictionary<string, MaterialSpec>? table)
    {
        Database = database;
        Table = table;
    }

    public MaterialReport Report
    {
        get { lock (_lock) return new MaterialReport(_uses.ToArray()); }
    }

    /// <summary>A caller spec for <paramref name="role"/>.</summary>
    public MaterialSpec Resolve(MaterialSpec spec, MaterialRole role, string where)
    {
        lock (_lock)
        {
            var cache = role == MaterialRole.Projectile ? _bySpecProjectile : _bySpec;
            if (!cache.TryGetValue(spec, out var r)) cache[spec] = r = Core(spec, spec.Key ?? "", role);
            Record(r, spec.Key ?? "", role, where);
            return r;
        }
    }

    /// <summary>A material referred to by key: the ship's table first, then a database entry with a profile.</summary>
    public MaterialSpec ResolveKey(string key, MaterialRole role, string where)
    {
        if (Table != null && Table.TryGetValue(key, out var spec) && spec != null) return Resolve(spec, role, where);
        lock (_lock)
        {
            var cache = role == MaterialRole.Projectile ? _byKeyProjectile : _byKey;
            if (!cache.TryGetValue(key, out var r))
            {
                var entry = Database.Find(key, out _);
                if (entry == null)
                    throw new MaterialKeyNotFoundException(key, where,
                        $"Unknown material key '{key}'{(where.Length > 0 ? $" ({where})" : "")}: it is not in the ship's material table " +
                        $"({(Table is { Count: > 0 } t ? string.Join(", ", t.Keys.OrderBy(k => k, StringComparer.Ordinal)) : "empty")}) and the materials database " +
                        $"({(Database.IsEmpty ? "empty" : string.Join(", ", Database.Files))}) has no entry for it. Add it to ShipSpec.Materials or to a materials file.");
                if (!entry.Has("profile.densityKgM3") && !entry.Has("profileOverride.densityKgM3"))
                    throw new MaterialKeyNotFoundException(key, where,
                        $"Material key '{key}'{(where.Length > 0 ? $" ({where})" : "")} is not in the ship's material table, and its materials file entry " +
                        $"'{entry.Id}' has no \"profile\" (at least profile.densityKgM3) to build it from. Add a MaterialSpec for it to ShipSpec.Materials.");
                cache[key] = r = Core(null, key, role);
            }
            Record(r, key, role, where);
            return r;
        }
    }

    public ProjectileSpec ResolveProjectile(ProjectileSpec p)
    {
        string where = $"projectile {p.Name}";
        if (p.CustomMaterial is { } cm)
        {
            if (cm.Resolution != null || Database.IsEmpty)
            {
                lock (_lock) Record(cm, cm.Key ?? "", MaterialRole.Projectile, where);
                return p;
            }
            return p with { CustomMaterial = Resolve(cm, MaterialRole.Projectile, where) };
        }
        if (p.MaterialKey is { } key) return p with { CustomMaterial = ResolveKey(key, MaterialRole.Projectile, where) };
        return p;
    }

    private MaterialSpec Core(MaterialSpec? caller, string key, MaterialRole role)
    {
        if (Database.IsEmpty) return caller!; // no database: the spec as given (derived on use, presets fixed)
        var raw = caller is { Resolution: not null } ? caller with { Resolution = null } : caller;
        var entry = Database.Find(raw?.Key is { Length: > 0 } k ? k : key, out var match);
        if (entry == null)
        {
            if (raw!.BuiltInPreset != null && role != MaterialRole.Projectile) return raw;
            return raw with { Resolution = ResolvedMaterial.Derive(raw, key) };
        }
        var merged = ResolvedMaterial.Merge(raw, key, entry);
        var res = ResolvedMaterial.FromEntry(merged, key, entry, match);
        var preset = raw?.BuiltInPreset != null ? raw : raw == null ? MaterialSpec.Presets.FirstOrDefault(p => p.Equals(merged)) : null;
        if (preset != null && role != MaterialRole.Projectile && merged.Equals(preset)
            && (res.Material with { IsBuiltIn = true }).Equals(MaterialDerivation.OfPreset(preset.BuiltInPreset!.Value)))
            return preset; // the entry gives exactly the built-in numbers: keep the preset (same plates, same fingerprints)
        return merged with { Resolution = res };
    }

    private void Record(MaterialSpec resolved, string key, MaterialRole role, string where)
    {
        if (!_seen.Add((key, role))) return;
        MaterialUse use;
        if (resolved.Resolution is { } r)
            use = new MaterialUse(key, role, r.SourceFor(role), r.Entry?.Id, r.Match,
                r.Entry == null ? ResolvedMaterial.FieldsOf(role).ToArray() : r.DerivedFieldsFor(role), where);
        else if (resolved.IsBuiltIn)
        {
            MaterialEntry? e = null;
            var m = MaterialMatch.None;
            if (!Database.IsEmpty) e = Database.Find(resolved.Key, out m);
            use = e != null
                ? new MaterialUse(key, role, MaterialSource.File, e.Id, m, Array.Empty<string>(), where)
                : new MaterialUse(key, role, MaterialSource.BuiltIn, null, MaterialMatch.None, Array.Empty<string>(), where);
        }
        else
            use = new MaterialUse(key, role, MaterialSource.Derived, null, MaterialMatch.None, ResolvedMaterial.FieldsOf(role).ToArray(), where);
        _uses.Add(use);
        Database.LogSink?.Invoke(new MaterialLogMessage(use.FellBack ? MaterialLogLevel.Warning : MaterialLogLevel.Info,
            (use.FellBack ? "fallback: " : "") + use, null, use.EntryId, null, key));
    }
}
