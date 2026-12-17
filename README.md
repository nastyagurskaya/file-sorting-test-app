# External sort

Two .NET 10 console programs:

- **Generator** writes lines in `<Number>. <String>` format, with many lines sharing the same string.
- **Sorter** externally sorts those lines by ordinal `String`, then ascending `Number`. It streams files and supports inputs much larger than RAM (the target use case is about 100 GB).

## Build and run

Requires the .NET 10 SDK.

```bash
dotnet build -c Release
dotnet test
dotnet test --filter "Category=Unit"
```

Generate a file. `--size` accepts bytes or a `KB`/`MB`/`GB` suffix; `--seed` is optional and makes the output reproducible.

```bash
dotnet run -c Release --project Generator -- --output data.txt --size 1GB --seed 42
```

The Generator defaults to `min(Environment.ProcessorCount, 4)` workers. Override with `--workers <n>`.

Sort it:

```bash
dotnet run -c Release --project Sorter -- --input data.txt --output sorted.txt
```

| Sorter option | Default | Meaning |
|---|---:|---|
| `--input`, `--output` | required | Input and output file paths |
| `--temp` | system temp folder | Where run files are written |
| `--chunk-size` | `64MB` | Approximate input bytes per sorted run |
| `--workers` | `min(cores, 4)` | Workers sorting chunks in phase 1 |
| `--merge-factor` | `64` | Maximum runs opened for one merge |

The Sorter reports line count, run count, merge passes, and workers. Malformed input lines are skipped and counted; the total is reported once at the end. Ctrl+C cancels generation or sorting with exit code 130. The Sorter writes to a staging file beside the destination and moves it into place only on success, so cancellation or failure removes temp files and leaves an existing output unchanged. The Generator replaces the output file when it starts; on cancellation or failure it deletes the partial file and leaves no file behind. It needs no staging because it never reads its own output.

## Project and test structure

- `Generator/` — `BlockGenerator` (text pool, number distribution, one block in memory), `FileGenerator` (batch loop and output file), and the CLI.
- `Sorter/Split/` — chunk reading and parallel split workers.
- `Sorter/Merge/` — k-way merge and intermediate merge passes.
- `Sorter/` — orchestration, run-file ownership, options, and record formatting.
- `Shared/` — line parsing/comparison and size parsing used by both programs.
- `Tests/Unit/` — tests built on in-memory values and `StringReader`/`StringWriter`; these do not touch the file system.
- `Tests/Integration/` — file-backed Generator and Sorter tests, including their end-to-end pipeline.

Every test class has an xUnit category trait. Run only the disk-free unit tests with `dotnet test --filter "Category=Unit"`; run integration tests with `dotnet test --filter "Category=Integration"`.

## Sorter algorithm

External merge sort has two phases.

1. **Split.** One async sequential reader parses input into byte-budgeted chunks. `Channel` provides backpressure to the CPU-bound chunk sort/write workers. Workers return cleared record lists for reuse.
2. **Merge.** A priority queue holds the current record from each open run. If there are more runs than `--merge-factor`, groups are merged into intermediate runs until a final merge can open the remainder. The final output is written to a staging file beside the destination and moved into place only after success.

Phase 2 intentionally stays single-reader/single-writer. Parallel reads on one disk contend; the k-way merge already consumes all run heads in order. Run files are plain text in the input format, tagged per sort (`run-<tag>-NNNNN.tmp`) so simultaneous sorts can share a temp folder safely. Inputs to intermediate runs are deleted after each successful group merge; remaining temp files are cleaned up on success, failure, and cancellation.

## Design decisions

**`long` for Number.** The sorter handles files it did not generate, so a wider numeric range is useful. Values beyond `long` fail `long.TryParse` and are counted as malformed. `LineRecord` stores the parsed number and text.

**Split on the first `". "` only.** Text may contain dots and digits itself (`32. Cherry is the best`); later separators remain part of the text.

**`StringComparer.Ordinal`.** Ordering is deterministic, case-sensitive, culture-independent, and allocation-free. Parsed records are written back rather than copied byte-for-byte, so alternate numeric spellings such as `0001. Apple` are normalized to `1. Apple` without retaining another input string per record.

**Byte-bounded chunks.** Line lengths vary, so phase 1 counts UTF-8 bytes rather than records. A line may take a chunk slightly over its target budget.

