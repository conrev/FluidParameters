# Parex — Preferential Bayesian Optimization (PBO) Workflow

Reference for the API built to generate a fluid-simulation library, describe its parameter space to a
preference-optimization backend, resolve a proposed point back to a stored run, and present it for a duel.

Everything lives under `Assets/Plugins/Parex/`. Nothing here edits the CW/FLOW plugin or `Assets/Scripts/`.

See also [PBO_PROTOCOL.md](PBO_PROTOCOL.md) for the wire format — example JSON payloads for the messages
exchanged with the backend.

---

## The pipeline

```
  GENERATE                 CATALOGUE & EXPORT              RESOLVE                    PRESENT
  ────────                 ──────────────────              ───────                    ───────
  sweep parameters   →     scan headers        →  send →   backend proposes    →      load & scrub
  record .parex runs       { name: [values] }     JSON     a point in space           the run for a duel
                                                            → find the run

  ParexStageHydrograph     ParexParameterSpace             ParexRunLibrary            ParexRunPlayer
  ParexRunRecorder         ParexRunLibrary                 .FindRun / .TryFindExact
  (sweep coroutine)        (.LoadCatalogue)                .FindNearestRun

                            ── DIAGNOSE (alongside): ParexRunAnalysis, Run Inspector window ──
```

The **stored `.parex` header** is the contract between the generator and the frontend: it carries the run's
parameter vector, so the whole library can be described and searched without opening any field data.

---

## 1. Generate — record a library of runs

### ParexStageHydrograph — the forcing curve, and which parameters are search axes

`Scripts/Recording/ParexStageHydrograph.cs`. Drives a stage (water-level) boundary condition over simulated
time by moving an `AddFluidBelow`/`RemoveFluidAbove` pair's Y position. Attach it to the recorder's
GameObject; assign the recorder and the boundary modifiers.

Curve shape is set by `baseStage`, `amplitude`, `period`, `peakPhase`, `riseFraction`, `peakDuration`, plus a
warm-up ramp (`spinUpStartElevation`, `spinUpDuration`). See the interactive explorer for what each does.

**The search-axis selector** decides which parameters become PBO dimensions:

| Member | Type | Purpose |
|---|---|---|
| `HydrographParameter` (enum, `[Flags]`) | — | Bit per parameter: `SillElevation, BaseStage, Amplitude, Period, PeakPhase, RiseFraction, PeakDuration` |
| `SearchParameters` | `HydrographParameter` | Which parameters get recorded as axes. Default `BaseStage \| Amplitude` |
| `SearchParameterNames` | `string[]` | Names of only the selected axes, canonical order |
| `SearchParameterValues` | `float[]` | Values of only the selected axes, index-aligned with the names |
| `ParameterNames` (static) | `string[]` | All seven names, canonical order |
| `ParameterFlags` (static) | `HydrographParameter[]` | One flag per name, index-aligned |
| `ParameterValues` | `float[]` | All seven current values |
| `Evaluate(float simTime)` | `float` | Water-surface elevation (world Y) at a sim time; negative time is the spin-up ramp |
| `MaxRiseRate()` | `float` | Peak m/s the curve rises — size modifier `Strength` above this |

> A parameter left **out** of `SearchParameters` is still applied to the simulation — it just isn't written
> into the header, so it is recorded as fixed context rather than a search dimension. This is what keeps the
> exported parameter space to the axes that actually vary.

### ParexRunRecorder — steps the sim and writes one run

`Scripts/Recording/ParexRunRecorder.cs`.

```csharp
public IEnumerator RecordRun(string runName, string[] parameterNames, float[] parameterValues)
```

Resets the simulation, steps it for `totalSimulatedDuration` (after `warmupDuration` uncaptured warm-up
steps), captures at each scheduled checkpoint, and writes `StreamingAssets/<outputFolder>/<runName>.parex`.
The `parameterNames`/`parameterValues` you pass are written verbatim into the header — this is where the axes
come from. Pass `hydrograph.SearchParameterNames` / `SearchParameterValues`.

