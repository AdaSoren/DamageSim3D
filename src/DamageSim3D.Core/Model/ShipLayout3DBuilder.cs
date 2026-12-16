using System.Numerics;
using DamageSim3D.Core.Geometry;

namespace DamageSim3D.Core.Model;

/// <summary>
/// Builds a 3D ship from a <see cref="ShipSpec"/>: a watertight faceted hull (octagonal cross-section rings, sloped bow,
/// tapered stern, sloped upper/lower belt plates), transverse bulkheads, and non-overlapping module boxes packed fore-to-aft
/// into three lanes per compartment (critical/dense components on the centre lane, fuel/cargo/crew outboard).
///
/// Ship axes: +X = bow, +Y = port, +Z = up, metres. Built-in hull: origin at the hull's centre. A placed ship
/// (<see cref="ShipSpec.Stations"/>) is built in the caller's frame as given: no shift, so hit positions, replays and
/// snapshots are in the caller's coordinates (docs/placed-ship.md).
/// </summary>
public static class ShipLayout3DBuilder
{
    /// <summary>Hull station: position along the hull (0 = stern, 1 = bow), width/height scale and vertical offset (fraction of half-height).</summary>
    private readonly record struct Station(float XFrac, float Sy, float Sz, float ZOff);

    private static readonly Station[] Stations =
    {
        new(0.00f, 0.62f, 0.70f, 0.05f),
        new(0.06f, 0.88f, 0.90f, 0.02f),
        new(0.15f, 1.00f, 1.00f, 0.00f),
        new(0.62f, 1.00f, 1.00f, 0.00f),
        new(0.78f, 0.86f, 0.92f, 0.03f),
        new(0.90f, 0.55f, 0.72f, 0.08f),
        new(0.97f, 0.22f, 0.42f, 0.12f),
    };
    private const float TipZOff = 0.10f;

    /// <summary>Octagon profile (y, z) in units of half-beam / half-height, counter-clockwise seen from the bow.</summary>
    private static readonly (float Y, float Z)[] Profile =
    {
        (1.0f, -0.4f), (1.0f, 0.4f), (0.6f, 1.0f), (-0.6f, 1.0f),
        (-1.0f, 0.4f), (-1.0f, -0.4f), (-0.6f, -1.0f), (0.6f, -1.0f),
    };

    private static readonly string[] FaceNames =
    {
        "port belt", "port upper glacis", "deck", "starboard upper glacis",
        "starboard belt", "starboard lower glacis", "keel", "port lower glacis",
    };

    // Compartment boundaries along the hull (fractions from the stern).
    public const float EngineeringStart = 0.05f;
    public const float EngineeringEnd = 0.32f;
    public const float MidshipEnd = 0.64f;
    public const float BowEnd = 0.84f;

    private const float LaneGap = 0.08f;
    private const float ModuleGap = 0.10f;

    /// <summary>
    /// <see cref="Build(ShipSpec, MaterialDatabase)"/> with <see cref="MaterialDatabase.Empty"/>: every material comes from the
    /// spec itself (specs on zones, layers and modules, keys into <see cref="ShipSpec.Materials"/>) and is derived from its
    /// profile. Legacy enum materials and the bulkhead need table keys ("rha", "structural-steel", ...) or
    /// <see cref="ShipSpec.BulkheadMaterialKey"/> / <see cref="ShipSpec.BulkheadSpec"/>.
    /// </summary>
    public static ShipModel Build(ShipSpec spec) => Build(spec, MaterialDatabase.Empty);

    /// <summary>
    /// Builds the ship with every material resolved through <paramref name="materials"/> (docs/materials.md, "Resolution"):
    /// material keys are looked up in <see cref="ShipSpec.Materials"/>, then in the database; every material
    /// uses its database entry where there is one and the profile derivation elsewhere. A legacy
    /// <see cref="ArmourMaterial"/> is its key (<see cref="LegacyMaterialKeys"/>); the bulkhead material is, first given wins,
    /// <see cref="ShipSpec.BulkheadMaterialKey"/>, <see cref="ShipSpec.BulkheadSpec"/>, <see cref="ShipSpec.BulkheadMaterial"/>,
    /// <see cref="MaterialDatabase.DefaultBulkheadKey"/> (none: <see cref="MaterialDefaultMissingException"/>); an unknown key
    /// throws <see cref="MaterialKeyNotFoundException"/>. <see cref="ShipModel.Spec"/> is the resolved spec; <see cref="ShipModel.MaterialReport"/>
    /// lists which entry each material used and every fallback (also sent to the database's log sink).
    /// </summary>
    public static ShipModel Build(ShipSpec spec, MaterialDatabase materials)
    {
        ArgumentNullException.ThrowIfNull(materials);
        ValidatePlaced(spec);
        var resolver = new MaterialResolver(materials, spec.Materials);
        var model = BuildResolved(ResolveMaterials(spec, resolver), resolver);
        model.Resolver = resolver;
        return model;
    }

