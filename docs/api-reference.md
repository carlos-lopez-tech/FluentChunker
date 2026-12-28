# API Reference

The public types you work with, and the contract of each member.

- [Building a pipeline](#building-a-pipeline)
- [Splitter.Builder](#splitterbuilder-inside-usesplitter)
- [ChunkingPipeline](#chunkingpipeline)
- [Chunk](#chunk)
- [ITokenizer](#itokenizer)
- [IStreamingChunker](#istreamingchunker)

## Building a Pipeline

The builder is stepped: each method returns the next step, so the order below is enforced at compile time:

- `ChunkingPipeline.CreateBuilder()`: Start a new pipeline configuration
- `.UseTokenizer(ITokenizer tokenizer)`: Set the tokenizer for token counting
- `.UseSplitter(Action<Splitter.Builder> configure)`: Configure the chunking strategy
- `.AddMetadata(Action<MetadataBuilder> configure)` (optional): add pipeline-level metadata to all chunks (may be called multiple times; callbacks compose)
- `.Build()`: Create the pipeline

## Splitter.Builder (inside UseSplitter)

Also stepped, in this order:

- `.WithFixedSizeChunking()`: Select the fixed-size strategy
- `.WithSentenceAwareChunking()`: Select the sentence-aware strategy (peer of `WithFixedSizeChunking`)
- `.WithRecursiveChunking()`: Select the recursive strategy (paragraphs, then lines, then sentences, then token windows), descending only for oversized pieces (peer of the other two strategy methods)
- `.WithStructureAwareChunking()`: Select the structure-aware Markdown strategy (peer of the other three strategy methods); its follow-up steps offer `WithMaxTokenSize` and `AddAbbreviations` but deliberately no `WithOverlap`
- `.WithMaxTokenSize(int maxTokens)`: Maximum tokens per chunk (must be at least 4, the most tokens a single character can span, since a character is never split across chunks)
- `.WithOverlap(int overlap)` (optional): tokens shared between consecutive chunks (must be non-negative and smaller than the max token size; budgeted inside it, not added on top)
- `.AddAbbreviations(params string[] abbreviations)` (optional): additional abbreviations (beyond the built-in EN/DE/FR/ES set) that should not be treated as sentence endings; entries may include a trailing dot, matching is case-insensitive.  
Only the abbreviation guard is language-specific, so no configuration is needed for the non-Latin scripts listed under [Sentence-aware chunking](chunking-strategies.md#sentence-aware-chunking).  
May be called multiple times; entries accumulate rather than replace.  
Used by the strategies with a sentence tier (`WithSentenceAwareChunking()`, `WithRecursiveChunking()` and `WithStructureAwareChunking()`); has no effect when combined with `WithFixedSizeChunking()`.

## ChunkingPipeline

- `.ChunkAsync(string document, CancellationToken cancellationToken = default)`: Run the pipeline, streaming chunks lazily in document order
- `.ChunkAsync(string document, Action<MetadataBuilder>? configureMetadata, CancellationToken cancellationToken = default)`: Run with additional document-level metadata; merged over the pipeline metadata, document values win on key collision
- `.ChunkAsync(TextReader reader, CancellationToken cancellationToken = default)`: Stream a document with bounded memory (strategy must support streaming)
- `.ChunkAsync(TextReader reader, Action<MetadataBuilder>? configureMetadata, CancellationToken cancellationToken = default)`: Same, with document-level metadata

## Chunk

Each chunk contains:
- `Index`: Zero-based position in the chunk sequence (resets per `ChunkAsync` call)
- `SourceStart`: Index in the source document where `Text` begins, or `-1` when the chunker does not track it; a `long`, because positions in streamed sources can exceed `int.MaxValue`
- `SourceLength`: Length of `Text` in the source document, or `-1` when the chunker does not track it. 
`chunk.SliceOf(document)` returns `Text` exactly; with overlap configured, consecutive chunks deliberately cover overlapping ranges
- `SliceOf(string document)`: The verification idiom — returns the verbatim source slice (equal to `Text` for every built-in strategy); throws `InvalidOperationException` when offsets are untracked
- `Text`: The actual chunk content
- `TokenCount`: Number of tokens the pipeline measured for this chunk; never exceeds the max token size.  
An upper bound on the cost of encoding `Text` on its own rather than always an exact match, for the byte-pair reason described under [On `TokenCount`](benchmarks.md#on-tokencount)
- `OverlapCount`: Tokens carried into this chunk from the previous chunk (`0` on the first chunk)
- `Metadata`: Immutable map of custom key-value pairs as `JsonElement` (read with e.g. `chunk.Metadata["Source"].GetString()`; add entries with `chunk with { Metadata = chunk.Metadata.With("Key", value) }`)

## ITokenizer

Implement to use custom tokenization:
- `IReadOnlyList<int> Encode(string text)`: Convert text to token IDs
- `string Decode(IReadOnlyList<int> tokens)`: Convert token IDs back to text
- `int CountTokens(string text)`: Count the number of tokens in the text without materializing the token list

## IStreamingChunker

Implemented by the strategies that can read from a `TextReader` with bounded memory (fixed-size, sentence-aware, recursive).  
A custom `IChunker` opts into streaming by implementing it; the pipeline routes `ChunkAsync(TextReader)` to it and throws an actionable `InvalidOperationException` for strategies that do not.
