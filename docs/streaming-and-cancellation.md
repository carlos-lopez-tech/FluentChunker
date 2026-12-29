# Streaming and Cancellation

How chunks are streamed out, how to stop a run early, and how to chunk a document too large to hold in memory.

- [Streaming chunks](#streaming-chunks)
- [Cancellation behaviour](#cancellation-behaviour)
- [Streaming huge documents (TextReader)](#streaming-huge-documents-textreader)

## Streaming Chunks

Chunks are produced lazily, so the token is what bounds the work: pass it to `ChunkAsync` and the pipeline stops between chunks instead of running the document to completion.

```csharp
var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithRecursiveChunking()
        .WithMaxTokenSize(512))
    .Build();

// Embedding each chunk as it is cut, rather than waiting for the whole document to be split.
var chunks = pipeline.ChunkAsync(document, cancellationToken);

await foreach (var chunk in chunks)
{
    await index.UpsertAsync(chunk, cancellationToken);
}
```

With document-level metadata the token comes last, after the metadata callback:

```csharp
var chunks = pipeline.ChunkAsync(
    doc.Markdown,
    meta => meta.Set("Url", doc.Url),
    cancellationToken);

await foreach (var chunk in chunks)
{
    // ...
}
```

Batching takes it in both places, once for the chunking and once for the buffering:

```csharp
var chunks = await pipeline
    .ChunkAsync(document, cancellationToken)
    .ToListAsync(cancellationToken);
```

When the stream is handed to a layer that owns its own token, `WithCancellation` works too, and composes with any token already given to `ChunkAsync`:

```csharp
IAsyncEnumerable<Chunk> stream = pipeline.ChunkAsync(document);

await foreach (var chunk in stream.WithCancellation(cancellationToken))
{
    // ...
}
```

## Cancellation Behaviour

**What cancelling does.** The token is observed before every chunk, and `OperationCanceledException` is thrown from the enumeration, not from the `ChunkAsync` call, because that call only builds the stream.  
A token that is already cancelled throws before the first chunk is cut, even for a document that would produce none.  
A token cancelled mid-enumeration stops the stream before the next chunk, and the chunks already yielded remain valid: nothing is buffered, rolled back, or half-written.

**How quickly it takes effect, and where it does not.** Every strategy tokenizes, splits or parses the whole document before it can cut the first chunk, and on a large document that pass is most of the wait for the first chunk.  
The token is observed inside it, so what bounds cancellation is not the length of the pass but the longest span within it that has no check. 
Those spans are calls into a tokenizer or a parser that cannot be entered:

| Strategy | Upfront pass | Longest span with no cancellation check |
|---|---|---|
| Fixed-size | tokenize the whole document | one encode batch, **~7 ms** |
| Sentence-aware | find sentence boundaries, then size each sentence | the boundary scan, **~5 ms** |
| Recursive | find paragraph boundaries, then size each paragraph | the boundary scan, **~1 ms** |
| Structure-aware | parse the Markdown, then size each block | **the Markdig parse**, tens to hundreds of ms |

Indicative figures for a 2 MB document with `cl100k_base` (Release, .NET 10); absolute timings vary widely by machine and run, the ordering does not.  
Three of the four are bounded by work whose size does not grow with the document: fixed-size batches are capped by token count, and the two boundary scans are single passes over the text.  
Structure-aware is the exception, because [Markdig](https://github.com/xoofx/markdig) parses a document in one call that has no way to report progress or accept a token, and that parse grows with the document.    
The fixed-size row assumes the built-in `MicrosoftMLTokenizerAdapter`, which can be asked for a bounded number of tokens at a time.  
A custom [`ITokenizer`](tokenizers.md#custom-tokenizers) offers only a whole-document `Encode`, so fixed-size chunking calls it once and that call is then the uninterruptible span, growing with the document.  
Cancelling *before* enumeration begins costs nothing in any strategy: the work is lazy, so a token already cancelled when the first `MoveNextAsync` runs skips the upfront pass entirely rather than completing it and discarding the result.  
Once chunks are flowing, the token is checked before each one, which is a sub-millisecond gap for every strategy.

**Cancel at document granularity for Markdown.** For a hard bound such as a request timeout on structure-aware chunking, make one document the unit of work and cancel between documents, or cap document size at ingestion.  
A multi-MB Markdown document cannot be abandoned in less time than its parse takes.

**Chunking never yields the thread, for the `string` overload.** The work is CPU-bound, so `MoveNextAsync` completes synchronously and `await foreach` does not return control to the caller between chunks: there is no I/O to await, and nothing is pushed onto the thread pool on your behalf.  
On a UI thread or inside a request handler, wrap the enumeration in `Task.Run` when a large document would block something that matters.

**The `TextReader` overload is the exception: it does real I/O.** Each internal buffer refill awaits `TextReader.ReadBlockAsync`, a genuine yield, so `MoveNextAsync` does not always complete synchronously on that path.  
Everything between refills - segmenting, cutting a piece, delegating to the in-memory core - is the same synchronous CPU-bound work described above.  
The enumeration already yields control at each refill, so the `Task.Run` advice above is unnecessary for `ChunkAsync(TextReader, ...)`: wrapping it just moves an I/O wait onto a pool thread for no benefit.

## Streaming Huge Documents (TextReader)

A multi-gigabyte document cannot exist as a .NET string.  
Hand the pipeline a `TextReader` instead: the library reads through one fixed-size buffer (262,144 chars by default), so memory stays flat regardless of input size. You own the reader; it is read forward exactly once and never disposed by the library.

It is not a slower path, and for fixed-size chunking it is the cheaper one: see [What streaming costs](benchmarks.md#what-streaming-costs).

```csharp
using var reader = File.OpenText("very-large-corpus.txt");

var chunks = pipeline.ChunkAsync(reader);

await foreach (var chunk in chunks)
{
    var end = chunk.SourceStart + chunk.SourceLength;

    Console.WriteLine($"[{chunk.SourceStart}..{end}] {chunk.TokenCount} tokens");
}
```

**Offsets in streams:** `SourceStart` is the absolute `long` position in the stream and can exceed `int.MaxValue`. 
There is no in-memory string to slice, so verification means seeking and re-reading the source; `chunk.SliceOf(document)` remains the idiom for in-memory documents.

**Seam semantics:** a chunk never spans an internal buffer seam, and overlap resets there, the same rule the strategies already apply at descent seams.  
A document that fits one buffer produces output identical to `ChunkAsync(string)`, field for field.

**Memory model per strategy:**

| Strategy | What bounds memory | What degrades at the buffer edge |
|---|---|---|
| Fixed-size | one buffer | pieces are cut after the last whitespace so words never straddle a seam; a whitespace-free full buffer is cut hard, whole |
| Sentence-aware | one buffer | a segment holding a single sentence span cannot be confirmed complete without the next sentence's start in view, so it degrades to a hard-cut, budget-sized `TokenWindows.Strided` layout with overlap 0, even when the sentence's terminator sits exactly at the buffer edge |
| Recursive | one buffer | a paragraph still unclosed when the buffer fills triggers forced descent: the buffered prefix runs through the normal paragraph, then line, then sentence ladder, with its end as a descent seam |
| Structure-aware | not supported | `ChunkAsync(TextReader)` throws `InvalidOperationException`: Markdown structure needs the whole document in memory, use `ChunkAsync(string)` |

Every degradation keeps the two hard promises: no chunk exceeds the token budget, and reading never runs more than two segment buffers ahead of the chunks you have consumed.