### The sweep — record the whole grid

A sweep must be **sequential**: one run fully finishes before the next starts, because the recorder holds a
single writer and steps over many frames. Drive it from **one coroutine** that `yield return`s each
`RecordRun`. Per grid point:

1. Set the hydrograph properties (`hydrograph.BaseStage = b; hydrograph.Amplitude = a;`).
2. Build a **unique** `runName` encoding the values (a repeated name overwrites a previous file).
3. `yield return recorder.RecordRun(runName, hydrograph.SearchParameterNames, hydrograph.SearchParameterValues);`

Gotchas:
- **Never call `StartCoroutine(RecordRun)` twice back-to-back** — the runs overlap, collide on the single
  writer, and corrupt each other. One driving coroutine, `yield return` each run.
- **Reset is automatic** — each `RecordRun` resets before stepping, so sequential runs start clean.
- **Guard against double-launch** with an `isSweeping` bool.
- **Compute grid values as `start + i*step`**, not `+=`, to avoid float drift in run names.
- **Run count = product of axis lengths.** A 20×20 grid is 400 runs.

`Scripts/ParexRecordingDriver.cs` is an example driver: when a `ParexStageHydrograph` is assigned it records
the hydrograph's search axes, otherwise it falls back to a single `q` parameter.

---

## 2. Catalogue & export — describe the parameter space

### ParexRunLibrary — locate and read run headers

`Scripts/Storage/ParexRunLibrary.cs`. Header reads only; never opens field data, so it is cheap across
thousands of runs.

| Method | Returns | Purpose |
|---|---|---|
| `GetDirectory(folder)` | `string` | Absolute path of `StreamingAssets/<folder>` |
| `GetRunPath(folder, runName)` | `string` | Full `.parex` path for a run |
| `ListRunNames(folder)` | `string[]` | Sorted run names in a folder |
| `PeekHeader(fullPath)` | `ParexRunHeader` | Reads just one run's header |
| `LoadCatalogue(folder)` | `List<ParexRunHeader>` | Every run's header; unreadable files are skipped with a warning |

### ParexParameterSpace — fold headers into the axis map

`Scripts/Storage/ParexParameterSpace.cs`. Distinct sorted values per parameter across the library — the axis
description the backend needs.

| Member | Returns | Purpose |
|---|---|---|
| `Scan(folder, decimals = DefaultDecimals)` (static) | `ParexParameterSpace` | Build from a folder's headers |
| `FromHeaders(headers, decimals = DefaultDecimals)` (static) | `ParexParameterSpace` | Build from an in-hand catalogue |
| `Add(header)` | — | Fold one run in |
| `Values(name)` | `float[]` | Distinct values for one axis, sorted ascending |
| `Count(name)` | `int` | Number of distinct values (1 = a fixed datum) |
| `Names` | `IReadOnlyList<string>` | Axis names, first-seen order |
| `RunCount` | `int` | Runs folded in |
| `CombinationCount()` | `long` | Product of all axis lengths (grid size; saturates, never overflows) |
| `ToJson(bool pretty = true)` | `string` | `{ "name": [v, v, ...], ... }` — the payload for the backend |
| `DefaultDecimals` (const) | `int` = 4 | Rounding applied before dedup — see the contract below |

```csharp
var space = ParexParameterSpace.Scan("Checkpoints");
string json = space.ToJson(pretty: false);   // POST this to the backend
// { "baseStage":[-0.9,-0.5,1.5], "amplitude":[1.1,1.5,2,2.5] }
```

Notes:
- A parameter that never varied appears as a **singleton list** (`"sillElevation":[100]`). Left in
  deliberately; the backend decides whether a one-value axis is a constant. Recording only your search axes
  (via the hydrograph selector) keeps these out in the first place.
