# Caller-supplied materials

DamageSim3D used to know six armour materials (`ArmourMaterial`: RHA, stainless steel, aluminium, titanium, a notional
"composite" and structural steel), each with hand-set numbers. A host such as Pulsar4X has its own material data. Before this
change it had to squash every material onto one of the six. As a result plastic and carbon fibre both became "Composite", which
made them 6 to 8 times better than RHA per kg.

Now the caller can hand in the material itself as a `MaterialSpec`. The engine works out every number its solvers need from
the material's physical properties. The six presets still exist, as fixed `MaterialSpec` instances. A ship built only from
presets gives exactly the results it always did, byte for byte. Its snapshot fingerprint is also unchanged.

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

### Presets

`MaterialSpec.Rha`, `StainlessSteel`, `Aluminium`, `Titanium`, `Composite` and `StructuralSteel` are fixed instances. Each one
carries handbook profile numbers for show. The solver, however, uses the original tables for them: the RHA factor, the density
and the hypervelocity row. `MaterialSpec.FromPreset(ArmourMaterial)` returns one of these instances.

Only the instance itself counts as built in. A copy is treated as caller-supplied and goes through the derivation, even an
unchanged copy made with `MaterialSpec.Rha with { }`. That is how the derivation is checked against the original table.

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

All constants are in `MaterialConstants`, in one place. Here `T0` = 293.15 K and the reference material is the `MaterialSpec.Rha`
profile: ρ 7850, c 470, Tm 1773 K, yield 950 MPa, UTS 1100 MPa, HB 300.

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

The new behaviour applies only to plates with a caller-supplied material. Preset plates take exactly the old code path, including
the same random-number sequence.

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

### How the presets come out through the formulas

The test `DerivedPresetProfiles_StayCloseToTheOriginalTable` compares a derived copy of each preset with the original table:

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
| RHA (preset) | 1.000 | 9819 | 3075 | 722 | 1.00 |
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

- Plastic modules take about 4 times the fire damage of the built-in modules; ceramic modules take about a sixth.
- Contents with the config's own kerosene numbers change nothing.
- A fuel that needs 1500 K to light never catches.
- A 120 MJ/kg fuel burns hotter.

## Fingerprints and snapshots

`DamageSnapshot.ModelFingerprint` adds the following data, and only when it is present:

- every field of a plate's caller-supplied material;
- the plate's layer flags;
- a module's `Material` and `Contents`.

As a result:

- A ship built only from presets hashes exactly as before, so existing snapshots still load. This is covered by the reference run
  recorded on main before the change.
- A snapshot is refused by a ship whose materials differ in any field.
- A separately built ship with equal materials accepts the snapshot.

## Registry and serialisation

- `MaterialRegistry` looks up a material by key. It starts with the presets and can be filled from code or with
  `MaterialRegistry.FromJson`, which reads an array of objects using the field names above.
- `MaterialSpec.WriteTo` and `MaterialSpec.ReadFrom` let a host store specs in its own save format.
- `MaterialSpec.ContentHash()` is the stable hash used in fingerprints.

## Limits and guesses

- The RHA factor is one static number per material, taken at 1.5 km/s. Real mass efficiencies depend on speed. In the model,
  plastic and carbon fibre gain a little as speed rises and ceramic loses a little.
- Brinell hardness is the input that decides how ceramics behave. A host that derives hardness from UTS will make ceramics soft,
  so it should pass a real hardness.
- Pulsar's carbon-fibre profile gives yield = UTS = 600 MPa. These are in-plane fibre values. Carbon fibre still comes out poor
  per kg here because of its 600 K matrix limit, through the thermal softening, not because of its strength.
- The generic shock values per class are rounded typical values, not data for any particular material. Aluminium's C0 comes out
  14 % low. Pass `BulkSoundSpeedMs` and `HugoniotSlope` when they are known.
- Multi-hit damage counts hits per solver plate triangle, which is coarse. A large hull facet cracks as a whole.
