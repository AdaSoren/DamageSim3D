using System.Globalization;
using System.Text.Json;
using DamageSim3D.Core.Ballistics;

namespace DamageSim3D.Core.Model;

/// <summary>Value type of one field of a materials file entry.</summary>
public enum MaterialFieldKind : byte
{
    Number,
    Bool,
    Text,
    /// <summary>"metal", "ceramic" or "polymer" (<see cref="MaterialClass"/>).</summary>
    Class,
}

/// <summary>
/// One known field of a materials file entry: its path ("group.name"), kind, unit, valid range and meaning. Numbers outside
/// [<see cref="Min"/>, <see cref="Max"/>] (or equal to <see cref="Min"/> when <see cref="MinExclusive"/>) are refused.
/// </summary>
public sealed record MaterialFieldInfo(string Path, MaterialFieldKind Kind, string Unit, double Min, double Max, bool MinExclusive, string Description)
{
    public string Group => Path[..Path.IndexOf('.')];
    public string Name => Path[(Path.IndexOf('.') + 1)..];
}

/// <summary>The fields a materials file entry may carry (docs/materials.md, "Materials file").</summary>
public static class MaterialFields
{
    public const string Profile = "profile", ProfileOverride = "profileOverride", Armour = "armour", Shock = "shock", Fire = "fire",
        Projectile = "projectile";

    /// <summary>Groups in file order.</summary>
    public static IReadOnlyList<string> Groups { get; } = new[] { Profile, ProfileOverride, Armour, Shock, Fire, Projectile };

    private static readonly (string Name, string Unit, double Min, double Max, bool MinEx, string Desc)[] ProfileDefs =
    {
        ("densityKgM3", "kg/m³", 0, 1e6, true, "density"),
        ("heatCapacityJKgK", "J/(kg·K)", 0, 1e6, true, "specific heat"),
        ("thermalConductivityWmK", "W/(m·K)", 0, 1e5, true, "thermal conductivity"),
        ("meltingPointK", "K", 0, 1e5, true, "melting (or decomposition) point"),
        ("yieldStrengthPa", "Pa", 0, 1e12, true, "yield strength"),
        ("tensileStrengthPa", "Pa", 0, 1e12, true, "ultimate tensile strength"),
        ("hardnessBrinell", "HB", 0, 1e5, true, "Brinell hardness (Vickers-equivalent number for very hard materials)"),
        ("reflectivity", "0..1", 0, 1, false, "beam reflectivity (carried and fingerprinted only)"),
        ("elasticity", "0..1", 0, 1, false, "elasticity (carried and fingerprinted only)"),
        ("reflectivityOnsetNm", "nm", 0, 1e9, false, "reflectivity edge onset (carried only)"),
        ("reflectivityFullNm", "nm", 0, 1e9, false, "reflectivity edge, full value (carried only)"),
        ("fractureStrain", "0..", 0, 100, false, "elongation at break (sets the ductility)"),
        ("youngsModulusPa", "Pa", 0, 1e13, true, "Young's modulus (bar sound speed √(E/ρ) when shock.barSoundSpeedKmS is not given)"),
        ("latentHeatFusionJKg", "J/kg", 0, 1e9, false, "latent heat of fusion (derived melt pressures)"),
        ("boilingPointK", "K", 0, 1e5, true, "boiling point (derived vapour onset)"),
        ("latentHeatVaporisationJKg", "J/kg", 0, 1e10, false, "latent heat of vaporisation (derived vapour onset)"),
    };