- Heterogeneous libraries union cleanly: a parameter absent from some runs just lists the values it was seen
  with.

### Editor shortcut

**Tools ▸ Parex ▸ Run Inspector ▸ Parameter Space** builds the JSON, logs it, and offers **Copy** / **Save…**.

---

## 3. Resolve — a proposed point → a stored run

`ParexRunLibrary` (same file). Turns a `{ name: value }` point into the run to display. Cache the catalogue
once and pass it in; don't re-read files per query.

| Method | Returns | Use |
|---|---|---|
| `TryFindExactRun(headers, query, out header)` | `bool` | **On-grid case.** Definitively says whether the point was recorded |
| `FindNearestRun(headers, query)` | `ParexRunHeader` | Continuous case — closest recorded point |
| `FindRun(headers, query)` | `ParexRunHeader` | Exact first, nearest fallback (safe default) |
| `FindRun(folder, query)` | `ParexRunHeader` | Same, loading the catalogue itself (occasional use) |
| `FindRun(headers, names[], values[])` | `ParexRunHeader` | Array overload — pass hydrograph search arrays directly |

`query` is `IReadOnlyDictionary<string, float>` — the shape of the backend's `{name: value}` point.

```csharp
var catalogue = ParexRunLibrary.LoadCatalogue("Checkpoints");   // once
var header    = ParexRunLibrary.FindRun(catalogue, query);      // per duel
player.Open(header.RunName);
```

Contracts baked in:
- **Rounding matches the export.** Both round to `ParexParameterSpace.DefaultDecimals`, so a run stored as
  `amplitude 1.9999999` resolves for a query of `2.0`. Change precision in one place and both halves move.
- **Axes are normalized before nearest-distance**, so a large-magnitude axis (`period ~600`) can't swamp a
  small one (`amplitude ~2`). Uses each axis's range across the catalogue.
- **A run missing a queried axis is skipped**, never treated as that axis == 0.
- **Collisions warn.** Two runs rounding to the same point (an accidental re-record) keep the first and log —
  your signal that a sweep overwrote something.
- Report the **resolved** point back to the optimizer (what was shown), not the proposed one.

---

## 4. Present — load and scrub for the duel

### ParexRunPlayer

`Scripts/Playback/ParexRunPlayer.cs`. Restores any checkpoint into a live `FlowSimulation` and holds the file
open so scrubbing is a seek, not a reopen.

| Member | Returns | Purpose |
|---|---|---|
| `Open(name)` | `bool` | Open a run by name from the configured folder; shows checkpoint 0 |
| `OpenPath(fullPath, displayName = null)` | `bool` | Open from an explicit path |
| `Close()` | — | Release the file and restore FlowManagers |
| `ShowCheckpoint(int index)` | — | Restore a checkpoint by index (safe to call every frame) |
| `ShowNearest(float simTime)` | — | Restore the checkpoint nearest a sim time |
| `ShowNormalized(float t01)` | — | Restore by 0..1 position — wire a UI slider's `OnValueChanged` here |
| `ShowNext()` / `ShowPrevious()` | — | Step checkpoints, wrapping |
| `Resume()` | — | Hand the sim back to FlowManager to continue from the current checkpoint |
| `IsOpen`, `Header`, `CheckpointCount`, `CurrentIndex`, `RunName` | — | State |
| `CurrentSimTime`, `Duration` | `float` | Sim time of the shown checkpoint, and of the last one (scrub range) |
| `HasCurrent` | `bool` | Whether a checkpoint is actually loaded (distinguishes "at t=0" from "nothing loaded") |
| `ClearFluid()` | — | Empty the displayed fluid, leaving bare terrain — call between duels so a new pair starts from nothing |

`ClearFluid()` skips texture A, whose red channel is the ground height — clearing it would erase the terrain
along with the water. It also invalidates `CurrentIndex`, because `ShowCheckpoint` early-outs when asked for
the index it already holds and would otherwise leave the view blank on re-selection.

