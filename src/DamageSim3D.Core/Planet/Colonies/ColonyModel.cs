using System.Text.Json;
using System.Text.Json.Serialization;

namespace DamageSim3D.Core.Planet;

/// <summary>
/// How well a structure stands up to blast, heat, burial and shaking. Each class has one destroying level per mechanism
/// (see <see cref="ImpactEffectConstants"/>).
/// </summary>
public enum StructureHardness
{
    /// <summary>Prefab modules, light frames, domes, greenhouses, solar farms: houses collapse at 3–5 psi.</summary>
    Light,
    /// <summary>Wall-bearing multistorey buildings, industrial halls, tank farms.</summary>
    Medium,
    /// <summary>Reinforced concrete and steel frames: spaceports, reactors, administration.</summary>
    Heavy,
    /// <summary>Blast-hardened bunkers and silos.</summary>
    Hardened,
}

/// <summary>
/// One kind of installation in a colony: <see cref="Count"/> identical structures. Mirrors one Pulsar4X colony lot
/// (all installations of one design): Kind, Count, unit mass, footprint and height, plus how deep it is buried.
/// </summary>
public sealed class ColonyStructure
{
    /// <summary>Facility kind ("habitat", "mine", "industry", "power", "spaceport", ...): the Pulsar4X facility Kind.</summary>
    public string Kind { get; set; } = "habitat";
    /// <summary>Number of installations.</summary>
    public int Count { get; set; } = 1;
    public StructureHardness Hardness { get; set; } = StructureHardness.Medium;
    /// <summary>Cover above the structure (m); 0 = standing on the surface. Buried structures are spared by airblast and heat.</summary>
    public double BurialDepthM { get; set; }
    /// <summary>Height above the ground (m); information only.</summary>
    public double HeightM { get; set; } = 10;
    /// <summary>Plan area of one installation (m²); information only.</summary>
    public double FootprintM2 { get; set; }
    /// <summary>Mass of one installation (kg); information only.</summary>
    public double UnitMassKg { get; set; }
    /// <summary>
    /// Weight of the colony's people inside these structures (normalised over the colony, plus the outdoor share). If every
    /// structure of a colony has 0, people are spread by <see cref="Count"/>.
    /// </summary>
    public double Occupancy { get; set; }
    /// <summary>Optional override (Pa) of the overpressure that destroys half of them; null = from <see cref="Hardness"/>.</summary>
    public double? BlastStrengthPa { get; set; }

    [JsonIgnore] public bool IsUnderground => BurialDepthM > 0;

    public ColonyStructure Clone() => (ColonyStructure)MemberwiseClone();
}

/// <summary>
/// A colony on the planet: where it is, how far it spreads, how many people live there and what it is built of.
/// Pulsar-independent mirror of a Pulsar4X colony (see docs/planet-impact.md, "Colonies", for the field mapping).
/// </summary>
public sealed class ColonySite
{
    public string Name { get; set; } = "colony";
    /// <summary>Position (degrees). The impact point is <see cref="PlanetConfig.ImpactLatitudeDeg"/>/<see cref="PlanetConfig.ImpactLongitudeDeg"/>.</summary>
    public double LatitudeDeg { get; set; }
    public double LongitudeDeg { get; set; }
    /// <summary>Radius of the built-up area (m). Structures and people are spread evenly over it.</summary>
    public double FootprintRadiusM { get; set; } = 1_000;
    public long Population { get; set; }
    /// <summary>Share of the people outdoors at the moment of impact (no warning modelled).</summary>
    public double OutdoorFraction { get; set; } = 0.05;
    public List<ColonyStructure> Structures { get; set; } = [];

    public ColonySite Clone()
    {
        var c = (ColonySite)MemberwiseClone();
        c.Structures = Structures.Select(s => s.Clone()).ToList();
        return c;
    }

    /// <summary>Places the colony <paramref name="distanceM"/> along the surface from a point, towards <paramref name="bearingDeg"/> (0 = north, 90 = east).</summary>
    public ColonySite PlaceAt(double distanceM, double bearingDeg, double fromLatDeg = 0, double fromLonDeg = 0, double planetRadiusM = 6_371_000)
    {
        (LatitudeDeg, LongitudeDeg) = ColonyGeometry.Destination(fromLatDeg, fromLonDeg, distanceM, bearingDeg, planetRadiusM);
        return this;
    }
}

/// <summary>Great-circle helpers between latitude/longitude and the simulation frame (impact point on +z, +x east, +y north).</summary>
public static class ColonyGeometry
{
    private const double Deg = Math.PI / 180;

