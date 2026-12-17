# External sort

Two .NET 10 console programs:

- **Generator** writes lines in `<Number>. <String>` format, with many lines sharing the same string.
- **Sorter** sorts those lines by `String` (ordinal), then by `Number` ascending. It streams files, so the input can be much larger than RAM (~100 GB).

## Build and run

Requires the .NET 10 SDK.

```bash
dotnet build -c Release
dotnet test
dotnet test --filter "Category=Unit"   # disk-free unit tests only
```

```bash
dotnet run -c Release --project Generator -- --output data.txt --size 1GB --seed 42
dotnet run -c Release --project Sorter -- --input data.txt --output sorted.txt
```

| Generator option | Default | Meaning |
|---|---|---|
| `--output` | required | Output file |
| `--size` | required | Target size: bytes or `KB`/`MB`/`GB` |
| `--seed` | random | Makes the output reproducible |
| `--workers` | `min(cores, 4)` | Parallel block generators |

| Sorter option | Default | Meaning |
|---|---|---|
| `--input`, `--output` | required | Input and output files |
| `--temp` | system temp folder | Where run files are written |
| `--chunk-size` | `64MB` | Input bytes per sorted run |
| `--workers` | `min(cores, 4)` | Workers sorting chunks in phase 1 |
| `--merge-factor` | `64` | Maximum runs merged at once |

Ctrl+C cancels either program with exit code 130.

## How it works

### Generator
- Generates the file in ordered batches of `workers` blocks (4 MB each), in parallel with `Task.WhenAll`. While one batch is written, the next one is generated.
- Each block gets its seed from one master `Random` in block order, so the same seed produces the same file for any worker count.
- Two sets of preallocated buffers alternate between generating and writing, so block memory is bounded at `2 × workers × 4 MB`.
- The output is at least the requested size; each block can overshoot by at most one line.
- On cancellation or failure the partial file is deleted.

### Sorter
External merge sort in two phases:

1. **Split.** One reader parses the input into byte-bounded chunks. Workers sort chunks in memory and write them to temporary run files. A bounded channel provides backpressure, and chunk buffers are reused.
2. **Merge.** A k-way merge over a priority queue. If there are more runs than `--merge-factor`, they are merged in groups first. The merge is single-threaded: parallel reads on one disk contend.

The output is written to a staging file and moved into place only on success, so a failed or cancelled sort leaves an existing output unchanged. Run files are always deleted.

Phase 1 memory is about `chunkSize × (workers + 3)` chunks. In memory a chunk takes roughly 4–5× its size on disk (UTF-16 strings, object headers); the 1 GB benchmark peaked at about 2 GB RSS.

### Decisions
- **`long` for Number.** The Sorter must handle input it didn't generate. Numbers beyond `long` count as malformed.
- **Split on the first `". "` only.** The text may contain dots and digits itself.
- **`StringComparer.Ordinal`.** Deterministic, case-sensitive, allocation-free.
- **Malformed lines** are skipped, counted and reported once at the end.
- **Async I/O end to end.** It gives cancellation and consistent flow through the pipeline, not faster sequential I/O.
- **Worker cap of 4** in both programs keeps memory independent of the core count. Whether more Generator workers are faster varied between measurement sessions; set `--workers` to try.

## Project structure

- `Generator/`: `BlockGenerator` (one block in memory), `FileGenerator` (batches and output file).
- `Sorter/Split/`, `Sorter/Merge/`: the two phases. `Sorter/`: orchestration, run files, record writing.
- `Shared/`: line parsing, comparison, size parsing.
- `Tests/Unit/`: no file system access. `Tests/Integration/`: file-backed tests, including Generator → Sorter.

## Benchmarks

1 GB, seed 42, Release build, median of 3 runs. Apple M4, 10 cores, 24 GB RAM, SSD, macOS 15.6.

| Program | Workers | Time | Peak RSS |
|---|---:|---:|---:|
| Generator | 1 | 2.18 s | 59 MiB |
| Generator | 4 | 1.03 s | 84 MiB |
| Generator | 10 | 0.75 s | 131 MiB |
| Sorter | 4 | 17.5 s | about 2 GB |

## AI assistance

AI tools were used for implementation and benchmark execution. The benchmark method, trade-offs, and behavior requirements are documented above and covered by tests.
