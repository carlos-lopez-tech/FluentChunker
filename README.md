![FluentChunker: composable, token-bounded text splitting for RAG, embeddings and search indexing](https://raw.githubusercontent.com/carlos-lopez-tech/FluentChunker/main/assets/hero.png)

# FluentChunker

[![NuGet](https://img.shields.io/nuget/v/FluentChunker.svg)](https://www.nuget.org/packages/FluentChunker)
[![.NET](https://img.shields.io/badge/.NET-8.0%20%7C%2010.0%20%7C%2011.0-512BD4?logo=dotnet&logoColor=white)](#requirements)
[![License: MIT](https://img.shields.io/github/license/carlos-lopez-tech/FluentChunker)](https://github.com/carlos-lopez-tech/FluentChunker/blob/main/LICENSE.txt)
[![CI](https://github.com/carlos-lopez-tech/FluentChunker/actions/workflows/ci.yml/badge.svg)](https://github.com/carlos-lopez-tech/FluentChunker/actions/workflows/ci.yml)
[![Coverage](https://img.shields.io/coverallsCoverage/github/carlos-lopez-tech/FluentChunker?branch=main)](https://coveralls.io/github/carlos-lopez-tech/FluentChunker?branch=main)
[![Downloads](https://img.shields.io/nuget/dt/FluentChunker.svg)](https://www.nuget.org/packages/FluentChunker)
[![Stars](https://img.shields.io/github/stars/carlos-lopez-tech/FluentChunker)](https://github.com/carlos-lopez-tech/FluentChunker/stargazers)
[![Open issues](https://img.shields.io/github/issues/carlos-lopez-tech/FluentChunker)](https://github.com/carlos-lopez-tech/FluentChunker/issues)

**Fluent Chunker** is a fluent document chunking library for .NET  
Build composable document chunking pipelines for RAG, embeddings, semantic search, vector databases, and AI applications with an intuitive fluent, step-by-step builder API.

[Features](#features) • [Installation](#installation) • [Quick Start](#quick-start) • [Choosing a Strategy](#choosing-a-strategy) • [Common Tasks](#common-tasks) • [Before You Index](#before-you-index) • [Measured Guarantees](#measured-guarantees) • [Documentation](#documentation) • [Requirements](#requirements)

## Features

- **Four chunking strategies**: fixed-size, sentence-aware, recursive, and Markdown structure-aware with a `headingPath` breadcrumb on every chunk
- **A hard token budget**: no chunk ever exceeds the max token size, and overlap is budgeted inside it rather than added on top
- **Sized against your embedding model**: use the built-in `cl100k_base`, any `Microsoft.ML.Tokenizers.Tokenizer` (BERT, WordPiece, SentencePiece, Llama), or your own `ITokenizer`
- **Multilingual sentence detection**: Latin, CJK, Indic, Arabic, Hebrew and Thai text with no configuration
- **Source offsets**: every chunk reports where it came from, so results can be cited or highlighted in the original document
- **Streaming and cancellable**: chunks arrive lazily as `IAsyncEnumerable<Chunk>`, with `CancellationToken` support end to end
- **Documents bigger than a string**: `ChunkAsync(TextReader)` reads through one fixed-size buffer regardless of input size
- **Pipeline and document metadata**: attach your own values once per pipeline or per document
- **Value-equal chunks**: deduplicate with `Distinct()`, key caches by chunk, and assert whole chunks in tests
- **Stepped builder**: the step order is enforced at compile time, and a built pipeline is reusable across documents without metadata leaking between calls

## Installation

```bash
dotnet add package FluentChunker
```

## Quick Start

```csharp
using FluentChunker;
using FluentChunker.Tokenizers;

// Count tokens with the encoding of the model that will embed your chunks.
// cl100k_base ships with FluentChunker and matches OpenAI's text-embedding-3-small and text-embedding-3-large.
// You can change it: pass another encoding name, any Microsoft.ML.Tokenizers tokenizer, or your own ITokenizer (see Tokenizers under Documentation).
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(512)
        .WithOverlap(50))
    .AddMetadata(meta =>
    {
        meta.Set("Source", "document.txt");
        meta.Set("Model", "text-embedding-3-small");
    })
    .Build();

var chunks = pipeline.ChunkAsync(largeDocument, cancellationToken);

await foreach (var chunk in chunks)
{
    var source = chunk.Metadata["Source"].GetString();
    var model = chunk.Metadata["Model"].GetString();

    Console.WriteLine($"Chunk {chunk.Index}: {chunk.Text.Length} chars, {chunk.TokenCount} tokens");
    Console.WriteLine($"  Source: {source}");
    Console.WriteLine($"  Model: {model}");
}
```

Need the chunks as a list?

```csharp
var chunks = await pipeline
    .ChunkAsync(document, cancellationToken)
    .ToListAsync(cancellationToken);
```

`ToListAsync` is in the box on .NET 10 and later; on .NET 8 add the official [`System.Linq.AsyncEnumerable`](https://www.nuget.org/packages/System.Linq.AsyncEnumerable/) package.  
(The community `System.Linq.Async` package is deprecated, do not use it.)

## Choosing a Strategy

Swap `WithFixedSizeChunking()` in the example above for the strategy that fits your text (for Markdown, drop the `WithOverlap` line too):

| Your text | Strategy | Cuts at | Overlap | `TextReader` input |
|---|---|---|---|---|
| Prose, where sentences must stay whole | `WithSentenceAwareChunking()` | sentence ends | yes | yes |
| Plain text with paragraphs and lines | `WithRecursiveChunking()` | paragraphs, then lines, then sentences | yes | yes |
| Markdown | `WithStructureAwareChunking()` | headings, keeping code fences, tables and lists whole | none, by design | no |
| Anything, when only the token count matters | `WithFixedSizeChunking()` | every N tokens | yes | yes |

A sentence or block that alone exceeds the budget falls back to token windows, which never cut inside a character.  
The [chunking strategies guide][strategies] covers each one in detail, including language support and known limitations.

## Common Tasks

**Cite or highlight a result in the original document:**

```csharp
var original = chunk.SliceOf(document); // equal to chunk.Text
Console.WriteLine($"[{chunk.SourceStart}..{chunk.SourceStart + chunk.SourceLength}]");
```

**Attach metadata per document, reusing one pipeline:**

```csharp
var chunks = pipeline.ChunkAsync(
    doc.Markdown, 
    meta => meta.Set("Url", doc.Url), 
    cancellationToken);

await foreach (var chunk in chunks)
{
    // chunk.Metadata["Url"] is set, alongside any pipeline-level metadata
}
```

**Chunk a file too large to load into memory:**

```csharp
using var reader = File.OpenText("very-large-corpus.txt");

var chunks = pipeline.ChunkAsync(reader, cancellationToken);

await foreach (var chunk in chunks)
{
    Console.WriteLine($"{chunk.SourceStart}: {chunk.TokenCount} tokens");
}
```

More in [metadata and source offsets][metadata] and [streaming and cancellation][streaming].

## Before You Index

- **Non-Latin scripts cost 2x to 5x more tokens.** A budget chosen against English text fragments sentences in most other scripts, so scale it with the [per-script multipliers][scripts].
- **A tokenizer you bring must round-trip.** `Decode(Encode(text))` has to return `text` exactly, or chunk boundaries drift from the source. FluentChunker throws when the decoded length changes, but [run the check][round-trip] against your own corpus first.  
The built-in `cl100k_base` round-trips exactly.

## Measured Guarantees

Everything the feature list promises is checked rather than asserted.  
These figures come from a 1.2 million character document (Melville's *Moby-Dick*) at a 512-token budget with 64 tokens of overlap, and you can reproduce them exactly.

| Strategy | Chunks | Largest chunk | Over budget | Offsets not verbatim |
|---|---:|---:|---:|---:|
| Fixed-size | 688 | 512 | 0 | 0 |
| Sentence-aware | 700 | 512 | 0 | 0 |
| Recursive | 792 | 511 | 0 | 0 |
| Structure-aware | 947 | 511 | 0 | 0 |

The [benchmarks page][benchmarks] adds character safety, streaming costs, a comparison with Semantic Kernel's `TextChunker`, and the commands to run it all yourself.

## Documentation

| Guide | What it covers |
|---|---|
| [Chunking strategies][strategies] | How each strategy cuts, overlap, language support, known limitations |
| [Tokenizers][tokenizers] | Choosing an encoding, non-Latin scripts, non-OpenAI models, custom tokenizers |
| [Streaming and cancellation][streaming] | Lazy output, what cancelling does, `TextReader` input and its memory model |
| [Metadata and source offsets][metadata] | Citing sources, pipeline and document metadata, enriching chunks |
| [API reference][api] | The builder steps, `ChunkingPipeline`, `Chunk`, `ITokenizer` and `IStreamingChunker` |
| [Measured guarantees and benchmarks][benchmarks] | Every measurement and how to reproduce it |
| [Changelog][changelog] | What changed in each version, including breaking changes |

## Requirements

- .NET 8.0 or later (the package targets `net8.0`, `net10.0` and `net11.0`)
- Microsoft.ML.Tokenizers 2.0.0 or later, with the `cl100k_base` data package (included as dependencies)
- Markdig 1.3.2 or later (included as dependency; used by structure-aware chunking)
- Microsoft.Bcl.Memory 10.0.10 or later (included as dependency)
- On .NET 8 only, [`System.Linq.AsyncEnumerable`](https://www.nuget.org/packages/System.Linq.AsyncEnumerable/) if you use `ToListAsync` or other LINQ operators over the chunk stream. It is not a package dependency, and plain `await foreach` needs nothing extra; on .NET 10 and later those operators are in the BCL

## Building from Source

Requires the .NET 11 SDK; the tests also need the .NET 8 and .NET 10 runtimes.

```bash
dotnet build FluentChunker.slnx
dotnet test tests/FluentChunker.Tests
dotnet run --project samples/FluentChunker.Samples.Demo
```

## License

[MIT](https://github.com/carlos-lopez-tech/FluentChunker/blob/main/LICENSE.txt)

[strategies]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/chunking-strategies.md
[tokenizers]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/tokenizers.md
[scripts]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/tokenizers.md#non-latin-scripts-cost-2x-to-5x-more-tokens
[round-trip]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/tokenizers.md#the-round-trip-requirement
[streaming]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/streaming-and-cancellation.md
[metadata]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/metadata-and-offsets.md
[api]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/api-reference.md
[benchmarks]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/docs/benchmarks.md
[changelog]: https://github.com/carlos-lopez-tech/FluentChunker/blob/main/CHANGELOG.md
