# Hypervelocity impacts and Whipple shields

Below about 3 km/s a kinetic round that perforates a thin plate keeps going more or less intact. Well above that speed the
impact shock breaks it into a spreading cloud of fragments, then droplets, then partly vapour. A second plate some distance
behind (the rear wall of a **Whipple shield**) is hit by a wide, thin spray instead of one slug. That is why a 1.6 mm bumper
and a 3.2 mm rear wall 10 cm apart stop aluminium spheres about three times the diameter that a single 4.8 mm plate stops.

The classic solver had no such effect: spaced plates acted like their summed thickness. This document describes the
hypervelocity model added to `BallisticSolver3D`, how it was checked against NASA's ballistic limit equations, and what it does
not do.

Code: `src/DamageSim3D.Core/Ballistics/HypervelocityModel.cs` (physics), `BallisticSolver3D.cs` (`SolveDebrisCloud`,
`TraceCloudRay`), `WhippleBle.cs` (the NASA equations, used only by tests), `Model/PlateTargets.cs` (plate-stack targets).
Tests: `tests/DamageSim3D.Tests/HypervelocityTests.cs`, `LegacyRegressionTests.cs`.

## Design in brief

- **Where it hooks in.** Only in the kinetic (AP/APHE) perforation branch. When a round perforates a plate, the solver asks
  `HypervelocityModel.Breakup` how much of it breaks up. A fraction `F` of the projectile becomes a **debris cloud**. The rest
  continues as the classic slug, with its mass and length cut by `1 − F`. At `F ≈ 1` nothing is left to continue.
- **Blend.** Breakup is scaled by a smoothstep weight `w` of the *normal* impact speed `V_n = V·cos θ`: `w = 0` at 2.5 km/s and
  `w = 1` at 3.5 km/s. At `w = 0` the model is skipped entirely: no extra RNG draws, no extra events. Results below 2.5 km/s
  are bit-identical to the old solver. A golden SHA-256 of 480 low-speed shots across all presets, taken before this work,
  proves it (`LegacyRegressionTests`).
- **The cloud.** It forms at the perforated plate, along the projectile's path. It gets a cone half-angle, mass, mean and
  max speed, kinetic energy, melt fraction, largest fragment and solid-fragment count. 8–32 representative tracks are traced
  through the ship; they damage modules and lose energy in them. Then the whole cloud attacks **the first plate on its axis**
  (the rear wall). The plate tears if either:
  1. **Spread loading:** the cloud's energy reaching it (normal component) exceeds the plate's rupture energy over the loaded
     area. This is the melt/vapour mechanism.
  2. **Largest fragment:** the biggest solid fragment would crater through it on its own. This is the shatter mechanism.

  A torn plate passes on a weaker, wider **residual cloud**. Up to 3 cloud stages are traced.
- **Replay.** Each cloud is a `DebrisCloudRecord` in `HitReplay3D.DebrisClouds`, plus an `EventKind.DebrisCloud` event.
  Its tracks are `SegmentKind.DebrisCloud` segments, which the X-ray viewer draws in violet. The cloud's verdict on the next
  plate is an ordinary `Perforation` / `Exit` / `NonPenetration` event, so existing consumers keep working.
- **Switch.** `BallisticSolver3D.HypervelocityBreakup` (default `true`). Set it to `false` to get the classic intact slug at
  every speed.

## Regimes

| Regime | Al on Al, normal speed | What the projectile does | Model mechanism that limits the shield |
|---|---|---|---|
| Ballistic | below ~3 km/s | stays largely intact, deforms | classic slug penetration (De Marre / hydrodynamic cap) |
| Shatter | ~3 to ~6.5 km/s | breaks into solid fragments that get smaller with speed | largest fragment cratering the rear wall |
| Melt (and vapour) | above ~6.5 km/s | mostly molten droplets, partly vapour at the top end | spread cloud energy tearing the rear wall |

The NASA equations put the boundaries at 3 and 7 km/s. In the model the regime comes from the blend weight (`Ballistic`
while `w < 0.5`, which is 3 km/s) and from the computed melt fraction (`Melt` once it reaches 0.5). The melt fraction depends
on shock pressure, so a steel or tungsten projectile, or a steel bumper, moves the boundaries.

## Formulas used

Symbols: `d` projectile diameter, `L` projectile length (a sphere is treated as a cylinder of the same volume, `L = 2d/3`),
`m_p` projectile mass, `ρ_p` / `ρ_t` projectile / plate density, `t` plate thickness, `t_los = t / cos θ`, `V` impact speed,
`V_n = V cos θ`, `v_r` classic residual speed after the plate.

### 1. Shock state (planar impedance match)