    /// <summary>Great-circle distance (m) and initial bearing (degrees, 0 = north, clockwise) from point 1 to point 2.</summary>
    public static (double DistanceM, double BearingDeg) DistanceAndBearing(double lat1, double lon1, double lat2, double lon2, double radiusM)
    {
        double p1 = lat1 * Deg, p2 = lat2 * Deg, dl = (lon2 - lon1) * Deg;
        double a = Math.Sin((p2 - p1) / 2), b = Math.Sin(dl / 2);
        double h = a * a + Math.Cos(p1) * Math.Cos(p2) * b * b;
        double c = 2 * Math.Atan2(Math.Sqrt(h), Math.Sqrt(Math.Max(0, 1 - h)));
        double y = Math.Sin(dl) * Math.Cos(p2), x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
        double brg = c > 0 ? Math.Atan2(y, x) / Deg : 0;
        if (brg < 0) brg += 360;
        return (c * radiusM, brg);
    }

    /// <summary>The point <paramref name="distanceM"/> from (lat, lon) along <paramref name="bearingDeg"/>.</summary>
    public static (double LatDeg, double LonDeg) Destination(double latDeg, double lonDeg, double distanceM, double bearingDeg, double radiusM)
    {
        double p1 = latDeg * Deg, l1 = lonDeg * Deg, d = distanceM / radiusM, t = bearingDeg * Deg;
        double p2 = Math.Asin(Math.Clamp(Math.Sin(p1) * Math.Cos(d) + Math.Cos(p1) * Math.Sin(d) * Math.Cos(t), -1, 1));
        double l2 = l1 + Math.Atan2(Math.Sin(t) * Math.Sin(d) * Math.Cos(p1), Math.Cos(d) - Math.Sin(p1) * Math.Sin(p2));
        double lon = l2 / Deg;
        lon = (lon + 540) % 360 - 180;
        return (p2 / Deg, lon);
    }

    /// <summary>
    /// Point on a sphere of radius <paramref name="radiusM"/> in the simulation frame (impact point on +z, +x east, +y north
    /// at the impact point) for a surface distance and bearing from the impact point.
    /// </summary>
    public static (double X, double Y, double Z) ToSimFrame(double distanceM, double bearingDeg, double radiusM)
    {
        double c = distanceM / radiusM, b = bearingDeg * Deg;
        return (radiusM * Math.Sin(c) * Math.Sin(b), radiusM * Math.Sin(c) * Math.Cos(b), radiusM * Math.Cos(c));
    }
}

/// <summary>Typical colonies for tests and demos: a small outpost, a mid-sized colony and a big colony.</summary>
public static class ColonyPresets
{
    /// <summary>Names accepted by <see cref="Make"/>.</summary>
    public static readonly string[] Names = ["outpost", "colony", "large"];

    public static ColonySite Make(string preset, string name) => preset switch
    {
        "outpost" => Outpost(name),
        "colony" or "mid" => MidColony(name),
        "large" or "big" => LargeColony(name),
        _ => throw new ArgumentException($"unknown colony preset '{preset}' (use {string.Join(", ", Names)})"),
    };

    /// <summary>A mining outpost: 2,000 people, 400 m across the built-up area, a deep mine shaft, light modules.</summary>
    public static ColonySite Outpost(string name = "outpost") => new()
    {
        Name = name, FootprintRadiusM = 400, Population = 2_000,
        Structures =
        [
            new() { Kind = "habitat", Count = 12, Hardness = StructureHardness.Light, HeightM = 6, FootprintM2 = 400, UnitMassKg = 2e5, Occupancy = 0.75 },
            new() { Kind = "mine", Count = 2, Hardness = StructureHardness.Heavy, BurialDepthM = 270, HeightM = 45, FootprintM2 = 600, UnitMassKg = 5e6, Occupancy = 0.15 },
            new() { Kind = "power", Count = 4, Hardness = StructureHardness.Light, HeightM = 4, FootprintM2 = 5_000, UnitMassKg = 1e5, Occupancy = 0.02 },
            new() { Kind = "storage", Count = 3, Hardness = StructureHardness.Medium, HeightM = 12, FootprintM2 = 900, UnitMassKg = 1e6, Occupancy = 0.03 },
        ],
    };

