# Placed ship: caller hull, bulkheads and module solids

A placed ship is built from the caller's own layout instead of the built-in octagon hull, the four fixed bulkheads and the
module packer. Every field is optional: with all of them null, the ship is built exactly as before, and every result,
fingerprint, replay and snapshot stays byte-identical.

The API follows section 9.5 of the Pulsar4X integration plan. The solids are Pulsar4X's `ZoneSolid3D` (contract 1.6.0),
field for field.

## Frame, origin and units

* Axes: +X is the nose, +Y port, −Y starboard, +Z up. This is the engine's own frame too, so nothing is converted.
* Origin: wherever the caller puts it. Pulsar uses the layout's origin, not the hull's middle; the worked Tanker runs from
  X −24.94 (hull) and −25.70 (nozzle) to +31.26. A placed ship is built as given: there is no shift, so hit positions, replay
  segments and events, breach records, gas blocks, snapshots and the viewer all report the caller's coordinates.
* The built-in hull (no `Stations`) is still centred on the origin, as before.
* Units: metres, m², m³, kg.

## 1. Hull stations: `ShipSpec.Stations`

```csharp
public sealed record HullStationSpec(float X, float YStarboard, float YPort, float ZHalf);
public IReadOnlyList<HullStationSpec>? Stations { get; init; }   // on ShipSpec
```

* At a station the section spans Y from `YStarboard` to `YPort` and Z from −`ZHalf` to +`ZHalf`. The engine's octagon section
  is scaled to that box. Port and starboard are separate, so a lopsided outline (a shuttlebay on one side) is lopsided in 3D.
* The hull is linear between stations, and one octagon ring is built per station. If the first or last station is a point
  within `HullStationSpec.PointTolerance` (0.01 m: width `YPort − YStarboard` and height 2·`ZHalf` both under 1 cm and
  neither negative; `HullStationSpec.IsPoint`), it becomes an exact point at its Y centre (a pointed nose or stern), in the
  mesh and in every section and volume. Otherwise it is closed with a flat cap: "transom" aft, "nose cap" fore. The mesh is watertight, and armour zones come from the facet normal and the position
  along the hull, as before.