Each material has a linear Hugoniot `U_s = C0 + S·u_p`. The solver finds the target particle velocity `u_t` with
`ρ_t (C0_t + S_t u_t) u_t = ρ_p (C0_p + S_p (V_n − u_t)) (V_n − u_t)` by bisection. Peak pressure is
`P = ρ_t (C0_t + S_t u_t) u_t`, and the particle velocity jump in the projectile is `u_p = V_n − u_t`.
Al on Al at 7 km/s: `u_p = 3.5 km/s`, `P ≈ 95 GPa`.

### 2. How much breaks up

- Bumper areal-density ratio: `a = ρ_t t_los / (c_b ρ_p d)`, with `c_b = 0.25`. This is Christiansen's "adequate bumper"
  ratio for S/d < 30.
- Length shattered by the shock: `L_s = min(a · 2d/3, 1.0·d)`. A sphere is fully shattered at `a = 1`. Lateral release waves
  stop the shock shattering more than about one calibre of a long rod.
- Length eroded by the plate (hydrodynamic): `L_e = t_los √(ρ_t/ρ_p)`.
- Fragmented fraction: `F = w · clamp(max(L_s, L_e) / L, 0, 1)`.

The result: a thin bumper (t/d ≈ 0.05) leaves most of a sphere as a large residual slug, and t/d ≥ 0.25 shatters all of it. A
long tungsten rod through a thick belt loses only its front and eroded part. The 25 mm, L/D 3 railgun slug sheds 41% on the
Xerxes' 45 mm stainless belt.

### 3. Melt fraction and fragment size

- `f_m = smoothstep(P_melt_onset, P_melt_complete, P)`, using the projectile material's thresholds (table below).
- Largest fragment / `d`: `φ = min(1, P_onset / P) · (1 − f_m)^(1/3)`, blended towards 1 by `w`. `P_onset` is the
  same-material shock pressure at 2.5 km/s, where the blend starts, so fragments are projectile-sized at onset and shrink as
  `1/P`. Molten mass leaves no solid fragments.
- Solid fragment count: `N = F (1 − f_m) / (0.4 φ)³`, using a mean fragment diameter of 0.4 × the largest.

### 4. Cloud mass, speed, energy, shape

- The projectile debris `F m_p` sweeps a plug of plate ahead of it, of diameter `d`: `m_plug = w ρ_t t_los π d²/4`. The
  collision is perfectly inelastic, so momentum is conserved and the rest of the energy becomes heat:
  `v_mean = F m_p v_r / (F m_p + m_plug)`, `E = (F m_p v_r)² / (2 (F m_p + m_plug))`.
- Leading-edge speed: `v_max = max(v_mean, 0.95 v_r)`.
- Radial expansion speed `v_rad = 0.6 · u_p · (1 + 0.5 f_m)`. Cone half-angle `θ_c = atan(v_rad / v_mean)`, clamped to
  5–60°. This gives Al on Al ≈ 26° at 5 km/s and ≈ 32° at 7 km/s.
- Bumper hole (breach record only): `D_h = d (1 + 2 (t_los/d)^(1/3) (V_n/C)^(2/3))`, blended from the classic 1.2 d. This is
  an engineering estimate, not a cited fit; it gives D_h/d ≈ 2.6 for Al on Al at 7 km/s with t/d = 0.25.

### 5. Cloud against the next plate

`S` is the stand-off along the cloud axis, `cos θ_w` the incidence on that plate, and `σ_y` its yield stress.

- Loaded radius: `R = S tan θ_c + d/2`.
- **Spread loading:** the plate tears when `E_n ≥ K σ_y t² R`. Here `E_n = E_reached cos² θ_w`, and `E_reached` is the energy
  of the tracks that reached a plate without being absorbed in modules. `K σ t² R` has the form of plastic-hinge bending work
  around a loaded patch of radius R. It reproduces the `t_w^(2/3) S^(1/3) σ^(1/3) V^(-2/3)` scaling of Christiansen's
  hypervelocity equation. The single calibrated constant **K = 26** absorbs the coupling efficiency (only a few % of cloud
  energy goes into tearing the plate).
- **Largest fragment:** the plate is perforated when `t ≤ 1.8 · P∞`, using the Cour-Palais / Christiansen single-plate crater
  depth `P∞ = 5.24 d_f^(19/18) H^(-1/4) (ρ_f/ρ_t)^(1/2) (v_mean cos θ_w / C)^(2/3)`. Units are cgs; `H` is Brinell hardness
  and `C` is the bar sound speed √(E/ρ) of the plate.
- **Residual cloud** if torn: energy `E_n − K σ t² R`, or for a fragment-only perforation `0.25 E (1 − t/(1.8 P∞))`. Its
  half-angle grows by 10° and its largest fragment shrinks by 30%. It starts again at the torn plate.