    /// <summary>A mid-sized colony: 250,000 people over 2 km, with buried shelters and heavy industry.</summary>
    public static ColonySite MidColony(string name = "colony") => new()
    {
        Name = name, FootprintRadiusM = 2_000, Population = 250_000,
        Structures =
        [
            new() { Kind = "habitat", Count = 400, Hardness = StructureHardness.Medium, HeightM = 20, FootprintM2 = 1_500, UnitMassKg = 2e7, Occupancy = 0.62 },
            new() { Kind = "habitat-buried", Count = 40, Hardness = StructureHardness.Heavy, BurialDepthM = 20, HeightM = 10, FootprintM2 = 2_500, UnitMassKg = 5e7, Occupancy = 0.15 },
            new() { Kind = "industry", Count = 60, Hardness = StructureHardness.Medium, HeightM = 18, FootprintM2 = 6_000, UnitMassKg = 3e7, Occupancy = 0.12 },
            new() { Kind = "power", Count = 8, Hardness = StructureHardness.Heavy, HeightM = 30, FootprintM2 = 8_000, UnitMassKg = 2e8, Occupancy = 0.01 },
            new() { Kind = "farm", Count = 50, Hardness = StructureHardness.Light, HeightM = 8, FootprintM2 = 20_000, UnitMassKg = 2e6, Occupancy = 0.04 },
            new() { Kind = "spaceport", Count = 1, Hardness = StructureHardness.Heavy, HeightM = 40, FootprintM2 = 200_000, UnitMassKg = 1e9, Occupancy = 0.03 },
            new() { Kind = "mine", Count = 6, Hardness = StructureHardness.Heavy, BurialDepthM = 270, HeightM = 45, FootprintM2 = 600, UnitMassKg = 5e6, Occupancy = 0.03 },
        ],
    };

    /// <summary>A large colony: 5 million people over 8 km, towers, deep shelters and a hardened command post.</summary>
    public static ColonySite LargeColony(string name = "large colony") => new()
    {
        Name = name, FootprintRadiusM = 8_000, Population = 5_000_000,
        Structures =
        [
            new() { Kind = "habitat", Count = 6_000, Hardness = StructureHardness.Medium, HeightM = 25, FootprintM2 = 1_500, UnitMassKg = 2e7, Occupancy = 0.45 },
            new() { Kind = "habitat-tower", Count = 600, Hardness = StructureHardness.Heavy, HeightM = 120, FootprintM2 = 2_500, UnitMassKg = 2e8, Occupancy = 0.25 },
            new() { Kind = "habitat-buried", Count = 400, Hardness = StructureHardness.Heavy, BurialDepthM = 30, HeightM = 10, FootprintM2 = 3_000, UnitMassKg = 6e7, Occupancy = 0.12 },
            new() { Kind = "industry", Count = 900, Hardness = StructureHardness.Medium, HeightM = 18, FootprintM2 = 6_000, UnitMassKg = 3e7, Occupancy = 0.1 },
            new() { Kind = "admin", Count = 20, Hardness = StructureHardness.Heavy, HeightM = 60, FootprintM2 = 5_000, UnitMassKg = 2e8, Occupancy = 0.03 },
            new() { Kind = "command-bunker", Count = 2, Hardness = StructureHardness.Hardened, BurialDepthM = 100, HeightM = 10, FootprintM2 = 4_000, UnitMassKg = 5e8, Occupancy = 0.001 },
            new() { Kind = "power", Count = 30, Hardness = StructureHardness.Heavy, HeightM = 30, FootprintM2 = 8_000, UnitMassKg = 2e8, Occupancy = 0.01 },
            new() { Kind = "spaceport", Count = 3, Hardness = StructureHardness.Heavy, HeightM = 40, FootprintM2 = 200_000, UnitMassKg = 1e9, Occupancy = 0.02 },
            new() { Kind = "farm", Count = 300, Hardness = StructureHardness.Light, HeightM = 8, FootprintM2 = 20_000, UnitMassKg = 2e6, Occupancy = 0.01 },
        ],
    };

    /// <summary>
    /// The demo set: eight colonies from inside the crater to 2,500 km away, at bearings that keep the near ones in view in
    /// the 3D cut-away (whose removed quarter is south-east of the impact point).
    /// </summary>
    public static List<ColonySite> Sample(double impactLatDeg = 0, double impactLonDeg = 0, double planetRadiusM = 6_371_000)
    {
        (string Preset, string Name, double Km, double Bearing)[] spec =
        [
            ("outpost", "Crater Outpost", 2.5, 300),
            ("outpost", "Rim Station", 8, 20),
            ("outpost", "Ridge Mine", 12.5, 250),
            ("colony", "Harbour", 40, 330),
            ("colony", "New Kiruna", 120, 45),
            ("large", "Capital", 300, 280),
            ("colony", "Far Plains", 800, 200),
            ("large", "Far Reach", 2_500, 60),
        ];
        return spec.Select(s => Make(s.Preset, s.Name).PlaceAt(s.Km * 1000, s.Bearing, impactLatDeg, impactLonDeg, planetRadiusM)).ToList();
    }

