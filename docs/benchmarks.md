# Measured Guarantees and Benchmarks

Everything the feature list promises is checked rather than asserted.  
Every chunk count and safety figure here is deterministic: run the commands under [Reproducing this](#reproducing-this) and you will get these exact numbers back.  
The one exception is [What streaming costs](#what-streaming-costs), which is timings and says so.

- [Token budgets and offsets](#token-budgets-and-offsets)
- [On `TokenCount`](#on-tokencount)
- [Character safety](#character-safety)
- [What streaming costs](#what-streaming-costs)
- [How this differs from `TextChunker`](#how-this-differs-from-textchunker)
- [Reproducing this](#reproducing-this)
- [Running the benchmarks](#running-the-benchmarks)

## Token Budgets and Offsets

Measured over a 1.2 million character public-domain document (Melville's *Moby-Dick*), at a 512-token budget with 64 tokens of overlap, counted with `cl100k_base`.  
Every chunk is re-measured with the tokenizer rather than trusted, and every chunk is compared against `SliceOf(document)`.

| Strategy | Chunks | Largest chunk | Over budget | Offsets not verbatim |
|---|---:|---:|---:|---:|
| Fixed-size | 688 | 512 | 0 | 0 |
| Sentence-aware | 700 | 512 | 0 | 0 |
| Recursive | 792 | 511 | 0 | 0 |
| Structure-aware | 947 | 511 | 0 | 0 |

No chunk exceeded its budget, and every chunk sliced back out of the source verbatim from its offsets.  
The same holds across budgets 128 and 512 and overlaps 0 and 64, which the test suite sweeps over the whole document.

## On `TokenCount`

`TokenCount` is an upper bound on the cost of encoding a chunk on its own, not always an exact match.  
Byte-pair encodings merge according to what surrounds a character, so a chunk ending in two spaces holds two tokens inside the document, where the following text keeps them apart, and one token when encoded alone.  
Across the sweep this affects at worst one chunk in 602, never by more than a single token, and only ever in the direction that leaves the chunk smaller than reported.  
A chunk sized against `TokenCount` therefore always fits the budget of whatever consumes it.

## Character Safety

At a deliberately tight 64-token budget, on inputs with no convenient place to split.  
A cut through a UTF-16 surrogate pair leaves half a character behind, which only becomes U+FFFD once something encodes it, so "characters split" counts those halves directly in the chunk text before any encoding can hide them.

| Input | Chunks | Over budget | Characters split | Rebuilds the input |
|---|---:|---:|---:|---|
| CJK, no spaces | 38 | 0 | 0 | exact |
| Emoji, surrogate pairs and ZWJ | 108 | 0 | 0 | exact |
| Mixed Latin/Arabic/Hebrew/Devanagari/Thai | 75 | 0 | 0 | content complete |
| No whitespace at all | 16 | 0 | 0 | exact |

## What Streaming Costs

`ChunkAsync(TextReader)` exists so that a document too large to be a .NET string can be chunked at all.  
It turns out not to be a trade: on the same 1.2 million character document at a 512-token budget, the reader path is never slower than handing over the whole string.

| Strategy | In memory | Streaming | Allocated, in memory | Allocated, streaming |
|---|---:|---:|---:|---:|
| Fixed-size | 70.9 ms | 73.8 ms | 23.7 MB | 16.5 MB |
| Sentence-aware | 159.9 ms | 124.0 ms | 13.2 MB | 16.0 MB |
| Recursive | 135.2 ms | 130.4 ms | 12.5 MB | 15.0 MB |

Fixed-size allocates 30% less through the reader and reaches Gen2 far less often, because the in-memory path materialises the whole token array while the streaming path never holds more than one buffer.  
The packing strategies pay about 20% more for that buffer, having no large-object cost to save: they were already allocating roughly half what fixed-size did.

The first chunk also arrives sooner, by roughly 3.6x, because the reader has only to fill one buffer before it can cut rather than segment the whole document first.

Unlike every other table on this page, these are timings rather than guarantees.  
They move by around 10% between runs on the same machine and are not comparable across different ones, so the ranking is the durable part, not the milliseconds.  
"Never meaningfully slower" rests on more than the three rows shown: the same pairing was measured at budgets 128, 512 and 2048, and across all nine pairs the in-memory path won by at most 4%, which is inside the noise, while three favoured the reader by 13% to 22%.  
The allocation figures are the stable half of this table and reproduce between sessions to the byte.

## How This Differs from `TextChunker`

`Microsoft.SemanticKernel.Text.TextChunker` is the chunker a .NET RAG project most often already has to hand.  
The difference that matters is what it hands back.

`TextChunker` returns `List<string>`.  
FluentChunker returns `Chunk`, carrying its index, its `SourceStart` and `SourceLength` in the original document, its `TokenCount`, and an immutable metadata map.  
Those offsets are what make `SliceOf(document)` possible, so a chunk can always be traced back to the span it came from, which a bare string cannot do.

The pipeline is async end to end.  
`ChunkAsync` returns `IAsyncEnumerable<Chunk>` and observes a `CancellationToken` before every chunk, and the fixed-size, sentence-aware and recursive strategies also accept a `TextReader`, chunking documents that never fit in memory.

No speed or packing comparison appears here, and that is deliberate rather than an omission.  
`TextChunker` takes a second budget parameter alongside the one you set, and its value moves the result far enough that any figure published here would describe the configuration someone chose rather than either library.  
Every number on this page is measured on this library alone, against a corpus in this repository, by a command you can run.

## Reproducing This

The guarantees are assertions in the test suite, which sweeps them over the whole document at every budget and overlap above:

```bash
dotnet test tests/FluentChunker.Tests
```

The chunk counts and packing figures are measurements, so they live with the benchmarks:

```bash
dotnet run --project benchmarks/FluentChunker.Benchmarks -c Release -- verify
```

The streaming timings need a benchmark harness rather than a stopwatch, and take a few minutes:

```bash
dotnet run --project benchmarks/FluentChunker.Benchmarks -c Release -- --filter "*StrategyBenchmarks*"
```

## Running the Benchmarks

Timings are run locally rather than in CI, because numbers from a shared runner vary too much to compare against a previous run.

```bash
dotnet run --project benchmarks/FluentChunker.Benchmarks -c Release -- --filter "*"
```

Narrow the run with a filter, and add `--job short` while iterating:

```bash
dotnet run --project benchmarks/FluentChunker.Benchmarks -c Release -- --filter "*StrategyBenchmarks*"
```

Two further modes are not BenchmarkDotNet runs:

```bash
dotnet run --project benchmarks/FluentChunker.Benchmarks -c Release -- verify
dotnet run --project benchmarks/FluentChunker.Benchmarks -c Release -- drift
```

`verify` reports how tightly each library fills the budget it was given, alongside first-chunk latency.  
It never fails.  
The chunk invariants it used to gate on are sweeps in the test project, tagged `[Category("Sweep")]`, where a break names the strategy, the budget and the chunk instead of adding to a total.  
Skip them while iterating with `dotnet test --filter "TestCategory!=Sweep"`.

`drift` is a correctness check, so it returns an exit code and runs in CI.  
It compares chunk boundaries against a recorded baseline, because a moved boundary is a breaking change no API diff reveals: an adopter who upgrades and gets different chunk text has to re-embed their corpus.
