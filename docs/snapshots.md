# Damage-state snapshots

A `DamageSession` can be saved as a compact binary snapshot and loaded back exactly. The snapshot is the source of truth
for a damaged ship: there is no need to keep a log of hits and steps and replay it on load.

```csharp
byte[] data = session.SaveSnapshot();                       // or SaveSnapshot(new SnapshotOptions { IncludeGasEvents = true })

// Later: rebuild the model from the ShipSpec as usual, then
var ship = ShipLayout3DBuilder.Build(spec);
if (!DamageSession.TryLoadSnapshot(ship, data, config, out var loaded, out string why))
    Log($"cannot restore damage: {why}");                    // never throws on bad data

// or into an existing session of the same ship and config (left unchanged on failure):
bool ok = session.TryLoadSnapshot(data, out why);

// header facts without loading:
DamageSnapshot.TryReadInfo(data, out SnapshotInfo info, out why);   // version, fingerprints, LastUpdatedS, size
```

## Guarantees

- **Exact round trip.** Loading a snapshot gives a session whose state is bit-identical to the one saved: saving it again
  gives the same bytes, and the original and the loaded copy continue identically: same fixed steps, same elapsed-time
  catch-ups, same further hits. The tests check this on every preset mid-fire (fine blocks, plumes, routing caches),
  mid-smoulder (fire-rate sampling window half full), settled, classic (non-adaptive) and untouched.
- **Size does not grow with the number of hits.** It depends on how much of the ship is damaged or active: changed blocks,
  live fine blocks (capped at 4000), holes (nearby holes merge), module HP and per-plate hit counters. Hitting the same
  spot again leaves the size unchanged. See [catchup-benchmark.txt](catchup-benchmark.txt) for sizes after 1–1000 hits.
- **Model identity.** The snapshot stores a 64-bit fingerprint of the built `ShipModel` (spec name and dimensions,
  every plate's corners, kind, zone, material and thickness, every module's id, category, mass, HP, box and compartment,
  bulkhead stations, hull vertices). Loading into a different model is refused. The model itself is not stored: the caller
  rebuilds it from the `ShipSpec`.
- **Config identity.** A fingerprint of every public field of `GasFireConfig` is stored too. A snapshot with gas / fire
  state only loads into a session with the same config, because the state is only meaningful under the same tuning.
- **Clear failures.** `TryLoadSnapshot` returns `false` and a reason for: bad magic, a newer or unknown format version,
  unknown flags, length mismatch, checksum mismatch (corruption), a truncated or malformed body, and a different ship or
  config. It does not throw on bad input.

## Format (version 1)

All values are little-endian.

| Offset | Type | Field |
|---|---|---|
| 0 | 4 bytes | magic `DS3S` |
| 4 | u16 | format version (`DamageSnapshot.FormatVersion`, now 1) |
| 6 | u16 | flags: 1 = gas / fire state present (adaptive session), 2 = gas event log present, 4 = body is deflate-compressed |
| 8 | u64 | model fingerprint (`DamageSnapshot.ModelFingerprint`) |
| 16 | u64 | gas config fingerprint (`DamageSnapshot.ConfigFingerprint`) |
| 24 | f64 | `LastUpdatedS`: the game time the state is current to |
| 32 | u32 | raw body length |
| 36 | u32 | stored body length |
| 40 | u64 | FNV-1a 64 of the stored body |
| 48 | … | body (raw deflate when flag 4 is set; it is set whenever compression makes the body smaller) |

The body uses zig-zag varints for integers and masses, and raw IEEE floats and doubles for everything that must be exact:

1. **Clock:** `ClockOriginS` (game time of gas tick 0).
2. **Damage state:** module HP (float each); MaxHP only if changed from the model; the `OnFire`, `Leaking` and
   `Detonated` flags as bit sets; per-plate hit counters, stored sparsely (only plates that were hit); `ShotsFired`.
3. **Gas / fire state** (adaptive sessions only):
   - **Clock:** time and tick.
   - **Counters:** the exact mass ledger, plus the step counters the physics depends on (`Stats.Steps` sets the merge
     cadence) and the statistics counters.
   - **Ignition bookkeeping.**
   - **Per-module flags:** burning, and opened by destruction.
   - **Fire-rate sampling window:** ticks, per-module damage, per-patch burned fuel and O₂, and block O₂ at the start.
   - **Blocks:** every coarse block that differs from a freshly built ship: its remainder (O₂, inert, fuel,
     temperature) and its cached pressure / volume aggregates. A block equal to the fresh one is one zero byte.
   - **Fine patches:** cell by cell (grid key, O₂, inert, fuel, temperature, speed, static pressure, burning, burn
     rate, ignition kernel, adjacent module, exposed faces). Neighbour links and the lookup table are rebuilt.
   - **Holes:** kind, the two blocks, position, normal, opening time, area, active flag, flows, the plume-retired
     flag, the two routing caches, and the vent plume cell by cell. A routing cache's BFS layering is rebuilt from its
     saved root and mouth.
   - **Event log:** only with `IncludeGasEvents`.

### What is not included

- **The ship model**, which is rebuilt from the `ShipSpec`, and the gas config, which is supplied by the caller. Both
  are fingerprinted.
- **Recent hits** (`DamageSession.RecentHits`). This is a bounded ring buffer of `HitReplay3D`s for animation only:
  default 16, configurable, 0 = off. It is not part of the damage state, so it is excluded: a few kilobytes per hit
  of segments and events would make the snapshot grow with every hit. After a load the buffer is empty.
- **The gas / fire event log**, unless `IncludeGasEvents` is set. It is display-only, at most 512 entries with text
  notes, and the physics never reads it. Without it the loaded session continues identically, but starts with an empty
  event log.
- **Wall-clock statistics**, the step timings. Derived statistics are recomputed on load.
- **Solver RNG state.** None is needed: the ballistic solver seeds its RNG from each `ShotRequest`, and the gas / fire
  simulation uses no RNG.

## Placed ships and phase 7 state

A ship with contents blocks or burnable structure ([placed-ship.md](placed-ship.md)) stores the following after the damage
state, still in format version 1:

- each block's kg left;
- each block's breach flag;
- each module's burnable kg left;
- each module's metal-fire flag.

The model fingerprint covers the placed-ship data, so the section is present exactly for ships that have that data. Other
ships' blobs are byte-identical to before.

## Versioning

- Readers accept every format version up to their own `FormatVersion` and refuse newer ones with a reason.
- A future version that changes the body must bump `FormatVersion` and keep a reader for the older layouts.
- Unknown flag bits are refused, so a newer writer's optional sections cannot be silently ignored.