    /// <summary>
    /// <paramref name="count"/> colonies (cycling outpost, colony, large) at log-spaced distances from
    /// <paramref name="minKm"/> to <paramref name="maxKm"/> and golden-angle bearings: deterministic, for benchmarks.
    /// </summary>
    public static List<ColonySite> Spread(int count, double minKm = 1, double maxKm = 3_000, double impactLatDeg = 0, double impactLonDeg = 0, double planetRadiusM = 6_371_000)
    {
        var list = new List<ColonySite>(count);
        for (int i = 0; i < count; i++)
        {
            double f = count > 1 ? (double)i / (count - 1) : 0;
            double km = minKm * Math.Pow(maxKm / minKm, f);
            double bearing = (i * 137.50776405) % 360;
            list.Add(Make(Names[i % 3], $"C{i:D4}").PlaceAt(km * 1000, bearing, impactLatDeg, impactLonDeg, planetRadiusM));
        }
        return list;
    }
}

/// <summary>
/// A small JSON format for colony lists (viewer --colonies file.json). Either full colonies or presets placed by distance:
/// <code>
/// { "impactLatitudeDeg": 0, "impactLongitudeDeg": 0,
///   "colonies": [
///     { "name": "Harbour", "preset": "colony", "distanceKm": 40, "bearingDeg": 330 },
///     { "name": "Camp", "latitudeDeg": 1.2, "longitudeDeg": 0.4, "footprintRadiusM": 300, "population": 900,
///       "structures": [ { "kind": "habitat", "count": 8, "hardness": "Light", "occupancy": 1 },
///                       { "kind": "mine", "count": 1, "hardness": "Heavy", "burialDepthM": 200 } ] } ] }
/// </code>
/// A preset entry may also give latitudeDeg/longitudeDeg instead of a distance, and override population and footprintRadiusM.
/// </summary>
public static class ColonyFile
{
    public sealed class Entry
    {
        public string? Name { get; set; }
        public string? Preset { get; set; }
        public double? DistanceKm { get; set; }
        public double? BearingDeg { get; set; }
        public double? LatitudeDeg { get; set; }
        public double? LongitudeDeg { get; set; }
        public double? FootprintRadiusM { get; set; }
        public long? Population { get; set; }
        public double? OutdoorFraction { get; set; }
        public List<ColonyStructure>? Structures { get; set; }
    }

    public sealed class Document
    {
        public double ImpactLatitudeDeg { get; set; }
        public double ImpactLongitudeDeg { get; set; }
        public List<Entry> Colonies { get; set; } = [];
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Reads a colony list; the impact point it names is returned too.</summary>
    public static (List<ColonySite> Colonies, double ImpactLatDeg, double ImpactLonDeg) Parse(string json, double planetRadiusM = 6_371_000)
    {
        var doc = JsonSerializer.Deserialize<Document>(json, Options) ?? throw new ArgumentException("empty colony file");
        var list = new List<ColonySite>();
        for (int i = 0; i < doc.Colonies.Count; i++)
        {
            var e = doc.Colonies[i];
            string name = e.Name ?? $"colony {i + 1}";
            var c = e.Preset != null ? ColonyPresets.Make(e.Preset, name) : new ColonySite { Name = name };
            if (e.Structures != null) c.Structures = e.Structures;
            if (e.FootprintRadiusM is { } fr) c.FootprintRadiusM = fr;
            if (e.Population is { } pop) c.Population = pop;
            if (e.OutdoorFraction is { } of) c.OutdoorFraction = of;
            if (e.DistanceKm is { } km) c.PlaceAt(km * 1000, e.BearingDeg ?? 0, doc.ImpactLatitudeDeg, doc.ImpactLongitudeDeg, planetRadiusM);
            else if (e.LatitudeDeg is { } lat && e.LongitudeDeg is { } lon) { c.LatitudeDeg = lat; c.LongitudeDeg = lon; }
            else throw new ArgumentException($"colony '{name}' needs distanceKm (+ bearingDeg) or latitudeDeg and longitudeDeg");
            list.Add(c);
        }
        return (list, doc.ImpactLatitudeDeg, doc.ImpactLongitudeDeg);
    }

    public static (List<ColonySite> Colonies, double ImpactLatDeg, double ImpactLonDeg) Load(string path, double planetRadiusM = 6_371_000)
        => Parse(File.ReadAllText(path), planetRadiusM);

    /// <summary>Writes colonies in full form (latitude and longitude, every structure).</summary>
    public static string Serialize(IEnumerable<ColonySite> colonies, double impactLatDeg = 0, double impactLonDeg = 0)
    {
        var doc = new Document
        {
            ImpactLatitudeDeg = impactLatDeg, ImpactLongitudeDeg = impactLonDeg,
            Colonies = colonies.Select(c => new Entry
            {
                Name = c.Name, LatitudeDeg = c.LatitudeDeg, LongitudeDeg = c.LongitudeDeg, FootprintRadiusM = c.FootprintRadiusM,
                Population = c.Population, OutdoorFraction = c.OutdoorFraction, Structures = c.Structures,
            }).ToList(),
        };
        return JsonSerializer.Serialize(doc, Options);
    }
}
