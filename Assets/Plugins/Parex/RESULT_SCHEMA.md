# WebSocket Result Schema — Frontend Consumption Guide

How the backend reports reconstructions, and how to render them. This is the wire contract for
the `result` message produced by `PreferentialBOSession._make_result` (via `optim/reporting.py`)
and pushed by `server.py`.

The headline UI it feeds is the **"Similarly convincing reconstructions"** panel: a single best
pick plus the set of *genuinely distinct* reconstructions experts rated comparably, each with a
**share**, representative parameter values, and per-parameter **credible ranges**.

> **Read this first — the one rule that governs everything below.**
> These numbers describe **expert judgment elicited as preference**, not physical determinacy of
> the past. Shares, ranges, and "similarly good" regions are *preference-shaped* (how vague/picky
> the experts were and how much feedback was gathered). The frontend **must not** relabel them as
> "physically plausible range", "measured", or "the true parameters". Render `notes` verbatim.

---

## 1. Connection & message flow

- **Transport:** raw WebSocket, `ws://localhost:12345` (see `server.py`). One session per socket.
- **Framing:** every frame is a single JSON object with a `type` discriminator.

```
client connects
      │
      ▼
◀──── { type: "duel", ... }              server pushes the first duel immediately
      │
      │  user picks A or B
      ├───▶ { duelId, choice: "A" | "B" }   client sends preference
      │
◀──── { type: "duel", ... }              next duel  (repeats n_init + n_iterations times)
      ⋮
◀──── { type: "result", ... }            final frame — the subject of this document
```

You only ever receive two outbound `type`s: `"duel"` and `"result"`. After `"result"`, the
session is finished; the socket can be closed.

### Inbound (client → server)

```json
{ "duelId": "3f2c1e64-…-uuid", "choice": "A" }
```

`duelId` must echo the last `duel`'s `duelId`; `choice` is `"A"` or `"B"`. Anything else is a
protocol error server-side.

---

## 2. The `duel` message (context — you already consume this)

```jsonc
{
  "type": "duel",
  "duelId": "3f2c1e64-…-uuid",
  "phase": "warmup",                  // "warmup" | "bo"  (BO = the model-guided phase)
  "progress": { "current": 3, "total": 22 },
  "optionA": { "Qin": 20.8, "Qout": 16.4 },   // a reconstruction to render
  "optionB": { "Qin": 13.2, "Qout": 15.8 }
}
```

`optionA` / `optionB` are **flat** `{ paramName: number }` maps — the raw physical parameter
values for the two reconstructions to visualize. Keys are whatever the backend's parameter space
defines (today `Qin`, `Qout`; see §7 on param-agnosticism).

---

## 3. The `result` message — full example

```jsonc
{
  "type": "result",

  // ── Textbook single best (argmax of the posterior MEAN over the full grid) ─
  "optimalParameter": { "Qin": 20.8, "Qout": 17.4 },   // exact L0 point estimate; may differ from best
  "totalComparison": 22,

  // ── Reporting recommendation (top-share scenario's representative) ─────────
  "best": {
    "params": { "Qin": 20.8, "Qout": 16.4 },   // flat {param: value} — mode of the dominant basin
    "scenarioId": "A"                            // which scenario it belongs to (or null)
  },

  // ── The "similarly good" set — the scenario cards ────────────────────────
  "scenarios": [
    {
      "id": "A",
      "share": 0.44,             // fraction of plausible utility surfaces where this wins
      "probNearBest": 0.71,      // fraction where this setting is *within tolerance* of the best
      "params": {
        "Qin":  { "value": 20.8, "lo": 20.1, "hi": 21.5 },
        "Qout": { "value": 16.4, "lo": 15.9, "hi": 16.9 }
      }
    },
    {
      "id": "B",
      "share": 0.34,
      "probNearBest": 0.52,
      "params": {
        "Qin":  { "value": 13.2, "lo": 12.6, "hi": 13.9 },
        "Qout": { "value": 15.8, "lo": 15.2, "hi": 16.3 }
      }
    },
    {
      "id": "C",
      "share": 0.22,
      "probNearBest": 0.30,
      "params": {
        "Qin":  { "value": 17.9, "lo": 17.2, "hi": 18.6 },
        "Qout": { "value": 16.0, "lo": 15.5, "hi": 16.5 }
      }
    }
  ],

  // ── Convergence readout — drives the call-to-action ──────────────────────
  "convergence": {
    "distinctScenarios": 3,
    "topShare": 0.44,
    "entropy": 0.98,             // normalized [0,1] spread of shares (1 = evenly split)
    "status": "competing"        // "converged" | "competing" | "refining" | "insufficient_data"
  },

  // ── Provenance / honesty metadata ────────────────────────────────────────
  "meta": {
    "posteriorSamples": 512,     // Monte-Carlo sample count behind every share
    "reportGrid": { "Qin": 41, "Qout": 41 },
    "toleranceFraction": 0.10,   // the relative "near-best" tolerance used
    "shareFloor": 0.05,          // clusters below this were dropped
    "droppedShare": 0.00,        // total mass in dropped sub-floor clusters
    "laplaceOverconfident": true // ranges are a *floor* on uncertainty (real spread is wider)
  },

  // ── Disclaimer lines — render verbatim near the panel ────────────────────
  "notes": [
    "Scenarios are reconstructions experts found comparably convincing — not physically determined ranges.",
    "Ranges are relative credible bands from the preference posterior; treat them as a floor (the Laplace approximation is overconfident).",
    "Shares are Monte-Carlo estimates over 512 posterior samples of the utility surface."
  ]
}
```

