# Body scenes: weapon hits on small bodies, ground impacts and the impact cross-section

Three closed-form, deterministic "body scenes" in `src/DamageSim3D.Core/Bodies/` (namespace `DamageSim3D.Core.Bodies`). They
cost microseconds to a fraction of a millisecond per call. Every input comes from the caller: there are no built-in
materials, every constant is named, and every tunable number is a property of an options record. Values that are this
project's choices or were taken from memory are flagged "verify" below and in the code. Nothing existing was changed: all
earlier results are bit for bit the same.

| scene | entry point | cost |
|---|---|---|
| 1. weapon hits on an asteroid | `AsteroidHit.Resolve(BodySpec, BodyHitSpec, AsteroidHitOptions?)` | ~20 µs; a nuclear stand-off ~0.2 ms |
| 2. Earth impact slice | `GroundImpact.Resolve(ImpactorSpec, GroundTargetSpec, GroundImpactOptions?)` | ~1–2 µs; + profile ~20 µs |
| 3. colony cross-section picture | `ImpactCrossSection.Build(GroundImpactResult, CrossSectionOptions?)` / `ForColonyContext(...)` | 177 × 347 cells ~0.3 ms |

Tests: `AsteroidHitTests`, `GroundImpactTests`, `ImpactCrossSectionTests`. Each has an `Examples_ForTheReport`-style output.

## Scene 1: weapon hits on a small body

```csharp
using DamageSim3D.Core.Bodies;

// A 300 m rubble pile: radius 150 m, bulk density 2,000 kg/m³, porosity 0.4, cohesion 100 Pa.
var body = new BodySpec(150, 2000, 0.4, 100, BodyStructure.RubblePile);
// Or a triaxial ellipsoid (semi-axes along x, y, z): new BodySpec(300, 150, 100, 2000, 0.3, 50, BodyStructure.RubblePile)

var kinetic = BodyHitSpec.Kinetic(massKg: 500, speedMs: 6000, densityKgM3: 2700);               // head-on at +x
var oblique = kinetic with { SurfaceDirection = new BodyVector(1, 1, 0), TravelDirection = new BodyVector(-1, 0, 0) };
var nukeStandoff = BodyHitSpec.Nuclear(yieldKt: 100, heightM: 50);    // > 0 stand-off, 0 contact, < 0 buried
var nukeBuried   = BodyHitSpec.Nuclear(1000, -5);
var charge       = BodyHitSpec.Chemical(kgTnt: 100, heightM: 0);
var missile      = BodyHitSpec.Missile(massKg: 300, speedMs: 3000, densityKgM3: 1500, warheadKgTnt: 100, burstDepthM: 0);
var nuclearMissile = missile with { Explosive = ExplosiveKind.Nuclear, ExplosiveYieldJ = 10 * 4.184e12 };

AsteroidHitResult r = AsteroidHit.Resolve(body, nukeStandoff);
Console.WriteLine($"{r.Outcome}: lost {r.MassLostKg:G3} kg, Δv {r.DeltaVMagnitudeMs * 1000:F1} mm/s, integrity {r.Integrity:P0}");

// Everything is tunable:
var opts = AsteroidHitOptions.Default with { NeutronFraction = 0.2, StandoffBulkCoupling = 0.02 };
var r2 = AsteroidHit.Resolve(body with { CatastrophicDisruptionJPerKg = 300, Scaling = EjectaScaling.NonPorous }, nukeStandoff, opts);
```

**Frame.** The body frame has the ellipsoid's semi-axes along x, y and z. `SurfaceDirection` points from the centre to the
hit point; the hit point is where that ray meets the surface. `TravelDirection` is the impactor's flight direction (null =
straight down the local normal). All result vectors are in this frame.

### Inputs

`BodySpec(radiusM | semiAxisX, Y, Z, bulkDensityKgM3, porosity, strengthPa, structure)`:

| property | meaning | valid |
|---|---|---|
| `SemiAxisXM/YM/ZM` | ellipsoid semi-axes (m) | finite, > 0 |
| `BulkDensityKgM3` | bulk density, pores included | finite, > 0 |
| `Porosity` | 0 ≤ φ < 1; picks the default scaling set | |
| `StrengthPa` | crater strength Y (cohesion); 0 = strengthless | finite, ≥ 0 |
| `Structure` | `Monolith` (can shatter) or `RubblePile` | |
| `Scaling` | `EjectaScaling` (μ, ν, k, C1, H1, H2, n1, n2, p, plus optional `N2Strength`); null = by porosity | checked when used |
| `CatastrophicDisruptionJPerKg` | fixed Q*_D; null = the law in the options | finite, > 0 |

