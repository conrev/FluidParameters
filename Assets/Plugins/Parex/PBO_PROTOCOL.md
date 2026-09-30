# Parex ⇄ PBO Backend — Wire Protocol

Example payloads for the messages exchanged between the Unity frontend and the preference-optimization
backend. Companion to [PBO_WORKFLOW.md](PBO_WORKFLOW.md), which covers the C# API; this file is readable
without knowing Unity.

> **Status.** The `parameterSpace` object is the **exact, implemented** output of
> `ParexParameterSpace.ToJson()`. Everything else on this page is **proposed** — inferred from the data model
> (`ParexRunHeader`, `ParexRunLibrary.FindRun`, `ParexRunPlayer`), not yet implemented. There is no HTTP
> client in the codebase. Treat the duel messages as a starting contract to agree with your backend, not as
> something already on the wire.

The examples below are internally consistent: one 6 × 6 library of 36 runs.

---

## 1. Session init — Unity → backend

Sent once, after scanning the library. Describes what can be optimized over and what exists.

```json
{
  "schema": "parex.pbo/1",
  "library": {
    "folder": "Checkpoints",
    "runCount": 36,
    "gridWidth": 103,
    "gridHeight": 103,
    "columnSeparation": 1.0,
    "fixedStepDelta": 0.02,
    "totalSimulatedDuration": 300.0,
    "warmupDuration": 120.0,
    "checkpointsPerRun": 2
  },
  "precision": { "decimals": 4 },
  "parameterSpace": {
    "baseStage": [-0.5, 0, 0.5, 1, 1.5, 2],
    "amplitude": [1, 1.5, 2, 2.5, 3, 3.5]
  },
  "combinationCount": 36,
  "points": [
    { "runName": "base-0.5_amp1",   "parameters": { "baseStage": -0.5, "amplitude": 1.0 } },
    { "runName": "base-0.5_amp1.5", "parameters": { "baseStage": -0.5, "amplitude": 1.5 } },
    { "runName": "base0_amp1",      "parameters": { "baseStage": 0.0,  "amplitude": 1.0 } },
    { "runName": "base1.5_amp2.5",  "parameters": { "baseStage": 1.5,  "amplitude": 2.5 } }
  ]
}
```

### Where each field comes from

| Field | Source |
|---|---|
| `library.*` | `ParexRunHeader` — constant across a library recorded from one scene, so hoisted out of the per-run points |
| `precision.decimals` | `ParexParameterSpace.DefaultDecimals` |
| `parameterSpace` | `ParexParameterSpace.ToJson()` — verbatim |
| `combinationCount` | `ParexParameterSpace.CombinationCount()` |
| `points[].parameters` | Each run's `ParameterNames` / `ParameterValues` |
| `points[].runName` | `ParexRunHeader.RunName` |

### Why `points` as well as `parameterSpace`

`parameterSpace` describes the **axes**; it does not say which *combinations* were recorded. A backend given
only the axes will assume the full Cartesian grid and can propose a point that was never simulated.

Compare `runCount` against `combinationCount`: equal means the grid is complete, `runCount` lower means the
library is **sparse** and `points` is the only honest description of what exists. Sending `points` lets the
optimizer restrict its acquisition function to real runs.

For a large library (`points` is ~60 bytes/run, so ~600 KB at 10k runs) send a compact parallel form instead,
ordered by the `parameterSpace` key order:

```json
{
  "pointsCompact": {
    "order": ["baseStage", "amplitude"],
    "runNames": ["base-0.5_amp1", "base-0.5_amp1.5"],
    "values": [[-0.5, 1.0], [-0.5, 1.5]]
  }
}
```

### Filter dead runs before sending

Run `ParexRunAnalysis.Analyze` over the library first and exclude anything with `FluidChanged == false`
(nothing simulated) or `HasStartupSurge == true` (the boundary shocked the solver). A dead run writes a
perfectly valid file and would otherwise enter the duel pool as a legitimate candidate.

---

## 2. Duel proposal — backend → Unity

The optimizer picks two points to compare.

```json
{
  "duelId": "d-0f3a91",
  "round": 7,
  "candidates": [
    { "id": "A", "parameters": { "baseStage": 1.5, "amplitude": 2.5 } },
    { "id": "B", "parameters": { "baseStage": 0.0, "amplitude": 3.5 } }
  ]
}
```

`candidates[].parameters` is exactly the query shape `ParexRunLibrary.FindRun` accepts
(`IReadOnlyDictionary<string, float>`), so it can be passed straight through with no translation.

If the backend is a continuous optimizer it may propose off-grid values:

```json
{
  "duelId": "d-0f3a92",
  "round": 8,
  "candidates": [
    { "id": "A", "parameters": { "baseStage": 1.47, "amplitude": 2.62 } },
    { "id": "B", "parameters": { "baseStage": 0.12, "amplitude": 3.38 } }
  ]
}
```

