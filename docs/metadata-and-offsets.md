# Metadata and Source Offsets

How to trace a chunk back to its source, and how to attach your own data to it.

- [Source offsets (citation and highlighting)](#source-offsets-citation-and-highlighting)
- [Adding custom metadata](#adding-custom-metadata)
- [Per-document metadata (reusing one pipeline)](#per-document-metadata-reusing-one-pipeline)
- [Enriching chunks after chunking](#enriching-chunks-after-chunking)

## Source Offsets (Citation and Highlighting)

Every chunk reports the span of the original document it was taken from, so a retrieval result can be cited, highlighted in place, or re-ranked against its surrounding text without searching the document for the chunk text.

```csharp
var chunks = pipeline.ChunkAsync(document, cancellationToken);

await foreach (var chunk in chunks)
{
    // The offsets point back into the document the chunk came from.
    var original = chunk.SliceOf(document);
    var end = chunk.SourceStart + chunk.SourceLength;

    Console.WriteLine($"[{chunk.SourceStart}..{end}] {chunk.Text}");
}
```

`chunk.SliceOf(document)` returns `chunk.Text` exactly, for every strategy and every input.
With overlap configured, consecutive chunks deliberately cover overlapping ranges.  
`SourceStart` is a `long` because positions in streamed sources can exceed `int.MaxValue`; both properties are `-1` on a chunk produced by an `IChunker` implemented outside this library that does not track them, and `SliceOf` then throws `InvalidOperationException` instead of slicing garbage.

## Adding Custom Metadata

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(512))
    .AddMetadata(meta =>
    {
        meta.Set("Source", "document.md");
        meta.Set("Version", "1.0");
    })
    .Build();

var chunks = pipeline.ChunkAsync(largeDocument, cancellationToken);

await foreach (var chunk in chunks)
{
    var source = chunk.Metadata["Source"].GetString();
    var preview = chunk.Text[..Math.Min(80, chunk.Text.Length)];

    Console.WriteLine($"Chunk {chunk.Index}: {chunk.TokenCount} tokens");
    Console.WriteLine($"  Source: {source}");
    Console.WriteLine($"  Text: {preview}...");
}
```

## Per-Document Metadata (Reusing One Pipeline)

Pipeline-level metadata (`AddMetadata`) is constant for the whole run; document-level metadata is passed per `ChunkAsync` call. 
On key collision, the document value wins.

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(512)
        .WithOverlap(50))
    // Run-constant: the same for every document.
    .AddMetadata(meta => meta.Set("SourceType", "wiki"))
    .Build();

foreach (var doc in documents)
{
    var chunks = pipeline.ChunkAsync(
        doc.Markdown,
        meta =>
        {
            // Per document: the pipeline is reused, these values are not.
            meta.Set("Url", doc.Url);
            meta.Set("Title", doc.Title);
            meta.Set("CreatedAt", DateTime.UtcNow);
        },
        cancellationToken);

    await foreach (var chunk in chunks)
    {
        // ...
    }
}
```

## Enriching Chunks After Chunking

`Chunk.Metadata` is immutable, and chunks are records: to add an entry, copy the chunk with `with`:

```csharp
var enriched = chunk with
{
    Metadata = chunk.Metadata.With("Reviewed", true)
};
```

`With` returns a new metadata instance and never modifies the original chunk.  
Because chunks are value-equal, two chunks with the same content and metadata compare equal: `Distinct()`, `HashSet<Chunk>`, and equality assertions in tests behave the way the `record` keyword promises.  
One caveat is documented on `ChunkMetadata`: values compare by raw JSON text, which is stricter than semantic JSON equality for hand-crafted `JsonElement`s (`1e-3` != `0.001`).