`BodyHitSpec` (factories `Kinetic`, `Nuclear`, `Chemical`, `Missile`; `with` for the rest):

| property | meaning |
|---|---|
| `ImpactorMassKg`, `ImpactorSpeedMs`, `ImpactorDensityKgM3` | kinetic part (mass or speed 0 = none); density sets its radius |
| `ExplosiveYieldJ`, `Explosive` (`Chemical`/`Nuclear`) | explosive part (0 = none) |
| `BurstHeightM` / `BurstDepthM` | > 0 stand-off along the normal, 0 contact, < 0 (or depth > 0) buried. A missile's warhead: contact or buried only |
| `ChargeMassKg` | chemical stand-off: mass of the products (null = yield / TNT J/kg) |
| `SurfaceDirection`, `TravelDirection` | geometry, above |

Bad values throw `ArgumentOutOfRangeException` when the spec is built; an empty hit, a kinetic part without density, a
travel direction that does not enter the surface, or a stand-off missile throws `ArgumentException` in `Resolve`.

### How it is worked out

1. **Gravity:** point-mass, g = GM/r² and v_esc = √(2GM/r) at the hit point's distance r from the centre (shape and
   spin ignored).
2. **Kinetic crater and ejecta:** the point-source scaling of Housen & Holsapple (2011). The crater radius is the smaller
   of the gravity-regime radius R = H1 (m/ρ)^⅓ (ρ/δ)^((2+μ−6ν)/(3(2+μ))) (g a / U²)^(−μ/(2+μ)) and the strength-regime radius
   R = H2 (m/ρ)^⅓ (ρ/δ)^((1−3ν)/3) (Y/ρU²)^(−μ/2). U is the normal component of the speed. It is capped at the body's radius
   (`CraterLimitedByBody`). Ejecta leave from n1·a to n2·R at v(x) = C1 U [(x/a)(ρ/δ)^ν]^(−1/μ) (1 − x/n2R)^p, and the mass
   inside x is M(<x) = (3k m/4π)(ρ/δ)[(x/a)³ − n1³]. **Escaping** = what leaves faster than v_esc. **Re-accreted** = the rest.
3. **β:** β = 1 + p_ej / (m U_n). p_ej is the escaping ejecta's momentum, ∫ √(v² − v_esc²) sin(launch angle) dM. The momentum
   given to the body is m U (the impactor) + p_ej along −normal.
4. **Contact and buried bursts:** the coupled energy f E becomes an equivalent impactor at 5 km/s of the target's density,
   scaled like an impact. f is ½ at contact, rising linearly to 1 at the optimum scaled depth. The crater radius is scaled by
   the depth-of-burst curve G(λ), λ = d / W^⅓ (m kg^−⅓). Below the camouflet depth the burst is contained: there is no crater,
   and all the energy goes into the body.
5. **Nuclear stand-off:** a surface integral (48 × 96 cells) over the part of the ellipsoid seen from the burst. Each cell
   gets fluence E cos i / 4πd². The X-ray and neutron shares heat layers of 0.02 and 170 kg/m², and the layer (or the part of
   it the energy can vaporise at 1e7 J/kg) blows off. The impulse per area is √(2 η m_b e) with η = 0.3, into the surface.
   The blow-off all escapes. 1 % of the deposited energy reaches the interior as a shock (that is what is compared with
   Q*_D).
6. **Chemical stand-off:** the products (½ the energy, moving at √(2ηE/m_c)) that the body intercepts push it. β = 1, no crater.
7. **Integrity:** Q = coupled energy / body mass. Q*_D = Qs (R/1 cm)^a + B (ρ/1000)(R/1 cm)^b, the Benz & Asphaug (1999)
   form with their basalt 3 km/s values by default. Q*_S, the shattering threshold of a monolith, is the strength term. The
   mass lost is the larger of the escaping ejecta (+ blow-off) and the disruption law's share. That share is none below
   0.1 Q*_D, phased in linearly to ½ at Q*_D, and from Leinhardt & Stewart (2012) beyond, a power law past 1.8 Q*_D. The
   damaged volume is a hemisphere of 2 crater radii, at least twice the law's share, and all of the body once shattered or
   disrupted.