    /// <summary>The spec with every material key and spec resolved (unchanged parts are kept as they are).</summary>
    private static ShipSpec ResolveMaterials(ShipSpec spec, MaterialResolver r)
    {
        MaterialSpec One(MaterialSpec m, MaterialRole role, string where) => r.Resolve(m, role, where);

        ZoneArmour Zone(ZoneArmour z, ArmourZone which)
        {
            string where = $"zone {which}";
            if (z.Layers is { Count: > 0 } layers)
            {
                var resolved = new ArmourLayer[layers.Count];
                bool changed = false;
                for (int i = 0; i < layers.Count; i++)
                {
                    var l = layers[i];
                    string lw = $"{where} layer {i}";
                    var m = l.MaterialKey is { } key ? r.ResolveKey(key, MaterialRole.Armour, lw)
                        : l.Material is { } spec0 ? One(spec0, MaterialRole.Armour, lw)
                        : throw new ArgumentException($"{lw}: an armour layer needs a Material or a MaterialKey.", nameof(spec));
                    resolved[i] = ReferenceEquals(m, l.Material) ? l : l with { Material = m };
                    changed |= !ReferenceEquals(resolved[i], l);
                }
                if (!changed) return z;
                return resolved.Length == 1 ? ZoneArmour.Of(resolved[0].Material, resolved[0].ThicknessMm) : ZoneArmour.Layered(resolved);
            }
            if (z.MaterialKey is { } k) return ZoneArmour.Of(r.ResolveKey(k, MaterialRole.Armour, where), z.ThicknessMm);
            if (z.Spec is { } s)
            {
                var m = One(s, MaterialRole.Armour, where);
                return ReferenceEquals(m, s) ? z : ZoneArmour.Of(m, z.ThicknessMm);
            }
            return ZoneArmour.Of(r.ResolveKey(LegacyMaterialKeys.KeyOf(z.Material), MaterialRole.Armour, $"{where} (ArmourMaterial.{z.Material})"),
                z.ThicknessMm);
        }

        var a = spec.Armour;
        var armour = new ArmourSpec(Zone(a.Bow, ArmourZone.Bow), Zone(a.Broadside, ArmourZone.Broadside), Zone(a.Dorsal, ArmourZone.Dorsal),
            Zone(a.Ventral, ArmourZone.Ventral), Zone(a.Stern, ArmourZone.Stern));
        if (armour == a) armour = a;

        MaterialSpec bulkhead = spec.BulkheadMaterialKey is { } bk ? r.ResolveKey(bk, MaterialRole.Armour, "bulkheads")
            : spec.BulkheadSpec is { } bs ? One(bs, MaterialRole.Armour, "bulkheads")
            : spec.BulkheadMaterial is { } bm ? r.ResolveKey(LegacyMaterialKeys.KeyOf(bm), MaterialRole.Armour, $"bulkheads (ArmourMaterial.{bm})")
            : r.Database.DefaultBulkheadKey is { } dk ? r.ResolveKey(dk, MaterialRole.Armour, "bulkheads (database default)")
            : throw new MaterialDefaultMissingException("bulkhead", "bulkheads",
                $"Ship '{spec.Id}' sets no bulkhead material (BulkheadMaterialKey, BulkheadSpec and BulkheadMaterial are all unset) and the " +
                $"materials database ({(r.Database.IsEmpty ? "no entries" : string.Join(", ", r.Database.Files))}) sets no default bulkhead material. " +
                "Set ShipSpec.BulkheadMaterialKey (a key of ShipSpec.Materials or of the database) or BulkheadSpec, or a database default: " +
                "MaterialDatabase.WithDefaultKeys(bulkheadKey: \"...\", ...) or \"defaults\": { \"bulkhead\": \"...\" } in a materials file.");

        var comps = new ComponentSpec[spec.Components.Count];
        bool compChanged = false;
        for (int i = 0; i < comps.Length; i++)
        {
            var c = spec.Components[i];
            var mat = c.MaterialKey is { } mk ? r.ResolveKey(mk, MaterialRole.Structure, $"module {c.Id} structure")
                : c.Material is { } cm ? One(cm, MaterialRole.Structure, $"module {c.Id} structure") : null;
            var con = c.ContentsKey is { } ck ? r.ResolveKey(ck, MaterialRole.Contents, $"module {c.Id} contents")
                : c.Contents is { } cc ? One(cc, MaterialRole.Contents, $"module {c.Id} contents") : null;
            comps[i] = ReferenceEquals(mat, c.Material) && ReferenceEquals(con, c.Contents) ? c : c with { Material = mat, Contents = con };
            compChanged |= !ReferenceEquals(comps[i], c);
        }

        bool bulkChanged = !ReferenceEquals(bulkhead, spec.BulkheadSpec);
        if (ReferenceEquals(armour, a) && !compChanged && !bulkChanged) return spec;
        return spec with
        {
            Armour = armour,
            Components = compChanged ? comps : spec.Components,
            BulkheadSpec = bulkhead,
        };
    }

    private static ShipModel BuildResolved(ShipSpec spec, MaterialResolver resolver)
    {
        if (spec.IsPlaced) return BuildPlaced(spec, resolver);
        if (spec.LengthM <= 0 || spec.BeamM <= 0 || spec.HeightM <= 0)
            throw new ArgumentException("Hull dimensions must be positive.", nameof(spec));

        float L = spec.LengthM, B = spec.BeamM * 0.5f, H = spec.HeightM * 0.5f;
        float X(float frac) => -L * 0.5f + frac * L;

        // ---- Hull vertices (indexed, so shared edges are exact) ----
        var (verts, tris) = LegacyHullMesh(L, B, H);
        int P = Profile.Length;

        var plates = new List<Plate>();
        var indices = new List<(int, int, int)>();
        // Inner layers of layered zones: built after the bulkheads so the plate indices of unlayered ships do not change.
        var innerLayers = new List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N, ArmourZone Zone, string Name, IReadOnlyList<ArmourLayer> Layers)>();
        AddHullPlates(spec, verts, tris, -L * 0.5f, L, plates, indices, innerLayers);

        // ---- Bulkheads (transverse, fan-triangulated rings slightly inset from the hull) ----
        var bulkheadStations = new[] { EngineeringStart, EngineeringEnd, MidshipEnd, BowEnd };
        string[] bulkheadNames = { "Aft bulkhead (engineering)", "Bulkhead engineering/midship", "Bulkhead midship/bow", "Forward collision bulkhead" };
        for (int k = 0; k < bulkheadStations.Length; k++)
        {
            var st = Interp(bulkheadStations[k]);
            float x = X(bulkheadStations[k]);
            var centre = new Vector3(x, 0f, st.ZOff * H);
            var ring = Profile.Select(p => new Vector3(x, p.Y * B * st.Sy * 0.97f, (p.Z * st.Sz * 0.97f + st.ZOff) * H)).ToArray();
            for (int i = 0; i < P; i++)
            {
                var a = centre; var b = ring[i]; var c = ring[(i + 1) % P];
                plates.Add(MakePlate(plates.Count, a, b, c, Vector3.UnitX, PlateKind.Bulkhead, ArmourZone.Broadside,
                    spec.BulkheadSpec ?? throw new InvalidOperationException("bulkhead material not resolved"), spec.BulkheadMm, bulkheadNames[k]));
            }
        }

        AddInnerLayers(plates, innerLayers);

        // ---- Modules ----
        var modules = WithPhase7(PackModules(spec, L, B, H), resolver);