    private static IEnumerable<MaterialFieldInfo> Build()
    {
        foreach (var g in new[] { Profile, ProfileOverride })
            foreach (var d in ProfileDefs)
                yield return new($"{g}.{d.Name}", MaterialFieldKind.Number, d.Unit, d.Min, d.Max, d.MinEx,
                    g == Profile ? $"{d.Desc}: used where the caller's profile gives none" : $"{d.Desc}: replaces the caller's value");
        MaterialFieldInfo N(string g, string n, string unit, double min, double max, bool minEx, string desc) =>
            new($"{g}.{n}", MaterialFieldKind.Number, unit, min, max, minEx, desc);
        yield return new($"{Armour}.class", MaterialFieldKind.Class, "", 0, 0, false, "metal, ceramic or polymer (picks the generic shock data when derived)");
        yield return N(Armour, "rhaFactor", "mm RHA per mm", 0, 100, true, "kinetic resistance per mm relative to RHA");
        yield return N(Armour, "brittleness", "0..1", 0, 1, false, "0 ductile .. 1 hard and brittle (cracks, PlateFractured event)");
        yield return N(Armour, "multiHitLossPerHit", "0..1", 0, 1, false, "share of the RHA factor lost per earlier hit on the same plate");
        yield return N(Armour, "multiHitFloor", "0..1", 0, 1, false, "the RHA factor never falls below this share");
        yield return N(Armour, "shatterSpeedScale", "×", 0, 100, true, "multiplier on a round's shatter speed against this plate");
        yield return N(Armour, "ricochetShiftDeg", "deg", -45, 45, false, "shift of the round's ricochet window (negative: ricochets sooner)");
        yield return N(Armour, "spallCountScale", "×", 0, 100, false, "multiplier on the spall fragment count");
        yield return N(Armour, "spallPenetrationScale", "×", 0, 100, false, "multiplier on spall fragment penetration");
        yield return new($"{Shock}.name", MaterialFieldKind.Text, "", 0, 0, false, "display name of the shock row (not fingerprinted)");
        yield return N(Shock, "c0KmS", "km/s", 0, 100, true, "Hugoniot intercept C0 of U_s = C0 + s·u_p");
        yield return N(Shock, "s", "", 0, 10, true, "Hugoniot slope s");
        yield return N(Shock, "barSoundSpeedKmS", "km/s", 0, 100, true, "bar sound speed √(E/ρ) of the cratering law");
        yield return N(Shock, "meltOnsetGPa", "GPa", 0, 1e5, true, "peak shock pressure for incipient melting on release");
        yield return N(Shock, "meltCompleteGPa", "GPa", 0, 1e5, true, "peak shock pressure for complete melting on release");
        yield return N(Shock, "vaporisationOnsetGPa", "GPa", 0, 1e6, false, "peak shock pressure for incipient vaporisation (informational)");
        yield return N(Fire, "fireVulnerability", "×", 0, 100, true, "module fire / hot-gas damage multiplier (1 = steel-like modules)");
        yield return N(Fire, "hotGasThresholdScale", "×", 0, 100, true, "multiplier on the hot-gas damage threshold temperature");
        yield return N(Fire, "heatOfCombustionJKg", "J/kg", 0, 1e9, true, "fuel: heat of combustion");
        yield return N(Fire, "ignitionTemperatureK", "K", 0, 1e5, true, "fuel: ignition temperature");
        yield return N(Fire, "stoichO2PerKg", "kg/kg", 0, 1000, true, "fuel: kg O₂ per kg fuel");
        yield return N(Fire, "oxidiserFraction", "kg/kg", 0, 1, false, "oxidiser: kg O₂ released per kg leaked into a space (0 = not an oxidiser)");
        yield return N(Fire, "burnRateScale", "×", 0, 1000, true, "fuel: multiplier on the gas / fire config's burn rates");
        yield return N(Projectile, "densityKgM3", "kg/m³", 0, 1e6, true, "penetrator density (default: the material's density)");
        yield return N(Projectile, "deMarreK", "", 0, 1e6, true, "De Marre K of the penetrator (lower = better penetrator)");
        yield return N(Projectile, "shatterVelocityMs", "m/s", 0, 1e6, true, "a non-penetrating round faster than this shatters");
        yield return new($"{Projectile}.normalises", MaterialFieldKind.Bool, "", 0, 0, false, "turns a few degrees towards the plate normal on perforation (capped steel AP)");
        yield return N(Projectile, "fastRicochetMinDeg", "deg", 0, 90, false, "AP above 2.5 km/s: no-ricochet window start (0 = none)");
        yield return N(Projectile, "fastRicochetMaxDeg", "deg", 0, 90, false, "AP above 2.5 km/s: always-ricochet angle (0 = none)");
    }

    /// <summary>Every known field, in documentation order.</summary>
    public static IReadOnlyList<MaterialFieldInfo> All { get; } = Build().ToArray();

    private static readonly Dictionary<string, MaterialFieldInfo> ByPath = All.ToDictionary(f => f.Path, StringComparer.Ordinal);

    public static bool TryGet(string path, out MaterialFieldInfo info) => ByPath.TryGetValue(path, out info!);

    /// <summary>The <see cref="MaterialSpec"/> property a profile field fills ("densityKgM3" → DensityKgM3).</summary>
    public static IReadOnlyList<string> ProfileFieldNames { get; } = ProfileDefs.Select(d => d.Name).ToArray();
}

/// <summary>A materials file that cannot be used: names the file, the entry and the field.</summary>
public sealed class MaterialFileException : FormatException
{
    public string File { get; }
    public string? EntryId { get; }
    public string? Field { get; }

    public MaterialFileException(string file, string? entryId, string? field, string problem, Exception? inner = null)
        : base(Format(file, entryId, field, problem), inner)
    {
        File = file;
        EntryId = entryId;
        Field = field;
    }