8. **Δv and spin:** Δv = momentum / (body − escaping mass). For a disrupted body that is the fragments' mean. The spin
   change is I⁻¹ (r × Δp), with the ellipsoid's principal moments.
9. **Missile:** the kinetic and explosive parts are added. Momenta, energies, ejecta and crater volumes add, so the crater
   radius is (R_k³ + R_e³)^⅓. β is the kinetic part's.

### Outputs (`AsteroidHitResult`)

| output | meaning |
|---|---|
| `Outcome` | `Intact` (no crater), `Cratered`, `Eroded` (the disruption law takes more than the ejecta), `Shattered` (monolith, Q ≥ Q*_S), `Disrupted` (Q ≥ Q*_D), `SuperCatastrophic` (Q ≥ 1.8 Q*_D) |
| `SpecificEnergyJPerKg`, `QStarDJPerKg`, `QStarShatterJPerKg`, `DisruptionRatio` | Q, Q*_D, Q*_S, Q/Q*_D |
| `LargestRemnantFraction` | 1 − mass lost / body mass |
| `DamagedVolumeFraction`, `Integrity` | share of the body fractured, and 1 − that |
| `CraterRadiusM`, `CraterDepthM`, `CraterRegime`, `CraterLimitedByBody` | crater (depth = 0.2 × diameter) |
| `EjectaMassKg`, `EscapingEjectaMassKg`, `ReaccretedMassKg`, `BlowOffMassKg`, `MassLostKg`, `RemainingMassKg` | mass budget |
| `Beta`, `EffectiveBeta` | β along the normal (kinetic part; NaN without one), and momentum along the flight path / m v |
| `MomentumKgMs`, `DeltaVMs`, `DeltaVMagnitudeMs`, `SpinChangeRadS` | deflection |
| `EscapeSpeedMs`, `SurfaceGravityMs2`, `HitPointM`, `SurfaceNormal`, `IncidenceDeg`, `ImpactorRadiusM`, `ScaledBurstDepth`, `StandoffDepositedEnergyJ` | details |
| `Warnings` | why the numbers may be outside the fitted ranges (slow impact, crater capped, disrupted). Never changes a number |

### Checks and example numbers

**DART on Dimorphos** (579.4 kg at 6.1445 km/s, 17° off the normal, on a 151 m, 2,400 kg/m³ granular body). The model
gives β = 1.8–2.3 and Δv = 1.4–1.8 mm/s for cohesion 0–100 Pa and impactor density 300–2,700 kg/m³. Escaping ejecta are
0.1–0.3 % of the body. The measured values are β ≈ 3.6 (2.2–4.9 over the density range; Cheng et al. 2023), Δv_T ≈ 2.7 mm/s
and an ejecta mass of about 0.3–0.5 %. So the default scaling is in the published band but at its low end. Raising
`EjectaLaunchAngleDeg` to 90 (no cone factor) gives about 2.5.

**A 300 m rubble pile** (150 m, 2,000 kg/m³, 40 % porosity, 100 Pa; 2.83e10 kg, v_esc 15.9 cm/s, Q*_D 119 J/kg):

| hit | outcome | Q/Q*_D | crater R | mass lost | Δv |
|---|---|---|---|---|---|
| 1 kt nuclear, 50 m stand-off | Intact | 0.002 | – | 7.8 t (blow-off) | 0.97 mm/s |
| 100 kt nuclear, 50 m stand-off | Eroded | 0.17 | – | 0.6 % | 62 mm/s |
| 1 Mt nuclear, 50 m stand-off | Disrupted | 1.68 | – | 84 % | 0.38 m/s |
| 1 Mt nuclear, 150 m stand-off | Eroded | 0.67 | – | 21 % | 0.22 m/s |
| 1 kt nuclear, contact | Eroded | 0.62 | 106 m | 18 % | 27 mm/s |
| 100 kt / 1 Mt nuclear, contact | SuperCatastrophic | 62 / 620 | capped | ~100 % | – |
| 500 kg at 6 km/s (β 2.0) | Cratered | 0.003 | 17 m | 3.9e6 kg | 0.21 mm/s |
| 10 t at 10 km/s (β 2.1) | Cratered | 0.15 | 56 m | 0.5 % | 7.6 mm/s |

