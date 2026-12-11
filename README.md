# TLDDejank

A targeted bug-fix, stability, and zero-allocation CPU/GC optimization mod for **The Long Drive (Beta + BepInEx 5)**, compatible with both single-player and **TLD-RevaMP** multiplayer.

## What It Fixes (45+ Verified Harmony Patches)

- **Block A — Always-Active Netcode & Serialization Safety**: Fixes `DataByteConverterScript.GetBytes` Vector2Int serialization bug, guards null/invalid network payloads, and prevents silent disconnects/desyncs.
- **Block B — Vanilla Multiplayer & Voice/Chat Stability**: Prevents crash-prone vanilla multiplayer edge cases and redundant allocations.
- **Block C — Vehicle, Physics, Gameplay, Memory & GC Fixes**:
  - Fixes `carscript.DamageStuff` null-reference on blood effects, `carscript.AutoShift` speed-squared comparison bug, `enginescript.Upd` frame-rate-dependent rotation, `napszakvaltakozas.FixedUpdate` weather temperature typo (`0.7f` → `9f`), `radioscript.Update` material assignment spam, `metalDetectorScript.Scan` discarded `OrderBy` allocations, `explosionscript.Explode` doubled `explosionForce`, radiator fan hysteresis, and high-velocity tiny-mass throw spikes.
  - Adds console ring-buffer bounds and zero-allocation raycast/sorting helpers.
- **Block D — TLD-RevaMP Netcode Micro-Optimizations (soft dependency)**:
  - Caches hot `GetComponent<Rigidbody>()` in `Entities.TickOwnedState` and `GetComponent<BodyContactRelay>()` in `EntityCargoInteraction.BodyNearTick`, disables background debug `PoiCensusTick`, and configures remote car far-shadow LOD (`CopyFarShadowsM`).

All patches can be toggled individually in `BepInEx/config/tlddejank.fixes.cfg`.

## Installation

Extract `TLDDejank-1.1.2.zip` into your `The Long Drive` folder (`BepInEx/plugins/TLDDejank/TLDDejank.dll`), or install directly from TLD-RevaMP's in-game **Mods** browser.

## Building & Testing

```sh
dotnet build TLDDejank.csproj -c Release -p:GameDir="/path/to/The Long Drive"
dotnet run --project TLDDejank.Tests/TLDDejank.Tests.csproj -c Release
```

## License

Licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](LICENSE).
