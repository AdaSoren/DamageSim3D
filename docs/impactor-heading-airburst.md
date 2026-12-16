# Impactor heading, air bursts and elongated impactors

Two optional inputs on `ImpactorSpec` (and on `PlanetConfig` for planet runs) let a caller say where an impactor comes
from and how much of its energy it releases in the air before reaching the ground. Both are null by default. When they are
not set, every result is bit for bit the same as before: the colony assessment, the effect radii and planet runs. Tests
check this against hashes taken from main @ c993db1.

Code: `src/DamageSim3D.Core/Planet/Colonies/ImpactorInputs.cs` (`AirBurstSpec`, `ImpactEffectOptions`,
`AtmosphericEntry`, `Compass`), `ImpactEffects.cs` and `ColonyDamage.cs`. Tests: `tests/DamageSim3D.Tests/ImpactorHeadingAirBurstTests.cs`.
Back to [Colonies](planet-impact.md#colonies).

## The heading convention

**`ImpactorSpec.ComesFromDeg` is the compass direction the impactor COMES FROM**, in degrees **clockwise from north**:
0 = from the north, 90 = from the east, 180 = from the south, 270 = from the west. It is where an observer at the impact
point would see the body arrive from, as with a wind direction. The impactor travels towards
`DownrangeBearingDeg = ComesFromDeg + 180`. Any finite value is accepted and taken modulo 360; NaN or infinity throws
`ArgumentOutOfRangeException`.

`AngleDeg` is unchanged: the entry angle **above the horizontal** (90 = vertical).

| description | `AngleDeg` | `ComesFromDeg` | travels towards (`DownrangeBearingDeg`) |
|---|---|---|---|
| a body arriving 45.6° above horizontal from the NW | 45.6 | 315 | 135 (south-east) |
| a rod arriving 24° above horizontal from the W | 24 | 270 | 90 (east) |
| straight down | 90 | anything (the pattern stays circular) | |

```csharp
var body = new ImpactorSpec(massKg, radiusM, speedMs, 45.6) { ComesFromDeg = 315 };   // from the NW
var rod  = new ImpactorSpec(massKg, radiusM, speedMs, 24)   { ComesFromDeg = 270 };   // from the W
```

**Colony bearing.** Each colony's distance and bearing from the impact point come from `ColonyGeometry.DistanceAndBearing`:
the great-circle (haversine) distance on a sphere of the planet radius, and the **initial great-circle bearing** from the
impact point to the colony, θ = atan2(sin Δλ cos φ₂, cos φ₁ sin φ₂ − sin φ₁ cos φ₂ cos Δλ), in degrees clockwise from north
(0–360). The angle from downrange is the smallest angle between that bearing and `DownrangeBearingDeg` (0 = straight
downrange, 180 = straight up-range), reported as `ColonyExposure.DownrangeAngleDeg`. Each of the 19 footprint sample
points gets its own bearing (the colony bearing plus the sample's angle off the colony's line, on the local plane).

## How the heading changes the pattern

Collins et al. (2005) treat every effect as circular. With a heading, this project stretches each mechanism's pattern
downrange. A level reached at distance r₀ in the circular pattern is reached, at angle φ from downrange, at

  r(φ) = r₀ (1 + a cos φ) / √(1 + a²/2),  a = k cos θ  (θ = `AngleDeg`, a capped at 0.9)

so the pattern reaches (1 + a)/√(1 + a²/2) times as far downrange and (1 − a)/√(1 + a²/2) up-range. The area inside every
contour stays the same as in the circular pattern (the mean of the squared reach over all directions is 1). The damage is
moved downrange, not added. In practice each mechanism's intensity at a point (r, φ) is that of the circular law at
r / reach(φ).

| mechanism | k (`ImpactEffectOptions`) | a at 45.6° | a at 24° | downrange / up-range reach at 24° |
|---|---|---|---|---|
| ejecta | `EjectaDownrangeStretch` = 0.6 | 0.42 | 0.55 | 3.4 |
| airblast (ground impact) | `AirblastDownrangeStretch` = 0.25 | 0.175 | 0.228 | 1.59 |
| heat (ground fireball) | `ThermalDownrangeStretch` = 0.25 | 0.175 | 0.228 | 1.59 |
| shaking | `SeismicDownrangeStretch` = 0 | 0 | 0 | 1 |
| crater and rim | always circular | | | |

These k values are this project's choice ("verify"). They are not fitted to data. They follow what experiments and
simulations show in kind: ejecta go mostly downrange, and the up-range side is starved at low angles (Gault & Wedekind
1978); the vapour plume and its blast run downrange (Schultz 1996; Pierazzo & Melosh 2000). Vertical impacts (90°) get
a = 0 and stay exactly circular, and near-vertical ones are nearly circular (at 85°, a ≤ 0.05). The crater stays circular
and centred on the impact point (craters stay roughly circular above about 15° to the horizontal; elongation and the
downrange offset are not modelled).

**Planet runs.** `PlanetConfig.ImpactComesFromDeg` (null by default) turns the simulated trajectory about the vertical:
the impactor is placed up-range and given velocity towards `ComesFromDeg + 180` (+x east, +y north at the impact point,
the frame the colonies use). With null the trajectory is the original one, tilted towards +x. **That is a body coming
from the west (270)**, and `ImpactComesFromDeg = 270` reproduces the original simulation bit for bit (tested). The same
heading goes to the colony assessment through `ImpactorSpec.FromConfig`. The simulated crater is still measured as a
circle around the impact point, so an oblique run's crater asymmetry is not passed on. The colony pattern's asymmetry
comes from the stretch above.

## Air bursts

```csharp
var tunguskaLike = new ImpactorSpec(mass, 37.5, 17_000, 45) { AirBurst = AirBurstSpec.WithFraction(5_000, 1) };      // all in the air at 5 km
var partial      = ImpactorSpec.Reference(45) with { AirBurst = AirBurstSpec.WithFraction(20_000, 0.5) };            // half at 20 km, half reaches the ground
var byEnergy     = ImpactorSpec.Reference(45) with { AirBurst = AirBurstSpec.WithEnergy(20_000, 1.0e20) };            // 1e20 J at 20 km
```

`AirBurstSpec`:

| property | meaning | valid values (else an exception, no clamping) |
|---|---|---|
| `HeightM` | burst height above the ground (m) | finite, ≥ 0 |
| `EnergyJ` | energy released in the air (J) | finite, ≥ 0, ≤ ½mv² of the impactor (checked when used) |
| `KineticFraction` | share of ½mv² released in the air | 0–1 |

Exactly one of `EnergyJ` and `KineticFraction` must be set. Neither or both throws `ArgumentException` when the impactor is
used (`new ImpactEffects`, `ColonyImpactContext.ClosedForm`, a planet run). Out-of-range values throw
`ArgumentOutOfRangeException` when the spec is built.

What happens:

- **The air part.** E_air is released as a point at `HeightM`. Its ground zero is the point under the burst. With a heading,
  ground zero is up-range of the impact point, where the straight trajectory is at the burst height: h / tan θ towards
  `ComesFromDeg` (`ImpactEffects.AirBurstGroundZeroOffsetM`, `ColonyImpactContext.AirBurstGroundZero()`). Without a
  heading, or with `ImpactEffectOptions.AirBurstUprangeOfImpactPoint = false`, ground zero is the impact point. The given
  latitude and longitude are always where the trajectory meets the ground.
- **The ground part.** What is left, `ImpactorSpec.GroundRemnant()`, reaches the ground at the same speed, angle and density,
  with its mass reduced so its ½mv² is the remaining energy (radius × the cube root of the mass share). It makes the crater
  (Collins scaling), ejecta, seismic shaking, and the surface-burst airblast and fireball, all from the remaining energy.
  When everything is released in the air there is no crater, no ejecta and no shaking (`GroundImpactor` is null,
  `CraterRadiusM` = 0).
- **Airblast of the air burst** (Collins eqs. 54–58, scaled to 1 kt with r₁ = r / E_kt^⅓, z_b1 = h / E_kt^⅓, E = E_air,
  r = distance from ground zero):
  - regular reflection region (r₁ < r_m1): p = p₀ e^(−β r₁), p₀ = 3.14e11 z_b1^−2.6, β = 34.87 z_b1^−1.73 (eqs. 55–56);
  - Mach region (r₁ ≥ r_m1 = 550 z_b1 / (1.2 (550 − z_b1)), eq. 58): eq. 54 with r_x = 289 + 0.65 z_b1;
  - above z_b1 = 550 m there is no Mach region. The overpressure jumps up where the Mach region starts, as in the source
    data (the Mach stem can double the pressure).
  - For a colony, the blast is the **larger** of the ground impact's surface-burst blast and the air burst's blast. The
    peak wind follows from it (eq. 59).
- **Heat of the air burst.** Collins et al. give no thermal model for air bursts. Here the air burst is a point source,
  φ = f η_air E_air / (4π D²), with D = √(r² + h²) (at least the fireball radius R_f = 0.002 E_air^⅓). f is the share of the
  fireball's disc above the horizon, with its centre at the burst height: x = (h_drop − h) / R_f,
  f = (arccos x − x √(1 − x²)) / π, and 1 when the whole fireball is above the horizon. η_air defaults to Collins' impact
  value 3e-3. All of this is flagged "verify": it is the usual point-source law for explosions in the air (Glasstone &
  Dolan), taken from memory, and observed bolides radiate a larger share. The heat of both sources is added after
  scaling each to the same thresholds: Collins' E^⅙ threshold scaling (eq. 39) is applied to each source with its own
  energy, so the air part is multiplied by (E_scale / E_air)^⅙, where E_scale is the ground energy (or E_air when nothing
  reaches the ground).
- **Colonies.** The air burst goes through the existing mechanisms (airblast, thermal) and structure classes with the same
  fragility curves, burial factors and lethalities. The report shows what was applied:
  `ColonyDamageReport.AirBurstApplied` (an air burst reached this colony),
  `ColonyExposure.AirBurstDistanceM`, `AirBurstOverpressurePa` and `AirBurstThermalJPerM2` (the air burst's own values at
  the colony centre), and `MechanismDamage.AirBurstShare` (airblast: 1 when the air burst's peak pressure is the larger;
  heat: the air burst's share of the scaled heat). `ColonyImpactContext.Source` names the heading and the air burst.
- **Planet runs.** `PlanetConfig.AirBurst` (null by default) places only the remnant in the simulation: the same speed,
  with mass and radius reduced. With everything in the air nothing is placed. The colony assessment adds the air burst
  on top of the simulated crater.

### Optional: where does a body burst? (`AtmosphericEntry.Collins`)

A separate helper, not used unless called, implements Collins' pancake model. It covers the strength from density
(eq. 9, or the caller's strength), I_f (eq. 12; ≥ 1 means the body reaches the ground intact), the breakup altitude z*
(eq. 11) and the air-burst altitude z_b where the swarm has spread to 7 × its diameter (eqs. 15–16). It also gives the
speed at breakup (eq. 8) and at the air burst (eqs. 17 and 19; "verify": eq. 19 was read from a poorly extracted copy of
the paper). `ToAirBurst()` returns Collins' own treatment: all the energy released at z_b (their Fig. 2a), or null when the
body or its swarm reaches the ground. For Collins' worked example (a 75 m stony body, 2,000 kg/m³, 17 km/s) the helper
gives z* = 65.6 km and z_b = 4.8 km; the paper says ~66 km and ~5 km. When the swarm reaches the ground (z_b ≤ 0), its
reduced ground speed (eq. 18) is not computed.

## Elongated impactors (rods)

`ImpactorSpec.Penetrator` (null by default = the sphere; every result unchanged, tested against the golden hash) gives the
impactor a length and a diameter. A long rod arriving nose first digs in before its energy is released, so the energy is
released deeper: a larger and deeper crater, more ejecta, stronger shaking, and less blast and heat.

```csharp
// The reference rod: tungsten, 0.3 m across, 7.3 m long, 10 t, 10.5 km/s at the ground, straight down.
var rod = ImpactorSpec.Rod(massKg: 10_000, lengthM: 7.3, diameterM: 0.3, speedMs: 10_500, angleDeg: 90);       // nose first
var tumbling = ImpactorSpec.Rod(10_000, 7.3, 0.3, 10_500, 90, yawDeg: 60);                                     // acts as the sphere
var same = new ImpactorSpec(10_000, radiusM, 10_500, 90) { Penetrator = new PenetratorSpec(7.3, 0.3) };       // radiusM = equivalent sphere
var ctx = ColonyImpactContext.ClosedForm(rod, lat, lon);
```

`PenetratorSpec(LengthM, DiameterM) { YawDeg }`:

| property | meaning | valid values (else `ArgumentOutOfRangeException` when built) |
|---|---|---|
| `LengthM`, `DiameterM` | rod length and diameter (m) | finite, > 0 |
| `YawDeg` | angle between the rod's axis and its flight path; 0 = nose first (default), 90 = broadside | 0–90 |
| `LengthToDiameter`, `VolumeM3`, `EquivalentSphereRadiusM` | derived | |
| `FromLengthAndRatio(lengthM, lOverD)` | factory | L/D finite, > 0 |

`ImpactorSpec.RadiusM` stays the radius of the sphere of the same volume, so `DensityKgM3` is the rod's density (10 t in
0.516 m³ = 19,380 kg/m³). `ImpactorSpec.Rod(...)` fills it in. `GroundRemnant()` after an air burst keeps the diameter and
shortens the rod.

**How it is worked out** (`ImpactEffects.Penetrate`, result in `ImpactEffects.Penetration`, a `PenetrationResult`):

1. **Penetration path.** Tate–Alekseevskii steady state: the interface speed u solves ½ρp(v−u)² + Y_p = ½ρt u² + R_t, and the
   rod, eroding at v − u, gets P = L u / (v − u) deep (`ImpactEffects.TatePenetrationM`). With equal strengths this is the
   hydrodynamic limit P = L √(ρp/ρt) (tested). It is capped by the rigid-body (Poncelet) depth (ρp L / ρt) ln(1 + ρt v² / 2R_t),
   which takes over when the rod is too slow to erode. ρt is the rock target density (2,500 kg/m³).
2. **Rod or sphere.** A rod weight w = w_L/D × w_yaw: w_L/D rises linearly from 0 at L/D ≤ 1 to 1 at L/D ≥ 4; w_yaw is 1 up to
   5° of yaw and 0 from 30°. The path used is w P. With w = 0 (short, or sideways) every number is exactly the sphere's (tested).
3. **Coupling depth.** Vertical depth = path × sin(entry angle). The energy is taken to be released at the centroid of an even
   deposit, half that depth, but never shallower than the sphere's own coupling depth (one sphere diameter, Holsapple).
4. **Depth of burst.** Scaled depth λ = d / W^⅓ (W = ground energy in kg of TNT). Against the sphere (λ_s):
   - crater diameter × G(λ) / G(λ_s), G the depth-of-burst crater curve: G(0) = 1, rising smoothly to 2.0 at λ = 0.8 m/kg^⅓,
     falling to 0 at λ = 2.4 (a contained burst, no crater). The ejecta law follows the crater (A = D_tc⁴ / 112);
   - seismic energy × S(λ) / S(λ_s), S = 1 + 9 min(1, λ / 2.4) (a contained burst couples about 10 × more), so the magnitude
     rises by 0.67 log₁₀ of that;
   - energy into the air (blast and fireball) × A(λ) / A(λ_s), A = max(0, 1 − λ / 2.4) (`ImpactEffects.AirCoupledEnergyJ`).
   - crater depth `ImpactEffects.TransientCraterDepthM` = D_tc / 2√2, at least the rod's vertical penetration.
5. **Not changed by the rod:** the heading stretch, the air burst, the colony fragilities. Planet runs (`PlanetConfig`) have no
   rod input yet; the rod is for the closed-form assessment (`ColonyImpactContext.ClosedForm`, `new ImpactEffects`).

The depth-of-burst idea (an impact at speed couples like a charge buried about one projectile diameter, and a deeper burst
digs a bigger crater up to an optimum depth) is established (Holsapple 1993; Nordyke 1962). The curve's numbers here are from
memory and are flagged "verify" (below); every one is an `ImpactEffectOptions` property.

**The reference rod against a sphere of the same mass, speed and density** (from `ImpactorRodTests.Examples_ForTheReport`;
E = 5.5e11 J = 132 t TNT; colony = the `outpost` preset, 400 m footprint):

| | rod, 90° | sphere, 90° | rod, 45° | sphere, 45° |
|---|---|---|---|---|
| penetration path / vertical depth | 20.4 / 20.4 m | | 20.4 / 14.4 m | |
| coupling depth (λ) | 10.2 m (0.20) | 1.0 m (0.02) | 7.2 m (0.14) | 1.0 m (0.02) |
| transient crater diameter / depth | 111.7 / 39.5 m | 81.4 / 28.8 m | 91.6 / 32.4 m | 72.5 / 25.7 m |
| crater radius the colonies use | 69.8 m | 50.9 m | 57.2 m | 45.3 m |
| seismic magnitude | 2.14 | 2.00 | 2.10 | 2.00 |
| energy into the air | 92 % | 100 % | 95 % | 100 % |
| outpost at 100 m: destroyed / killed / ejecta | 41.2 % / 28.1 % / 1.39 m | 41.6 % / 23.5 % / 0.39 m | 40.4 % / 23.6 % / 0.63 m | 41.6 % / 23.2 % / 0.25 m |
| outpost at 250 m: destroyed / killed / overpressure | 31.2 % / 23.1 % / 26.5 kPa | 31.5 % / 18.8 % / 27.8 kPa | 30.9 % / 20.0 % / 26.9 kPa | 31.5 % / 17.9 % / 27.8 kPa |
| outpost at 500 m: destroyed / killed | 10.1 % / 6.4 % | 10.6 % / 6.5 % | 10.2 % / 6.4 % | 10.6 % / 6.0 % |

At this size the colony damage is mostly airblast either way; the rod moves damage from the blast to the crater and ejecta
close in (more people killed near the impact) and leaves slightly less blast further out.

## Validity floor (slow and light impactors)

The closed-form crater and effects are fits for hypervelocity impacts of at least tons of TNT. `ImpactEffects.Validity` (an
`ImpactValidity`, also `ColonyImpactContext.Validity` and `ColonyDamageReport.ModelValid`) says whether an impactor is inside
that range. **It never changes a number**: the caller branches on it. Every golden hash is unchanged.

| check | rule (option, default) | why ("verify") |
|---|---|---|
| `CraterScalingValid` | speed ≥ `MinCraterScalingSpeedMs`, 1,000 m/s | point-source crater scaling is fitted to hypervelocity impacts (laboratory guns at 1–7 km/s up to planetary speeds); a slower body digs in, crumples or bounces |
| `FireballValid` | speed ≥ `MinFireballSpeedMs`, 5,000 m/s | below a few km/s nothing vaporises, so there is no luminous plume; η = 3e-3 is for ≥ 10 km/s |
| `EnergyValid` | ground energy ≥ `MinValidEnergyJ`, 4.184e9 J (1 t TNT) | below it the crater is in the strength regime, and the 1 kt airblast fit is stretched by over 10⁶ |
| `IsValid` | all three | |
| `Reason` | the failed checks in words ("" when valid) | |

For an air burst with nothing reaching the ground, the energy checked is the air burst's.

**A ground-attack missile body** (25 kg at 85 m/s, 90 kJ = 22 g TNT; `ImpactValidityTests`): Collins scaling gives a transient
crater of 1.4–1.8 m and a final one of 1.7–2.2 m (density 1,500–2,865 kg/m³, 30–90°), so the colonies use a crater radius
of 0.9–1.1 m. The airblast is 49.5 kPa at 1 m and 3.9 kPa at 5 m. An `outpost` colony at 0, 5 or 20 m takes no damage. These
numbers are the same before and after this change; now `Validity.IsValid` is false, with all three checks failed. The
closed form does not give the reported 6 m crater; that figure comes from somewhere else (question for the integrator). At this
speed the body's kinetic energy is small beside its warhead (25 kg of missile against kilograms of explosive). **What the
wrapper should do below the floor:** skip the closed-form colony assessment. Resolve the warhead as an explosion: a crater
from the explosive's TNT mass, and the structures' damage from `BallisticSolver3D` or the simple engine. Treat the body as a
dent of about its own size. The floors are `ImpactEffectOptions` properties, so a caller can move them.

## Constants

From Collins et al. (2005), in `ImpactEffectConstants` and `AtmosphericEntry`:

| constant | value | source |
|---|---|---|
| `AirBurstP0Coefficient`, `AirBurstP0Exponent` | 3.14e11, −2.6 | eq. 56a |
| `AirBurstBetaCoefficient`, `AirBurstBetaExponent` | 34.87, −1.73 | eq. 56b |
| `MachLimitScaledHeightM`, `MachDivisor` | 550 m, 1.2 | eq. 58 |
| `MachRx0`, `MachRxPerHeight` | 289 m, 0.65 | text before eq. 55 |
| `PancakeFactor` | 7 | text before eq. 15 |
| `StrengthLogOffset`, `StrengthLogSlope` | 2.107, 0.0624 | eq. 9 |
| `BreakupA`, `BreakupB`, `BreakupC` | 1.308, 0.314, 1.303 | eq. 11 |
| `IntactCoefficient` | 4.07 | eq. 12 |
| drag coefficient, scale height, surface air density | 2, 8 km, 1 kg/m³ (existing) | Collins |

This project's choices, in `ImpactEffectOptions` (a record: pass your own to `new ImpactEffects(..., options: ...)` or
`ColonyImpactContext.ClosedForm(..., options: ...)`):

| option | default | flag |
|---|---|---|
| `EjectaDownrangeStretch` | 0.6 | verify (not fitted) |
| `AirblastDownrangeStretch` | 0.25 | verify (not fitted) |
| `ThermalDownrangeStretch` | 0.25 | verify (not fitted) |
| `SeismicDownrangeStretch` | 0 | |
| `MaxAsymmetry` | 0.9 | |
| `AirBurstLuminousEfficiency` | 3e-3 (Collins' impact value) | verify |
| `AirBurstFireballCoefficient` | 0.002 (Collins eq. 32) | verify for air bursts |
| `AirBurstUprangeOfImpactPoint` | true | |
| `TargetResistancePa` (R_t) | 1e9 Pa | verify |
| `PenetratorStrengthPa` (Y_p) | 1.5e9 Pa | verify (tungsten heavy alloy) |
| `PenetratorSphereLengthToDiameter`, `PenetratorFullLengthToDiameter` | 1, 4 | verify |
| `PenetratorYawFullDeg`, `PenetratorYawNoneDeg` | 5°, 30° | verify |
| `DepositionCentroidShare` | 0.5 | |
| `SphereCouplingDiameters` | 1 | verify (Holsapple 1993) |
| `OptimumScaledDepth`, `DepthOfBurstMaxCraterFactor`, `CamoufletScaledDepth` | 0.8 m/kg^⅓, 2.0, 2.4 m/kg^⅓ | verify (depth-of-burst curves, from memory) |
| `ContainedSeismicGain` | 10 | verify |
| `TntJoulesPerKg` | 4.184e6 | |
| `MinCraterScalingSpeedMs`, `MinFireballSpeedMs`, `MinValidEnergyJ` | 1,000 m/s, 5,000 m/s, 4.184e9 J | verify |

The point-source heat law φ = f η E / (4π D²) for the air burst is also flagged "verify" (Glasstone & Dolan, from memory).

## Exact API changes

- `ImpactorSpec`: new init properties `double? ComesFromDeg` and `AirBurstSpec? AirBurst`. New `DownrangeBearingDeg`
  and `GroundRemnant()`. `FromConfig` copies `PlanetConfig.ImpactComesFromDeg` and `PlanetConfig.AirBurst`.
- New types: `AirBurstSpec` (`HeightM`, `EnergyJ`, `KineticFraction`, `WithEnergy`, `WithFraction`, `EnergyFor`,
  `FractionFor`), `ImpactEffectOptions` (above; `Default`, `Asymmetry`, `Reach`), `AtmosphericEntry` (`Collins`,
  `YieldStrengthPa`, constants), `EntryBreakup` (`BurstsInTheAir`, `ToAirBurst`), and `Compass` (`Normalize`,
  `Difference`, `Unit`).
- `ImpactEffects`: constructor gets an optional last parameter `ImpactEffectOptions? options`. New fields: `Options`,
  `TotalEnergyJ`, `GroundImpactor`, `IsOriented`, `DownrangeBearingDeg`, the `...Asymmetry` fields, `HasAirBurst`,
  `AirBurstEnergyJ`, `AirBurstHeightM`, `AirBurstFireballRadiusM`, `AirBurstGroundZeroOffsetM` and
  `ThermalScaleEnergyJ`. New methods: `ReachFactor`, `SurfaceBurstOverpressurePa`, `AirBurstOverpressurePa`,
  `WindForOverpressure`, `SurfaceThermalExposure`, `AirBurstThermalExposure` and `AirBurstThermalEquivalent`.
  `EnergyJ`/`EnergyMt`/`EnergyKt` are now the energy delivered at the ground; this is the same as before without an air
  burst. `OverpressurePa(r)` and `ThermalExposure(r)` include the air burst, with ground zero taken at r.
- `ColonyImpactContext.ClosedForm` gets an optional `ImpactEffectOptions? options`. New: `Describe(fx)` and
  `AirBurstGroundZero()`.
- `ColonyExposure` gets new trailing parameters with defaults: `DownrangeAngleDeg`, `AirBurstDistanceM`,
  `AirBurstOverpressurePa` and `AirBurstThermalJPerM2`. `MechanismDamage` gets `AirBurstShare`, and
  `ColonyDamageReport` gets `AirBurstApplied`.
- `PlanetConfig`: new fields `double? ImpactComesFromDeg` and `AirBurstSpec? AirBurst`.
- Validity floor: new `ImpactValidity` (`CraterScalingValid`, `FireballValid`, `EnergyValid`, `IsValid`, `Reason`, `Of`),
  `ImpactEffects.Validity`, `ColonyImpactContext.Validity`, `ColonyDamageReport.ModelValid` (new trailing parameter, default
  true), and `ImpactEffectOptions.MinCraterScalingSpeedMs`, `MinFireballSpeedMs` and `MinValidEnergyJ`.
- Elongated impactors: `ImpactorSpec.Penetrator` (`PenetratorSpec?`, init) and `ImpactorSpec.Rod(massKg, lengthM, diameterM,
  speedMs, angleDeg, yawDeg = 0)`. New types `PenetratorSpec` and `PenetrationResult`. `ImpactEffects`: new fields
  `Penetration`, `AirCoupledEnergyJ`, `TransientCraterDepthM`; new static methods `TatePenetrationM` and `Penetrate`.
  `ImpactEffectOptions`: the penetrator options above, plus `DepthOfBurstCraterCurve`, `SeismicCouplingCurve` and
  `AirCouplingCurve`.

## Example results (from `Examples_ForTheReport`)

The reference asteroid (1.5e12 kg, 17.01 km/s) arriving 45.6° above horizontal from the NW, and the `colony` preset at
the same distance straight downrange (SE) and straight up-range (NW):

| distance | downrange: destroyed / killed / overpressure | up-range: destroyed / killed / overpressure |
|---|---|---|
| 40 km | 92.3 % / 71.1 % / 848 kPa (ejecta) | 91.9 % / 54.9 % / 391 kPa (airblast) |
| 120 km | 89.0 % / 46.5 % / 82.8 kPa | 52.1 % / 24.3 % / 41.8 kPa |
| 200 km | 24.9 % / 12.0 % / 31.3 kPa | 2.7 % / 1.2 % / 16.9 kPa |

A dense rod (1.4e8 kg, 12 m radius, 12 km/s: 2.4 Mt) arriving 24° above horizontal from the W, and the `outpost` preset
straight east (downrange) and west (up-range):

| distance | downrange | up-range |
|---|---|---|
| 3 km | 90.5 % / 69.0 % / 189 kPa (ejecta) | 89.1 % / 42.4 % / 73.1 kPa (airblast) |
| 6 km | 82.5 % / 40.4 % / 47 kPa | 24.4 % / 12.9 % / 20.3 kPa |
| 10 km | 18.5 % / 9.8 % / 18.8 kPa | 0.7 % / 0.4 % / 9.0 kPa |

A 75 m stony body (2,000 kg/m³, 17 km/s: 15.3 Mt), with all its energy released in the air, against the `outpost` preset
at a distance from ground zero (no crater in any of these):

| burst | 0 km | 5 km | 10 km | 20 km |
|---|---|---|---|---|
| all at 5 km | 90.5 % destroyed, 320 kPa | 90.4 %, 155 kPa | 89.7 %, 81 kPa | 32.2 %, 22 kPa |
| all at 10 km | 85.3 %, 53 kPa | 79.3 %, 42 kPa | 68.4 %, 34 kPa | 31.1 %, 22 kPa |
| all at 20 km | 0.6 %, 8.7 kPa | 0.4 %, 8.2 kPa | 0.3 %, 7.6 kPa | 0.2 %, 6.7 kPa |
| half at 5 km, half to the ground | crater | 90.2 %, 98 kPa | 87.6 %, 60 kPa | 13.0 %, 17 kPa |

With the burst at 5 km, light structures are half destroyed out to 19 km. Collins et al. report substantial damage to
wooden buildings to about 15 km for this body. The reference asteroid with half its energy released at 20 km leaves a
transient crater of 8.7 km instead of 10.4 km, and seismic magnitude 7.55 instead of 7.76.