## Scene 2: Earth impact slice

`PlanetImpactSim` was not reused for this. It is a fixed, ocean-covered Earth with blocks of 250 m and more, and takes
3–50 s, so it cannot resolve a 300 m body in milliseconds. The closed-form Collins et al. (2005) model behind the colony
assessment (`ImpactEffects`) already gives the crater and the ejecta law; `GroundImpact` wraps it with a caller target, the
crater layers and a profile.

```csharp
using DamageSim3D.Core.Bodies;
using DamageSim3D.Core.Planet;

double r = 150, rho = 3000;
var impactor = new ImpactorSpec(rho * 4.0 / 3 * Math.PI * r * r * r, r, 17_000, 45);     // heading, AirBurst, Rod work as usual
var target = GroundTargetSpec.EarthLike(2500) with { WaterDepthM = 0 };                   // or new GroundTargetSpec(ρ) { GravityMs2 = 3.7, ... }
GroundImpactResult g = GroundImpact.Resolve(impactor, target);
CraterProfilePoint[] profile = g.Profile(points: 177, maxRadiusM: 3 * g.FinalRadiusM);
var p = g.ProfileAt(1200);     // one radius
var fromColonies = GroundImpact.FromEffects(colonyContext.Effects, target);   // the same crater the colony model used
```

`GroundTargetSpec`: `DensityKgM3` (required), `GravityMs2` (9.81), `PlanetRadiusM` (6,371 km), `SimpleToComplexDiameterM`
(3,200 m; scales roughly as 1/g), `WaterDepthM` (0). `EarthLike(ρ)` keeps the Earth defaults. With the default target at
2,500 kg/m³ the crater is exactly the colony model's (tested).