**Sorter memory.** Chunk memory is the dominant phase-1 cost: approximately `chunkSize × (workers + channel capacity + 1)` record lists (the extra chunk is the one the reader is filling), with parsed strings/objects making actual memory greater than input bytes. Phase 2 holds one reader buffer per open run, bounded by `merge-factor`, plus the writer buffer and one current record per run. Buffer sizes are centralized in `SorterBufferSizes`. `RecordWriter` and `StreamWriter` each keep a 64K-char buffer on purpose: a small `StreamWriter` buffer would turn each `RecordWriter` flush into many small writes.

**Why async I/O.** Async does not make sequential disk I/O intrinsically faster. It provides consistent async flow through the worker/channel pipeline, cooperative cancellation, and avoids dedicating blocked pool threads to file operations. Chunk sorting itself remains synchronous CPU work inside worker tasks.

**Generator batches and reproducibility.** The Generator works in ordered batches of up to `workers` blocks. Block seeds come from one master `Random` in block order, and each block's budget depends only on its index (the last block gets the remainder), so output is byte-identical across worker counts for the same seed. A batch starts one `Task.Run` per block and is awaited with `Task.WhenAll`, so exactly `workers` generations run at once (fewer only in a final partial batch). When a batch completes, the next one starts generating while the completed batch is written block by block. Two sets of `workers` preallocated `MemoryStream`s (capacity `BlockSize` plus one maximum line) alternate between generating and writing, which bounds block memory at `2 × workers × BlockSize`. The trade-off is a batch barrier: the next batch waits for the slowest block of the current one, in exchange for concurrency and memory limits that are visible in the code. The selected `BlockSize` is 4 MB: in 1 GB runs of an earlier pipeline that allocated a fresh array per block, 4 MB was 14–26% faster than 1 MB. Output is at least the requested size; each block can overshoot its budget by at most one complete line.

**Default Generator workers.** The measured 1 GB runs favored four over one and ten workers for every Generator pipeline measured on this 10-core machine. The default is therefore `min(Environment.ProcessorCount, 4)`; callers can override it if their environment or workload differs.

## Benchmarks

Measurements use Release apphosts directly (not `dotnet run`) and `/usr/bin/time -l`; each configuration ran three times and the table reports median elapsed time and median maximum resident set size. Inputs use seed 42. The Generator target is 1 GB; the old and new Generator outputs are not expected to match. For the Sorter comparison, both versions sort the same new-Generator 4 MB-block output, 1,073,744,449 bytes (50,740,188 lines). Sort runs use `--workers 4`, default 64 MB chunks, and default merge factor. Results are warm-cache measurements and one-machine observations, not promises of speedup on other storage/workloads.

Machine: Apple M4 MacBook Air, 10 CPU cores, 24 GB RAM, internal SSD, macOS 15.6.1, .NET SDK 10.0.400 / runtime 10.0.11.

### Generator

| Version / block size | Workers | Median time | Median peak RSS |
|---|---:|---:|---:|
| Old (`790d069`) | — | 2.32 s | 50.0 MiB |
| Channel pipeline, 1 MB | 1 | 1.74 s | 63.6 MiB |
| Channel pipeline, 1 MB | 4 | 1.39 s | 74.9 MiB |
| Channel pipeline, 1 MB | 10 | 1.82 s | 109.7 MiB |
| Channel pipeline, 4 MB (`f95c2d2`) | 1 | 1.76 s | 60.7 MiB |
| Channel pipeline, 4 MB (`f95c2d2`) | 4 | 1.16 s | 72.8 MiB |
| Channel pipeline, 4 MB (`f95c2d2`) | 10 | 1.23 s | 96.0 MiB |
| Channel pipeline, 4 MB, bounded (`540022d`) | 1 | 2.30 s | 59.8 MiB |
| Channel pipeline, 4 MB, bounded (`540022d`) | 4 | 1.41 s | 72.8 MiB |
| Channel pipeline, 4 MB, bounded (`540022d`) | 10 | 1.55 s | 97.8 MiB |
| Batch pipeline, 4 MB (this commit) | 1 | 2.17 s | 58.9 MiB |
| Batch pipeline, 4 MB (this commit) | 4 | 0.95 s | 83.8 MiB |
| Batch pipeline, 4 MB (this commit) | 10 | 1.47 s | 132.4 MiB |

The 1 MB rows were measured on an earlier version of the channel pipeline, so they are not a controlled block-size-only comparison. The seeded 4 MB output hash is `401c5ac7f20dcaf28c756c33b89c6301d595876860b9314a84f51ac30e5e97c5`; its bytes match across 1, 4, and 10 workers for every 4 MB pipeline, including the batch pipeline.