---

## 4. Field reference

### Top level

| Field | Type | Meaning / how to use |
|---|---|---|
| `type` | `"result"` | Discriminator. Stop the duel loop when you see this. |
| `optimalParameter` | `{ [param]: number } \| null` | **Textbook single best**: the argmax of the posterior *mean* utility over the full discrete grid (the classic BO point estimate). Exact, on-grid. **May differ from `best.params`** — see §4.1. |
| `totalComparison` | `number` | How many duels the user answered. The "from N comparisons" caption. |
| `best` | `object` | The reporting-based recommended reconstruction (§4.1). |
| `scenarios` | `Scenario[]` | The distinct "similarly good" reconstructions, **sorted by `share` desc** (§4.2). May be empty. |
| `convergence` | `object` | Whether the answer is settled; drives the CTA (§4.3). |
| `meta` | `object` | Provenance + honesty flags (§4.4). |
| `notes` | `string[]` | Human-readable disclaimers. Render verbatim. |

### 4.1 `best` — and how it differs from `optimalParameter`

| Field | Type | Meaning |
|---|---|---|
| `best.params` | `{ [param]: number } \| null` | Flat map of the recommended raw parameter values. `null` only in the degenerate insufficient-data case. |
| `best.scenarioId` | `string \| null` | Which scenario card this pick corresponds to (e.g. `"A"`). `null` if there are no scenarios. |

`best.params` equals `scenarios[0].params[*].value` (the representative of the top-share
scenario). **It is a flat `{param: number}`** — *not* the `{value, lo, hi}` shape used inside
`scenarios`. Don't try to read `.value` off it.

**There are two "best" points, on purpose — pick per use-case:**

| | `optimalParameter` | `best.params` |
|---|---|---|
| **What it is** | Argmax of the posterior **mean** utility — the classic single-point BO estimate (L0). | Mode of the **dominant basin** — the most-often-optimal setting in the top scenario (L1). |
| **Computed over** | The **full** discrete grid (exact). | The subsampled reporting grid (then snapped). |
| **Ties to a scenario?** | No. | Yes — `best.scenarioId`. |
| **Use it for** | A precise, defensible single recommendation / regression baseline. | Headlining the scenario panel so the top card and the "best" agree. |

They usually coincide and are **both on-grid**, but they can differ by a few grid steps when the
utility surface is broad or multi-modal (the mean's peak isn't always the most-frequently-optimal
cell). If you show only one number, use `optimalParameter` for a "the single answer" framing and
`best.params` for a "top of these scenarios" framing. Showing both is fine — just label them
(e.g. "best estimate" vs "most robust pick").

### 4.2 `Scenario` (each card)

