# Tokenizers

How to count tokens the way your model does, which is what makes a chunk budget mean anything.

- [Built-in adapter](#built-in-adapter)
- [Choosing an encoding](#choosing-an-encoding)
- [Non-Latin scripts cost 2x to 5x more tokens](#non-latin-scripts-cost-2x-to-5x-more-tokens)
- [Sizing against a non-OpenAI model](#sizing-against-a-non-openai-model)
- [The round-trip requirement](#the-round-trip-requirement)
- [Custom tokenizers](#custom-tokenizers)

## Built-In Adapter

FluentChunker includes built-in support for [Microsoft.ML.Tokenizers](https://www.nuget.org/packages/Microsoft.ML.Tokenizers), enabling accurate token counting for OpenAI models:

```csharp
// cl100k_base ships with FluentChunker.
var tokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(1024))
    .Build();
```

Need a different tokenizer?  
Pass any `Microsoft.ML.Tokenizers.Tokenizer` instance to the same adapter (see [Sizing against a non-OpenAI model](#sizing-against-a-non-openai-model) below), or implement `ITokenizer` yourself (see [Custom Tokenizers](#custom-tokenizers)).

## Choosing an Encoding

**Pick the encoding of the model that consumes the chunks.** In a RAG pipeline that is usually two different models: you size chunks against the *embedding* model when indexing, and against the *chat* model when assembling a prompt from retrieved chunks.  
The counts are not interchangeable: the same text can differ by roughly 10% between encodings, in either direction, which is enough to push prose chunked to 8,000 tokens past the 8,191 token limit of `text-embedding-3-large`.

| Encoding | Use it when your chunks feed | Included? |
|---|---|---|
| `cl100k_base` | Embedding models: `text-embedding-3-small`, `text-embedding-3-large`, `text-embedding-ada-002`. Also legacy chat: GPT-4, GPT-3.5 | **Yes** |
| `o200k_base` | GPT-4o and the newer chat and reasoning models | No, add the matching data package |
| Every other encoding | The legacy GPT-3 and Codex models, and anything else | No, add the matching data package |

The encoding is a property of the model, not of the task, so check the model card rather than assuming a newer embedding model kept `cl100k_base`.

`cl100k_base` is the encoding FluentChunker ships with, so most examples in this documentation use it.

Any other encoding needs its own `Microsoft.ML.Tokenizers.Data.*` package referenced in your project.  
Without it the constructor throws an `InvalidOperationException` that names the exact package to add, so the failure tells you how to fix it.

## Non-Latin Scripts Cost 2x to 5x More Tokens

**A `maxTokens` value chosen against English is too small for most other scripts.** Tiktoken encodings are trained predominantly on English, so the same content costs far more tokens elsewhere.  
The same sentence, "This is a sentence about the weather today.", translated into each script and counted with `cl100k_base`:

| Script | chars | tokens | tokens/char | vs English |
|---|---|---|---|---|
| English | 43 | 9 | 0.209 | 1.00x |
| Spanish | 41 | 10 | 0.244 | 1.17x |
| German | 44 | 12 | 0.273 | 1.30x |
| Russian | 36 | 16 | 0.444 | 2.12x |
| Arabic | 24 | 18 | 0.750 | 3.58x |
| Greek | 44 | 36 | 0.818 | 3.91x |
| Japanese | 17 | 15 | 0.882 | 4.22x |
| Thai | 36 | 34 | 0.944 | 4.51x |
| Korean | 20 | 19 | 0.950 | 4.54x |
| Hindi | 38 | 38 | 1.000 | 4.78x |
| Urdu | 38 | 39 | 1.026 | 4.90x |
| Hebrew | 28 | 29 | 1.036 | 4.95x |
| Chinese | 14 | 15 | 1.071 | 5.12x |

Greek and Russian are affected too, which is easy to overlook because both are cased alphabetic scripts that read as "close to Latin".

**What goes wrong if you ignore this.** Sentence-aware, recursive and structure-aware chunking pack whole units into each chunk.  
A unit that alone exceeds the budget cannot be packed, so it falls back to token windows, which cut mid-sentence and mid-word.  
Set `WithMaxTokenSize(64)` and you get clean one-sentence chunks in English; feed the same pipeline Hindi, where a typical sentence costs 4.8x more, and sentences start exceeding the budget on their own and come back fragmented.  
That is the fallback doing its job, not a detection failure.  
Sentence detection itself works across these scripts without configuration.

**What to do.** Scale `maxTokens` by the multiplier for your corpus rather than reusing an English-derived value, and make sure the budget comfortably exceeds your longest single sentence in the target script.  
Sized that way, sentence-aware chunking reproduces sentence boundaries exactly in Chinese, Japanese, Hindi, Arabic, Hebrew, Urdu, Greek and Russian.  
Note that this is a budget concern only: no chunk ever exceeds `maxTokens`, in any script.

## Sizing Against a Non-OpenAI Model

`MicrosoftMLTokenizerAdapter` also accepts any `Microsoft.ML.Tokenizers.Tokenizer` instance, which covers the tokenizers behind the open embedding models:  
BERT and WordPiece for BGE and E5, SentencePiece for Nomic and Qwen, and the Llama family.

```csharp
using Microsoft.ML.Tokenizers;

// BERT-based embedding models such as BGE and E5
var options = new BertOptions { LowerCaseBeforeTokenization = false };
var bert = BertTokenizer.Create("vocab.txt", options);
var tokenizer = new MicrosoftMLTokenizerAdapter(bert);

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithSentenceAwareChunking()
        .WithMaxTokenSize(512))
    .Build();
```

```csharp
// SentencePiece models such as Nomic and Qwen, and the Llama family
using var model = File.OpenRead("tokenizer.model");
var sentencePiece = SentencePieceTokenizer.Create(model);
var tokenizer = new MicrosoftMLTokenizerAdapter(sentencePiece);
```

## The Round-Trip Requirement

**Check the round trip before you index anything with it.** FluentChunker decodes token runs both to find legal cut points and to measure how far a chunk extends in the source, so it requires a tokenizer whose `Decode` reproduces the encoded text exactly.  
A tokenizer that normalises text still counts tokens correctly, but chunk boundaries are then derived from decoded lengths that drift from the source.

**FluentChunker throws `InvalidOperationException` when that drift changes the decoded length, instead of returning truncated output.** The throw surfaces while the chunk stream is enumerated, at the first affected window, so put your error handling around the `await foreach` (or `ToListAsync`) rather than the `ChunkAsync` call.  
The table below is the behaviour that guard exists to prevent, measured against a `BertTokenizer` whose vocabulary did not cover the text, on a 185-character document at an 8-token budget:

| | Shipped `cl100k_base` | Normalising tokenizer, before the guard |
|---|---|---|
| Chunks produced | 5 | 2 |
| Longest chunk | 42 chars | 180 chars |
| Characters never emitted | 0 | 4, the end of the document |
| Chunks reassemble to the source | Yes | No |

That column now throws rather than returning those chunks.  
Note what did **not** fail while it was silent: `chunk.SliceOf(document) == chunk.Text` held for every chunk in both runs.  
The offsets stay internally consistent, so the obvious sanity check passes on truncated output, and no inspection of the chunks reveals the problem.

**Run the round trip anyway.** The guard compares decoded lengths, so a normalisation that preserves length passes it: BERT lowercasing plain ASCII produces correct chunks and correctly does not throw, but the same tokenizer meeting one out-of-vocabulary word does.  
The guard turns a silent failure into a loud one at chunking time; the round trip tells you before you get there.

Paste this into your own project and run it over a representative sample of your corpus:

```csharp
static string? FindRoundTripFailure(ITokenizer tokenizer, IEnumerable<string> corpus)
{
    foreach (var text in corpus)
    {
        if (tokenizer.Decode(tokenizer.Encode(text)) != text)
            return text;
    }

    return null; // every sample survived the round trip
}
```

The failure is not hypothetical. Two common causes, both reproducible with `BertTokenizer`:

| Cause | Effect on `Decode(Encode(text))` |
|---|---|
| `LowerCaseBeforeTokenization`, on by default for BERT | `"The state of a program."` comes back as `"the state of a program."` |
| A word missing from the vocabulary | That word comes back as `"[UNK]"` |

The first is why the example above sets `LowerCaseBeforeTokenization = false`.  
The second cannot be configured away: it depends on your text matching the model's vocabulary, which is exactly what the check above measures.  
SentencePiece and Llama tokenizers carry their own normalisation, so run the check for those too.  
`cl100k_base`, the encoding FluentChunker ships, round-trips exactly and is covered by the test suite.

## Custom Tokenizers

Implement `ITokenizer` to use your own tokenization logic:

```csharp
public class CustomTokenizer : ITokenizer
{
    public IReadOnlyList<int> Encode(string text) => /* your tokenization */;

    public string Decode(IReadOnlyList<int> tokens) => /* your detokenization */;

    // Called once per candidate chunk, so count directly rather than building the token list when your tokenizer can.
    public int CountTokens(string text) => /* your token count */;
}

var tokenizer = new CustomTokenizer();

var pipeline = ChunkingPipeline.CreateBuilder()
    .UseTokenizer(tokenizer)
    .UseSplitter(s => s
        .WithFixedSizeChunking()
        .WithMaxTokenSize(512))
    .Build();
```

All three methods (`Encode`, `Decode`, `CountTokens`) are required by the `ITokenizer` interface.

The [round-trip requirement](#the-round-trip-requirement) applies to your implementation too: `Decode(Encode(text))` must return `text` exactly.
