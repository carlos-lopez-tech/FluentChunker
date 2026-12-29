# Chunking Strategies

How each strategy decides where to cut, what it guarantees, and where its limits are.  
To pick one, start with the comparison table in the [README](../README.md#choosing-a-strategy).

- [Fixed-size chunking](#fixed-size-chunking)
- [Sentence-aware chunking](#sentence-aware-chunking)
- [Recursive chunking](#recursive-chunking)
- [Structure-aware chunking (Markdown)](#structure-aware-chunking-markdown)

## Fixed-Size Chunking

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(1024))
    .Build();

var chunks = await pipeline
    .ChunkAsync(text, cancellationToken)
    .ToListAsync(cancellationToken);
```

### With overlap

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(512)
        .WithOverlap(128))
    .Build();

var chunks = await pipeline
    .ChunkAsync(text, cancellationToken)
    .ToListAsync(cancellationToken);
```

## Sentence-Aware Chunking

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithSentenceAwareChunking()
        .WithMaxTokenSize(512)
        .WithOverlap(50)
        .AddAbbreviations("Vgl.", "sog."))   // optional, additive to the built-in list
    .Build();

var chunks = await pipeline
    .ChunkAsync(document, cancellationToken)
    .ToListAsync(cancellationToken);
```

Chunks contain whole sentences and are verbatim slices of the source text: whitespace and paragraph breaks between packed sentences are preserved exactly, not re-joined or trimmed.  
Every chunk's `TokenCount` stays within the configured max at any max token size of 4 or above: a sentence that alone exceeds the budget is split into evenly-sized token windows as a fallback (with `OverlapCount = 0` on those windows).  
Fallback windows are sliced from the source like every other chunk, and every boundary lands on a cut that does not fall inside a character, so the windows reconstruct the sentence exactly. 
Do not trim them before joining.

`WithOverlap(n)` carries whole trailing sentences into the next chunk, as many as fit within `n` tokens. 
`OverlapCount` reports the tokens carried *into* a chunk (0 on the first chunk), the same semantics both strategies use.

**Language support:** works with no configuration for bicameral scripts (Latin, Greek, Cyrillic) using `. ! ?`, and for caseless scripts, where a letter with no case counts as a valid sentence start.  
Recognized terminators are `. ! ?`, the Arabic question mark `؟`, the Urdu full stop `۔`, the Devanagari danda `।` and double danda `॥`, and the fullwidth forms `。 ！ ？ ．`. 
The fullwidth forms end a sentence unconditionally, since CJK is written without spaces between sentences. 
This covers Chinese, Japanese, Hindi, Urdu, Arabic, Hebrew and Thai alongside the European languages, including a passage of one script quoted inside a document written in another.  
Uppercase detection is Unicode-aware, and `¿ ¡ « „` are recognized as valid sentence openers (Spanish/French/German). 
A built-in abbreviation guard covers common EN/DE/FR/ES abbreviations (`Dr`, `Mr`, `Nr`, `bzw`, `M`, `Sra`, etc.); extend it with `.AddAbbreviations(...)`; entries may include a trailing dot, and matching is case-insensitive.

**Known limitations:** German ordinal periods (e.g. "am 3. Oktober") are falsely split; no code disambiguates them from sentence ends.  
The ellipsis `…` is not treated as a terminator, since it is at least as often mid-sentence as sentence-ending.  
CJK quote brackets (`」』】》`) are not kept attached to the sentence they close, so a closing bracket starts the following sentence.  
Thai has no sentence terminator of its own, so Thai text splits only where other punctuation appears.

## Recursive Chunking

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithRecursiveChunking()
        .WithMaxTokenSize(512)
        .WithOverlap(64)
        .AddAbbreviations("Vgl.", "sog."))   // optional, feeds the sentence tier
    .Build();

var chunks = await pipeline
    .ChunkAsync(document, cancellationToken)
    .ToListAsync(cancellationToken);
```

The document is split along a fixed hierarchy of structural separators: **paragraphs** (blank-line separated), then **lines**, then **sentences** (using the same abbreviation-aware detection as sentence-aware chunking), then **balanced token windows** as a last resort.  
Only a unit that *alone* exceeds the max token size descends to the next level; adjacent small units are packed together up to the budget.  
Chunks never merge across a descent boundary: a small paragraph before or after an oversized one always stays in its own chunk, so every chunk respects the largest structural boundary possible.

Chunks are verbatim slices of the source (interior line breaks preserved), token-window fallback chunks included, since every boundary lands on a cut that does not fall inside a character, exactly like the sentence-aware fallback.

`WithOverlap(n)` carries whole trailing units (paragraphs, lines or sentences) into the next chunk, as many as fit within `n` tokens.  
Overlap applies *within* a packing run and **resets to zero at every structural seam** (before the first chunk inside an oversized unit, after the last one, and around token-window fallbacks), so carried context always comes from the same structural region.  
`OverlapCount` reports the tokens carried *into* a chunk (0 on the first chunk and wherever a seam resets it).

## Structure-Aware Chunking (Markdown)

```csharp
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithStructureAwareChunking()
        .WithMaxTokenSize(512)
        .AddAbbreviations("Vgl.", "sog."))   // optional, feeds the sentence descent
    .Build();

var chunks = pipeline.ChunkAsync(markdownDocument, cancellationToken);

await foreach (var chunk in chunks)
{
    var headingPath = chunk.Metadata["headingPath"].GetString();
    var preview = chunk.Text[..Math.Min(60, chunk.Text.Length)];

    Console.WriteLine($"[{headingPath}] {preview}");
}
```

Designed for Markdown content: every heading (ATX `#`..`######` or Setext underline) starts a new section, and **sections are hard boundaries**: a chunk never spans two sections, even small neighboring ones.  
Every chunk carries its heading breadcrumb in `Metadata["headingPath"]` (heading texts joined with `" > "`, empty for content before the first heading), a reserved key for this strategy.  
Code fences, tables, lists and quotes are atomic: never split while they fit the budget, so a fence containing blank lines stays whole where recursive chunking's paragraph tier would cut it.  

A block that exceeds the budget on its own is cut along its own structure:

| Oversized block | Cut between |
|---|---|
| Paragraph | sentences |
| Table | rows |
| List | items; an item that is itself too large is cut between its nested items and blocks |
| Code block | lines, keeping their indentation |

Whatever is still too large (a single sentence, row, code line or item text, a heading or a quote) falls back to balanced token windows, sliced from the source like the other strategies' fallbacks.

The header row of an oversized table appears only in the first chunk of that table. Repeating it would break the guarantee that `Text` is a verbatim slice of the document (see `SliceOf`).

**No overlap by design:** structure is the sole boundary authority, so this strategy's builder path does not offer `WithOverlap` (misuse is a compile error) and `OverlapCount` is always `0`.  
Use recursive or sentence-aware chunking when overlap continuity matters.

**Plain text degrades gracefully** (Markdown is a superset of plain text, so nothing throws): the whole document becomes one heading-less section packed by paragraphs, with an empty `headingPath` on every chunk, which doubles as the "no structure found" signal.  
For plain-text corpora, `WithRecursiveChunking()` is the better choice; route by file type in your ingestion code, as the sample project does (`testfile.md` → structure-aware, `testfile.txt` → the other strategies).
