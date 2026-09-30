# The `.parex` Container Format

A `.parex` file is a single, seekable binary container holding a **time series of
full-field FLOW simulation checkpoints** for one run — everything a viewer needs to
scrub to any checkpoint and resume simulating from it, plus the run-level metadata
that makes the stored fields interpretable without the originating scene.

Two properties are guaranteed by construction:

- **Lossless.** Blob payloads are the exact `GetRawTextureData()` bytes at the
  simulation's own texture precision. Deflate, when used, is a reversible size
  reduction — never a reduction in precision.
- **Deduplicated by content, not by assumption.** Every texture is hashed at every
  checkpoint; unchanged bytes are stored once and referenced, whatever happens to be
  static in a given run.

Source of truth: [`ParexCheckpointFormat.cs`](Scripts/Storage/ParexCheckpointFormat.cs),
[`ParexCheckpointIO.cs`](Scripts/Storage/ParexCheckpointIO.cs),
[`ParexCheckpointWriter.cs`](Scripts/Storage/ParexCheckpointWriter.cs),
[`ParexCheckpointReader.cs`](Scripts/Storage/ParexCheckpointReader.cs).

---

## Top-level layout

```
┌───────────────────────────────────────────────┐
│ Preamble          magic · version · indexOffset│  16 bytes, fixed
├───────────────────────────────────────────────┤
│ Run header        grid, timing, parameters …   │  variable
├───────────────────────────────────────────────┤
│ Blob payloads     raw (or Deflated) texture     │  variable
│                   bytes, back-to-back, in       │
│                   write order                   │
├───────────────────────────────────────────────┤ ← indexOffset
│ Index             blob table + checkpoint index │  variable
└───────────────────────────────────────────────┘
```

The index lives at the **end** because its size is not known until the run
completes. `indexOffset` in the preamble is written as `0`, then **patched on
close** so a reader can seek straight to it. Blob payloads are streamed as the run
executes; nothing has to be held in memory.

### Encoding conventions

- **Little-endian** throughout (.NET `BinaryWriter` / `BinaryReader`).
- **Integers**: `int32`/`int64` two's-complement; `uint32` for the magic.
- **Floats**: IEEE-754 `float32` (`Single`).
- **Strings**: .NET length-prefixed — an unsigned **7-bit-encoded length** (LEB128
  style, one byte per 7 bits) followed by the UTF-8 bytes. A non-.NET reader must
  decode the varint length, not assume a fixed prefix.
- **Arrays** (parameter names/values): an `int32` count, then that many elements. A
  `null` array is written as count `0`.

---

## Preamble — 16 bytes, fixed

| Offset | Size | Type   | Field         | Value                                             |
|-------:|-----:|--------|---------------|---------------------------------------------------|
| `0x00` | 4    | uint32 | `magic`       | `0x43585250` — ASCII `PRXC` (bytes `50 52 58 43`) |
| `0x04` | 4    | int32  | `version`     | `2`                                               |
| `0x08` | 8    | int64  | `indexOffset` | Absolute file offset of the index (patched on close) |

`0x10` is where the run header begins.

---

## Run header — variable

Written once, immediately after the preamble. This is everything needed to interpret
the stored fields.

| Order | Type       | Field                    | Notes                                                     |
|------:|------------|--------------------------|-----------------------------------------------------------|
| 1     | string     | `RunName`                | Human-readable run id.                                    |
| 2     | int32      | `GridWidth`              | `FlowSimulation.ColumnCount.x`.                            |
| 3     | int32      | `GridHeight`             | `FlowSimulation.ColumnCount.z`.                            |
| 4–6   | 3× float32 | `ColumnSeparation` x,y,z | World-space spacing between columns.                      |
| 7     | float32    | `FixedStepDelta`         | The `dt` passed to `UpdateFluidTransport` every step.     |
| 8     | float32    | `TotalSimulatedDuration` | Simulated seconds stepped, **excluding** warm-up.         |
| 9     | float32    | `WarmupDuration`         | Warm-up seconds before the schedule began. *(added in v2)* |
| 10    | string[]   | `ParameterNames`         | `int32` count, then each string.                          |
| 11    | float32[]  | `ParameterValues`        | `int32` count, then each float. Index-aligned with names. |
| 12    | int32      | `TextureMask`            | Bitmask of captured `ParexTexture` slots (see below).     |

Parameters are stored as **parallel name/value arrays** rather than a fixed struct,
so the search space can grow beyond a single scalar without a format change.

---

## Blob payloads — variable

Immediately after the header, every unique texture payload is written **back-to-back
in the order it was first added** (checkpoint by checkpoint, texture by texture,
skipping any that deduplicate against an earlier blob).

A payload is either the **raw** `GetRawTextureData()` bytes or those bytes
**Deflate-compressed** — there is no inline per-blob header here; all the metadata
needed to locate and decode a blob lives in the blob table. A blob's absolute
`Offset` and on-disk `StoredLength` are what the reader uses to slice it back out.

---

## Index — at `indexOffset`

Two sections: the **blob table** (how to find and decode each payload) and the
**checkpoint index** (which blobs make up each instant of state).

### Blob table

```
int32  blobCount
blobCount × ParexBlobRecord   (29 bytes each)
```

**`ParexBlobRecord` — 29 bytes:**