    private static string Format(string file, string? entry, string? field, string problem)
    {
        string s = $"materials file '{file}'";
        if (entry != null) s += $", entry '{entry}'";
        if (field != null) s += $", field '{field}'";
        return $"{s}: {problem}";
    }
}

public enum MaterialLogLevel : byte
{
    Info,
    Warning,
}

/// <summary>One line of the materials log (load warnings, resolution and fallback notes).</summary>
public sealed record MaterialLogMessage(MaterialLogLevel Level, string Message, string? File = null, string? EntryId = null, string? Field = null,
    string? Key = null)
{
    public override string ToString() => $"[{Level}] {Message}";
}

/// <summary>
/// One entry of a materials file after loading (and after overlaying later files): its id, aliases and fields. Field values
/// are <see cref="double"/>, <see cref="bool"/> or <see cref="string"/> by <see cref="MaterialFieldKind"/>.
/// </summary>
public sealed class MaterialEntry
{
    internal static readonly object Removed = new();
    private readonly SortedDictionary<string, object> _fields;

    public string Id { get; }
    /// <summary>Other keys that find this entry (lower-case).</summary>
    public IReadOnlyList<string> Aliases { get; }
    internal bool HasAliasList { get; }
    /// <summary>The entry's "source" note (not fingerprinted).</summary>
    public string? Source { get; }
    /// <summary>The files that contributed to this entry, in load order.</summary>
    public IReadOnlyList<string> Files { get; }

    internal MaterialEntry(string id, IReadOnlyList<string> aliases, bool hasAliasList, string? source, IReadOnlyList<string> files,
        SortedDictionary<string, object> fields)
    {
        Id = id;
        Aliases = aliases;
        HasAliasList = hasAliasList;
        Source = source;
        Files = files;
        _fields = fields;
    }

    /// <summary>Display name ("name", else the id).</summary>
    public string Name => Text("name") ?? Id;

    /// <summary>Every field that is set, path → value, in ordinal path order ("name" included; "source" and aliases not).</summary>
    public IEnumerable<KeyValuePair<string, object>> Fields => _fields.Where(kv => !ReferenceEquals(kv.Value, Removed));

    public bool Has(string path) => _fields.TryGetValue(path, out var v) && !ReferenceEquals(v, Removed);
    public double? Number(string path) => _fields.TryGetValue(path, out var v) && v is double d ? d : null;
    public bool? Bool(string path) => _fields.TryGetValue(path, out var v) && v is bool b ? b : null;
    public string? Text(string path) => _fields.TryGetValue(path, out var v) && v is string s ? s : null;

    internal IReadOnlyDictionary<string, object> RawFields => _fields;

    /// <summary>
    /// Hash of the entry's canonical content: the id and every numeric, boolean and class field, sorted by path, numbers as
    /// IEEE bits (−0 as 0). Not included: "source", the display names ("name", "shock.name"), aliases, whitespace, field and
    /// entry order, the file the values came from.
    /// </summary>
    public ulong ContentHash()
    {
        var h = new Fnv64();
        h.Add(Id);
        foreach (var (path, v) in Fields)
        {
            if (path is "name" or "shock.name") continue;
            h.Add(path);
            switch (v)
            {
                case double d: h.Add(1); h.Add(BitConverter.DoubleToInt64Bits(d == 0 ? 0.0 : d)); break;
                case bool b: h.Add(2); h.Add(b ? 1 : 0); break;
                case string s: h.Add(3); h.Add(s); break;
            }
        }
        return h.Value;
    }

    public override string ToString() => $"{Id} ({string.Join(", ", Files)})";
}

/// <summary>How a key found its <see cref="MaterialEntry"/> (docs/materials.md, "Lookup order").</summary>
public enum MaterialMatch : byte
{
    /// <summary>No entry.</summary>
    None,
    /// <summary>The whole key is an entry id.</summary>
    Id,
    /// <summary>The whole key is an alias of an entry.</summary>
    Alias,
    /// <summary>"armor:&lt;id&gt;": the resource id after the prefix.</summary>
    ArmourPrefix,
    /// <summary>"contents:&lt;id&gt;": the cargo / resource id after the prefix.</summary>
    ContentsPrefix,
    /// <summary>"composite:a=0.3|b=0.7": the part with the largest mass fraction (ties: the smaller id, ordinal).</summary>
    CompositeDominant,
}