* `SectionAt`, the new `SectionOf` (which also gives the section's Y centre), `SectionArea`, `InsideHull`,
  `HullVolumeBetween` and the gas sim's spaces all come from the stations. `HullVolumeBetween` is exact for a station hull,
  because the section area is quadratic between stations and Simpson's rule is applied per piece.
* The built model's `Spec` (`ShipModel.Spec`) takes its size from the stations:
  * `LengthM` = last X − first X;
  * `BeamM` = the widest `YPort − YStarboard`;
  * `HeightM` is kept when the caller gives one, else it is 2 × the largest `ZHalf`.
* `ShipSpec.HullExtentX` gives the hull's aft and fore X (the first and last station, else ±L/2).

**Validation** (an `ArgumentException` that names the ship, the station and the rule):

* at least 2 stations;
* X strictly ascending;
* every value finite;
* every station has `YPort > YStarboard` and `ZHalf > 0`, except that the first and last may be a point within
  `PointTolerance`. A middle station that small is still an error.

## 2. Bulkheads: `ShipSpec.BulkheadX`

```csharp
public IReadOnlyList<float>? BulkheadX { get; init; }   // on ShipSpec; ascending X, metres
```

* Each value is a transverse bulkhead across the whole section at that X: an octagon fan inset 3% from the hull, of the bulkhead
  material, named "Bulkhead k (X … m)".
* The ship's **spaces** run from the hull's aft end, through every bulkhead, to its fore end:
  * `ShipModel.SpaceBoundsX` holds n + 2 values;
  * `ShipModel.SpaceNames` is "Aft peak", "Compartment 1" … "Compartment n−1", "Fore peak", or "Hull space" with no bulkheads;
  * `ShipModel.SpaceCount` is the number of spaces.

  The gas sim has one coarse space per ship space.
* Null keeps the four bulkheads at 0.05, 0.32, 0.64 and 0.84 of L, and the five built-in spaces.
* **Validation:** every value is finite, strictly inside the hull, and strictly ascending. An empty list is allowed (one
  space).
* **Packing compartments** are the spaces between bulkheads, or every space when there are fewer than two bulkheads. Packed
  engines and reactors go to the aftmost; sensors, the bridge and even-numbered weapons to the foremost; the rest to the
  middle one (index (n−1)/2). With the built-in bulkheads, these are the old Engineering, Midship and Bow compartments.

## 3. Module solids: `ComponentSpec.Solids`

```csharp
public enum SolidShape { Box, Cylinder, Sphere, Bell }
public sealed record SolidSpec(SolidShape Shape, Vector3 Centre, Vector2 Axis, float Length, float Width, float Height)
{
    public bool Elliptic { get; init; }                   // Box only: the ellipse inscribed in the plan, standing Height tall
    public float HollowLength { get; init; }              // hollow of the same form and full height, centred; 0 = solid
    public float HollowWidth { get; init; }
    public IReadOnlyList<Vector2>? Profile { get; init; } // Bell only: (t, w), t 0 = exhaust lip (aft) .. 1 = inlet (fore)
    public string? MaterialKey { get; init; }             // a ShipSpec.Materials / database key
    public float SpanFrom { get; init; }                  // phase 7: this block's span along Axis, 0 aft .. 1 fore
    public float SpanTo { get; init; } = 1;
    public bool IsContents { get; init; }                 // phase 7: a contents block (not in ZoneSolid3D; see below)
    public float? ContentsMassKg { get; init; }           // phase 7, contents blocks: the block's mass, kg (null: full)
    public float? ContentsFill { get; init; }             // phase 7, contents blocks: filled share 0..1 (null: full)
}
public IReadOnlyList<SolidSpec>? Solids { get; init; }   // on ComponentSpec
```

The forms:

* `Axis` is the solid's length direction in the plan. It is normalised, and its Z is 0.
* **Box:** `Length` × `Width` × `Height`. With `Elliptic`, it is an elliptic prism.
* **Cylinder:** runs along `Axis`, with an elliptic section `Width` × `Height` and flat ends.
* **Sphere:** an ellipsoid with axes `Length`, `Width` and `Height`.
* **Bell:** turned about `Axis`. At axial share t it has the section `w(t)·Width` × `w(t)·Height`, with w straight between
  profile points. A Bell without a `Profile` is a cone from w 1 at the lip to w 0 at the inlet.
* **Hollow:** a hollow is the same form, `HollowLength` × `HollowWidth` and the full `Height`, centred in the solid.

| Form | Volume |
|---|---|
| Box | L·W·H (elliptic: π/4·L·W·H) |
| Cylinder | π/4·L·W·H |
| Sphere | π/6·L·W·H |
| Bell | π/4·L·W·H·∫w² dt |

In every case the hollow's volume, worked out the same way, is subtracted. A span gives the exact part of the form between
its two axial cuts; for a sphere, for example, the share is 3s² − 2s³.

A component with `Solids`:

* is **not packed**. Its hitbox is its solids, exactly: ray hits are found analytically for every form and hollow. A ray
  through a hollow wall gives two module hits, one per wall. `Module.Box` is the solids' bounding box;
* has `Module.VolumeM3` equal to the sum of its solids less their hollows (`Module.SolidsVolumeM3`). `ComponentSpec.VolumeM3` is
  left as the caller gave it. Fill density and absorption use `Module.VolumeM3`;
* is reached by blast and fragments through its exact solids too (see below);
* sits in the space that holds its solids' bounding-box centre X (`Module.SpaceIndex`, `Module.Space`). `Module.Compartment` is
  only a label then: Engineering for the aftmost packing compartment, Bow for the foremost, Midship otherwise.

Components without `Solids` are packed as before, into the space the placed ones leave. Each lane skips the stretches of X
where a placed module's box crosses it (with the 0.1 m module gap) and shrinks its items to fit what is free. Placed and
packed modules are listed in the caller's component order (`Module.Index` = position). A packed component that finds no room
is left out, as before.

**Blast and fragments.** Fragment rays (burst, spall, debris-cloud tracks) were already exact, because they are rays. Blast and
fragment reach by distance now use the exact solids as well, hollows and spans included:

* `Overpressure` (a burst inside the hull, or a magazine detonation) and the external blast against exposed mounts;
* the hit point passed on to a damaged module: the nearest point of its solids, not of its box;
* the line-of-sight check for a blast: to that nearest point instead of the box centre;
* the contents block chosen for a hit outside every block: the nearest by exact distance.

`Module.DistanceTo(point, out nearest)` gives the distance and nearest point. `SolidGeometry.Distance(solid, point[, out
nearest])` does the same for one solid. Box and Cylinder, whose section along the axis only changes at the hollow's ends, are
solved in closed form. The other forms (elliptic Box, Sphere, Bell) are minimised numerically along the axis: 32 samples plus
the profile and hollow knots, then a golden-section search to about 1e-7 of the length. The section distance is exact
(rectangle, or ellipse by bisection). The box distance is used first as a cheap cull, since it is never more than the exact
distance. Packed modules keep their box, so ships without `Solids` are unchanged.

Cost on the Tanker: 500 mixed shots took 289.7 µs a shot with box reach and 296.9 µs with exact reach, about 2% more
(`PulsarFeedbackTests.Tanker_ExactReach_Timing`; this machine, best of 3).

Other parts of the engine still use the solids' bounding box:

* the breach face recorded for the gas sim (it is given the exact nearest point, then snapped to the box face);
* a module's coarse gas block and its fine cells.

The module's internal gas volume does come from the solids.

**Validation**, per solid, with an `ArgumentException` naming "component 'id' solid i":

* the sizes are positive and finite, and the centre is finite;
* `Axis` is non-zero;
* the hollow sizes are both 0 or both positive, and smaller than the solid;
* 0 ≤ `SpanFrom` < `SpanTo` ≤ 1;
* `Elliptic` is only allowed on a Box, and `Profile` only on a Bell;
* a profile has at least 2 points, t runs strictly ascending from 0 to 1, and every w ≥ 0.

## 4. Phase 7: contents blocks, contents loss, self-oxidised fuel, metal fires

### Contents blocks

A contents zone is one `SolidSpec` per block, with `IsContents = true`. Each block has its own `SpanFrom` / `SpanTo` and its
own `MaterialKey`. A bipropellant tank is two blocks on the zone's one solid, fuel aft (span 0 to the cut) and oxidiser fore
(the cut to 1).

`ZoneSolid3D` has no field that tells contents from structure; the wrapper knows it from `ModuleVolume3D.Contents`. So
`IsContents` is the one field added beyond the plan's record.

Every block becomes a `ContentsBlock(Index, ModuleIndex, SolidIndex, MaterialKey, Material, VolumeM3, MassKg)`:

* `ShipModel.ContentsBlocks` lists them ship-wide, and `Module.ContentsBlocks` per module.
* Its material is the solid's key, else the component's contents.
* Its **full mass** is volume × the material's density, else the component's mass by volume share.
* Its **mass** (`ContentsBlock.MassKg`) is:
  * `SolidSpec.ContentsMassKg`, the caller's kg, when set. A 1000 m³ hold carrying 2 t of tungsten says 2000 here, not the
    19,300 t of a full hold. A mass over the full mass is clamped to it, with a warning to the material database's log
    (`MaterialDatabase.WithLog`);
  * else `SolidSpec.ContentsFill` × the full mass, when set;
  * else the full mass, as before. Old ships and old snapshots are unchanged.

  That mass is the block's starting `ShipDamageState.ContentsKg`, so everything lost from it (spilled, vented, burned at the
  hit, and the oxidiser that leaks into the gas sim) comes out of the caller's mass. The model fingerprint and the snapshot
  follow it.