How: the transient crater is Collins' D_tc = 1.161 (ρi/ρt)^⅓ L^0.78 v^0.44 g^−0.22 sin^⅓θ, from the remnant after any air
burst, × a rod's depth-of-burst factor. Its speed is first slowed by the water layer (Collins' water drag, see "Water layer" below). The depth is
D_tc / 2√2. The final crater is 1.25 D_tc (simple) or 1.17 D_tc^1.13 / D_c^0.13 (complex). Simple craters: rim
h = 0.07 D_tc⁴/D_fr³, breccia lens V = 0.032 D_fr³, thickness t = 2.8 V (d_tc + h)/(d_tc D_fr²), depth d_tc + h − t.
Complex: depth 0.4 D_fr^0.3 (km). Melt is V_m = 8.9e-12 E sin θ (energy at the rock), at most the transient crater's volume.
Ejecta follow t = A / r³ with A = D_tc⁴/112 (or the planet run's). The volume beyond R_tc is 2πA/R_tc, and the mass is
that × target density.

Outputs (`GroundImpactResult`): `TransientDiameterM/DepthM`, `FinalDiameterM/DepthM`, `IsComplex`, `RimHeightM`,
`FallbackThicknessM`, `MeltVolumeM3`, `MeltThicknessM`, `EjectaAmplitudeM4`, `EjectaVolumeM3`, `EjectaMassKg`,
`ContinuousBlanketRadiusM` (2 final radii), `EjectaOneMetre/TenCentimetre/OneCentimetre/OneMillimetreRadiusM` (NaN if not
reached outside the crater), `EjectaThicknessAt(r)`, `ProfileAt(r)` / `Profile(n, max)` (surface, ejecta, fallback, melt,
bedrock top; elevations relative to the original ground), `Effects` (blast, heat, shaking, radii), `Validity`,
`RockImpactSpeedMs`, `EnergyJ`/`EnergyMt`, and the water-layer outputs `WaterSurfaceSpeedMs`, `WaterTransientDiameterM/DepthM`,
`WaterCavityReachesSeaFloor`, `RimWaveAmplitudeM`, `RimWavePeakRadiusM`, `CollapseWaveAmplitudeM`, `CollapseWaveRadiusM`,
`RimWaveAmplitudeAt(r)` and `WaterSurfaceAt(r, rockSurface)` (below). With everything released in the air there is no crater: sizes are 0 and the
ranges NaN.

**300 m stony body (3,000 kg/m³) at 17 km/s, 45°, on 2,500 kg/m³ rock:** E = 1,465 Mt. Transient crater 4.14 km across
and 1.46 km deep; final crater 5.00 km across and 648 m deep (complex). Rim 164 m, fallback 65 m, melt 0.039 km³ (16 m at
the centre). Ejecta 7.9 km³ = 2.0e13 kg; the continuous blanket reaches 5.0 km; the deposit is 1 m / 10 cm / 1 cm / 1 mm
thick at 13.8 / 29.7 / 63.9 / 138 km. The fireball is 3.7 km. Vertical: 4.64 / 5.70 km.
### Water layer (fixed 17 Dec 2026)

**Drag.** Speed at the sea floor, Collins et al. (2005), "Effect of a water layer", eq. 65\*:

`v_floor = v_surface × exp(−3 ρw C_D dw / (2 ρi L sin θ))`

with ρw = 1,000 kg/m³, dw the water depth, L the impactor diameter, and **C_D = 0.877**, "the drag coefficient for a rigid
sphere of water in the supersonic regime" (Landau and Lifshitz 1959). Until 17 Dec 2026 the code used the atmospheric
C_D = 2 here, so the exponent was 2.28 times too large. (The paper says it integrates its eq. 7, which has 3/4 rather than
3/2; the printed 3/2 with 0.877 is what the online Earth Impact Effects Program gives: for a 1 km, 2,000 kg/m³ body at
20 km/s, 90°, into 4 km of water it reports a 3.4 km transient sea-floor crater, which needs about 1.4 km/s, and our
3.50 km matches; 3/4 would give about 5.4 km/s and a crater of about 6 km.)

**Transient crater in the water.** Collins et al. (2005): the crater scaling with 1.365 in place of 1.161, target density
= water (1,000 kg/m³), and the speed at the water surface:
`D_w = 1.365 (ρi/ρw)^⅓ L^0.78 v^0.44 g^−0.22 sin^⅓θ`, depth `d_w = D_w / 2√2`. If d_w ≥ the water depth the cavity reaches
the sea floor (`WaterCavityReachesSeaFloor`).

**Waves** (Earth Impact Effects Program tsunami notes, §2.3):
- Rim wave: largest amplitude `A_rw = min(D_w / 14.1, H)` at `R_rw = 3 D_w / 4`; beyond that `A_rw(r) = A_max R_rw / r`.
- Collapse wave, only if H > 2 L: largest amplitude `0.06 × min(d_w, H)` at `5 D_w / 2` (0 and NaN otherwise).

New `GroundImpactOptions`: `WaterDragCoefficient` 0.877, `WaterCraterCoefficient` 1.365, `WaterDensityKgM3` 1,000,
`RimWaveDiameterDivisor` 14.1, `RimWavePeakDiameters` 0.75, `CollapseWaveDepthDiameters` 2, `CollapseWaveAmplitudeFactor` 0.06
(all from the sources above). `GroundImpact.FromEffects` adds the water crater and waves too, but leaves the effects'
crater and `RockImpactSpeedMs` as given, as before.

**1 km rubble pile (2,000 kg/m³) at 20 km/s into 4 km of sea, rock 2,500 kg/m³:**

| | 45°, before | 45°, after | 90°, before | 90°, after |
|---|---|---|---|---|
| Speed at the sea floor | 4 m/s | 484 m/s | 50 m/s | 1,440 m/s |
| Rock transient crater | 0.24 km | 1.93 km | 0.80 km | 3.50 km |
| Rock final crater | – | 2.41 km | – | 4.14 km |
| Water crater across / deep | not computed | 15.8 km / 5.6 km | not computed | 17.8 km / 6.3 km |
| Rim wave (largest) | not computed | 1,123 m | not computed | 1,261 m |

At 1,800 / 1,900 / 2,100 kg/m³ the sea-floor speed is 1,075 / 1,254 / 1,632 m/s at 90° and 320 / 398 / 578 m/s at 45°.
The body does not keep most of its speed: 4 km of water is 4 body diameters, and Collins' drag (which the paper says agrees
with Wünnemann and Lange's deep-sea simulations) leaves about 7 % at 90°. What was wrong was the extra factor, and that no
water crater or wave was reported or drawn.

## Scene 3: the colony impact cross-section (for show)

```csharp
var section = ImpactCrossSection.Build(g, new CrossSectionOptions { Columns = 177, Rows = 347 });
// or straight from a colony assessment:
var section2 = ImpactCrossSection.ForColonyContext(colonyContext, GroundTargetSpec.EarthLike(2500));
for (int row = 0; row < section.Rows; row++)
    for (int col = 0; col < section.Columns; col++)
        Draw(col, row, section.At(col, row));      // SectionCell: Air, Fireball, Blast, Water, Ejecta, Fallback, Melt, Fractured, Bedrock
```

The grid's row 0 is at the top. x runs from `XMinM` to `XMaxM` (+x = `BearingDeg`, downrange by default when there is a
heading) and z from `ZMaxM` down to `ZMinM`; z = 0 is the original ground. Cells need not be square. Also given:
`SurfaceM[column]`, the fireball centre and radius (an air burst's sits at its height over ground zero, up-range), and the
ground reach of `BlastLevelPa` (default 24 kPa) towards +x and −x, stretched downrange by a heading. The air within that
reach is drawn as a `Blast` dome. Options: `Columns`, `Rows`, `HalfWidthM`, `HeightAboveM`, `DepthBelowM` (NaN = chosen
from the crater and fireball), `BlastLevelPa` (0/NaN = no dome), `ShowFireball`, `BearingDeg`. The fractured zone reaches one
transient depth under the floor. With water, the transient water cavity and its rim wave are drawn by default
(`CrossSectionOptions.ShowTransientWaterCavity`, default true; false gives the earlier flat, refilled water). Inside the
water crater the water surface is drawn as a paraboloid bowl from the cavity floor (or the rock surface, if the cavity
reaches the sea floor) up to the rim; outside, the still level plus the rim wave (drawn shapes, "verify"). The default
frame widens to 2 × the rim-wave peak distance and rises to 1.1 × the wave top. `WaterSurfaceM[column]` gives the top of
the water per column. It is a picture: the colony damage model does
the damage.

## Constants ("verify" = this project's choice or a value not checked against a source)

On 17 Dec 2026 the literature values were checked against the papers: Housen & Holsapple (2011)
Table 3 (public copy of the paper), Benz & Asphaug (1999) Table 3 (arXiv:astro-ph/9907117),
Leinhardt & Stewart (2012) eqs. 5 and 44 (arXiv:1106.6084), Collins et al. (2005), and LLNL
reports on nuclear stand-off deflection. Checked values cite their source; "verify" stays on
anything that is this project's choice or could not be checked.

`AsteroidHitOptions` (scene 1):

| option | default | flag |
|---|---|---|
| `Disruption` (Q*_D law) | Benz & Asphaug 1999 basalt 3 km/s: 3.5e3 J/kg, −0.38, 3e-5 J/kg, 1.36 | checked: Table 3 gives Q0 3.5e7 erg/g, B 0.3 erg cm³/g², a −0.38, b 1.36 (1 erg/g = 1e-4 J/kg) |
| `SuperCatastrophicRatio`, `SuperCatastrophicExponent` | 1.8, −1.5 (Leinhardt & Stewart 2012) | checked: eqs. 5 and 44, and §4.1 (onset where M_lr < 0.1 M_tot, Q/Q* > 1.8) |
| `ErosionOnsetRatio` | 0.1 | verify (this project) |
| `EjectaLaunchAngleDeg`, `UseSpeedAtInfinity` | 45°, true | 45° checked (Housen & Holsapple 2011 assume a 45° launch angle); speed at infinity is this project's choice (verify) |
| `CraterDepthToDiameter`, `CraterCapRadiusFraction`, `DamageZoneRadiusFactor` | 0.2, 1, 2 | verify |
| `ExplosionEquivalentSpeedMs` | 5,000 m/s | verify |
| `ChemicalContactCoupling`, `NuclearContactCoupling` | 0.5, 0.5 | verify |
| `OptimumScaledDepth`, `DepthOfBurstMaxCraterFactor`, `CamoufletScaledDepth` | 0.8, 2.0, 2.4 (as `ImpactEffectOptions`) | verify |
| `XRayFraction`, `NeutronFraction` | 0.7, 0.1 | X-rays 0.7 checked (Santistevan et al. 2026, PSJ 7, 196, citing Glasstone & Dolan 1977: about 70–80 %); neutrons 0.1 verify |
| `XRayDepositionKgM2`, `NeutronDepositionKgM2` | 0.02, 170 kg/m² | neutrons 170 checked (17 g/cm² penetration depth, Dearborn & Bruck Syal 2011, LLNL-PROC-485160; was 300); X-rays 0.02 verify |
| `BlowOffEnergyJPerKg`, `BlowOffEfficiency` | 1e7 J/kg, 0.3 | verify |
| `StandoffBulkCoupling` | 0.01 | verify (this project; drives stand-off Q) |
| `ChemicalProductEfficiency` | 0.5 | verify |
| `MinCraterScalingSpeedMs` | 1,000 m/s | verify |
| `TntJoulesPerKg`, `GravitationalConstant` | 4.184e6, 6.674e-11 | |

`EjectaScaling` sets (Housen & Holsapple 2011 Table 3, checked), μ / ν / k / C1 / H1 / H2 / n1 / n2 (gravity) / n2,S / p.
Table 3 gives n2 separately for the gravity regime (n2,G) and the strength regime (n2,S); `N2` is n2,G and the optional
`N2Strength` is n2,S (NaN = use `N2` in both regimes, which is how caller sets made before this option behave).

| set | curve in Table 3 | μ | ν | k | C1 | H1 | H2 | n1 | n2 (gravity) | `N2Strength` | p |
|---|---|---|---|---|---|---|---|---|---|---|---|
| `NonPorous` (porosity < 0.2) | C2, rock, ≈ 0 % | 0.55 | 0.4 | 0.3 | 1.5 | 0.68 (borrowed from C1, water) | 1.1 | 1.2 | 1.5 | 1 | 0.5 |
| `Granular` (to 0.45) | C4, C5, sand, 35 ± 5 % | 0.41 | 0.4 | 0.3 | 0.55 | 0.59 | 0.4 (borrowed from C7, sand/fly ash) | 1.2 | 1.3 | not set (1.3 used) | 0.3 |
| `HighlyPorous` | C8, perlite/sand, 60 % | 0.35 | 0.4 | 0.32 | 0.6 | 0.59 (borrowed from sand) | 0.81 | 1.2 | 1.3 (borrowed from sand) | 1 | 0.2 |

All cases in Table 3 use ν = 0.4 and n1 = 1.2. Changed on 17 Dec 2026: `NonPorous` n2 1.3 -> 1.5 in the gravity regime and
1 in the strength regime; `HighlyPorous` n2 1.3 -> 1 in the strength regime. Borrowed values stay "verify". The porosity
band edges 0.2 / 0.45 are this project's choice (verify).

`GroundImpactOptions` (scene 2): Collins' 1.25, 1.17/1.13, 0.07, 0.032, 2.8, 0.4/0.3 (Earth fit) and 8.9e-12 (rock). This
project's: `FloorRadiusFraction` 0.5, `ComplexFallbackDepthFraction` 0.1, `ContinuousBlanketRadii` 2 and
`FractureDepthFactor` 1 (`FloorRadiusFraction`, `ComplexFallbackDepthFraction` and `FractureDepthFactor` stay verify, drawing only). `ContinuousBlanketRadii` 2 is checked: Collins et al. (2005) take
ranges under two crater radii as the continuous ejecta blanket, citing Melosh (1989, p. 90). The complex depth
0.4 D^0.3 km, D_c 3.2 km on Earth and melt 8.9e-12 E sin θ are Collins et al. (2005). `EffectOptions` passes through to `ImpactEffects`.

## Limits

- Scene 1 is a point-source model. The crater and ejecta laws are lab fits; a crater the size of the body is capped and
  flagged, and Q/Q*_D then decides. The stand-off coupling to the interior (1 %) is a knob, not a result. Gravity is a
  point mass (no spin or shape terms, no binary primary). Δv after disruption is the fragments' mean, not the largest
  remnant's.
- Scene 2 has no atmosphere entry unless the caller sets an air burst (`AtmosphericEntry.Collins` can suggest one). The
  water layer slows the body and gives the water crater and waves (since 17 Dec 2026), but the sea-floor crater is still
  treated as an ordinary crater in rock. Craters are circular. The complex-crater depth fit is the
  Earth's.
- Scene 3 is a picture: shapes are drawn from the profile and are not simulated.