/// <summary>
/// The materials file(s): material id → the numbers the solver uses, read from JSON (docs/materials.md, "Materials file").
/// An entry wins over the derivation from a caller's <see cref="MaterialSpec"/>; fields it leaves out are derived, field by
/// field, and every fallback is recorded (<see cref="ShipModel.MaterialReport"/>) and sent to the log sink
/// (<see cref="WithLog"/>). DamageSim3D.Core ships no materials file and no built-in materials: the caller loads its own
/// (the standalone viewer's sample file is src/DamageSim3D.Viewer/Data/materials.json) or starts from <see cref="Empty"/>
/// and supplies every material in the ship's <see cref="ShipSpec.Materials"/> table. Mods load more files on top with
/// <see cref="Overlay"/> or <see cref="LoadWithMods"/>: later files win per entry and per field.
/// <para>Default keys (<see cref="DefaultBulkheadKey"/>, <see cref="DefaultProjectileKey"/>) name the material the engine uses
/// when a ship or a round names none; set them with <see cref="WithDefaultKeys"/> or a file's top-level "defaults" object.
/// Unset and needed: <see cref="MaterialDefaultMissingException"/>.</para>
/// <para>Immutable and thread-safe. Parsing is culture-invariant (System.Text.Json) and the result does not depend on entry,
/// field or file whitespace order.</para>
/// </summary>
public sealed class MaterialDatabase
{
    /// <summary>The only "schema" value this build reads.</summary>
    public const int SchemaVersion = 1;

    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private readonly SortedDictionary<string, MaterialEntry> _entries;
    private readonly Dictionary<string, MaterialEntry> _index;

    /// <summary>Every entry, sorted by id (ordinal).</summary>
    public IReadOnlyList<MaterialEntry> Entries { get; }
    /// <summary>The files this database was built from, in load order.</summary>
    public IReadOnlyList<string> Files { get; }
    /// <summary>Load warnings (unknown fields, ignored values) of every file.</summary>
    public IReadOnlyList<MaterialLogMessage> Warnings { get; }
    /// <summary>Where resolution notes and fallbacks are sent (null: nowhere; they are still recorded on the ship).</summary>
    public Action<MaterialLogMessage>? LogSink { get; }

    /// <summary>True when there are no entries (default keys may still be set).</summary>
    public bool IsEmpty => _entries.Count == 0;

    /// <summary>
    /// Key of the bulkhead material for ships that set none (<see cref="ShipSpec.BulkheadMaterialKey"/>,
    /// <see cref="ShipSpec.BulkheadSpec"/> and <see cref="ShipSpec.BulkheadMaterial"/> all unset). Looked up like any key: the
    /// ship's table, then this database. Null: no default (such a ship throws <see cref="MaterialDefaultMissingException"/>).
    /// File: <c>"defaults": { "bulkhead": "structural-steel" }</c>.
    /// </summary>
    public string? DefaultBulkheadKey { get; }

    /// <summary>
    /// Key of the penetrator material for rounds that name none (<see cref="ProjectileSpec.CustomMaterial"/>,
    /// <see cref="ProjectileSpec.MaterialKey"/> and <see cref="ProjectileSpec.Material"/> all unset). Null: no default (such a
    /// round throws <see cref="MaterialDefaultMissingException"/> when fired). File: <c>"defaults": { "projectile": "steel" }</c>.
    /// </summary>
    public string? DefaultProjectileKey { get; }

    private MaterialDatabase(SortedDictionary<string, MaterialEntry> entries, IReadOnlyList<string> files, IReadOnlyList<MaterialLogMessage> warnings,
        Action<MaterialLogMessage>? sink, string? defaultBulkheadKey = null, string? defaultProjectileKey = null)
    {
        DefaultBulkheadKey = defaultBulkheadKey;
        DefaultProjectileKey = defaultProjectileKey;
        _entries = entries;
        Entries = entries.Values.ToArray();
        Files = files;
        Warnings = warnings;
        LogSink = sink;
        _index = BuildIndex(entries);
    }

    /// <summary>
    /// No entries and no default keys: every material comes from the caller (the ship's <see cref="ShipSpec.Materials"/> table
    /// or specs on zones, modules and rounds) and is derived from its profile.
    /// </summary>
    public static MaterialDatabase Empty { get; } = new(new SortedDictionary<string, MaterialEntry>(StringComparer.Ordinal), Array.Empty<string>(),
        Array.Empty<MaterialLogMessage>(), null);

    /// <summary>
    /// The same entries with these default keys (null clears one). <paramref name="bulkheadKey"/>: <see cref="DefaultBulkheadKey"/>;
    /// <paramref name="projectileKey"/>: <see cref="DefaultProjectileKey"/>.
    /// </summary>
    public MaterialDatabase WithDefaultKeys(string? bulkheadKey, string? projectileKey) =>
        new(_entries, Files, Warnings, LogSink, NullIfBlank(bulkheadKey), NullIfBlank(projectileKey));

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    // ---------------------------------------------------------------- loading