`FindRun` handles both: exact match when on-grid, nearest recorded point otherwise.

---

## 3. Preference — Unity → backend

Sent after the person chooses.

```json
{
  "duelId": "d-0f3a92",
  "round": 8,
  "winner": "A",
  "candidates": [
    {
      "id": "A",
      "requested": { "baseStage": 1.47, "amplitude": 2.62 },
      "resolved":  { "baseStage": 1.5,  "amplitude": 2.5 },
      "runName": "base1.5_amp2.5",
      "exactMatch": false
    },
    {
      "id": "B",
      "requested": { "baseStage": 0.12, "amplitude": 3.38 },
      "resolved":  { "baseStage": 0.0,  "amplitude": 3.5 },
      "runName": "base0_amp3.5",
      "exactMatch": false
    }
  ],
  "response": {
    "secondsToDecide": 47.2,
    "checkpointsViewed": [0, 1],
    "simTimesViewed": [0.0, 300.0]
  },
  "session": { "sessionId": "s-22b7", "participantRole": "knowledge-holder" }
}
```

### `requested` vs `resolved` — the field that matters most

**Report the point that was actually shown, not the point that was asked for.** When the optimizer proposes
`amplitude 2.62` and the nearest recorded run is `2.5`, the person judged **2.5**. Training on 2.62 attributes
the preference to a simulation nobody saw, and the error compounds over a session.

`exactMatch` comes from `ParexRunLibrary.TryFindExactRun` returning `bool`. A backend can use it to weight or
discard duels where the snap distance was large. If your library is dense and you see `exactMatch: false`
often, that is a signal the optimizer and library disagree about the grid — worth surfacing.

### `winner`

`"A"`, `"B"`, or `"abstain"`. Abstention is worth carrying explicitly: with archaeologists and knowledge
holders, "these two look the same to me" and "I can't judge this pair" are real and informative answers, and
forcing a binary choice manufactures signal that isn't there.

---

## The rounding contract

`precision.decimals` (4) is not decoration. Both halves round to it:

- the **export** rounds before deduplicating values into `parameterSpace`;
- the **lookup** rounds before matching a proposed point to a run.

A run stored as `amplitude = 1.9999999` is published as `2` and resolves for a query of `2.0`. If the backend
re-rounds to a different precision, or treats the published values as exact floats to compare with `==`,
matching will fail intermittently. In C# it is the single constant `ParexParameterSpace.DefaultDecimals`;
mirror it on the backend rather than hard-coding `4` in two places.

---

## Message flow

```
Unity                                            Backend
  │                                                 │
  ├── 1. session init ─────────────────────────────►│   axes + points + precision
  │                                                 │   fit / initialise the model
  │◄────────────────────────── 2. duel proposal ────┤   two candidate points
  │                                                 │
  │   FindRun × 2  →  player.Open × 2               │
  │   person scrubs and chooses                     │
  │                                                 │
  ├── 3. preference ───────────────────────────────►│   winner + resolved points
  │                                                 │   update posterior
  │◄────────────────────────── 2. duel proposal ────┤   next pair
  │                    ⋮                            │
```

Steps 2 and 3 repeat for the length of the session. Only step 1 needs the full library description.


## 4. Result : Backend -> Unity

```json
{"optimalParameter": {"baseStage": -2.5, "amplitude": 0}, "type": "result", "totalComparison": 22, "best": {"params": {"baseStage": -2.5, "amplitude": 0.0}, "scenarioId": "A"}, "scenarios": [{"id": "A", "share": 0.609, "probNearBest": 0.734, "params": {"baseStage": {"value": -2.5, "lo": -2.5, "hi": -0.5}, "amplitude": {"value": 0.0, "lo": 0.0, "hi": 0.0}}}, {"id": "B", "share": 0.229, "probNearBest": 0.381, "params": {"baseStage": {"value": 2.5, "lo": 0.5, "hi": 2.5}, "amplitude": {"value": 0.0, "lo": 0.0, "hi": 1.0}}}, {"id": "C", "share": 0.162, "probNearBest": 0.299, "params": {"baseStage": {"value": -2.5, "lo": -2.5, "hi": -1.5}, "amplitude": {"value": 1.0, "lo": 1.0, "hi": 4.0}}}], "convergence": {"distinctScenarios": 3, "topShare": 0.609, "entropy": 0.85, "status": "competing"}, "meta": {"posteriorSamples": 512, "reportGrid": {"baseStage": 11, "amplitude": 5}, "toleranceFraction": 0.1, "shareFloor": 0.05, "droppedShare": 0.0, "laplaceOverconfident": true}, "notes": ["Scenarios are reconstructions experts found comparably convincing \u2014 not physically determined ranges.", "Ranges are relative credible bands from the preference posterior; treat them as a floor (the Laplace approximation is overconfident).", "Shares are Monte-Carlo estimates over 512 posterior samples of the utility surface."]}
```