* **Validation** (`ArgumentException`, "component 'id' solid i"): `ContentsMassKg` must be finite and ≥ 0; `ContentsFill`
  must be 0..1; they may not both be set; and both are only for a solid with `IsContents`.
* The gas sim's fuel tanks are still filled from the config and the component's `MassKg` (`GasFireConfig.FuelMassFraction`),
  not from the blocks, as before.

Each block has its own breach flag and its own contents left (`ShipDamageState.BlockBreached`, `ShipDamageState.ContentsKg`),
so a hole in the oxidiser half vents oxidiser and leaves the fuel half sealed.

### Contents loss at the hit

`HitReplay3D.ContentsLost` is a list of
`ContentsLossRecord(ModuleIndex, ModuleId, BlockIndex, MaterialKey, SpilledKg, VentedKg, BurnedKg, Time)`. It is filled by
the solver at the hit, whether the gas sim is on or off. A shot has one record per module and block.

* **Which block:** the breached block is the one whose solid holds the hit point, else the nearest by exact distance. A destroyed module
  breaches every block.
* **How much:** the block loses (kg left) × min(1, the hit's share of the module's HP + `ContentsLossOnBreach` (0.05) on the
  block's first breach). It loses everything if the module is destroyed.
* **Where it goes:**
  * When the module is on fire, the self-oxidised share burns at once (`BurnedKg`).
  * The rest is vented (`VentedKg`) if the material is a gas or a cryogen: density below 100 kg/m³ or boiling point below
    250 K.
  * Otherwise it is spilled (`SpilledKg`).
* The loss uses no random draws, so nothing else in the shot changes.
* The constants are provisional, first-order choices: `BallisticSolver3D.ContentsLossOnBreach` and
  `BallisticSolver3D.MetalIgnitionHpShare`.

### Self-oxidised fuel: `ComponentSpec.SelfOxidisedFraction`

`float?`, 0..1 (null = 0). It is the share of the contents that brings its own oxidiser: solid propellant, a monopropellant,
a mixed spill.

* At the hit, that share of a burning module's loss burns.
* In the gas sim, `ShipFuel.Apply` lowers the ship fuel's O₂ demand (`StoichO2PerFuel`) by the fuel tanks' mass-weighted
  self-oxidised share, down to at least 1% of it, so that fuel burns without outside O₂. A ship whose tanks leave it null
  keeps the config unchanged.

### Burnable structure, the second fuel: `ComponentSpec.BurnableMassKg` and `BurnableMaterialKey`

* `BurnableMassKg` is the kg of the module's structure that can burn: a magnesium, aluminium or titanium casing.
* The fuel is `BurnableMaterialKey`, else the structure material. It burns only when that material has a heat of combustion
  (`Module.BurnableMassKg` is 0 otherwise).

It burns apart from the tank's fuel:

* **Ignition:** a hit that takes `MetalIgnitionHpShare` (0.25) of the module's HP lights it, and so does a hit on a burning
  or destroyed module. The hit logs `EventKind.MetalFire` and sets `ShipDamageState.MetalFire`.
* **At the hit:** nothing burns. The hit that lights it adds one `ContentsLossRecord` with `BlockIndex` −1, the structure's
  key and 0 kg (the ignition marker); `ShipDamageState.BurnableKg` is unchanged. (In c993db1 the hit's HP share burned at
  once, half the structure when the module was destroyed.)
* **Over time:** with the adaptive gas sim on, a lit metal fire burns in its module's space as a second fuel species. It
  uses that space's O₂, follows the oxygen level, and its self-oxidised share burns without air. With the gas sim off,
  `DamageSession` burns it in normal air at `MetalBurnRate` × burnRateScale over the elapsed time until it is gone
  ([fire.md](fire.md)).
* **Several materials:** `ComponentSpec.Burnables` (a list of `BurnableSpec(materialKey, kg)`) replaces the single pair, with
  one burning species per material ([fire.md](fire.md#several-burnable-materials-per-module-componentspecburnables)).
* **Oxidiser leaks:** a contents block whose material has `OxidiserFraction` (e.g. LOX) leaks into its space's air in the gas
  sim and feeds fires there, unless the space is open to vacuum ([fire.md](fire.md)).

## Snapshots and compatibility

* **Ships without the new fields** take the old code path, so their fingerprints, replays (`ToDeterministicBytes`) and
  snapshot bytes are unchanged. The existing reference hashes and tests pass as they were.
* **Model fingerprint:** it adds the following only when they are set:
  * per module, the space index, every solid field, the contents blocks' masses and materials, the self-oxidised fraction and
    the burnable structure;
  * for a placed ship, the space bounds.
* **Snapshot body:** after the damage state, a ship with phase 7 state stores each block's kg left and breach flag, and each
  module's burnable kg left and metal-fire flag. The model fingerprint fixes which ships have this section, so the format
  version stays 1 and old blobs load as before. A snapshot of a placed ship loads only into the same placed ship.
* **Replay bytes:** a replay writes its contents-loss records (marker 0x43) only when there are any.
* **API breaks:** `GasFireSim.SpaceCount` is now an instance property (the ship's space count). Use
  `GasFireSim.DefaultSpaceCount` for the built-in 5.

## Worked example: the Tanker

`tests/DamageSim3D.Tests/TankerFixture.cs`.

* **Size:** 25 stations, 16 components and 59 solids. The hull runs X −24.94 … 31.26 and Y −7.08 … 15.57, with D 14.72.
* **Bulkheads:** at −20, −8, 14 and 24.5.
* **From the plan:**
  * the 3000 m³ fuel tank: the wall Cylinder and the two contents blocks, methane 0–0.45 and LOX 0.45–1;
  * the crew quarters pressure hull;
  * the Raptor (Vac) bell and its profile;
  * the Alcubierre-White sphere;
  * the stations the plan lists.
* **Invented:** everything else, chosen to be plausible.
* **Results:** hull volume 10,854 m³. The tank is in Compartment 2 (X −8 … 14); the Raptor and the Alcubierre drive are in
  the aft peak.
* **Sample hit:** an APHE shot from starboard at X −1 enters at (−1.00, −7.05, 0.00) through the starboard belt. It takes the
  tank from 400 to 278 HP and vents about 150 t of methane from the fuel half; the LOX half stays sealed.
* **Speed:** a mixed shot costs about 0.25–0.35 ms on this machine.

## Exact API changes

```csharp
// DamageSim3D.Core.Model (new)
public sealed record HullStationSpec(float X, float YStarboard, float YPort, float ZHalf);
public readonly record struct HullSection(float YCentre, float HalfY, float ZCentre, float HalfZ) { float YStarboard; float YPort; float Area; }
public enum SolidShape { Box, Cylinder, Sphere, Bell }
public sealed record SolidSpec(SolidShape Shape, Vector3 Centre, Vector2 Axis, float Length, float Width, float Height)
    { bool Elliptic; float HollowLength; float HollowWidth; IReadOnlyList<Vector2>? Profile; string? MaterialKey;
      float SpanFrom; float SpanTo = 1; bool IsContents; float VolumeM3; Aabb Bounds; bool Contains(Vector3 p); }
public sealed record ContentsBlock(int Index, int ModuleIndex, int SolidIndex, string? MaterialKey, MaterialSpec? Material, float VolumeM3, float MassKg)
    { SolidSpec Solid; }
public static class SolidGeometry { double Volume(SolidSpec); Aabb Bounds(SolidSpec); bool Contains(SolidSpec, Vector3);
    void Intervals(SolidSpec, Vector3 origin, Vector3 dir, float tMin, float tMax, List<(float T0, float T1)>);
    IReadOnlyList<Vector2> ProfileOf(SolidSpec); List<(double, double)> Merge(List<(double, double)>); void Validate(SolidSpec, string where); }

// Added after c993db1 (integration feedback)
HullStationSpec: public const float PointTolerance = 0.01f;  public bool IsPoint { get; }
SolidSpec: public float? ContentsMassKg { get; init; }  public float? ContentsFill { get; init; }
SolidGeometry: public static double Distance(SolidSpec s, Vector3 p);  public static double Distance(SolidSpec s, Vector3 p, out Vector3 closest);
Module: public float DistanceTo(Vector3 p, out Vector3 nearest);
GasFireSim: public static double BurnMetalWithoutGas(ShipModel ship, ShipDamageState state, GasFireConfig config, double seconds);
// Behaviour: the solver no longer burns structure at the hit (ignition record: BlockIndex -1, 0 kg); DamageSession with
// the gas sim off burns lit structure in AdvanceTo / CatchUp / timed Fire / Advance; blast and fragment reach use exact solids;
// an end station within PointTolerance of a point is a point.

// ShipSpec
public IReadOnlyList<HullStationSpec>? Stations { get; init; }
public IReadOnlyList<float>? BulkheadX { get; init; }
public bool IsPlaced { get; }
public (float Aft, float Fore) HullExtentX { get; }

// ComponentSpec
public IReadOnlyList<SolidSpec>? Solids { get; init; }
public float? SelfOxidisedFraction { get; init; }
public float? BurnableMassKg { get; init; }
public string? BurnableMaterialKey { get; init; }
public bool IsPlaced { get; }

// Module
public IReadOnlyList<SolidSpec>? Solids { get; init; }
public float? SolidsVolumeM3 { get; init; }
public float VolumeM3 { get; }                       // FillDensityKgM3 now uses it (= Box.Volume for packed modules)
public int SpaceIndex { get; init; } = -1;
public int Space { get; }
public IReadOnlyList<ContentsBlock>? ContentsBlocks { get; init; }
public MaterialSpec? BurnableMaterial { get; init; }
public string? BurnableMaterialKey { get; init; }
public float BurnableMassKg { get; }
public bool RayIntervals(Vector3 origin, Vector3 dir, float tMin, float tMax, List<(float T0, float T1)> result);
public bool Contains(Vector3 p);

// ShipModel
public ShipModel(..., IReadOnlyList<float>? spaceBoundsX = null, IReadOnlyList<string>? spaceNames = null);  // new optional parameters
public IReadOnlyList<float> SpaceBoundsX { get; }
public IReadOnlyList<string> SpaceNames { get; }
public int SpaceCount { get; }
public IReadOnlyList<ContentsBlock> ContentsBlocks { get; }
public bool HasContentsState { get; }

// ShipLayout3DBuilder
public static HullSection SectionOf(ShipSpec spec, float x);
public static void ValidatePlaced(ShipSpec spec);
// SectionAt, SectionArea, InsideHull, HullVolumeBetween: same signatures, station-aware

// Ballistics
public readonly record struct ContentsLossRecord(int ModuleIndex, string ModuleId, int BlockIndex, string MaterialKey,
    float SpilledKg, float VentedKg, float BurnedKg, float Time) { float TotalKg; }
HitReplay3D: public List<ContentsLossRecord> ContentsLost { get; }  public bool HasContentsLost { get; }
EventKind.MetalFire (new last value)
ShipDamageState: public float[]? ContentsKg; public bool[]? BlockBreached; public float[]? BurnableKg; public bool[]? MetalFire;
BallisticSolver3D: public const float ContentsLossOnBreach = 0.05f; public const float MetalIgnitionHpShare = 0.25f;

// GasFire
GasFireSim: public const int DefaultSpaceCount = 5;  public int SpaceCount { get; }   // was: public const int SpaceCount = 5
```

## Not done / open

* Mixing a breached fuel block and oxidiser block into one spill that burns without outside air. Today only
  `SelfOxidisedFraction` burns at the hit.
* Exact solids for the gas sim's breach faces, coarse blocks and fine cells. These still use the solids' bounding box.
* The built-in viewer's presets are not placed ships, so it has no UI for them yet. It draws any built model in its own
  coordinates.