| Offset | Size | Type   | Field          | Meaning                                                      |
|-------:|-----:|--------|----------------|--------------------------------------------------------------|
| `+0`   | 8    | int64  | `Offset`       | Absolute file offset of the payload bytes.                   |
| `+8`   | 4    | int32  | `StoredLength` | Bytes on disk (post-compression).                            |
| `+12`  | 4    | int32  | `RawLength`    | Bytes after decoding — the exact `GetRawTextureData()` length. |
| `+16`  | 1    | byte   | `Compression`  | `0` = None, `1` = Deflate.                                    |
| `+17`  | 4    | int32  | `Format`       | `RenderTextureFormat` enum value.                            |
| `+21`  | 4    | int32  | `Width`        | Texture width (columns).                                     |
| `+25`  | 4    | int32  | `Height`       | Texture height (columns).                                    |

### Checkpoint index

```
int32  checkpointCount
checkpointCount × {
    float32  SimTime        // accumulated SIMULATION seconds (not Time.time)
    int64    StepIndex      // completed physics steps at capture
    int32    entryCount
    entryCount × {
        byte   Texture      // ParexTexture slot (0–11)
        int32  BlobId       // index into the blob table
    }
}
```

Each checkpoint is **16 bytes fixed** (`SimTime` + `StepIndex` + `entryCount`) plus
**5 bytes per entry**. An entry binds one texture slot to the blob holding its bytes;
several checkpoints (and several slots) may reference the same `BlobId` — that is how
deduplication is expressed. Scrubbing is an O(1) lookup of `SimTime → blob offsets`.

---

## Texture slots

`TextureMask` and each checkpoint entry's `Texture` byte refer to a `ParexTexture`
slot. The ordering mirrors `FlowSnapshotData`'s internal indexing, so a value is
interchangeable with that class's texture slots.

| Slot | Name        | Bit    | FLOW contents                                  |
|-----:|-------------|--------|------------------------------------------------|
| 0    | `FlowA`     | `0x001`| Ground height (R) + wet height (G)             |
| 1    | `FlowB`     | `0x002`| Column velocity / outflow                      |
| 2    | `FlowC`     | `0x004`| Fluid depth (R)                                |
| 3    | `FlowD`     | `0x008`| Fluid colour R,G,B,A                           |
| 4    | `FlowE`     | `0x010`| Emission, smoothness, metallic, viscosity      |
| 5    | `FlowF`     | `0x020`| Foam, custom1, custom2, custom3                |
| 6    | `ParticleA` | `0x040`| Particle state                                 |
| 7    | `ParticleB` | `0x080`| Particle state                                 |
| 8    | `ParticleC` | `0x100`| Particle state                                 |
| 9    | `ParticleD` | `0x200`| Particle state                                 |
| 10   | `ParticleE` | `0x400`| Particle state                                 |
| 11   | `ParticleF` | `0x800`| Particle state                                 |

Convenience masks: `FluidTextureMask = 0x03F` (slots 0–5),
`ParticleTextureMask = 0xFC0` (slots 6–11), `AllTextureMask = 0xFFF`. Runs that leave
particles disabled capture only the fluid mask, and the six particle slots simply
never appear.

---

## Deduplication & compression

**Deduplication (content-addressed).** On `AddBlob`, the payload is hashed with
SHA-256. On a hash hit the writer byte-compares against the candidate blob before
reusing it (`verifyDeduplication`, on by default) — so correctness never rests on
hash-collision resistance. A match returns the existing `BlobId`; a miss appends a
new blob. This collapses whatever is actually static in a run — ground height when
wetness is off, colour/material on a uniform fluid, particle slots when disabled —
**without declaring in advance** which channels those are. If something presumed
static does evolve, it is simply stored; there is no silent loss.

**Compression (Deflate, lossless).** When enabled, each new payload is Deflated and
the smaller of {raw, compressed} is kept — `Compression` records which. Decoding a
blob is: read `StoredLength` bytes at `Offset`, then if `Compression == Deflate`,
inflate to exactly `RawLength` bytes; otherwise use them as-is. The result is
byte-identical to the original texture data.

---

## Reading a file

```
1. Read preamble: magic (verify 0x43585250), version, indexOffset.
2. Read the run header (grid, timing, parameters, TextureMask).
3. Seek to indexOffset.
4. Read blobCount, then the blob table (29 bytes × blobCount).
5. Read checkpointCount, then each checkpoint record.

To materialise texture T at checkpoint C:
6. Find C's entry with Texture == T → BlobId.
7. Look up blobs[BlobId]: seek Offset, read StoredLength bytes.
8. Decode with Compression to RawLength bytes → the exact GetRawTextureData() array
   for a (Width × Height) texture of the given Format.
```

The editor's PNG exporter and the runtime player both do exactly this; the
[losslessness test](Scripts/Diagnostics/ParexLosslessnessTest.cs) captures a
checkpoint through `.parex` and through the stock FLOW snapshot at the same instant
and asserts the byte arrays are identical.

---

## Versioning

The `version` field currently reads `2`. **v2 added `WarmupDuration`** to the run
header. A reader should check `version` before parsing; new fields are appended to
the header (and, for future growth, to record structures) so that offsets of
existing fields do not shift within a version.

---

## Rough size

Per checkpoint, raw size is `Σ (Width × Height × bytesPerTexel)` over the captured
textures — e.g. a ~103×103 grid capturing the six fluid textures is on the order of
a few hundred KB before dedup/Deflate. Exact per-blob sizes are always recorded in
the blob table (`RawLength` and `StoredLength`), so a file reports its own footprint;
`ParexCheckpointWriter.RawBytesSeen` and `DeduplicatedBytesSaved` expose the totals
at write time.