### Two freeze settings — they do different jobs

| Setting | Default | Effect |
|---|---|---|
| `freezeWhileScrubbing` | on | Sets `FlowSimulation.Simulating = false`. **This alone** holds the restored checkpoint still — it gates forces, transport, wetness and particles inside `FlowSimulation`. |
| `suspendFlowManagers` | on | Also disables the scene's `FlowManager` components. Only needed when the scene has **Continuously**-applied `FlowModifier`s, which `FlowManager` applies regardless of `Simulating`. |

> **Turn `suspendFlowManagers` OFF in a playback-only scene.** `FlowManager.FixedUpdate` is also what calls
> `UpdateAllSamples()`, which feeds every `FlowSample` — and that call is *not* gated by `Simulating`.
> Suspending the managers therefore stops `FlowFloat`, `FlowSample`, and anything else reading the fluid,
> even though the field itself is perfectly intact. Symptom: a buoyant object stops floating under Parex
> playback but works fine when loading the same state via `FlowSnapshot`.

| Freeze | Suspend | Field evolves? | Samples update? |
|---|---|---|---|
| ✓ | ✓ | no | **no** — buoyancy dead |
| ✓ | ✗ | no | yes — *use this for duels* |
| ✗ | ✗ | yes, drifts off the checkpoint | yes |

For a two-up duel: resolve two points → open two runs (two players, or swap one) → let the user scrub and
pick → report the preference against the resolved grid points. Call `ClearFluid()` when a new duel arrives so
the viewer shows bare terrain until a candidate is selected.

---

## Diagnose — did the run actually simulate, and cleanly?

### ParexRunAnalysis

`Scripts/Storage/ParexRunAnalysis.cs`. Inspects a run without a GPU.

| Member | Purpose |
|---|---|
| `Analyze(path)` (static) | Decode a run into an analysis |
| `FluidChanged` | False ⇒ depth is byte-identical at every checkpoint = **nothing simulated** (dead run) |
| `Statistics` | Per-checkpoint time series (wet cells, max/mean depth, max flux) |
| `HasStartupSurge` | True ⇒ flux peaked early and far above the settled value = the boundary shocked the solver |
| `PeakFlux`, `PeakFluxTime`, `SettledFlux`, `SurgeRatio` | The surge-check numbers |
| `ToReport()` | Full text report (header, time series, surge verdict) |

Use the surge check to validate the spin-up ramp on real terrain: record the same hydrograph with
`spinUpDuration = 0` (control) and with a ramp, and compare — the control should flag, the ramp should not.

### Editor: Run Inspector

**Tools ▸ Parex ▸ Run Inspector** — Inspect one run, **Scan All** (flags dead runs and totals library size),
Open File…, and Parameter Space (§2).

---

## Rounding: the one contract to remember

`ParexParameterSpace.DefaultDecimals` (4) is rounded into **both** the exported parameter space **and** the
lookup that resolves a point back to a run. They must agree, or the backend searches an axis it was handed
while the lookup matches against a slightly different one. It is a single constant referenced by both — change
it there if a real axis is ever finer than 1e-4.

---

## End-to-end, in one place

```csharp
// 1. GENERATE (sweep coroutine, per grid point)
hydrograph.BaseStage = b; hydrograph.Amplitude = a;
yield return recorder.RecordRun($"base{b}_amp{a}",
    hydrograph.SearchParameterNames, hydrograph.SearchParameterValues);

// 2. EXPORT (once the library exists)
string json = ParexParameterSpace.Scan("Checkpoints").ToJson(false);   // → backend

// 3. RESOLVE (per duel, backend proposes `query`)
var catalogue = ParexRunLibrary.LoadCatalogue("Checkpoints");          // cache once
var header    = ParexRunLibrary.FindRun(catalogue, query);

// 4. PRESENT
player.Open(header.RunName);
player.ShowNormalized(0.5f);   // scrub
```