        return new ShipModel(spec, plates, modules, bulkheadStations.Select(X).ToArray(), verts, indices);
    }

    /// <summary>The built-in hull: 7 octagon rings, a bow tip and a transom centre (hull centred on the origin).</summary>
    private static (List<Vector3> Verts, List<(int, int, int, string Face)> Tris) LegacyHullMesh(float L, float B, float H)
    {
        float X(float frac) => -L * 0.5f + frac * L;
        var verts = new List<Vector3>();
        var ringStart = new int[Stations.Length];
        for (int s = 0; s < Stations.Length; s++)
        {
            var st = Stations[s];
            ringStart[s] = verts.Count;
            foreach (var (py, pz) in Profile)
                verts.Add(new Vector3(X(st.XFrac), py * B * st.Sy, (pz * st.Sz + st.ZOff) * H));
        }
        int tip = verts.Count;
        verts.Add(new Vector3(X(1f), 0f, TipZOff * H));
        int sternCentre = verts.Count;
        verts.Add(new Vector3(X(0f), 0f, Stations[0].ZOff * H));

        int P = Profile.Length;
        var tris = new List<(int, int, int, string Face)>();
        for (int s = 0; s < Stations.Length - 1; s++)
        {
            for (int i = 0; i < P; i++)
            {
                int a = ringStart[s] + i, b = ringStart[s] + (i + 1) % P;
                int d = ringStart[s + 1] + i, c = ringStart[s + 1] + (i + 1) % P;
                tris.Add((a, b, d, FaceNames[i]));
                tris.Add((b, c, d, FaceNames[i]));
            }
        }
        int last = ringStart[Stations.Length - 1];
        for (int i = 0; i < P; i++)
            tris.Add((last + i, last + (i + 1) % P, tip, FaceNames[i]));
        for (int i = 0; i < P; i++)
            tris.Add((sternCentre, ringStart[0] + (i + 1) % P, ringStart[0] + i, "transom"));
        return (verts, tris);
    }

    /// <summary>
    /// A hull from caller stations (<see cref="ShipSpec.Stations"/>): one octagon ring per station scaled to its box, a point
    /// for a first or last station of zero size, else a flat cap (transom aft, nose cap fore). Same winding as the built-in hull.
    /// </summary>
    private static (List<Vector3> Verts, List<(int, int, int, string Face)> Tris) StationHullMesh(IReadOnlyList<HullStationSpec> st)
    {
        int P = Profile.Length, n = st.Count;
        var verts = new List<Vector3>();
        var ringStart = new int[n];
        var point = new bool[n];
        for (int s = 0; s < n; s++)
        {
            var sec = StationHull.Section(st, st[s].X);
            ringStart[s] = verts.Count;
            point[s] = (s == 0 || s == n - 1) && st[s].IsPoint;
            if (point[s]) { verts.Add(new Vector3(st[s].X, sec.YCentre, sec.ZCentre)); continue; }
            foreach (var (py, pz) in Profile)
                verts.Add(new Vector3(st[s].X, sec.YCentre + py * sec.HalfY, sec.ZCentre + pz * sec.HalfZ));
        }
        var tris = new List<(int, int, int, string Face)>();
        int R(int s, int i) => point[s] ? ringStart[s] : ringStart[s] + i % P;
        for (int s = 0; s < n - 1; s++)
        {
            for (int i = 0; i < P; i++)
            {
                int a = R(s, i), b = R(s, i + 1), d = R(s + 1, i), c = R(s + 1, i + 1);
                if (!point[s]) tris.Add((a, b, d, FaceNames[i]));
                if (!point[s + 1]) tris.Add((b, c, d, FaceNames[i]));
            }
        }
        if (!point[n - 1])
        {
            var sec = StationHull.Section(st, st[n - 1].X);
            int cap = verts.Count;
            verts.Add(new Vector3(st[n - 1].X, sec.YCentre, sec.ZCentre));
            for (int i = 0; i < P; i++) tris.Add((R(n - 1, i), R(n - 1, i + 1), cap, "nose cap"));
        }
        if (!point[0])
        {
            var sec = StationHull.Section(st, st[0].X);
            int cap = verts.Count;
            verts.Add(new Vector3(st[0].X, sec.YCentre, sec.ZCentre));
            for (int i = 0; i < P; i++) tris.Add((cap, R(0, i + 1), R(0, i), "transom"));
        }
        return (verts, tris);
    }

    /// <summary>Hull plates from the mesh: zone from the facet's normal and its position along the hull (aft end <paramref name="xAft"/>).</summary>
    private static void AddHullPlates(ShipSpec spec, List<Vector3> verts, List<(int, int, int, string Face)> tris, float xAft, float L,
        List<Plate> plates, List<(int, int, int)> indices,
        List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N, ArmourZone Zone, string Name, IReadOnlyList<ArmourLayer> Layers)> innerLayers)
    {
        foreach (var (a, b, c, face) in tris)
        {
            var va = verts[a]; var vb = verts[b]; var vc = verts[c];
            var n = Vector3.Normalize(Vector3.Cross(vb - va, vc - va));
            var cen = (va + vb + vc) / 3f;
            float frac = (cen.X - xAft) / L;
            ArmourZone zone = face == "transom" || frac < 0.08f ? ArmourZone.Stern
                : frac > 0.80f ? ArmourZone.Bow
                : n.Z > 0.7f ? ArmourZone.Dorsal
                : n.Z < -0.7f ? ArmourZone.Ventral
                : ArmourZone.Broadside;
            var arm = spec.Armour[zone];
            indices.Add((a, b, c));
            if (arm.IsLayered)
            {
                // The outer layer is the hull skin; the layers behind it are added below.
                var outer = arm.Layers![0];
                plates.Add(MakePlate(plates.Count, va, vb, vc, n, PlateKind.Hull, zone, outer.Material, outer.ThicknessMm, $"{zone} {face} (layer 0)")
                    with { SpacedOuterLayer = true });
                innerLayers.Add((va, vb, vc, n, zone, $"{zone} {face}", arm.Layers));
            }
            else
            {
                var custom = (arm.Layers is { Count: 1 } one ? one[0].Material : arm.Spec)
                             ?? throw new InvalidOperationException($"zone {zone}: material not resolved (build the ship with ShipLayout3DBuilder.Build)");
                var p = MakePlate(plates.Count, va, vb, vc, n, PlateKind.Hull, zone, custom,
                    arm.Layers is { Count: 1 } l1 ? l1[0].ThicknessMm : arm.ThicknessMm, $"{zone} {face}");
                plates.Add(p);
            }
        }
    }

    /// <summary>Inner layers of layered zones: copies of the hull triangle moved inward (along -n) by the layers in front and the gaps.</summary>
    private static void AddInnerLayers(List<Plate> plates,
        List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N, ArmourZone Zone, string Name, IReadOnlyList<ArmourLayer> Layers)> innerLayers)
    {
        foreach (var (va, vb, vc, n, zone, name, layers) in innerLayers)
        {
            float depth = 0f;
            for (int i = 1; i < layers.Count; i++)
            {
                depth += layers[i - 1].ThicknessMm / 1000f + MathF.Max(layers[i].GapBeforeM, 0f);
                var off = -n * depth;
                plates.Add(MakePlate(plates.Count, va + off, vb + off, vc + off, n, PlateKind.Hull, zone, layers[i].Material, layers[i].ThicknessMm,
                    $"{name} (layer {i})") with { LayerIndex = i, SpacedOuterLayer = i < layers.Count - 1 });
            }
        }
    }

    /// <summary>
    /// Checks the placed-ship fields (<see cref="ShipSpec.Stations"/>, <see cref="ShipSpec.BulkheadX"/>, every
    /// <see cref="ComponentSpec.Solids"/>, the phase 7 numbers); throws <see cref="ArgumentException"/> naming the field and rule.
    /// </summary>
    public static void ValidatePlaced(ShipSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Stations != null) StationHull.Validate(spec);
        if (spec.BulkheadX is { } bx)
        {
            var (aft, fore) = spec.Stations is { Count: >= 2 } ? spec.HullExtentX
                : spec.LengthM > 0 ? spec.HullExtentX : throw new ArgumentException("Hull dimensions must be positive.", nameof(spec));
            for (int i = 0; i < bx.Count; i++)
            {
                if (!float.IsFinite(bx[i]) || bx[i] <= aft || bx[i] >= fore)
                    throw new ArgumentException($"Ship '{spec.Id}': BulkheadX[{i}] = {bx[i]} must be strictly inside the hull ({aft} .. {fore}).", nameof(spec));
                if (i > 0 && !(bx[i] > bx[i - 1]))
                    throw new ArgumentException($"Ship '{spec.Id}': BulkheadX must be strictly ascending ({bx[i - 1]} then {bx[i]}).", nameof(spec));
            }
        }
        foreach (var c in spec.Components)
        {
            if (c.Solids != null)
                for (int i = 0; i < c.Solids.Count; i++) SolidGeometry.Validate(c.Solids[i], $"Ship '{spec.Id}' component '{c.Id}' solid {i}");
            if (c.SelfOxidisedFraction is { } f && !(f >= 0f && f <= 1f))
                throw new ArgumentException($"Ship '{spec.Id}' component '{c.Id}': SelfOxidisedFraction must be 0..1 (got {f}).", nameof(spec));
            if (c.BurnableMassKg is { } kg && !(kg >= 0f && float.IsFinite(kg)))
                throw new ArgumentException($"Ship '{spec.Id}' component '{c.Id}': BurnableMassKg must be finite and >= 0 (got {kg}).", nameof(spec));
            if (c.Burnables is { } bl)
            {
                if (c.BurnableMassKg is > 0f)
                    throw new ArgumentException($"Ship '{spec.Id}' component '{c.Id}': give either BurnableMassKg or Burnables, not both.", nameof(spec));
                for (int i = 0; i < bl.Count; i++)
                {
                    var b = bl[i] ?? throw new ArgumentException($"Ship '{spec.Id}' component '{c.Id}': Burnables[{i}] is null.", nameof(spec));
                    if (!(b.MassKg >= 0f && float.IsFinite(b.MassKg)))
                        throw new ArgumentException($"Ship '{spec.Id}' component '{c.Id}': Burnables[{i}].MassKg must be finite and >= 0 (got {b.MassKg}).", nameof(spec));
                    if (b.Material == null && string.IsNullOrEmpty(b.MaterialKey))
                        throw new ArgumentException($"Ship '{spec.Id}' component '{c.Id}': Burnables[{i}] needs a MaterialKey or a Material.", nameof(spec));
                }
            }
        }
    }

    /// <summary>The spec with L, beam (and height when not given) from its stations.</summary>
    private static ShipSpec WithStationDimensions(ShipSpec spec)
    {
        if (spec.Stations is not { Count: >= 2 } st) return spec;
        float L = st[^1].X - st[0].X, beam = st.Max(s => s.YPort - s.YStarboard), zh = st.Max(s => s.ZHalf);
        return spec with { LengthM = L, BeamM = beam, HeightM = spec.HeightM > 0 ? spec.HeightM : 2f * zh };
    }

    /// <summary>Placed ship: caller hull stations, bulkhead X and module solids (each optional).</summary>
    private static ShipModel BuildPlaced(ShipSpec spec, MaterialResolver resolver)
    {
        spec = WithStationDimensions(spec);
        if (spec.LengthM <= 0 || spec.BeamM <= 0 || spec.HeightM <= 0)
            throw new ArgumentException("Hull dimensions must be positive.", nameof(spec));
        float L = spec.LengthM, B = spec.BeamM * 0.5f, H = spec.HeightM * 0.5f;
        var (aft, fore) = spec.HullExtentX;

        var (verts, tris) = spec.Stations is { } st ? StationHullMesh(st) : LegacyHullMesh(L, B, H);
        var plates = new List<Plate>();
        var indices = new List<(int, int, int)>();
        var innerLayers = new List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N, ArmourZone Zone, string Name, IReadOnlyList<ArmourLayer> Layers)>();
        AddHullPlates(spec, verts, tris, aft, L, plates, indices, innerLayers);

        // ---- Bulkheads ----
        float[] bx;
        string[] names;
        if (spec.BulkheadX is { } given)
        {
            bx = given.ToArray();
            names = bx.Select((x, k) => $"Bulkhead {k + 1} (X {x:0.##} m)").ToArray();
        }
        else
        {
            bx = new[] { EngineeringStart, EngineeringEnd, MidshipEnd, BowEnd }.Select(f => aft + f * L).ToArray();
            names = new[] { "Aft bulkhead (engineering)", "Bulkhead engineering/midship", "Bulkhead midship/bow", "Forward collision bulkhead" };
        }
        int P = Profile.Length;
        for (int k = 0; k < bx.Length; k++)
        {
            var sec = SectionOf(spec, bx[k]);
            var centre = new Vector3(bx[k], sec.YCentre, sec.ZCentre);
            var ring = Profile.Select(p => new Vector3(bx[k], sec.YCentre + p.Y * sec.HalfY * 0.97f, sec.ZCentre + p.Z * sec.HalfZ * 0.97f)).ToArray();
            for (int i = 0; i < P; i++)
                plates.Add(MakePlate(plates.Count, centre, ring[i], ring[(i + 1) % P], Vector3.UnitX, PlateKind.Bulkhead, ArmourZone.Broadside,
                    spec.BulkheadSpec ?? throw new InvalidOperationException("bulkhead material not resolved"), spec.BulkheadMm, names[k]));
        }
        AddInnerLayers(plates, innerLayers);

        // ---- Spaces: the hull's ends and every bulkhead ----
        var bounds = new List<float> { aft };
        bounds.AddRange(bx);
        bounds.Add(fore);
        string[] spaceNames = spec.BulkheadX == null ? SpaceNames
            : bx.Length == 0 ? new[] { "Hull space" }
            : Enumerable.Range(0, bx.Length + 1).Select(i => i == 0 ? "Aft peak" : i == bx.Length ? "Fore peak" : $"Compartment {i}").ToArray();

        var modules = WithPhase7(PackPlaced(spec, bounds, resolver), resolver);
        return new ShipModel(spec, plates, modules, bx, verts, indices, bounds, spaceNames);
    }

    /// <summary>Space index (0 = aft) holding X, for space bounds aft..fore.</summary>
    /// <summary>
    /// Phase 7: a contents block's mass. Full is volume × the material's density, else the component's mass by volume share.
    /// <see cref="SolidSpec.ContentsMassKg"/> wins (clamped to full, with a warning), then <see cref="SolidSpec.ContentsFill"/> × full.
    /// </summary>
    private static float BlockMass(ShipSpec spec, ComponentSpec c, int k, SolidSpec s, MaterialSpec? mat, float bv, double vol, MaterialResolver resolver)
    {
        float full = mat is { } m && double.IsFinite(m.DensityKgM3) && m.DensityKgM3 > 0 ? (float)(bv * m.DensityKgM3)
            : vol > 0 ? (float)(c.MassKg * bv / vol) : 0f;
        if (s.ContentsMassKg is { } kg)
        {
            if (kg <= full) return kg;
            resolver.Database.LogSink?.Invoke(new MaterialLogMessage(MaterialLogLevel.Warning,
                $"Ship '{spec.Id}' component '{c.Id}' solid {k}: ContentsMassKg {kg} kg is over the block's full mass {full} kg; clamped to full."));
            return full;
        }
        return s.ContentsFill is { } f ? f * full : full;
    }

    private static int SpaceAt(IReadOnlyList<float> bounds, float x)
    {
        int s = 0;
        for (int i = 1; i < bounds.Count - 1; i++) if (x > bounds[i]) s = i;
        return s;
    }

    /// <summary>
    /// Modules of a placed ship, in component order: components with solids where the caller put them, the rest packed as the
    /// built-in packer does (three lanes per compartment, fore to aft by category) into the space the placed ones leave.
    /// Packing compartments are the spaces between bulkheads (all spaces when there are fewer than two bulkheads); engines and
    /// reactors go to the aftmost, sensors and the bridge to the foremost, the rest to the middle one.
    /// </summary>
    private static List<Module> PackPlaced(ShipSpec spec, IReadOnlyList<float> bounds, MaterialResolver resolver)
    {
        int nSpaces = bounds.Count - 1;
        var packComps = new List<int>();
        if (nSpaces >= 3) for (int s = 1; s < nSpaces - 1; s++) packComps.Add(s);
        else for (int s = 0; s < nSpaces; s++) packComps.Add(s);
        int CompSpace(Compartment c) => c switch
        {
            Compartment.Engineering => packComps[0],
            Compartment.Bow => packComps[^1],
            _ => packComps[(packComps.Count - 1) / 2],
        };
        Compartment LabelOf(int space)
        {
            int k = packComps.IndexOf(space);
            if (k < 0) k = space < packComps[0] ? 0 : packComps.Count - 1;
            return packComps.Count == 1 ? Compartment.Midship : k == 0 ? Compartment.Engineering : k == packComps.Count - 1 ? Compartment.Bow : Compartment.Midship;
        }

        var result = new Module?[spec.Components.Count];
        var obstacles = new List<Aabb>();
        int blockIndex = 0;
        for (int i = 0; i < spec.Components.Count; i++)
        {
            var c = spec.Components[i];
            if (!c.IsPlaced) continue;
            var box = Aabb.Empty;
            double vol = 0;
            foreach (var s in c.Solids!) { box = box.Union(s.Bounds); vol += SolidGeometry.Volume(s); }
            int space = SpaceAt(bounds, box.Center.X);
            var blocks = new List<ContentsBlock>();
            for (int k = 0; k < c.Solids!.Count; k++)
            {
                var s = c.Solids[k];
                if (!s.IsContents) continue;
                var mat = s.MaterialKey is { } key ? resolver.ResolveKey(key, MaterialRole.Contents, $"module {c.Id} contents block {k}") : c.Contents;
                float bv = (float)SolidGeometry.Volume(s);
                float mass = BlockMass(spec, c, k, s, mat, bv, vol, resolver);
                blocks.Add(new ContentsBlock(blockIndex++, i, k, s.MaterialKey ?? c.ContentsKey, mat, bv, mass) { Solid = s });
            }
            result[i] = new Module(i, c, box, LabelOf(space))
            {
                Solids = c.Solids, SolidsVolumeM3 = (float)vol, SpaceIndex = space,
                ContentsBlocks = blocks.Count > 0 ? blocks : null,
            };
            obstacles.Add(box);
        }

        // ---- Pack the rest ----
        var perCategoryCount = new Dictionary<ComponentCategory, int>();
        var assigned = new List<(ComponentSpec Spec, int Space, int Order)>();
        for (int i = 0; i < spec.Components.Count; i++)
        {
            var c = spec.Components[i];
            if (c.IsPlaced) continue;
            perCategoryCount.TryGetValue(c.Category, out int ord);
            perCategoryCount[c.Category] = ord + 1;
            assigned.Add((c, CompSpace(CompartmentFor(c.Category, ord)), i));
        }

        foreach (int space in packComps.Distinct().Reverse())
        {
            var items = assigned.Where(a => a.Space == space).OrderBy(a => ForeAftOrder(a.Spec.Category)).ThenBy(a => a.Order).ToList();
            if (items.Count == 0) continue;
            float x0 = bounds[space] + ModuleGap, x1 = bounds[space + 1] - ModuleGap;
            if (x1 - x0 < 0.2f) continue;

            // Inscribed box of the octagon over this x range (sampled).
            float yLo = float.MinValue, yHi = float.MaxValue, zLo = float.MinValue, zHi = float.MaxValue;
            for (int k = 0; k <= 16; k++)
            {
                var sec = SectionOf(spec, x0 + (x1 - x0) * k / 16f);
                yLo = MathF.Max(yLo, sec.YCentre - 0.72f * sec.HalfY); yHi = MathF.Min(yHi, sec.YCentre + 0.72f * sec.HalfY);
                zLo = MathF.Max(zLo, sec.ZCentre - 0.72f * sec.HalfZ); zHi = MathF.Min(zHi, sec.ZCentre + 0.72f * sec.HalfZ);
            }
            const float margin = 0.15f;
            float halfW = (yHi - yLo) * 0.5f - margin, yMid = (yHi + yLo) * 0.5f;
            float halfH = (zHi - zLo) * 0.5f - margin, zc = (zHi + zLo) * 0.5f;
            if (halfW <= 0.2f || halfH <= 0.2f) continue;

            float centreHalf = halfW * 0.4f;
            var lanes = new (float YMin, float YMax)[]
            {
                (yMid - centreHalf + LaneGap * 0.5f, yMid + centreHalf - LaneGap * 0.5f),
                (yMid + centreHalf + LaneGap * 0.5f, yMid + halfW),
                (yMid - halfW, yMid - centreHalf - LaneGap * 0.5f),
            };
            var laneItems = new List<(ComponentSpec Spec, int Order, float Dx, float Height, bool Top)>[3];
            var laneLen = new float[3];
            for (int l = 0; l < 3; l++) laneItems[l] = new();
            float fullH = 2f * halfH;
            foreach (var (c, _, order) in items)
            {
                int lane = IsInboard(c.Category) ? 0 : laneLen[1] <= laneLen[2] ? 1 : 2;
                float w = lanes[lane].YMax - lanes[lane].YMin;
                bool top = c.Category is ComponentCategory.Weapon;
                float h = top ? MathF.Min(fullH, MathF.Max(1.2f, MathF.Cbrt(MathF.Max(c.VolumeM3, 0.01f)) * 1.3f)) : fullH;
                float dx = MathF.Max(0.4f, MathF.Max(c.VolumeM3, 0.01f) / (w * h));
                laneItems[lane].Add((c, order, dx, h, top));
                laneLen[lane] += dx;
            }

            for (int l = 0; l < 3; l++)
            {
                var li = laneItems[l];
                if (li.Count == 0) continue;
                // Free stretches of this lane (fore to aft), around the placed modules' boxes.
                var laneBox = new Aabb(new Vector3(x0, lanes[l].YMin, zc - halfH), new Vector3(x1, lanes[l].YMax, zc + halfH));
                var free = FreeStretches(x0, x1, obstacles.Where(o => o.Overlaps(laneBox)).Select(o => (o.Min.X - ModuleGap, o.Max.X + ModuleGap)));
                float avail = free.Sum(f => f.Hi - f.Lo);
                if (avail <= 0f) { free = new() { (x0, x1) }; avail = x1 - x0; }
                float gaps = ModuleGap * (li.Count - 1);
                float scale = MathF.Min(1f, MathF.Max(0.05f, (avail - gaps) / laneLen[l]));
                int fi = 0;
                float cursor = free[0].Hi;
                foreach (var (c, order, dx, h, top) in li)
                {
                    float len = dx * scale;
                    while (fi < free.Count - 1 && cursor - len < free[fi].Lo - 1e-4f) { fi++; cursor = free[fi].Hi; }
                    float zMax = zc + halfH, zMin = top ? zMax - h : zc - halfH;
                    var box = new Aabb(new Vector3(cursor - len, lanes[l].YMin, zMin), new Vector3(cursor, lanes[l].YMax, zMax));
                    result[order] = new Module(order, c, box, LabelOf(space)) { SpaceIndex = space };
                    cursor -= len + ModuleGap;
                }
            }
        }

        // Component order; a component that found no room (too thin a hull) is left out, as the built-in packer does.
        var list = new List<Module>();
        foreach (var m in result)
            if (m != null) list.Add(m with { Index = list.Count, ContentsBlocks = m.ContentsBlocks?.Select(b => b with { ModuleIndex = list.Count }).ToArray() });
        return list;
    }

    /// <summary>[x0, x1] less the blocked stretches, fore to aft.</summary>
    private static List<(float Lo, float Hi)> FreeStretches(float x0, float x1, IEnumerable<(float Lo, float Hi)> blocked)
    {
        var free = new List<(float Lo, float Hi)> { (x0, x1) };
        foreach (var (bl, bh) in blocked)
        {
            var next = new List<(float, float)>();
            foreach (var (lo, hi) in free)
            {
                if (bh <= lo || bl >= hi) { next.Add((lo, hi)); continue; }
                if (bl > lo) next.Add((lo, bl));
                if (bh < hi) next.Add((bh, hi));
            }
            free = next;
        }
        free.RemoveAll(f => f.Hi - f.Lo < 0.05f);
        free.Sort((a, b) => b.Hi.CompareTo(a.Hi));
        return free;
    }

    /// <summary>Phase 7: each module's burnable structure material (only when a component sets <see cref="ComponentSpec.BurnableMassKg"/>).</summary>
    private static List<Module> WithPhase7(List<Module> modules, MaterialResolver resolver)
    {
        int next = 0;
        for (int i = 0; i < modules.Count; i++)
        {
            var m = modules[i];
            if (m.Spec.Burnables is { Count: > 0 } bl)
            {
                var blocks = new BurnableBlock[bl.Count];
                for (int k = 0; k < bl.Count; k++)
                {
                    var b = bl[k];
                    var bmat = b.Material is { } bm ? resolver.Resolve(bm, MaterialRole.Structure, $"module {m.Id} burnable {k}")
                        : resolver.ResolveKey(b.MaterialKey!, MaterialRole.Structure, $"module {m.Id} burnable {k}");
                    blocks[k] = new BurnableBlock(next++, i, b.MaterialKey ?? b.Material?.Key, bmat, b.MassKg);
                }
                modules[i] = m = m with { BurnableBlocks = blocks };
            }
            if (m.Spec.BurnableMassKg is not > 0f) continue;
            string? key = m.Spec.BurnableMaterialKey ?? m.Spec.MaterialKey;
            var mat = m.Spec.BurnableMaterialKey is { } bk ? resolver.ResolveKey(bk, MaterialRole.Structure, $"module {m.Id} burnable structure") : m.Spec.Material;
            modules[i] = m with { BurnableMaterial = mat, BurnableMaterialKey = key };
        }
        return modules;
    }

    /// <summary>
    /// A plate of <paramref name="material"/> (<see cref="Plate.CustomMaterial"/>). A material whose numbers are exactly those of
    /// an old built-in table (<see cref="LegacyFingerprints.ArmourOf"/>) gets that enum and <see cref="Plate.LegacyFingerprint"/>,
    /// so it keeps its old fingerprint; any other gets <see cref="ArmourMaterial.Custom"/>.
    /// </summary>
    public static Plate MakePlate(int index, Vector3 a, Vector3 b, Vector3 c, Vector3 normal, PlateKind kind, ArmourZone zone,
        MaterialSpec material, float thicknessMm, string name)
    {
        ArgumentNullException.ThrowIfNull(material);
        var legacy = LegacyFingerprints.ArmourOf(material);
        return new Plate(index, a, b, c, normal, kind, zone, legacy ?? ArmourMaterial.Custom, thicknessMm, name)
        {
            CustomMaterial = material,
            LegacyFingerprint = legacy != null,
        };
    }

    /// <summary>Area of the unit octagon profile (half-beam = half-height = 1).</summary>
    public const float UnitProfileArea = 3.52f;

    /// <summary>
    /// Hull fractions (0 = stern, 1 = bow) bounding the five internal spaces separated by the four bulkheads:
    /// aft peak, engineering, midship, bow, fore peak.
    /// </summary>
    public static readonly float[] SpaceBounds = { 0f, EngineeringStart, EngineeringEnd, MidshipEnd, BowEnd, 1f };
    public static readonly string[] SpaceNames = { "Aft peak", "Engineering space", "Midship space", "Bow space", "Fore peak" };

    /// <summary>Space index (0..4) for a module compartment.</summary>
    public static int SpaceOf(Compartment c) => c switch
    {
        Compartment.Engineering => 1,
        Compartment.Midship => 2,
        _ => 3,
    };

    /// <summary>
    /// Hull cross-section at ship X: half-width, half-height and the vertical centre of the octagon. For a lopsided station
    /// hull the section is not centred on Y 0: use <see cref="SectionOf"/> for its Y centre.
    /// </summary>
    public static (float HalfY, float HalfZ, float ZCentre) SectionAt(ShipSpec spec, float x)
    {
        if (spec.Stations is { Count: >= 2 } stations)
        {
            var sec = StationHull.Section(stations, x);
            return (sec.HalfY, sec.HalfZ, sec.ZCentre);
        }
        float L = spec.LengthM;
        float frac = Math.Clamp((x + L * 0.5f) / L, 0f, 1f);
        var st = Interp(frac);
        float B = spec.BeamM * 0.5f, H = spec.HeightM * 0.5f;
        return (B * st.Sy, H * st.Sz, st.ZOff * H);
    }

    /// <summary>Hull cross-section at ship X with its Y centre (station hulls may be lopsided: Y from YStarboard to YPort).</summary>
    public static HullSection SectionOf(ShipSpec spec, float x)
    {
        if (spec.Stations is { Count: >= 2 } stations) return StationHull.Section(stations, x);
        var (hy, hz, zc) = SectionAt(spec, x);
        return new HullSection(0f, hy, zc, hz);
    }

    /// <summary>Hull cross-section area (m²) at ship X.</summary>
    public static float SectionArea(ShipSpec spec, float x)
    {
        var (hy, hz, _) = SectionAt(spec, x);
        return UnitProfileArea * hy * hz;
    }

    /// <summary>True when <paramref name="p"/> is inside the hull, at least <paramref name="inset"/> m from the skin (approximately).</summary>
    public static bool InsideHull(ShipSpec spec, Vector3 p, float inset = 0f)
    {
        float yc = 0f;
        float hy, hz, zc;
        if (spec.Stations is { Count: >= 2 } stations)
        {
            if (p.X < stations[0].X + inset || p.X > stations[^1].X - inset) return false;
            var sec = StationHull.Section(stations, p.X);
            (yc, hy, zc, hz) = (sec.YCentre, sec.HalfY, sec.ZCentre, sec.HalfZ);
        }
        else
        {
            float L = spec.LengthM;
            if (p.X < -L * 0.5f + inset || p.X > L * 0.5f - inset) return false;
            (hy, hz, zc) = SectionAt(spec, p.X);
        }
        hy -= inset; hz -= inset;
        if (hy <= 0f || hz <= 0f) return false;
        float u = MathF.Abs(p.Y - yc) / hy, w = MathF.Abs(p.Z - zc) / hz;
        // Octagon: |u| <= 1, |w| <= 1 and the chamfer edge from (1, 0.4) to (0.6, 1).
        return u <= 1f && w <= 1f && 0.6f * u + 0.4f * w <= 0.76f;
    }

    /// <summary>
    /// Hull volume (m³) between two ship X positions: Simpson integration of the section area (built-in hull), exact for a
    /// station hull (the section is quadratic in X between stations; <paramref name="samples"/> is then not used).
    /// </summary>
    public static float HullVolumeBetween(ShipSpec spec, float x0, float x1, int samples = 32)
    {
        if (x1 <= x0) return 0f;
        if (spec.Stations is { Count: >= 2 } stations) return (float)StationHull.Volume(stations, x0, x1);
        int n = samples % 2 == 0 ? samples : samples + 1;
        float h = (x1 - x0) / n, sum = SectionArea(spec, x0) + SectionArea(spec, x1);
        for (int i = 1; i < n; i++) sum += SectionArea(spec, x0 + i * h) * (i % 2 == 1 ? 4f : 2f);
        return sum * h / 3f;
    }

    private static Station Interp(float frac)
    {
        if (frac <= Stations[0].XFrac) return Stations[0];
        for (int i = 0; i < Stations.Length - 1; i++)
        {
            var a = Stations[i]; var b = Stations[i + 1];
            if (frac <= b.XFrac)
            {
                float t = (frac - a.XFrac) / (b.XFrac - a.XFrac);
                return new Station(frac, a.Sy + (b.Sy - a.Sy) * t, a.Sz + (b.Sz - a.Sz) * t, a.ZOff + (b.ZOff - a.ZOff) * t);
            }
        }
        // Between the last ring and the tip.
        var lastSt = Stations[^1];
        float u = (frac - lastSt.XFrac) / (1f - lastSt.XFrac);
        return new Station(frac, lastSt.Sy * (1 - u), lastSt.Sz * (1 - u), lastSt.ZOff + (TipZOff - lastSt.ZOff) * u);
    }

    public static Compartment CompartmentFor(ComponentCategory cat, int ordinalInCategory) => cat switch
    {
        ComponentCategory.Sensor or ComponentCategory.Bridge => Compartment.Bow,
        ComponentCategory.Weapon => ordinalInCategory % 2 == 0 ? Compartment.Bow : Compartment.Midship,
        ComponentCategory.Reactor or ComponentCategory.Engine => Compartment.Engineering,
        _ => Compartment.Midship,
    };

    /// <summary>Fore-to-aft order inside a compartment (lower = further forward).</summary>
    private static int ForeAftOrder(ComponentCategory cat) => cat switch
    {
        ComponentCategory.Sensor => 0,
        ComponentCategory.Weapon => 1,
        ComponentCategory.Bridge => 2,
        ComponentCategory.Magazine => 3,
        ComponentCategory.FuelTank => 4,
        ComponentCategory.Cargo => 5,
        ComponentCategory.Structure => 6,
        ComponentCategory.Reactor => 7,
        ComponentCategory.Engine => 8,
        _ => 9,
    };

    /// <summary>Critical / dense components ride on the centre lane, protected by everything outboard.</summary>
    public static bool IsInboard(ComponentCategory cat) =>
        cat is ComponentCategory.Reactor or ComponentCategory.Magazine or ComponentCategory.Bridge or ComponentCategory.Sensor;

    private static List<Module> PackModules(ShipSpec spec, float L, float B, float H)
    {
        var perCategoryCount = new Dictionary<ComponentCategory, int>();
        var assigned = new List<(ComponentSpec Spec, Compartment Comp, int Order)>();
        for (int i = 0; i < spec.Components.Count; i++)
        {
            var c = spec.Components[i];
            perCategoryCount.TryGetValue(c.Category, out int ord);
            perCategoryCount[c.Category] = ord + 1;
            assigned.Add((c, CompartmentFor(c.Category, ord), i));
        }

        var modules = new List<Module>();
        foreach (var comp in new[] { Compartment.Bow, Compartment.Midship, Compartment.Engineering })
        {
            (float f0, float f1) = comp switch
            {
                Compartment.Engineering => (EngineeringStart, EngineeringEnd),
                Compartment.Midship => (EngineeringEnd, MidshipEnd),
                _ => (MidshipEnd, BowEnd),
            };
            float x0 = -L * 0.5f + f0 * L + ModuleGap, x1 = -L * 0.5f + f1 * L - ModuleGap;

            // Inscribed box of the octagon over this x range (stations are piecewise linear: sample densely).
            float syMin = float.MaxValue, szMin = float.MaxValue, zLo = float.MaxValue, zHi = float.MinValue;
            for (int k = 0; k <= 16; k++)
            {
                var st = Interp(f0 + (f1 - f0) * k / 16f);
                syMin = MathF.Min(syMin, st.Sy); szMin = MathF.Min(szMin, st.Sz);
                zLo = MathF.Min(zLo, st.ZOff); zHi = MathF.Max(zHi, st.ZOff);
            }
            const float margin = 0.15f;
            float halfW = 0.72f * B * syMin - margin;
            float zc = (zLo + zHi) * 0.5f * H;
            float halfH = 0.72f * H * szMin - (zHi - zLo) * 0.5f * H - margin;
            if (halfW <= 0.2f || halfH <= 0.2f) continue;

            float centreHalf = halfW * 0.4f / 1f; // centre lane takes ~40% of the width
            var lanes = new (float YMin, float YMax)[]
            {
                (-centreHalf + LaneGap * 0.5f, centreHalf - LaneGap * 0.5f), // 0: centre
                (centreHalf + LaneGap * 0.5f, halfW),                        // 1: port
                (-halfW, -centreHalf - LaneGap * 0.5f),                       // 2: starboard
            };

            var items = assigned.Where(a => a.Comp == comp)
                .OrderBy(a => ForeAftOrder(a.Spec.Category)).ThenBy(a => a.Order).ToList();
            var laneItems = new List<(ComponentSpec Spec, float Dx, float Height, bool Top)>[3];
            var laneLen = new float[3];
            for (int l = 0; l < 3; l++) laneItems[l] = new();
            float fullH = 2f * halfH;
            foreach (var (c, _, _) in items)
            {
                int lane;
                if (IsInboard(c.Category)) lane = 0;
                else lane = laneLen[1] <= laneLen[2] ? 1 : 2;
                float w = lanes[lane].YMax - lanes[lane].YMin;
                bool top = c.Category is ComponentCategory.Weapon;
                float h = top ? MathF.Min(fullH, MathF.Max(1.2f, MathF.Cbrt(MathF.Max(c.VolumeM3, 0.01f)) * 1.3f)) : fullH;
                float dx = MathF.Max(0.4f, MathF.Max(c.VolumeM3, 0.01f) / (w * h));
                laneItems[lane].Add((c, dx, h, top));
                laneLen[lane] += dx;
            }

            float avail = x1 - x0;
            for (int l = 0; l < 3; l++)
            {
                var li = laneItems[l];
                if (li.Count == 0) continue;
                float gaps = ModuleGap * (li.Count - 1);
                float scale = MathF.Min(1f, (avail - gaps) / laneLen[l]);
                float used = laneLen[l] * scale + gaps;
                float spare = MathF.Min((avail - used) / (li.Count + 1), 1.0f);
                float cursor = x1 - MathF.Max(0f, spare); // fill from the front (bow side) aft
                foreach (var (c, dx, h, top) in li)
                {
                    float len = dx * scale;
                    float zMax = zc + halfH, zMin = top ? zMax - h : zc - halfH;
                    var box = new Aabb(new Vector3(cursor - len, lanes[l].YMin, zMin), new Vector3(cursor, lanes[l].YMax, zMax));
                    modules.Add(new Module(modules.Count, c, box, comp));
                    cursor -= len + ModuleGap + MathF.Max(0f, spare);
                }
            }
        }
        return modules;
    }
}
