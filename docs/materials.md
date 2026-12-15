# Caller-supplied materials

DamageSim3D used to know six armour materials (`ArmourMaterial`: RHA, stainless steel, aluminium, titanium, a notional
"composite" and structural steel), each with hand-set numbers. A host such as Pulsar4X has its own material data. Before this
change it had to squash every material onto one of the six. As a result plastic and carbon fibre both became "Composite", which
made them 6 to 8 times better than RHA per kg.

Now the caller hands in the material itself as a `MaterialSpec`, and the engine works out every number its solvers need from the
material's physical properties, unless a materials file entry gives them.

**DamageSim3D.Core ships no materials** (see "Core ships no materials" below). The six old materials and the three old rounds
live in the viewer's sample file, `src/DamageSim3D.Viewer/Data/materials.json`, with exactly their old numbers. A sample ship
built with that file gives exactly the results it always did, byte for byte, and its snapshot fingerprint is unchanged.

Where a file has an entry for a material, the entry wins. The derivation described here is the fallback for materials without
one, field by field, and every fallback is logged. A ship definition can carry its own material table, and every zone, armour
layer, module, contents block, bulkhead and projectile can refer to a material by key (see "Filling a ship from an external
builder").

## Core ships no materials

- **No built-in materials in Core.** There are no preset `MaterialSpec` instances, no hand-tuned solver tables (RHA factors,
  hypervelocity rows, projectile rows), no embedded materials file and no default database. Everything goes through the
  profile formulas (`MaterialSpec.FromProfile` plus the init extras: Young's modulus, fracture strain, latent heats, boiling
  point, Hugoniot C0 / s, combustion values) unless a database entry gives a number.
- **Material class and armour numbers** come from the profile (`MaterialDerivation.ClassOf`: polymer below 800 K, ceramic from
  HB 700 or a brittle high-melting profile, else metal), unless a file entry gives `armour.class` or the armour fields. Nothing
  depends on which instance or key a material is.
- **The one reference left in Core is RHA as a unit.** The RHA factor means "mm of RHA per mm", so the derivation needs the
  reference RHA profile (`MaterialConstants.RhaReference`), and debris-fragment penetration is reported in mm of RHA through
  `MaterialConstants.RhaReferenceShock`. Neither is ever used as the material of a plate, module or round.

### Sample data (viewer, sample ships, tests)

- **File:** `src/DamageSim3D.Viewer/Data/materials.json`, copied beside the viewer binary as `Data/materials.json`. The test
  project links the same file into its output (`Data/materials.json`) and loads it in `SampleMaterials`.
- **Content:** the six old armour materials (`rha`, `stainless-steel`, `aluminium`, `titanium`, `composite`,
  `structural-steel`, with aliases `steel`, `iron`, `aluminum`) and the three old rounds (`steel` = the structural-steel entry,
  `tungsten`, `aluminium`), with exactly the numbers Core used to carry, plus
  `"defaults": { "bulkhead": "structural-steel", "projectile": "steel" }`.
- **Viewer:** loads it explicitly at start-up (`SampleData.Materials` in `Program.cs`). `--materials <file|folder>` overlays
  more files on it, and `--materials-report` prints which entry each material used.
- **Sample ships** (`ShipPresets`) still name their armour with `ArmourMaterial` values and set no bulkhead material, so they
  need the sample file (or any database with those keys and a default bulkhead key).

### Legacy enums are keys

`ArmourMaterial` and `ProjectileMaterial` stay as a convenience for the sample ships and tests. Each value is only a material key
(`LegacyMaterialKeys.KeyOf`): `rha`, `stainless-steel`, `aluminium`, `titanium`, `composite`, `structural-steel`; rounds `steel`,
`tungsten`, `aluminium`. The key is looked up like any other: the ship's table first, then the database. Neither has it:
`MaterialKeyNotFoundException`, with `Where` naming the enum, for example `zone Bow (ArmourMaterial.StainlessSteel)` or
`projectile Railgun AP (ProjectileMaterial.Tungsten)`. `ArmourMaterial.Custom` (255) labels plates and zones whose material is
a caller spec.

### What a caller (for example the Pulsar4X wrapper) supplies

With `MaterialDatabase.Empty`, a ship needs:

- a material for every armour zone or layer (a spec, or a key in `ShipSpec.Materials`);
- a bulkhead material: `ShipSpec.BulkheadMaterialKey` or `BulkheadSpec` (or a database default key);
- materials for modules and contents where wanted (optional: a module without one uses the plain module values, factor 1);
- for every round fired: `ProjectileSpec.MaterialKey` or `CustomMaterial` (or a database default key).

A database (`MaterialDatabase.Load`, `Parse`, `LoadDirectory`, `Overlay`) adds entries with hand-set numbers and can name the
defaults. The test `NoBuiltInMaterialsTests.EmptyDatabase_AndTheShipsOwnTable_RunEndToEnd` builds a ship this way and runs
layout, a kinetic hit, a hypervelocity hit, a fire with catch-up and a snapshot round trip.

### Default keys

| Setting | Code | File | Used when |
|---|---|---|---|
| `MaterialDatabase.DefaultBulkheadKey` | `db.WithDefaultKeys(bulkheadKey, projectileKey)` | `"defaults": { "bulkhead": "key" }` | a ship sets none of `BulkheadMaterialKey`, `BulkheadSpec`, `BulkheadMaterial` |
| `MaterialDatabase.DefaultProjectileKey` | the same | `"defaults": { "projectile": "key" }` | a round sets none of `CustomMaterial`, `MaterialKey`, `Material` |

The key is resolved like any key (ship table, then database). `Empty` has no defaults. `Overlay` keeps the earlier file's
default unless the later file sets one. `WithDefaultKeys(null, ...)` clears one. A non-string default in a file is a
`MaterialFileException` with field `defaults.bulkhead` / `defaults.projectile`.

### Exceptions when something is missing

| Missing | Exception | Message pattern |
|---|---|---|
| bulkhead material and no default | `MaterialDefaultMissingException` (`InvalidOperationException`), `Setting` = `"bulkhead"`, `Where` = `"bulkheads"` | `Ship '<id>' sets no bulkhead material (BulkheadMaterialKey, BulkheadSpec and BulkheadMaterial are all unset) and the materials database (<files or "no entries">) sets no default bulkhead material. Set ShipSpec.BulkheadMaterialKey ... or BulkheadSpec, or a database default: MaterialDatabase.WithDefaultKeys(bulkheadKey: "...", ...) or "defaults": { "bulkhead": "..." } in a materials file.` |
| round material and no default | the same type, `Setting` = `"projectile"`, `Where` = `"projectile <name>"` | `Projectile '<name>' names no material (CustomMaterial, MaterialKey and Material are all unset) and the materials database (...) sets no default projectile material. Give the round a MaterialKey or CustomMaterial, or set a default: MaterialDatabase.WithDefaultKeys(projectileKey: "...") or "defaults": { "projectile": "..." } in a materials file.` |
| a key (or an enum's key) nobody knows | `MaterialKeyNotFoundException` (`KeyNotFoundException`), `Key`, `Where` | `Unknown material key '<key>' (<where>): it is not in the ship's material table (<keys>) and the materials database (<files>) has no entry for it. Add it to ShipSpec.Materials or to a materials file.` |
| a material property of an unresolved round (`DeMarreK`, `PenetrationAt`, `MaterialData`, ...) | `InvalidOperationException` | `Projectile '<name>' has no resolved material (...). Fire it at a ship (the ship resolves it) or resolve it with MaterialDatabase.Resolve(projectile, table) first.` |
| a hand-made `Plate` without `CustomMaterial` | `InvalidOperationException` | `Plate <i> ('<name>') has no material: build plates with ShipLayout3DBuilder.MakePlate ...` |

### Fingerprints of sample-data ships

Plates are now always built with their material in `Plate.CustomMaterial`. To keep old snapshots and shot logs valid,
`LegacyFingerprints` holds a 64-bit hash of the numbers of each old built-in table (taken from main 23d2fcf; no material
numbers). A plate whose resolved material hashes to one of them (key, profile and every solver number) gets that enum as
`Plate.Material` and `Plate.LegacyFingerprint = true`, and `DamageSnapshot.ModelFingerprint` hashes it as before (the enum
only). A round whose solver numbers match an old row logs `HitReplay3D.ProjectileMaterialHash` = 0, as before. Any other numbers
(a mod, a different profile) get the full material hash, so such snapshots are refused as before. The check never picks physics.
`MaterialRegressionReferenceTests` and `LegacyRegressionTests` (hashes recorded on main) pass unchanged with the sample file.

### API changes (breaking)

Removed:

- `MaterialSpec.Rha`, `StainlessSteel`, `Aluminium`, `Titanium`, `Composite`, `StructuralSteel`; `MaterialSpec.FromPreset(ArmourMaterial)`;
  `MaterialSpec.Presets`; `MaterialSpec.BuiltInPreset`; `MaterialSpec.IsBuiltIn`; `MaterialSpec.NearestPreset`.
- `MaterialDerivation.OfPreset(ArmourMaterial)`.
- `Materials.Get(ArmourMaterial)` and `MaterialInfo`.
- `HypervelocityMaterials.Of(ArmourMaterial)`, `HypervelocityMaterials.Of(ProjectileMaterial)`.
- `HypervelocityModel.Breakup(ProjectileSpec, float, float, ArmourMaterial, float, float)`,
  `RuptureEnergyJ(ArmourMaterial, float, float)`, `FragmentPerforationLimitMm(float, float, ArmourMaterial, float)` (the
  `in HypervelocityMaterial` overloads stay).
- `ProjectileMaterialData.Of(ProjectileMaterial)`.
- `MaterialDatabase.Default`, `MaterialDatabase.DefaultFileText()`, `MaterialDatabase.DefaultFileName`; the embedded resource
  `DamageSim3D.Core.Data.materials.json`.
- `MaterialSource.BuiltIn`.

Changed:

- `DerivedMaterial`: the positional `bool IsBuiltIn` parameter (2nd) is gone.
- `ShipSpec(..., float BulkheadMm = 10f, ArmourMaterial? BulkheadMaterial = null)` (was `ArmourMaterial BulkheadMaterial =
  ArmourMaterial.StructuralSteel`).
- `ProjectileSpec(..., ProjectileMaterial? Material = null, ...)` (was `ProjectileMaterial Material = ProjectileMaterial.Steel`).
  `MaterialData`, `ShockMaterial`, `Normalises`, `DensityKgM3`, `DeMarreK`, `ShatterVelocityMs`, `RicochetWindow` (AP) and
  everything built on them (`PenetrationAt`, ...) need a resolved round. `Fingerprint()` hashes an unset `Material` as -1.
- `DamageSession.Create(ShipSpec spec, MaterialDatabase materials, bool adaptive = true, GasFireConfig? config = null, double
  gameTimeS = 0)`: `materials` is required (was optional, defaulting to the built-in file).
- `MaterialDatabase.LoadWithMods(string baseFile, string? modDirectory)` (was `LoadWithMods(string? modDirectory)` on top of the
  built-in file).
- `MaterialRegistry()` and `MaterialRegistry.FromJson(string json)`: no `withPresets` parameter; a registry starts empty.
- `ShipLayout3DBuilder.Build(ShipSpec)` = `Build(spec, MaterialDatabase.Empty)`: enum materials and the bulkhead need table keys.
- `ShipLayout3DBuilder.MakePlate(...)` always sets `Plate.CustomMaterial`; `Plate.Props` / `Plate.MaterialSpec` throw for a plate
  without one.
- `ZoneArmour.MaterialSpec` is `MaterialSpec?` (null for an unresolved key or enum zone). `ZoneArmour.Of(spec)`,
  `ZoneArmour.Of(key)`, `ZoneArmour.Layered(...)` and `TargetPlate.Of(spec)` set `ArmourMaterial.Custom`.
- `PlateTargets.Whipple(float bumperMm, float gapM, float rearWallMm, MaterialDatabase materials, ArmourMaterial material =
  Aluminium, float halfSizeM = 1f)` (database added); `PlateTargets.Whipple(MaterialSpec, float, float, MaterialSpec, float,
  float halfSizeM = 1f, MaterialDatabase? materials = null)`; `PlateTargets.Layered(IReadOnlyList<ArmourLayer>, float halfSizeM
  = 1f, MaterialDatabase? materials = null)`. Plate stacks now resolve plates and rounds through a database
  (`PlateTargets.Stack(..., float)` uses `Empty`).
- `ShipModel.ResolveProjectile` resolves every round (enum by its key, none by the default key) when the model has a resolver.
- `MaterialResolver` no longer keeps "preset instances": every material with a database entry is resolved through it.
- `ArmourMaterial` gains `Custom = 255`.

New:

- `MaterialDatabase.DefaultBulkheadKey`, `MaterialDatabase.DefaultProjectileKey`,
  `MaterialDatabase WithDefaultKeys(string? bulkheadKey, string? projectileKey)`; top-level `"defaults"` object in a materials
  file.
- `MaterialDefaultMissingException` (`Setting`, `Where`).
- `LegacyMaterialKeys.KeyOf(ArmourMaterial)`, `LegacyMaterialKeys.KeyOf(ProjectileMaterial)`
  (`ProjectileMaterialData.DefaultKey` now forwards to it).
- `LegacyFingerprints.ArmourOf(MaterialSpec)`, `RoundOf(ProjectileMaterialData)`, `ArmourHash`, `RoundHash`;
  `Plate.LegacyFingerprint`.
- `PlateTargets.Stack(IReadOnlyList<TargetPlate>, MaterialDatabase, float halfSizeM = 1f)`.
- `MaterialConstants.RhaReference` (reference RHA profile of the derivation) and `MaterialConstants.RhaReferenceShock`.

## MaterialSpec

`MaterialSpec` is an immutable record. Its ten positional fields are Pulsar4X's `MaterialProfile` fields, in the same order:

| MaterialSpec field | Pulsar `MaterialProfile` field | Unit | Used for |
|---|---|---|---|
| `Key` | `Key` | | name, fingerprint |
| `DensityKgM3` | `DensityKgM3` | kg/m³ | penetration law, mass efficiency, plugs and spall, Hugoniot, fuel density |
| `HeatCapacityJKgK` | `HeatCapacityJKgK` | J/(kg·K) | thermal softening, melt energy, fire vulnerability |
| `ThermalConductivityWmK` | `ThermalConductivityWmK` | W/(m·K) | fire vulnerability |
| `MeltingPointK` | `MeltingPointK` | K | thermal softening, material class, melt energy, hot-gas threshold |
| `YieldStrengthPa` | `YieldStrengthPa` | Pa | flow strength, ductility, debris-cloud rupture energy |
| `TensileStrengthPa` | `TensileStrengthPa` | Pa | ductility, spall |
| `HardnessBrinell` | `HardnessBrinell` | HB | flow strength, brittleness, shatter, ricochet, crater depth |
| `Reflectivity` | `Reflectivity` | 0..1 | carried and fingerprinted only (no beam model here) |
| `Elasticity` | `Elasticity` | 0..1 | carried and fingerprinted only |
| `ReflectivityOnsetNm`, `ReflectivityFullNm` (init) | the same | nm | carried and fingerprinted only |

`MaterialSpec.FromProfile(...)` takes exactly the twelve profile values. It also sets the reflectivity edge, so nothing from the
profile is lost.

Optional engine fields are init-only. Their default is NaN, which means "not given, derive it":

| Field | Meaning | When missing |
|---|---|---|
| `FractureStrain` | elongation at break | ductility from UTS / yield |
| `BulkSoundSpeedMs`, `HugoniotSlope` | shock Hugoniot `U_s = C0 + s·u_p` | generic values for the material class |
| `YoungsModulusPa` | gives the bar sound speed `√(E/ρ)` | generic value for the class |
| `LatentHeatFusionJKg` | latent heat of fusion | `0.5·c·(Tm − T0)` |
| `BoilingPointK`, `LatentHeatVaporisationJKg` | vapour onset (shown in results only) | `2·Tm`, `8·L_f` |
| `HeatOfCombustionJKg`, `IgnitionTemperatureK`, `StoichO2PerKg` | fuels | the gas / fire config values |

### No presets

Core has no preset instances. The old six live in the sample file; tests build their profiles from it
(`SampleMaterials.Profile`). A raw profile is derived; the same profile resolved through the sample file uses the entry's
numbers.

### Bad or missing fields

A positional field that is 0, negative, NaN or infinite counts as missing, and `MaterialDerivation.Sanitize` replaces it:

| Field | Fallback |
|---|---|
| density | 7850 kg/m³ |
| heat capacity | 500 J/(kg·K) |
| conductivity | 20 W/(m·K) |
| melting point | 1700 K |
| yield | UTS × 0.8; else HB × 3.45 MPa × 0.8; else 250 MPa |
| UTS | max(yield / 0.8, HB × 3.45 MPa), and never below yield |
| hardness | UTS / 3.45 MPa |
| reflectivity, elasticity | clamped to 0..1 (NaN gives 0 and 0.5) |

The derived numbers are always finite, and a test checks this for zeros, NaNs, negatives, infinities, liquids and loose cargo.

## How the solver numbers are derived

All constants are in `MaterialConstants`, in one place. Here `T0` = 293.15 K and the reference material is the
`MaterialConstants.RhaReference` profile: ρ 7850, c 470, Tm 1773 K, yield 950 MPa, UTS 1100 MPa, HB 300.

| Solver number | Formula | Notes |
|---|---|---|
| Flow strength σ | `max(3.45 MPa × HB, yield)` | the UTS ≈ 3.45·HB rule for steels |
| Thermal share f | `max(0.1, 1 − ΔT/(Tm − T0))`, `ΔT = 0.9·σ/(ρ·c)` | adiabatic heating at a strain of 1 (Taylor–Quinney 0.9), Johnson–Cook softening with m = 1 |
| Target resistance R | `5·σ·f` | Tate and Rosenberg give R_t ≈ 4–5.5 σ for metals |
| Relative penetration P | `ln(1 + ρ·v²/R) / ρ` at v = 1500 m/s | Forrestal cavity-expansion law for a rigid projectile, per unit m/A |
| **RHA factor** (kinetic, per mm) | `P_RHA / P_material` | exactly 1 for the RHA profile |
| Mass efficiency | `RHA factor × 7850 / ρ`, clamped 0.05–4 | protection per kg relative to RHA |
| Ductility D | `clamp((UTS/yield − 1)/0.15, 0, 1)`, or `clamp(ε_f/0.10, 0, 1)` when `FractureStrain` is given | |
| **Brittleness** B | `(1 − D) × smoothstep(400, 900, HB)` | hard and brittle; ceramics come out at about 1 |
| Multi-hit | each earlier hit on the same plate keeps `(1 − 0.35·B)`; at least `1 − 0.6·B` is kept | |
| **Shatter speed** scale | `clamp(√(300/HB), 0.4, 2)` × the round's shatter speed | hard faces shatter rounds sooner |
| **Ricochet** shift | `clamp(−4°·ln(HB/300), −8°, +8°)` added to the round's window | hard faces deflect rounds at shallower angles |
| **Spall** count | `clamp((1 + B)·(1100 MPa/UTS)^0.25, 0.5, 2.5)` × the original count | |
| Spall penetration | `clamp(√(ρ/7850), 0.3, 1.2)` × the original | light plates throw weak spall |
| Material class | polymer if Tm < 800 K; ceramic if HB ≥ 700, or UTS ≤ 1.05·yield with Tm ≥ 1500 K; metal otherwise | |
| **Hugoniot** C0, s | given values, else by class: metal 4.6 km/s and 1.45; ceramic 7.5 and 1.0; polymer 2.9 and 1.5 | |
| Bar sound speed | `√(E/ρ)` if E is given, else metal 5.0, ceramic 9.5, polymer 2.0 km/s | |
| **Melt onset** pressure | the peak pressure whose post-release heat `u_p²/2 × 1/6` equals `c·(Tm − T0)`, with `P = ρ(C0 + s·u_p)u_p` | the 1/6 is fitted on the original aluminium and steel rows (0.16–0.17) |
| Melt complete | the same with `c·(Tm − T0) + L_f` | |
| Vapour onset (shown only) | the same with `c·(Tb − T0) + L_f + L_v` | the breakup model has no separate vapour regime |
| Yield and hardness of the hypervelocity row | yield in MPa, HB | debris-cloud rupture energy, crater depth |
| **Fire vulnerability** | `clamp(E_ref/E × clamp((50/k)^0.15, 0.6, 1.6), 0.2, 5)`, `E = c·(Tm − T0)`, `E_ref` = structural steel (486 J/(kg·K), 1723 K) | scales a module's fire and hot-gas damage |
| Hot-gas threshold | `config threshold × clamp(Tm/1723, 0.5, 1.5)`, at least `T_ambient + 20 K` | |

### Where the derived numbers are used

Every plate now has a material and takes the same code path. A material with the old neutral numbers (brittleness 0, no
multi-hit loss, shatter scale 1, ricochet shift 0, spall scales 1, as in the sample file) gives exactly the old results,
including the same random-number sequence.

- **Kinetic rounds:**
  - Effective thickness is `t × RHA factor / cos θ`.
  - A brittle plate that is hit records `EventKind.PlateFractured`, and its RHA factor drops on every later hit.
  - A non-penetrating round shatters above the scaled shatter speed.
  - The ricochet window moves by the ricochet shift.
  - Spall count, plug mass and spall penetration are scaled.
- **Hypervelocity:** breakup, debris-cloud rupture energy, fragment crater depth and the reported RHA-equivalent all use the
  derived hypervelocity row.
- **HEAT, HESH and HE** use the RHA factor through the effective thickness. HESH scabs use the density.
- **Modules:** a `ComponentSpec.Material` scales how much a round loses per metre of the module, by its mass efficiency. It also
  scales the module's fire damage.

### How the old presets come out through the formulas

The test `DerivedPresetProfiles_StayCloseToTheOriginalTable` compares each sample profile, derived, with its sample entry
(the old table):

| Preset | Original RHA factor | Derived | Hugoniot C0, original / derived (km/s) | Melt onset, original / derived (GPa) |
|---|---|---|---|---|
| RHA | 1.000 | 1.000 | 4.57 / 4.60 | 200 / 199 |
| Stainless steel | 0.900 | 0.863 | 4.58 / 4.60 | 200 / 202 |
| Structural steel | 0.700 | 0.704 | — | — |
| Aluminium | 0.330 | 0.326 | 5.35 / 4.60 | 65 / 59 |
| Titanium | 0.650 | 0.759 | 5.00 / 4.60 | 120 / 131 |
| Composite | 1.250 | 0.64 | not compared: notional material | |

The stated tolerances are 6 % for the steels and aluminium and 20 % for titanium. For the hypervelocity row they are 15 % on C0
and 35 % on melt onset.

## Protection per kg against kinetic rounds

These numbers come from the test `PerKg_AgainstKineticRounds_...`, which bisects the plate thickness through the solver at normal
incidence. The test materials and their sources:

- **Pulsar4X armour profiles** (`DamageMaterials.KnownArmor`): stainless steel, aluminium and plastic.
- **Pulsar4X `particleMaterials.json`, via `FromShape`** (Pulsar's rule HB = UTS / 3.45 MPa): mild steel and carbon fibre.
- **Ceramic:** Pulsar's alumina-class numbers (3950 kg/m³, 880 J/(kg·K), 30 W/(m·K), 2345 K, 300 MPa), with a handbook
  hardness of HB 1400. This is the Vickers equivalent of HV 1500 for alumina. Pulsar's rule would give HB 87.
- **Armour steel:** generic high-hardness armour (HB 480, yield 1250 MPa, UTS 1550 MPa). Pulsar has no armour steel yet.

| Material | RHA factor | 120 mm-class W long rod (6 kg, 1650 m/s), kg/m² | 120 mm steel AP (20 kg, 1600 m/s), kg/m² | 40 mm AP (0.9 kg, 1200 m/s), kg/m² | Per kg vs RHA |
|---|---|---|---|---|---|
| RHA (sample entry) | 1.000 | 9819 | 3075 | 722 | 1.00 |
| Steel (Pulsar stainless) | 0.858 | 11522 | 3609 | 847 | 0.85 |
| Mild steel | 0.695 | 14119 | 4422 | 1038 | 0.70 |
| Armour steel | 1.186 | 8280 | 2593 | 609 | 1.19 |
| Aluminium | 0.326 | 10351 | 3242 | 761 | 0.95 |
| Plastic | 0.101 | 14597 | 4572 | 1073 | 0.67 |
| Carbon fibre | 0.130 | 15430 | 4832 | 1135 | 0.64 |
| Ceramic (HB 1400) | 1.237 | 3994 | 1251 | 294 | 2.46 |
| Ceramic, HB from Pulsar's UTS rule (87) | 0.417 | 11840 | 3708 | 871 | 0.83 |
| *Old squash: plastic as "Composite"* | 1.25 | 1176 | 368 | 86 | *8.35* |
| *Old squash: carbon fibre as "Composite"* | 1.25 | 1601 | 501 | 118 | *6.13* |

How to read the table:

- Plastic and carbon fibre now come out worse per kg than any steel. Against mild steel the margin is small, about 4 % and 8 %.
- Armour steel beats the other steels per mm.
- Ceramic is the best per kg against these rounds, but it cracks. A second round on the same plate meets 65 % of the first plate's
  resistance, and a third meets 42 %.
- The RHA factor does not depend on the round, so the per-kg column is the same for all three rounds. The penetration law is
  evaluated once, at 1.5 km/s.

## Layered armour zones

Each zone can hold a stack of layers, outermost first: a bumper, a gap, then the main belt.

```csharp
public sealed record ArmourLayer(MaterialSpec Material, float ThicknessMm, float GapBeforeM = 0f);
ZoneArmour.Layered(params ArmourLayer[] layers);          // ZoneArmour.Layers, IsLayered, EffectiveLayers
ZoneArmour.Of(MaterialSpec spec, float thicknessMm);      // a single plate of a caller material
ArmourSpec.FromBelt(MaterialSpec mat, float beltMm);      // the usual zone multipliers
ArmourSpec.Uniform(ZoneArmour zone);
PlateTargets.Layered(IReadOnlyList<ArmourLayer> layers);  // the same stack as a flat test target
PlateTargets.LayerStack(IReadOnlyList<ArmourLayer> layers);

var belt = ZoneArmour.Layered(
    new ArmourLayer(aluminium, 3f),                 // bumper on the hull skin
    new ArmourLayer(armourSteel, 90f, GapBeforeM: 0.3f));
var ship = ShipLayout3DBuilder.Build(spec with { Armour = spec.Armour with { Broadside = belt } });
```

How the builder lays out a layered zone:

- **Layer 0** is the hull skin itself.
- **Layer i** is a copy of each hull triangle of the zone, moved inward along its normal. The distance is the sum of the
  thicknesses in front of it plus the gaps up to and including its own.
- The gap of the first layer is ignored.
- Inner layers get plate indices after the bulkheads, so ships without layers keep their plate indices.
- The hull mesh, which must stay watertight, is unchanged.

Layered plates carry two flags:

- `Plate.LayerIndex` is the layer number.
- `Plate.SpacedOuterLayer` is true for every layer except the innermost. Perforating such a layer opens no hole into the ship for
  the gas simulation, because there is empty space behind it.

The ballistic solver needs no special case for layers. A kinetic round perforates the bumper and meets the belt. A
hypervelocity round breaks up on the bumper, and the debris cloud attacks the belt, using the Whipple plate-stack code that already
existed.

Tests check three things:

- A layered ship zone stops an autocannon round at the belt.
- On that zone, a 4 mm aluminium sphere at 7 km/s breaks up on the bumper, and its cloud is stopped by the belt.
- `PlateTargets.Layered` gives byte-identical results to a hand-built `PlateTargets.Stack`.

Limits of the layered zones:

- Inner layers follow the hull facets, which are flat triangles. At sharp hull corners, the inner copies of neighbouring facets
  can leave small gaps or overlap.
- The gas simulation treats the gap between layers as outside the ship.

## Modules, contents and fuel

A placed ship's solids can each carry their own `MaterialKey`, and contents blocks (phase 7) each have their own material.
Self-oxidised fuel and burnable structure are also covered there. See [placed-ship.md](placed-ship.md).

- **`ComponentSpec.Material`** is the module's structure:
  - Absorption per metre is multiplied by the mass efficiency.
  - Fire and hot-gas damage are multiplied by the fire vulnerability.
  - The hot-gas threshold is scaled by Tm / 1723 K.
- **`ComponentSpec.Contents`** is what a tank holds. The gas simulation has a single fuel species, so a ship with fuel-tank
  contents gets one fuel for the whole ship:
  - density, heat of combustion and O₂ demand are averages weighted by tank mass;
  - the ignition temperature is the lowest one given;
  - any value not given falls back to the config.

  This is done on a copy of the config. The config fingerprint is unchanged; the model fingerprint covers the contents.
- **`ShipSpec.BulkheadSpec`** is a caller-supplied bulkhead material.

Tests check these directions:

- Plastic modules take about 4 times the fire damage of modules without a material; ceramic modules take about a sixth.
- Contents with the config's own kerosene numbers change nothing.
- A fuel that needs 1500 K to light never catches.
- A 120 MJ/kg fuel burns hotter.

## Fingerprints and snapshots

`DamageSnapshot.ModelFingerprint` adds the following data, and only when it is present:

- every field of a plate's material, except for plates whose numbers are exactly an old built-in table's
  (`Plate.LegacyFingerprint`, see "Fingerprints of sample-data ships");
- the plate's layer flags;
- a module's `Material` and `Contents`.

As a result:

- A sample ship built with the sample file hashes exactly as before, so existing snapshots still load. This is covered by the
  reference run recorded on main before the change.
- A snapshot is refused by a ship whose materials differ in any field.
- A separately built ship with equal materials accepts the snapshot.
- With a materials file, the content of the entries in use and the ship's material table are part of the fingerprint too
  (see "Fingerprint rule" below).

## Registry and serialisation

- `MaterialRegistry` looks up a material by key. It starts empty and can be filled from code or with
  `MaterialRegistry.FromJson`, which reads an array of objects using the field names above.
- `MaterialSpec.WriteTo` and `MaterialSpec.ReadFrom` let a host store specs in its own save format.
- `MaterialSpec.ContentHash()` is the stable hash used in fingerprints.

## Materials file (the source of truth)

DamageSim3D keeps its material numbers in a data file, so a mod can change or add materials without recompiling.

- **No default file in Core.** The caller loads its own. The viewer's sample file is `src/DamageSim3D.Viewer/Data/materials.json`
  (see "Sample data"); it holds the six old armour materials and the three old rounds with exactly the old numbers. The test
  `SampleFile_ReproducesTheOldBuiltInTablesExactly` checks every one against the old tables (through `LegacyFingerprints`), and
  the reference run (hash recorded on main) gives the same hash with it.
- **Entry wins:** where an entry exists, its numbers are used. The derivation from the `MaterialSpec` profile (described above)
  is only the fallback: for materials with no entry (for example a modded resource), and field by field for the numbers an
  entry leaves out.
- **Fallbacks are visible:** every fallback is recorded on the ship (`ShipModel.MaterialReport`), sent to the log sink, and
  printed by the viewer.

### Format

```json
{
  "schema": 1,
  "_comment": "anything starting with _ is ignored",
  "defaults": { "bulkhead": "structural-steel", "projectile": "steel" },
  "materials": [
    {
      "id": "structural-steel",
      "aliases": [ "steel", "iron" ],
      "name": "Structural steel",
      "source": "Where the numbers come from (free text, like SandSim's file).",
      "profile":  { "densityKgM3": 7850, "heatCapacityJKgK": 486, "thermalConductivityWmK": 50, "meltingPointK": 1723,
                    "yieldStrengthPa": 250e6, "tensileStrengthPa": 400e6, "hardnessBrinell": 120, "reflectivity": 0.55, "elasticity": 0.5 },
      "profileOverride": { },
      "armour":   { "class": "metal", "rhaFactor": 0.7, "brittleness": 0, "multiHitLossPerHit": 0, "multiHitFloor": 1,
                    "shatterSpeedScale": 1, "ricochetShiftDeg": 0, "spallCountScale": 1, "spallPenetrationScale": 1 },
      "shock":    { "name": "Structural steel", "c0KmS": 4.57, "s": 1.49, "barSoundSpeedKmS": 5.05,
                    "meltOnsetGPa": 200, "meltCompleteGPa": 280, "vaporisationOnsetGPa": 0 },
      "fire":     { "fireVulnerability": 1, "hotGasThresholdScale": 1 },
      "projectile": { "deMarreK": 2400, "shatterVelocityMs": 950, "normalises": true, "fastRicochetMinDeg": 0, "fastRicochetMaxDeg": 0 }
    }
  ]
}
```

General rules:

- `schema` is required. This build reads version 1 and refuses any other version.
- `defaults` is optional: `bulkhead` and `projectile` are material keys (see "Default keys").
- `id` is required. Ids and aliases are case-insensitive and are stored in lower case.
- Every group and every field is optional.
- Numbers are parsed with System.Text.Json, so parsing does not depend on the culture. `950e6` is fine.
- Comments and trailing commas are allowed.
- A JSON `null` for a field removes a value that an earlier file set, so that field is derived again.

| Field | Unit | Meaning |
|---|---|---|
| `profile.*` | SI, as `MaterialSpec` | Base physical fields, used where the caller's profile gives none (or for an entry used by key only). Fields: `densityKgM3`, `heatCapacityJKgK`, `thermalConductivityWmK`, `meltingPointK`, `yieldStrengthPa`, `tensileStrengthPa`, `hardnessBrinell`, `reflectivity`, `elasticity`, `reflectivityOnsetNm`, `reflectivityFullNm`, `fractureStrain`, `youngsModulusPa`, `latentHeatFusionJKg`, `boilingPointK`, `latentHeatVaporisationJKg` |
| `profileOverride.*` | same | The same fields, but they **replace** the caller's values |
| `armour.class` | metal / ceramic / polymer | Picks the generic shock data when those numbers are derived |
| `armour.rhaFactor` | mm RHA per mm | Kinetic resistance relative to RHA (the De Marre plate factor) |
| `armour.brittleness` | 0..1 | 0 = ductile, 1 = hard and brittle; at 0.5 or more a hit records `PlateFractured` |
| `armour.multiHitLossPerHit`, `armour.multiHitFloor` | 0..1 | Share of the RHA factor lost per earlier hit on the same plate, and the lowest share it can fall to |
| `armour.shatterSpeedScale` | × | Multiplier on a round's shatter speed against this plate |
| `armour.ricochetShiftDeg` | deg | Shift of the round's ricochet window |
| `armour.spallCountScale`, `armour.spallPenetrationScale` | × | Spall fragment count and spall penetration |
| `shock.c0KmS`, `shock.s` | km/s, – | Hugoniot U_s = C0 + s·u_p (target and penetrator) |
| `shock.barSoundSpeedKmS` | km/s | Bar sound speed √(E/ρ) of the cratering law |
| `shock.meltOnsetGPa`, `shock.meltCompleteGPa` | GPa | Shock pressures for incipient and complete melting on release |
| `shock.vaporisationOnsetGPa` | GPa | Incipient vaporisation (informational) |
| `fire.fireVulnerability`, `fire.hotGasThresholdScale` | × | Module fire / hot-gas damage multiplier, and the hot-gas threshold scale |
| `fire.heatOfCombustionJKg`, `fire.ignitionTemperatureK`, `fire.stoichO2PerKg` | J/kg, K, kg/kg | Fuel numbers (contents). These win over the caller's `MaterialSpec` values |
| `fire.burnRateScale` | × | Fuel: multiplies the config's `BurnRateBase`, `BurnRatePerKgFuel` and `MaxCellBurnRate` (mass-weighted over the tanks) |
| `fire.oxidiserFraction` | kg/kg | Oxidiser: kg O₂ released per kg leaked into a space by the gas sim (LOX 1). Not given = not an oxidiser ([fire.md](fire.md)) |
| `projectile.densityKgM3` | kg/m³ | Penetrator density (default: the material's density) |
| `projectile.deMarreK` | – | De Marre K of the penetrator (penetrator quality; lower is better) |
| `projectile.shatterVelocityMs` | m/s | A round that does not penetrate shatters above this speed |
| `projectile.normalises` | bool | Turns a few degrees towards the plate normal on perforation, like capped steel AP |
| `projectile.fastRicochetMinDeg`, `projectile.fastRicochetMaxDeg` | deg | No-ricochet window of AP above 2.5 km/s (0 / 0 = none) |
| `name`, `shock.name`, `source` | text | Display names and the source note; not fingerprinted |

`MaterialFields.All` lists every field with its range. Values outside the range are refused.

### Lookup order

`MaterialDatabase.Find(key)` understands the key forms of Pulsar4X's `MaterialKeys.Parse`
(`Pulsar4X.Damage.Abstractions/MaterialKeys.cs`). It tries, in this order, and the first hit wins:

1. **The whole key**, as an id or an alias. An entry `"armor:stainless-steel"` therefore beats the prefix rule below.
2. **`armor:<id>`:** the resource id `<id>`.
3. **`contents:<id>`:** the cargo or resource id `<id>`.
4. **`composite:a=0.300|b=0.700`:** the dominant part, that is the largest mass fraction (ties go to the smaller id, ordinal),
   parsed as `MaterialKeys.Parse` does. A malformed composite is a plain key, so only step 1 applies to it.

Keys of the form `component:<design>` and other plain ids have no further step. With no entry, the material is derived from its
profile, and that fallback is logged.

In the sample file, `steel` and `iron` are aliases of `structural-steel`, and `aluminum` is an alias of `aluminium`.

### Resolution: what the entry gives and what the profile gives

`ShipLayout3DBuilder.Build(spec, database)` and `DamageSession.Create(spec, database)` resolve every material of the
ship through the database. `database.Resolve(spec)` does the same for a single material. For each material:

- **Base physical fields** (density, strength, hardness, ...) come from `profileOverride` if the entry has it, else from the
  caller's profile (a `MaterialSpec` from Pulsar's `MaterialProfile`), else from the entry's `profile`. If none of these has
  a value, the documented fallback applies and is logged as `profile.<field>`.
  - So the **profile is the authority** for physical numbers: a Pulsar stainless profile with density 7900 keeps 7900.
  - The **entry is the authority** for the ballistic numbers (RHA factor 0.90, shock row).
- **Ballistic, shock, fire and projectile numbers** come from the entry where it has them. Each missing field is derived from
  the merged profile on its own, using the entry's shock data and class when those are given. Each such field is logged.
- **Legacy enum materials** are keys, resolved like any key. A mod that changes `rha` changes every enum-built RHA plate.
- **`ShipLayout3DBuilder.Build(spec)`**, without a database, is `Build(spec, MaterialDatabase.Empty)`: caller specs derived, keys
  resolved through `ShipSpec.Materials` only.

### Overlay rules (mods)

- `MaterialDatabase.Load(path)` reads one file. `LoadDirectory(dir)` reads every `*.json` in the folder (not recursive), in
  ordinal file-name order. `LoadWithMods(baseFile, dir)` is `Load(baseFile).Overlay(LoadDirectory(dir))`. `Merge(layers)` overlays layers in order.
- Later files win **per entry and per field**:
  - an entry with a new id is added;
  - an entry with an existing id is merged field by field (the later value wins, and a `null` removes the field);
  - `aliases` is replaced as a whole list when the later file gives one;
  - `source` is replaced when given.
- An alias that is already another entry's id or alias is an error that names both entries and their files.
- **Malformed files** throw `MaterialFileException`, with `File`, `EntryId` (the id, or `#index` when the id is missing) and
  `Field`. The message names all three, for example `materials file 'mod.json', entry 'x', field 'armour.rhaFactor': must be a
  number`. This covers invalid JSON (with line and byte), a missing or unsupported `schema`, a missing `id`, wrong types,
  out-of-range or non-finite numbers, and duplicate ids or fields.
- **Unknown fields** are ignored, with a warning in `database.Warnings`. The warning is also sent to the log sink.

### The fallback log

- `ShipModel.MaterialReport.Uses` lists one `MaterialUse` per (key, role), where the role is armour, structure, contents or
  projectile. Each use gives the entry id, how the key matched, and `Source`:
  - `File`: every number this role uses came from the file;
  - `FileAndDerived`: `DerivedFields` names the numbers derived from the profile;
  - `Derived`: no entry.
- `MaterialReport.Fallbacks` holds the uses with derived numbers. Projectiles fired at the ship add their uses as they are
  resolved.
- `database.WithLog(sink)` returns the same database with an `Action<MaterialLogMessage>` sink, and sends the load warnings to
  it straight away. Each use is sent as Info, and each fallback as Warning (`fallback: material 'ceramic' (Armour, zone Broadside
  layer 1): NO materials file entry; every number derived from the profile`). The engine never writes to the console.
- The viewer prints the report: `--materials <file|folder>` overlays files on the sample file and prints at start-up, and
  `--materials-report` prints a headless report.

### Fingerprint rule

- `MaterialSpec.ContentHash()` of a resolved spec adds the **canonical content of the entry** it used.
  - Canonical content: the id plus every numeric, boolean and class field, sorted by path, with numbers as IEEE bits.
  - Left out: `source`, the display names, aliases, whitespace, field and entry order, and the file name.
  - The hash also covers **every resolved number, derived fallbacks included**.
- Plates and modules already put their material's `ContentHash` in `ModelFingerprint`. The ship's material table
  (`ShipSpec.Materials`) is added too, sorted by key, so the dictionary's insertion order does not matter. As a result:
  - a snapshot is refused when the file or a mod changes an entry the ship uses, or when a fallback would derive different
    numbers;
  - a snapshot still loads after reformatting, reordering, editing `source` notes, or changing entries for materials the ship
    does not use.

  One edge case: a plate whose material still has exactly an old built-in table's numbers hashes as the enum only
  (`Plate.LegacyFingerprint`), so an edit to its entry that leaves every number alone (say its source note or an unused
  profile field of a round) does not refuse a snapshot. The physics of that ship is unchanged.
- Shots: `HitReplay3D.ProjectileMaterialHash` is the `ContentHash` of the round's caller material. `ToDeterministicBytes()`
  writes it (rounds with exactly an old built-in row's numbers have 0 and keep their bytes), and `ProjectileSpec.Fingerprint()` covers it too. A logged or
  replayed shot with another projectile material, or another entry for it, does not compare equal.
  `ToDeterministicBytes(includeProjectileMaterial: false)` compares only what the shot did.

## Projectile materials

A `ProjectileSpec` names its penetrator material, first given wins:

- `CustomMaterial = spec` carries a `MaterialSpec` directly;
- `MaterialKey = "tungsten"` names a key, looked up in the target ship's material table, then in the database;
- `Material = ProjectileMaterial.Tungsten` (legacy enum) is the key `tungsten`;
- none of them: the database's `DefaultProjectileKey` (the sample file says `steel`); unset: `MaterialDefaultMissingException`.

When the round is fired at a ship, the material is resolved through that ship's table and database
(`ShipModel.ResolveProjectile`, which the solver calls). Plate stacks resolve through the database they were built with. For
stand-alone use (`PenetrationAt` and the other material properties need a resolved round), use
`database.Resolve(projectile, table)`. Resolution follows the same rules as above: the entry wins, missing fields are derived
one by one, and fallbacks are logged with role `Projectile`.

The numbers in use are in `ProjectileSpec.MaterialData` (`ProjectileMaterialData`):

| Number | Entry field | Derived from the profile when there is no entry |
|---|---|---|
| Density | `projectile.densityKgM3`, else the material's density | ρ |
| De Marre K | `projectile.deMarreK` | `K = 2400·(7850/ρ)^0.25·max(1, 300 MPa/σ)^0.25` (the density exponent was fitted on the three built-in rounds, within 5 %; soft penetrators below 300 MPa flow strength deform and lose) |
| Shatter speed | `projectile.shatterVelocityMs` | `950·(σ/1380 MPa)^0.25·(1 − 0.5·brittleness)` m/s (brittle ceramics shatter early) |
| Normalises | `projectile.normalises` | metal, ductile (≥ 0.5), not brittle, HB ≥ 150 |
| Fast no-ricochet window | `projectile.fastRicochetMin/MaxDeg` | 78–86° when ρ ≥ 12000 (heavy-metal rods) |
| Hugoniot C0, s; melt onset and complete | `shock.*` | as for armour (given values, else by class; melt from c·(Tm − T0) and L_f) |

Here σ is the flow strength max(3.45 MPa·HB, yield). The constants are in `MaterialConstants`. The tungsten round's 2200 m/s
shatter speed is a design value that the derivation does not reproduce. That is one reason the file is the source of truth.

The sample file reproduces the old rounds: `steel` (the `structural-steel` entry), `tungsten` and `aluminium`. A round with
`MaterialKey = ProjectileMaterialData.DefaultKey(material)` gives results identical to the enum round, which is tested on ships
and plate stacks, kinetic and hypervelocity.

## Filling a ship from an external builder

The ship definition carries everything an external builder knows:

- **A material table:** `ShipSpec.Materials`, key → `MaterialSpec`, with `TryGetMaterial` and `GetMaterial`.
- **Armour zones by key or by spec:** `ZoneArmour.Of(key, mm)`, `ZoneArmour.Of(spec, mm)`, or layered with
  `ZoneArmour.Layered(...)`. A layer is `ArmourLayer.Ref(key, mm, gapBeforeM)` or `new ArmourLayer(spec, mm, gapBeforeM)`.
- **Modules** with their name, role (`ComponentCategory`) and HP, plus a structure material (`MaterialKey` or `Material`) and
  contents (`ContentsKey` or `Contents`).
- **Bulkheads:** `BulkheadMaterialKey`, `BulkheadSpec`, the enum, or the database's `DefaultBulkheadKey`.
- **The hull shell** is the zones' outer layer.

Keys win over specs, and specs win over enums. Enums and specs can be mixed freely.

```csharp
// 1. The material table, from the scene's MaterialProfiles (key -> MaterialSpec).
static MaterialSpec Spec(MaterialProfile p) => MaterialSpec.FromProfile(p.Key, p.DensityKgM3, p.HeatCapacityJKgK,
    p.ThermalConductivityWmK, p.MeltingPointK, p.YieldStrengthPa, p.TensileStrengthPa, p.HardnessBrinell, p.Reflectivity,
    p.Elasticity, p.ReflectivityOnsetNm, p.ReflectivityFullNm);
var table = scene.Materials.ToDictionary(p => p.Key, Spec, StringComparer.Ordinal);
// (e.g. "armor:stainless-steel", "armor:aluminium", "ceramic", "steel", "plastic", "rp-1", "tungsten")

// 2. Hull zones: a layered belt (bumper, gap, ceramic, backing) and single plates, all by key.
var belt = ZoneArmour.Layered(
    ArmourLayer.Ref("armor:aluminium", 3f),
    ArmourLayer.Ref("ceramic", 20f, gapBeforeM: 0.3f),
    ArmourLayer.Ref("armor:stainless-steel", 60f));
var skin = ZoneArmour.Of("armor:stainless-steel", 25f);

// 3. Modules: name, role and HP as before, plus their materials by key.
var spec = new ShipSpec("frigate-1", "Frigate", "built by an external builder", 52f, 9.5f, 8.5f,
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
    Materials = table,
    BulkheadMaterialKey = "steel",
};

// 4. The session: the game's own materials file + its mod-data folder, with a log sink (or MaterialDatabase.Empty: the table
//    above is enough). The defaults are only needed for ships / rounds that name no bulkhead / round material.
var db = MaterialDatabase.LoadWithMods(gameMaterialsFile, modDataFolder).WithDefaultKeys(bulkheadKey: "steel", projectileKey: "steel")
    .WithLog(m => logger.Log(m.ToString()));
var session = DamageSession.Create(spec, db, adaptive: true, config: null, gameTimeS: now);
foreach (var f in session.Ship.MaterialReport.Fallbacks) logger.Log(f.ToString()); // ceramic, plastic, rp-1: no entry

// 5. Hit it: a tungsten round named by key (table profile + file entry), then snapshot.
var round = new ProjectileSpec("40 mm W AP", WarheadType.AP, 40f, 2.2f, 1200f) { MaterialKey = "tungsten" };
HitReplay3D hit = session.Fire(new ShotRequest(round, AzimuthDeg: 90f, ElevationDeg: 0f, AimPoint: Vector3.Zero, Seed: 1), gameTimeS: now + 1);
byte[] snapshot = session.SaveSnapshot();
// Later: rebuild with the same spec and database, then DamageSession.TryLoadSnapshot(ShipLayout3DBuilder.Build(spec, db), snapshot, null, ...).
```

The test `ExternalBuilderShipTests.ShipFromCallerMaterialsOnly_WorksEndToEnd` runs this ship, with literal profiles, end to
end:

- every plate carries a caller material;
- a kinetic hit, a 6 km/s hypervelocity hit and a fuel fire;
- a snapshot round trip on a separately built ship, with the table in reverse insertion order;
- a refusal when the table changes.

An unknown key throws `MaterialKeyNotFoundException` with `Key` and `Where`, for example "zone Dorsal" or
"module tank-1 contents". The message lists the table's keys and the database's files. A key that is not in the table but has a
file entry with a `profile` is built from that entry.

## How SandSim's equivalent is organised, and how this differs

- **SandSim:** `Data/materials.json` (shipped in Pulsar as `Pulsar4X/lib/SandSim/Data/materials.json`, `{"materials":[{name,
  density, cpSolid, meltK, ..., yieldPa, tensilePa, ..., "source"}]}`) holds SandSim's own fixed set of materials (steel,
  aluminium, titanium, copper, plastic, ceramic, water, ...).
- **The Pulsar wrapper:** maps Pulsar resource ids onto those names with `MaterialMapper.Table`
  (Pulsar4X.Damage.SandSim, `src/Pulsar4X.Damage.SandSim/MaterialMapper.cs`). That table is hard-coded C#. Unknown ids,
  component blends and loose contents go to the nearest SandSim material by density.

DamageSim3D differs in these ways:

- **The mapping is the data file.** Entries are keyed by Pulsar ids, with aliases and the `armor:` / `contents:` / `composite:`
  rules. A mod adds an id or overrides a number in JSON, without recompiling.
- **Overlay by field.** Mods overlay per entry and per field instead of replacing the file.
- **No nearest-material snapping.** An unmatched material is not snapped to a near neighbour. It keeps its own profile numbers,
  derived physically, and the fallback is logged.
- **The profile stays the authority** for physical fields, unless an entry says `profileOverride`. The file adds what a
  profile cannot say: RHA factor, shock row, shatter and ricochet behaviour, penetrator quality and fuel numbers.
- **Fingerprints.** The content of the entries in use is part of the snapshot and shot fingerprints.

## Limits and guesses

- The sample materials file has entries only for the six old presets and the three old rounds. Other Pulsar ids, such as
  plastic, carbon-fibre, ceramic, copper and the fuels, have no entry yet. They are derived from their profiles and show up as
  fallbacks in the log. Pulsar (or a mod) can add entries for them.
- The tungsten entry's specific heat, conductivity and UTS are approximate typical heavy-alloy values. Its density, yield,
  hardness, penetrator numbers and shock row are the original tables.
- The RHA factor is one static number per material, taken at 1.5 km/s. Real mass efficiencies depend on speed. In the model,
  plastic and carbon fibre gain a little as speed rises and ceramic loses a little.
- Brinell hardness is the input that decides how ceramics behave. A host that derives hardness from UTS will make ceramics soft,
  so it should pass a real hardness.
- Pulsar's carbon-fibre profile gives yield = UTS = 600 MPa. These are in-plane fibre values. Carbon fibre still comes out poor
  per kg here because of its 600 K matrix limit, through the thermal softening, not because of its strength.
- The generic shock values per class are rounded typical values, not data for any particular material. Aluminium's C0 comes out
  14 % low. Pass `BulkSoundSpeedMs` and `HugoniotSlope` when they are known.
- Multi-hit damage counts hits per solver plate triangle, which is coarse. A large hull facet cracks as a whole.