    /// <summary>Reads one materials file. Throws <see cref="MaterialFileException"/> (file, entry, field) on malformed content.</summary>
    public static MaterialDatabase Load(string path)
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new MaterialFileException(path, null, null, $"cannot read the file ({e.Message})", e);
        }
        return Parse(text, path);
    }

    /// <summary>
    /// Every *.json file in <paramref name="directory"/> (not recursive), in ordinal file-name order, each overlaid on the ones
    /// before (later files win per entry and per field). A missing or empty directory gives <see cref="Empty"/>.
    /// </summary>
    public static MaterialDatabase LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return Empty;
        var files = Directory.GetFiles(directory, "*.json").OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToArray();
        return Merge(files.Select(Load));
    }

    /// <summary>The file <paramref name="baseFile"/> with every *.json of <paramref name="modDirectory"/> overlaid (null or missing: just the base file).</summary>
    public static MaterialDatabase LoadWithMods(string baseFile, string? modDirectory)
    {
        var db = Load(baseFile);
        return string.IsNullOrEmpty(modDirectory) ? db : db.Overlay(LoadDirectory(modDirectory));
    }

    /// <summary>Parses materials JSON. <paramref name="fileName"/> is used in error messages and <see cref="MaterialEntry.Files"/>.</summary>
    public static MaterialDatabase Parse(string json, string fileName = "(json)")
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, JsonOptions); }
        catch (JsonException e)
        {
            throw new MaterialFileException(fileName, null, null, $"not valid JSON (line {e.LineNumber + 1}, byte {e.BytePositionInLine + 1}): {e.Message}", e);
        }
        using (doc)
        {
            var warnings = new List<MaterialLogMessage>();
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new MaterialFileException(fileName, null, null, "the top level must be an object {\"schema\": 1, \"materials\": [...]}");
            JsonElement? schema = null, materials = null, defaults = null;
            foreach (var p in root.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "schema": schema = p.Value; break;
                    case "materials": materials = p.Value; break;
                    case "defaults": defaults = p.Value; break;
                    default:
                        if (!p.Name.StartsWith('_'))
                            warnings.Add(new(MaterialLogLevel.Warning, $"{fileName}: unknown top-level field '{p.Name}' ignored", fileName, null, p.Name));
                        break;
                }
            }
            if (schema is not { } sv)
                throw new MaterialFileException(fileName, null, "schema", $"missing; add \"schema\": {SchemaVersion}");
            if (sv.ValueKind != JsonValueKind.Number || !sv.TryGetInt32(out int version))
                throw new MaterialFileException(fileName, null, "schema", "must be an integer");
            if (version != SchemaVersion)
                throw new MaterialFileException(fileName, null, "schema", $"schema version {version} is not supported (this build reads version {SchemaVersion})");
            if (materials is not { } list || list.ValueKind != JsonValueKind.Array)
                throw new MaterialFileException(fileName, null, "materials", "missing or not an array");

            string? defBulkhead = null, defProjectile = null;
            if (defaults is { } dv)
            {
                if (dv.ValueKind != JsonValueKind.Object)
                    throw new MaterialFileException(fileName, null, "defaults", "must be an object {\"bulkhead\": \"key\", \"projectile\": \"key\"}");
                foreach (var p in dv.EnumerateObject())
                {
                    if (p.Name.StartsWith('_')) continue;
                    if (p.Name is not ("bulkhead" or "projectile"))
                    {
                        warnings.Add(new(MaterialLogLevel.Warning, $"{fileName}: unknown field 'defaults.{p.Name}' ignored", fileName, null, "defaults." + p.Name));
                        continue;
                    }
                    if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                        throw new MaterialFileException(fileName, null, "defaults." + p.Name, "must be a non-empty material key string");
                    if (p.Name == "bulkhead") defBulkhead = p.Value.GetString()!.Trim();
                    else defProjectile = p.Value.GetString()!.Trim();
                }
            }

            var entries = new SortedDictionary<string, MaterialEntry>(StringComparer.Ordinal);
            int index = 0;
            foreach (var e in list.EnumerateArray())
            {
                var entry = ParseEntry(e, index++, fileName, warnings);
                if (entries.ContainsKey(entry.Id))
                    throw new MaterialFileException(fileName, entry.Id, "id", "the id is given twice in this file");
                entries[entry.Id] = entry;
            }
            return new MaterialDatabase(entries, new[] { fileName }, warnings, null, defBulkhead, defProjectile);
        }
    }

    private static MaterialEntry ParseEntry(JsonElement e, int index, string file, List<MaterialLogMessage> warnings)
    {
        string label = $"#{index}";
        if (e.ValueKind != JsonValueKind.Object)
            throw new MaterialFileException(file, label, null, "an entry must be an object");
        string? id = null;
        foreach (var p in e.EnumerateObject())
            if (p.Name == "id")
            {
                if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                    throw new MaterialFileException(file, label, "id", "must be a non-empty string");
                id = Normalise(p.Value.GetString()!);
            }
        if (id == null) throw new MaterialFileException(file, label, "id", "missing");
        label = id;

        var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var aliases = new List<string>();
        bool hasAliases = false;
        string? source = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in e.EnumerateObject())
        {
            if (!seen.Add(p.Name)) throw new MaterialFileException(file, label, p.Name, "given twice");
            switch (p.Name)
            {
                case "id":
                    break;
                case "source":
                    if (p.Value.ValueKind != JsonValueKind.String) throw new MaterialFileException(file, label, "source", "must be a string");
                    source = p.Value.GetString();
                    break;
                case "name":
                    if (p.Value.ValueKind == JsonValueKind.Null) { fields["name"] = MaterialEntry.Removed; break; }
                    if (p.Value.ValueKind != JsonValueKind.String) throw new MaterialFileException(file, label, "name", "must be a string");
                    fields["name"] = p.Value.GetString()!;
                    break;
                case "aliases":
                    if (p.Value.ValueKind != JsonValueKind.Array) throw new MaterialFileException(file, label, "aliases", "must be an array of strings");
                    hasAliases = true;
                    foreach (var a in p.Value.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(a.GetString()))
                            throw new MaterialFileException(file, label, "aliases", "must be an array of non-empty strings");
                        string al = Normalise(a.GetString()!);
                        if (al != id && !aliases.Contains(al)) aliases.Add(al);
                    }
                    break;
                default:
                    if (p.Name.StartsWith('_')) break;
                    if (MaterialFields.Groups.Contains(p.Name))
                    {
                        if (p.Value.ValueKind != JsonValueKind.Object)
                            throw new MaterialFileException(file, label, p.Name, "must be an object of fields");
                        ParseGroup(p.Name, p.Value, file, label, fields, warnings);
                    }
                    else
                        warnings.Add(new(MaterialLogLevel.Warning, $"{file}: entry '{label}': unknown field '{p.Name}' ignored", file, label, p.Name));
                    break;
            }
        }
        aliases.Sort(StringComparer.Ordinal);
        return new MaterialEntry(id, aliases, hasAliases, source, new[] { file }, fields);
    }

    private static void ParseGroup(string group, JsonElement obj, string file, string entry, SortedDictionary<string, object> fields,
        List<MaterialLogMessage> warnings)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in obj.EnumerateObject())
        {
            string path = $"{group}.{p.Name}";
            if (!seen.Add(p.Name)) throw new MaterialFileException(file, entry, path, "given twice");
            if (p.Name.StartsWith('_')) continue;
            if (!MaterialFields.TryGet(path, out var info))
            {
                warnings.Add(new(MaterialLogLevel.Warning, $"{file}: entry '{entry}': unknown field '{path}' ignored", file, entry, path));
                continue;
            }
            var v = p.Value;
            if (v.ValueKind == JsonValueKind.Null)
            {
                // null in a mod file removes the field set by an earlier file (it falls back to the derivation again).
                fields[path] = MaterialEntry.Removed;
                continue;
            }
            switch (info.Kind)
            {
                case MaterialFieldKind.Number:
                    if (v.ValueKind != JsonValueKind.Number)
                        throw new MaterialFileException(file, entry, path, $"must be a number ({info.Unit}), got {v.ValueKind}");
                    if (!v.TryGetDouble(out double d) || !double.IsFinite(d))
                        throw new MaterialFileException(file, entry, path, $"'{v.GetRawText()}' is not a finite number");
                    bool low = info.MinExclusive ? d <= info.Min : d < info.Min;
                    if (low || d > info.Max)
                        throw new MaterialFileException(file, entry, path,
                            $"{d.ToString("R", CultureInfo.InvariantCulture)} is out of range ({(info.MinExclusive ? ">" : "≥")} {info.Min.ToString(CultureInfo.InvariantCulture)}, ≤ {info.Max.ToString(CultureInfo.InvariantCulture)} {info.Unit})");
                    fields[path] = d == 0 ? 0.0 : d;
                    break;
                case MaterialFieldKind.Bool:
                    if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        throw new MaterialFileException(file, entry, path, $"must be true or false, got {v.ValueKind}");
                    fields[path] = v.GetBoolean();
                    break;
                case MaterialFieldKind.Text:
                    if (v.ValueKind != JsonValueKind.String) throw new MaterialFileException(file, entry, path, "must be a string");
                    fields[path] = v.GetString()!;
                    break;
                case MaterialFieldKind.Class:
                    string? c = v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim().ToLowerInvariant() : null;
                    if (c is not ("metal" or "ceramic" or "polymer"))
                        throw new MaterialFileException(file, entry, path, "must be \"metal\", \"ceramic\" or \"polymer\"");
                    fields[path] = c;
                    break;
            }
        }
    }

    private static string Normalise(string id) => id.Trim().ToLowerInvariant();

    private static Dictionary<string, MaterialEntry> BuildIndex(SortedDictionary<string, MaterialEntry> entries)
    {
        var index = new Dictionary<string, MaterialEntry>(StringComparer.Ordinal);
        foreach (var e in entries.Values) index[e.Id] = e;
        foreach (var e in entries.Values)
            foreach (var a in e.Aliases)
            {
                if (index.TryGetValue(a, out var other) && !ReferenceEquals(other, e))
                    throw new MaterialFileException(string.Join(" + ", e.Files), e.Id, "aliases",
                        $"alias '{a}' is already {(other.Id == a ? "the id" : "an alias")} of entry '{other.Id}' ({string.Join(", ", other.Files)})");
                index[a] = e;
            }
        return index;
    }

    // ---------------------------------------------------------------- overlay

    /// <summary>
    /// This database with <paramref name="top"/> laid over it: an entry of <paramref name="top"/> with a new id is added; one with
    /// an existing id is merged field by field (top's fields win, a null field in top removes the field, top's "aliases" list
    /// replaces the old one when given, top's "source" replaces the old one when given). Warnings are concatenated. Default
    /// keys: top's win where it sets them.
    /// </summary>
    public MaterialDatabase Overlay(MaterialDatabase top)
    {
        bool topBare = top.IsEmpty && top.Warnings.Count == 0 && top.DefaultBulkheadKey == null && top.DefaultProjectileKey == null;
        if (topBare) return this;
        if (IsEmpty && Warnings.Count == 0 && DefaultBulkheadKey == null && DefaultProjectileKey == null) return top;
        var merged = new SortedDictionary<string, MaterialEntry>(_entries, StringComparer.Ordinal);
        foreach (var t in top.Entries)
        {
            if (!merged.TryGetValue(t.Id, out var b)) { merged[t.Id] = t; continue; }
            var fields = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in b.RawFields) fields[kv.Key] = kv.Value;
            foreach (var kv in t.RawFields) fields[kv.Key] = kv.Value;
            merged[t.Id] = new MaterialEntry(t.Id, t.HasAliasList ? t.Aliases : b.Aliases, t.HasAliasList || b.HasAliasList, t.Source ?? b.Source,
                b.Files.Concat(t.Files).ToArray(), fields);
        }
        return new MaterialDatabase(merged, Files.Concat(top.Files).ToArray(), Warnings.Concat(top.Warnings).ToArray(), LogSink ?? top.LogSink,
            top.DefaultBulkheadKey ?? DefaultBulkheadKey, top.DefaultProjectileKey ?? DefaultProjectileKey);
    }

    /// <summary>The layers overlaid in order (later wins). No layers: <see cref="Empty"/>.</summary>
    public static MaterialDatabase Merge(IEnumerable<MaterialDatabase> layers)
    {
        var db = Empty;
        foreach (var l in layers) db = db.Overlay(l);
        return db;
    }

    /// <summary>
    /// The same entries with a log sink: load warnings are sent to it at once, and resolution notes (which entry a material
    /// used, which fields or whole materials fell back to the derivation) as ships and projectiles are resolved.
    /// </summary>
    public MaterialDatabase WithLog(Action<MaterialLogMessage>? sink)
    {
        var db = new MaterialDatabase(_entries, Files, Warnings, sink, DefaultBulkheadKey, DefaultProjectileKey);
        if (sink != null) foreach (var w in Warnings) sink(w);
        return db;
    }

    // ---------------------------------------------------------------- lookup

    /// <summary>The entry with this id or alias (case-insensitive), without the key-form rules of <see cref="Find"/>.</summary>
    public bool TryGetEntry(string idOrAlias, out MaterialEntry entry) =>
        _index.TryGetValue(Normalise(idOrAlias ?? ""), out entry!);

    /// <summary>
    /// The entry a material key uses (docs/materials.md, "Lookup order"): (1) the whole key as an id or alias; then by the key's
    /// form (the forms Pulsar4X's MaterialKeys.Parse understands): (2) "armor:&lt;id&gt;" → &lt;id&gt;; (3) "contents:&lt;id&gt;" →
    /// &lt;id&gt;; (4) "composite:a=0.3|b=0.7" → the part with the largest mass fraction (ties: smaller id, ordinal);
    /// "component:&lt;design&gt;" and plain resource ids have no further step. Ids and aliases are case-insensitive.
    /// </summary>
    public MaterialEntry? Find(string? key, out MaterialMatch match)
    {
        match = MaterialMatch.None;
        string k = Normalise(key ?? "");
        if (k.Length == 0 || IsEmpty) return null;
        if (_index.TryGetValue(k, out var e))
        {
            match = e.Id == k ? MaterialMatch.Id : MaterialMatch.Alias;
            return e;
        }
        string? id = null;
        var how = MaterialMatch.None;
        if (k.StartsWith("armor:", StringComparison.Ordinal)) { id = k["armor:".Length..]; how = MaterialMatch.ArmourPrefix; }
        else if (k.StartsWith("contents:", StringComparison.Ordinal)) { id = k["contents:".Length..]; how = MaterialMatch.ContentsPrefix; }
        else if (k.StartsWith("composite:", StringComparison.Ordinal)) { id = DominantPart(k["composite:".Length..]); how = MaterialMatch.CompositeDominant; }
        if (id != null && id.Length > 0 && _index.TryGetValue(id, out e))
        {
            match = how;
            return e;
        }
        return null;
    }

    /// <summary>
    /// The dominant part of a composite key body "a=0.3|b=0.7" as Pulsar4X's MaterialKeys.Parse reads it (invariant culture;
    /// a malformed piece or a non-positive total makes it not a composite: null).
    /// </summary>
    internal static string? DominantPart(string body)
    {
        var parts = new List<(string Id, double F)>();
        foreach (var piece in body.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = piece.LastIndexOf('=');
            if (eq <= 0 || !double.TryParse(piece.AsSpan(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double f)
                || !double.IsFinite(f) || f < 0)
                return null;
            parts.Add((piece[..eq], f));
        }
        if (parts.Count == 0 || parts.Sum(p => p.F) <= 0) return null;
        return parts.OrderByDescending(p => p.F).ThenBy(p => p.Id, StringComparer.Ordinal).First().Id;
    }

    /// <summary>Hash of every entry's canonical content (<see cref="MaterialEntry.ContentHash"/>), in id order.</summary>
    public ulong ContentHash()
    {
        var h = new Fnv64();
        h.Add(_entries.Count);
        foreach (var e in Entries) h.Add((long)e.ContentHash());
        return h.Value;
    }

    // ---------------------------------------------------------------- resolution (stand-alone use; ships do this in the builder)

    /// <summary>
    /// <paramref name="spec"/> resolved through this database for <paramref name="role"/> (docs/materials.md, "Resolution"):
    /// the entry's numbers where it has them, the profile derivation elsewhere.
    /// </summary>
    public MaterialSpec Resolve(MaterialSpec spec, MaterialRole role = MaterialRole.Armour) => new MaterialResolver(this, null).Resolve(spec, role, "");

    /// <summary>A material referred to by key only: built from the entry's "profile" group (throws when there is no such entry).</summary>
    public MaterialSpec Resolve(string key, MaterialRole role = MaterialRole.Armour) => new MaterialResolver(this, null).ResolveKey(key, role, "");

    /// <summary>
    /// <paramref name="p"/> with its material resolved: <see cref="ProjectileSpec.MaterialKey"/> looked up in
    /// <paramref name="table"/> then in this database, or <see cref="ProjectileSpec.CustomMaterial"/> resolved, or the key of
    /// <see cref="ProjectileSpec.Material"/>, or <see cref="DefaultProjectileKey"/> (none of them:
    /// <see cref="MaterialDefaultMissingException"/>).
    /// </summary>
    public ProjectileSpec Resolve(ProjectileSpec p, IReadOnlyDictionary<string, MaterialSpec>? table = null) =>
        new MaterialResolver(this, table).ResolveProjectile(p);

    public override string ToString() => $"MaterialDatabase({_entries.Count} entries; {string.Join(", ", Files)}" +
        (DefaultBulkheadKey != null || DefaultProjectileKey != null ? $"; defaults: bulkhead {DefaultBulkheadKey ?? "-"}, projectile {DefaultProjectileKey ?? "-"})" : ")");
}

/// <summary>64-bit FNV-1a over little-endian values (fingerprints).</summary>
internal struct Fnv64
{
    private const ulong Offset = 14695981039346656037UL, Prime = 1099511628211UL;
    private ulong _h;
    private bool _started;

    public readonly ulong Value => _started ? _h : Offset;

    public void Add(ReadOnlySpan<byte> bytes)
    {
        if (!_started) { _h = Offset; _started = true; }
        foreach (byte b in bytes) { _h ^= b; _h *= Prime; }
    }

    public void Add(long v) { Span<byte> b = stackalloc byte[8]; BitConverter.TryWriteBytes(b, v); Add(b); }
    public void Add(int v) { Span<byte> b = stackalloc byte[4]; BitConverter.TryWriteBytes(b, v); Add(b); }
    public void Add(float v) => Add(BitConverter.SingleToInt32Bits(v));
    public void Add(string s) { Add(s.Length); Add(System.Text.Encoding.UTF8.GetBytes(s)); }
}