The batch pipeline was the fastest at 4 workers (0.95 s median vs. 1.16 s and 1.41 s for the two channel-pipeline versions), and its runs were tighter (0.92–1.04 s vs. 1.04–1.98 s). Its peak RSS is higher (about 84 vs. 73 MiB at 4 workers, 132 vs. 98 MiB at 10) because it keeps two full buffer sets, as its `2 × workers × BlockSize` bound states.

### Sorter, old vs. async

| Version | Workers | Median time | Median peak RSS |
|---|---:|---:|---:|
| Old (`790d069`) | 4 | 15.53 s | 2,273 MiB |
| New | 4 | 17.46 s | 2,093 MiB |

The new Sorter was about 12% slower in this sample, with about 180 MiB lower median peak RSS. This is the honest trade-off observed here: async/cancellation benefits are primarily control-flow and resource behavior, not faster sequential throughput. The six old/new sorted files were byte-identical; SHA-256 for each was `be5de4cc462ee7a87a62d2f67f800340924e4df4fd69aeaeda9102918fcd8009`.

## Behavior tests

The tests assert observable properties, not type existence. Sorter integration coverage checks ordered `(Text, Number)` output and that output is a permutation of all valid input lines. Other cases include empty input, one line, shared-text numeric tie-breaks, multi-run and multi-pass merges, malformed input counts, output preservation on failure/cancellation, run cleanup, and concurrent sorts sharing a temp folder. Generator coverage includes well-formed output, counts/bytes, the per-block size contract, same-seed determinism, number/text distribution, UTF-8 without BOM, identical output for 1, 2, and 4 workers across full and partial batches, cancellation after the first block reaches disk (no output file left), and the Generator-to-Sorter pipeline. Unit coverage exercises `SizeParser`, `ChunkReader`, `KWayMerger`, `RecordWriter` (including records that land exactly on its buffer boundaries), and `BlockGenerator.GenerateBlock` without disk access.

## Review follow-up

| Review point | Change | Commits | Trade-off |
|---|---|---|---|
| #1: Generator sync I/O and buffer size | Async `FileStream` writes of whole 4 MB blocks from preallocated buffers; cancellation or failure deletes the partial output; constant comments state why each size was chosen | `f95c2d2`, follow-ups `540022d`, (this commit) | Batch barrier vs. simpler bounds; a block may overshoot its budget by one line |
| #2: Generator parallelism | Ordered batches of `workers` blocks generated with `Task.WhenAll`; the next batch generates while the previous one is written; one worker default | `f95c2d2`, follow-ups `540022d`, `3dc506c`, (this commit) | Batch barrier vs. simpler bounds: a batch waits for its slowest block, but concurrency and memory limits are explicit |
| #3: `GetAwaiter().GetResult()` | Removed the blocking wait on the split phase in `ExternalSorter`; `SortAsync`/`GenerateAsync` are awaited end to end from the async entry points, with Ctrl+C cancellation | `2e0f734` | None beyond async signatures throughout |
| #4: Sync I/O in async code | Async reads/writes through split and merge with `FileOptions.Asynchronous`; one shared run-file stream helper | `2e0f734`, follow-up `3dc506c` | Measured about 12% slower sequential throughput; gains are cancellation and non-blocking I/O flow |
| #5: ExternalSorter complexity | Split, merge, run-file ownership, options, and record writing separated into focused concrete components; static `KWayMerger`; one Sorter worker default in `SorterOptions` | `0aaf8ab`, follow-up `3dc506c` | More files, but each phase is independently testable |
| #6: Chunk tuple | Replaced tuple with `RunChunk` | `242f9f7` | Adds a small named type to clarify the channel contract |
| #7: Test quality and isolation | Disk-free Unit and file-backed Integration folders; multi-block generator tests, `RecordWriter` boundary tests, realistic cancellation test, duplicates removed | `0b40883`, follow-ups `540022d`, `3dc506c` | Integration tests are slower and should be filtered when iterating on pure logic |
| #8: Style enforcement | Root `.editorconfig`, explicit accessibility, field naming, and build-time style enforcement | `6882935` | Naming rules require a small amount of extra syntax but make conventions enforceable |

## AI assistance

AI tools were used for implementation and benchmark execution. The benchmark method, trade-offs, and behavior requirements are documented above and covered by tests.