| Field | Type | Meaning / rendering |
|---|---|---|
| `id` | `string` | Stable label `"A"`, `"B"`, `"C"`, … in share order. Use as React key and card badge. |
| `share` | `number` in `[0,1]` | **The headline stat.** "How often this reconstruction is the single best fit across plausible utility surfaces." Render as a percentage. |
| `probNearBest` | `number` in `[0,1]` | Softer robustness: how often this setting is *within tolerance* of the best (⩾ `share`). Optional secondary stat / tooltip. |
| `params` | `{ [param]: { value, lo, hi } }` | Per-parameter representative `value` and credible range `[lo, hi]`. |

Per-parameter object:

| Field | Type | Guarantee |
|---|---|---|
| `value` | `number` | Representative (modal) setting. **Guaranteed `lo ≤ value ≤ hi`.** |
| `lo` / `hi` | `number` | Credible range (10th–90th percentile of where the optimum lands in this basin). **Guaranteed `lo ≤ hi`.** Render as a sub-caption, e.g. `20.1–21.5`. |

> **On-grid guarantee.** Every reported parameter number — `best.params`, `optimalParameter`, and
> each scenario's `value`, `lo`, `hi` — is an **actual allowed value in the discrete parameter
> space** (the same grid the duel `optionA`/`optionB` come from). Nothing interpolated or off-grid
> is ever emitted, so you can safely feed any of these straight back into the simulator/renderer as
> a real reconstruction. (Internally the report is computed on a subsampled real grid and snapped.)

> `share` values across all scenarios sum to `1 − meta.droppedShare` (not necessarily 1.0). Do
> **not** re-normalize them to 100% silently — see §6.

### 4.3 `convergence`

| Field | Type | Meaning |
|---|---|---|
| `distinctScenarios` | `number` | Count of scenarios above the share floor (== `scenarios.length`). |
| `topShare` | `number` in `[0,1]` | `scenarios[0].share`. How dominant the leading reconstruction is. |
| `entropy` | `number` in `[0,1]` | Normalized spread of shares. `0` = one scenario owns it; `1` = evenly split. |
| `status` | enum | The state that picks your call-to-action ↓ |

`status` values:

| `status` | Meaning | Suggested CTA |
|---|---|---|
| `"converged"` | One basin dominates (`topShare ≥ 0.8`). The single best is robust. | Emphasize `best`; offer "Accept" / "Finish". |
| `"competing"` | A few genuine, distinct basins with comparable shares (the mock's headline case). | "Compare side by side" + "Keep refining". |
| `"refining"` | Posterior still diffuse (many basins / lots of dropped mass). Not yet resolved. | Nudge "Keep refining" (collect more comparisons). |
| `"insufficient_data"` | Model could not be fit (essentially no signal yet). `scenarios` is empty. | Show a "need more input" state; hide cards. |

### 4.4 `meta`

| Field | Type | Meaning |
|---|---|---|
| `posteriorSamples` | `number` | Monte-Carlo draws behind the shares. With 512, a share carries ≈ ±2% sampling noise — **don't render more than whole-percent precision.** |
| `reportGrid` | `{ [param]: number }` | Reporting-grid resolution per parameter (diagnostic). |
| `toleranceFraction` | `number` | Relative near-best tolerance used for `probNearBest`. |
| `shareFloor` | `number` | Scenarios below this share were dropped. |
| `droppedShare` | `number` in `[0,1]` | Total mass in dropped clusters. If large (say `> 0.15`), the result is diffuse — consider a "still exploring" hint. |
| `laplaceOverconfident` | `boolean` (always `true`) | The credible ranges are a **floor**; true uncertainty is wider. Never present ranges as exhaustive. |

---

## 5. TypeScript types

```ts
type ParamValues = Record<string, number>;              // { Qin: 20.8, Qout: 16.4 }

interface ParamRange { value: number; lo: number; hi: number; }
type ParamRanges = Record<string, ParamRange>;          // { Qin: {value,lo,hi}, … }

interface Scenario {
  id: string;                 // "A" | "B" | "C" | …  (share order)
  share: number;              // 0..1
  probNearBest: number;       // 0..1
  params: ParamRanges;
}

type ConvergenceStatus =
  | "converged" | "competing" | "refining" | "insufficient_data";

interface Convergence {
  distinctScenarios: number;
  topShare: number;           // 0..1
  entropy: number;            // 0..1
  status: ConvergenceStatus;
}

interface ResultMeta {
  posteriorSamples: number;
  reportGrid: Record<string, number>;
  toleranceFraction: number;
  shareFloor: number;
  droppedShare: number;       // 0..1
  laplaceOverconfident: boolean;
}

interface ResultMessage {
  type: "result";
  optimalParameter: ParamValues | null;   // textbook mean-argmax (full grid); may differ from best.params
  totalComparison: number;
  best: { params: ParamValues | null; scenarioId: string | null };
  scenarios: Scenario[];                   // sorted by share desc; may be []
  convergence: Convergence;
  meta: ResultMeta;
  notes: string[];
}

interface DuelMessage {
  type: "duel";
  duelId: string;
  phase: "warmup" | "bo";
  progress: { current: number; total: number };
  optionA: ParamValues;
  optionB: ParamValues;
}

type ServerMessage = DuelMessage | ResultMessage;
```

---

## 6. Rendering recipes (mapped to the mock)

**Panel header** — `"3 distinct scenarios reviewers rated comparably · from 24 comparisons"`:

```ts
const header =
  `${result.convergence.distinctScenarios} distinct scenario` +
  `${result.convergence.distinctScenarios === 1 ? "" : "s"} reviewers rated comparably`;
const caption = `from ${result.totalComparison} comparisons`;
```

**Scenario cards** — iterate `scenarios` (already in share order):

```tsx
{result.scenarios.map((s) => (
  <Card key={s.id} badge={s.id} shareLabel={pct(s.share)}>
    {Object.entries(s.params).map(([name, p]) => (
      <ParamStat
        key={name}
        label={name}                    // "Qin" — map to a display name if desired
        value={fmt(p.value)}            // "20.8"
        range={`${fmt(p.lo)}–${fmt(p.hi)}`}   // "20.1–21.5"
      />
    ))}
  </Card>
))}
```

**Formatting share as a percentage** — round to whole percent (see `posteriorSamples` noise):

```ts
const pct = (x: number) => `${Math.round(x * 100)}% share`;
```

> **Whether to re-normalize to 100%** is a UI choice. `Σ share = 1 − droppedShare`. If you want
> the visible cards to read as "100%", normalize *only the displayed* percentages and keep a
> footnote; do not mutate the underlying `share` values, and don't imply the dropped mass doesn't
> exist. The honest default is to show raw percentages (they'll sum to ≤ 100%).

**How many cards to show** — the backend returns *all* scenarios above the floor. Cap on the UI
side (e.g. top 3) and, if you truncate, surface the remainder as "+N more" rather than hiding it.

**Call-to-action** from `convergence.status` — see the table in §4.3. Example:

```ts
const cta =
  result.convergence.status === "converged" ? ["Accept best"] :
  result.convergence.status === "competing"  ? ["Keep refining", "Compare side by side"] :
  result.convergence.status === "refining"   ? ["Keep refining"] :
  /* insufficient_data */                        ["Add more comparisons"];
```

**Disclaimer footer** — render `result.notes` verbatim (the mock's bottom panel). Optionally add a
"ranges are a floor" hint when `meta.laplaceOverconfident` (always true today).

---

## 7. Param-agnosticism (important for the UI)

The parameter set is **not hard-coded**. `best.params`, `optionA/B`, and each `scenario.params`
are keyed by whatever parameters the backend defines. Today that's `Qin`, `Qout`; a third
parameter (e.g. `Manning's n`) would appear automatically with no protocol change.

**Do:** iterate `Object.entries(params)` and render each key generically. Keep an optional
display-name / unit lookup table (`Qin → "Q_in (m³/s)"`), but **never assume a fixed set of keys**
or a fixed count. The mock's three-column layout should be data-driven off the params object.

---

## 8. Defensive handling / edge cases

- **`scenarios` is empty** (`status: "insufficient_data"`, or a rare reporting fallback): show a
  "not enough signal yet" state. `best.params` may still be present (a rough pick) or `null`.
- **`best.params` is `null`**: no recommendation available — don't render the headline pick.
- **Single scenario** (`distinctScenarios === 1`): render one card; `status` will be `converged`
  (dominant) or `refining` (broad). Don't assume there are always multiple.
- **Shares don't sum to 1**: expected — the remainder is `meta.droppedShare`. See §6.
- **`value` vs range**: `lo ≤ value ≤ hi` is guaranteed; you can render a marker at `value` inside
  a `[lo, hi]` bar without clamping.
- **Numbers**: all values are already rounded server-side (`value`/`lo`/`hi` to 3 decimals, shares
  to 3) **and snapped to real grid values** (§4.2 on-grid guarantee). Apply your own display
  precision on top; don't imply more precision than whole-percent for shares.

---

## 9. What the frontend must NOT do (honesty contract)

These follow from how the numbers are produced (preference posterior, Laplace approximation,
Monte-Carlo shares). Violating them makes the UI overclaim:

1. **Don't** label ranges/scenarios as "physically plausible", "measured", "actual", or "the true
   past". They are *reconstructions experts found convincing*. Use `notes` wording.
2. **Don't** present a range's width as how physically determined the ancient system was. Its width
   reflects expert vagueness + feedback volume, and is a **floor** (`laplaceOverconfident`).
3. **Don't** show share percentages to sub-percent precision, or animate them as if exact — they
   carry Monte-Carlo noise (`meta.posteriorSamples`).
4. **Don't** silently drop `droppedShare` mass into "100%" without a footnote.
5. **Don't** merge `competing` scenarios into a single "range" — they are *genuinely different*
   reconstructions, not endpoints of one interval (that's the whole point of the panel).

---

## 10. Appendix — example payloads by `status`

**`converged`** (one basin owns it):

```jsonc
{
  "type": "result",
  "best": { "params": { "Qin": 20.8, "Qout": 16.4 }, "scenarioId": "A" },
  "scenarios": [
    { "id": "A", "share": 0.86, "probNearBest": 0.92,
      "params": { "Qin": {"value":20.8,"lo":20.4,"hi":21.2},
                  "Qout":{"value":16.4,"lo":16.1,"hi":16.8} } }
  ],
  "convergence": { "distinctScenarios": 1, "topShare": 0.86, "entropy": 0.0, "status": "converged" },
  "meta": { "posteriorSamples": 512, "reportGrid": {"Qin":41,"Qout":41},
            "toleranceFraction": 0.1, "shareFloor": 0.05, "droppedShare": 0.02,
            "laplaceOverconfident": true },
  "notes": [ "…" ]
}
```

**`refining`** (diffuse — keep collecting):

```jsonc
{
  "type": "result",
  "best": { "params": { "Qin": 12.6, "Qout": 9.2 }, "scenarioId": "A" },
  "scenarios": [
    { "id": "A", "share": 0.21, "probNearBest": 0.30, "params": { "…": {"value":0,"lo":0,"hi":0} } },
    { "id": "B", "share": 0.17, "probNearBest": 0.25, "params": { "…": {"value":0,"lo":0,"hi":0} } },
    { "id": "C", "share": 0.13, "probNearBest": 0.19, "params": { "…": {"value":0,"lo":0,"hi":0} } },
    { "id": "D", "share": 0.09, "probNearBest": 0.14, "params": { "…": {"value":0,"lo":0,"hi":0} } }
  ],
  "convergence": { "distinctScenarios": 4, "topShare": 0.21, "entropy": 0.93, "status": "refining" },
  "meta": { "…": "…", "droppedShare": 0.40, "laplaceOverconfident": true },
  "notes": [ "…" ]
}
```

**`insufficient_data`** (no fit):

```jsonc
{
  "type": "result",
  "optimalParameter": { "Qin": 12.0, "Qout": 12.0 },
  "totalComparison": 1,
  "best": { "params": { "Qin": 12.0, "Qout": 12.0 }, "scenarioId": null },
  "scenarios": [],
  "convergence": { "distinctScenarios": 0, "topShare": 0.0, "entropy": 0.0, "status": "insufficient_data" },
  "meta": { "posteriorSamples": 0, "reportGrid": {}, "toleranceFraction": 0.1,
            "shareFloor": 0.05, "droppedShare": 0.0, "laplaceOverconfident": true },
  "notes": [ "…" ]
}
```