### Material table (`HypervelocityMaterials`)

| Material | ρ kg/m³ | C0 km/s | S | σ_y MPa | Brinell | C (bar) km/s | melt onset / complete GPa |
|---|---|---|---|---|---|---|---|
| Aluminium (6061-T6; target and projectile) | 2700 | 5.35 | 1.34 | 276 | 95 | 5.06 | 65 / 90 |
| RHA | 7850 | 4.57 | 1.49 | 950 | 300 | 5.05 | 200 / 280 |
| Stainless steel | 8000 | 4.58 | 1.49 | 450 | 200 | 4.91 | 200 / 280 |
| Structural steel | 7850 | 4.57 | 1.49 | 250 | 120 | 5.05 | 200 / 280 |
| Titanium 6Al-4V | 4500 | 5.0 | 1.1 | 880 | 334 | 5.03 | 120 / 180 |
| Composite (notional) | 3200 | 4.0 | 1.5 | 600 | 300 | 4.5 | 60 / 100 |
| Steel projectile | 7850 | 4.57 | 1.49 | 1200 | 400 | 5.05 | 200 / 280 |
| Tungsten heavy alloy projectile | 17500 | 4.03 | 1.24 | 1000 | 350 | 4.0 | 400 / 550 |

Reliability of these values varies:

- The aluminium Hugoniot and strength numbers are standard handbook values.
- The aluminium melt pressures (incipient ~65 GPa, complete ~90 GPa on release) are approximate literature values.
- The steel, titanium and tungsten melt pressures are rough estimates. Only the aluminium values are validated.
- "Composite" has no single real counterpart and its row is notional.

`ProjectileMaterial.Aluminium` was added: density 2700 kg/m³, De Marre K = 3000 (a game estimate for a soft, light
penetrator) and shatter velocity 700 m/s. The existing `ArmourMaterial.Aluminium` keeps its RHA factor 0.33 and density
2700. Its hypervelocity properties are those of 6061-T6.

### Calibration constants (`HypervelocityModel`)

| Constant | Value | Origin |
|---|---|---|
| `BlendStartKmS`, `BlendEndKmS` | 2.5, 3.5 | brief: smooth transition around the 3 km/s ballistic/shatter boundary |
| `FullFragmentationRatio` c_b | 0.25 | Christiansen's adequate-bumper ratio |
| `MaxShockedLengthCalibres` | 1.0 | lateral-release argument; affects long rods only |
| `FragmentationOnsetKmS` | 2.5 | defines P_onset; tied to the blend start, not fitted |
| `RadialExpansionFactor` | 0.6 | chosen for half-angles of ~25–35° |
| `MeltExpansionBoost` | 0.5 | molten/vapour debris spreads faster |
| `RuptureEnergyFactor` K | 26 | **fitted once**, by hand, to the BLE at 7 km/s for the standard shield |
| `PerforationFactor` | 1.8 | NASA single-wall perforation convention |
| `MeanFragmentRatio` | 0.4 | fragment-count estimate only |
| `HoleFactor` | 2.0 | bumper hole size, breach record only |

K is the only constant fitted to the validation data, and only at one point. The other speeds in the table below are
predictions of the model.

## Validation against the Christiansen ballistic limit equations

`WhippleBle` implements the NASA Whipple shield equations for an aluminium bumper and rear wall. The three regimes are
ballistic (V_n ≤ 3 km/s), shatter (linear interpolation between 3 and 7 km/s) and hypervelocity (V_n ≥ 7 km/s). The full
formulas are in the XML comments. Sources: E. L. Christiansen, "Design and performance equations for advanced
meteoroid and debris shields", *Int. J. Impact Engineering* 14 (1993); E. L. Christiansen, *Meteoroid/Debris Shielding*,
NASA TP-2003-210788 (2003).

Standard shield: 1.6 mm Al bumper, 10 cm gap, 3.2 mm Al 6061-T6 rear wall (σ = 276 MPa = 40 ksi). Projectiles are
aluminium spheres (ρ = 2.7 g/cm³), at normal incidence unless stated. For each speed the sim's critical diameter is the
smallest sphere that perforates the rear wall, found by bisection over diameter (30 steps, seed 1). Any perforation counts:
slug, fragment or cloud.

| V (km/s) | BLE regime | BLE d_c (mm) | Sim d_c (mm) | Error | Test tolerance |
|---|---|---|---|---|---|
| 3.0 | ballistic/shatter edge | 2.53 | 2.82 | +11% | report only (ratio 0.3–3) |
| 4.0 | shatter | 3.34 | 3.55 | +6.4% | ±30% |
| 5.0 | shatter | 4.14 | 4.02 | −2.9% | ±30% |
| 6.0 | shatter | 4.95 | 5.19 | +4.8% | ±30% |
| **7.0** | hypervelocity | **5.76** | **5.85** | **+1.6%** | **±20%** (calibration point for K) |
| 8.0 | hypervelocity | 5.27 | 5.42 | +2.9% | ±30% |
| 10.0 | hypervelocity | 4.54 | 4.79 | +5.4% | ±30% |
| 7.0 at 45° | hypervelocity | 4.61 | 4.28 | −7% | report only (ratio 0.3–3) |

The tolerances are looser than the errors achieved, to leave room for future model changes. No test tolerance was loosened
to make a test pass.

**Same metal as one solid plate.** At 7 km/s a single 4.8 mm aluminium plate (the bumper and rear wall added together) is
perforated by spheres of 1.74 mm and up. The Whipple holds up to 5.85 mm: 3.4× the diameter and about 38× the mass. A 4 mm
sphere at 7 km/s holes the solid plate but is stopped by the Whipple (test
`Whipple_StopsWhatPerforatesTheSameMetalAsOneSolidPlate`). For comparison, the NASA single-wall equation for 4.8 mm of
6061-T6 gives about 1.4 mm.

Example clouds on the standard shield (seed 1):

| Shot | Regime | P (GPa) | Half-angle | Cloud mass (proj.) | Largest fragment | Mean / max speed | Outcome on rear wall |
|---|---|---|---|---|---|---|---|
| 4.0 mm @ 5 km/s | Shatter | 59 | 26° | 0.145 g (0.090 g) | 1.61 mm, 237 solid fragments | 3.09 / 4.70 km/s | stopped (fragment limit 3.18 mm < 3.2 mm) |
| 5.8 mm @ 7 km/s | Melt | 95 | 32° | 0.390 g (0.276 g) | none (molten) | 4.94 / 6.63 km/s | stopped (4751 J vs 4902 J to tear) |
| 4.8 mm @ 10 km/s | Melt | 163 | 34° | 0.235 g (0.156 g) | none (molten) | 6.65 / 9.48 km/s | torn (5191 J vs 5146 J) |

On a ship, the railgun preset (25 mm tungsten, 6 km/s) fired broadside into the Xerxes behaves as follows:

- It sheds 41% of its mass on the 45 mm stainless belt as a 0.47 kg, 3.2 MJ shatter-regime cloud with a 21° half-angle.
- The cloud's tracks hit modules on the way across.
- The cloud is stopped by the far belt 9.5 m away: 2.6 MJ reached it against 87 MJ needed to tear it.
- The eroded residual slug still exits the far side.

## What is modelled and what is not

Modelled:

- Shock pressure from real Hugoniots (projectile and plate materials both matter).
- Fragmentation depends on bumper areal density, on projectile shape (sphere or long rod) and on speed.
- Melt fraction from shock pressure.
- Momentum and energy are lost to the swept bumper plug.
- The cloud spreads with stand-off, so a wider gap gives a lower areal load.
- Two independent rear-wall failure modes, spread loading and largest-fragment cratering.
- Residual clouds behind a torn plate.
- Module damage from cloud tracks.
- Breach records for the gas/fire simulation.
- Deterministic: same seed, same bytes.

Not modelled:

- **No hydrocode.** There is no continuum mechanics, real equation of state, or wave propagation through the projectile; the
  shock state is a 1D planar impedance match.
- **No real vapour or plasma physics**, and no thermal effects. Melting only changes fragment size and spread. Hot debris does
  not ignite anything: `SegmentKind.DebrisCloud` breaches are not ignition sources in the gas/fire simulation.
- **Oblique impacts** use the normal speed for the blend and shock, line-of-sight thickness for the areal density, and
  cos² of incidence on the rear wall. The real split into an in-line and a normal debris cloud is not modelled. A single 45°
  point came out 7% below the BLE; that is all the checking oblique impacts have had.
- The cloud is resolved against **one plate on its axis**. Tracks that hit other plates only count as energy delivered. A
  cloud hitting the edge of a plate or a corner is treated as if the plate were large.
- Stuffed Whipples, multi-shock shields, honeycomb, MLI and non-aluminium bumpers are **not validated**. The model will run
  them, but only all-aluminium Whipples have been compared with data.
- The perforation of the bumper itself is still decided by the classic penetration model (De Marre with the hydrodynamic
  cap). For aluminium spheres at 7 km/s that gives a single-plate limit about 20% above the NASA single-wall equation.
- Detached spall from the rear wall (which the BLE counts as failure) is not separated from perforation.
- An APHE round that is completely broken up disperses its filler and does not burst.
- No cloud forms behind a hull exit plate, because there is nothing behind it to load.
