using System.Text.Json;
using FluentChunker.Chunkers.SentenceAware;
using FluentChunker.Contracts;
using FluentChunker.Tokenizers;

namespace FluentChunker.Chunkers.StructureAware
{
    /// <summary>
    /// Splits Markdown documents along their explicit structure.
    /// Every heading starts a new section and sections are hard boundaries: a chunk never spans two sections.
    /// Blocks inside a section are packed greedily up to the token budget; atomic blocks (code fences, tables, lists, quotes) are never split while they fit.
    /// An oversized paragraph descends to whole sentences, an oversized table to rows, a list to items and a code block to lines.
    /// Whatever is still oversized falls back to evenly balanced token windows.
    /// Every chunk carries its heading path in <c>Metadata["headingPath"]</c> (empty for content before the first heading).
    /// This strategy applies no overlap: <c>OverlapCount</c> is always 0.
    /// Plain text without Markdown structure degrades gracefully to paragraph packing.
    /// </summary>
    internal class StructureAwareChunker(ITokenizer tokenizer, int maxTokens, IReadOnlySet<string>? additionalAbbreviations = null) : IChunker
    {
        internal const string HeadingPathMetadataKey = "headingPath";
        private const string HeadingPathSeparator = " > ";

        // The two levels the packer works on inside a section.
        // Blocks descend to sentences (paragraphs) or to their parts, which are blocks again; sentences have no smaller structure and fall back to token windows.
        private enum Tier { Blocks, Sentences }

        private readonly ITokenizer _tokenizer = tokenizer;
        private readonly int _maxTokens = maxTokens;
        private readonly IReadOnlySet<string>? _additionalAbbreviations = additionalAbbreviations;

        /// <inheritdoc/>
        public IAsyncEnumerable<Chunk> ChunkAsync(string text, CancellationToken cancellationToken = default) =>
            ChunkStream.Over(token => ChunkCore(text, token), cancellationToken);

        // The Markdig parse deliberately stays upfront: Markdig does not parse incrementally and the document is fully in memory here by definition.
        // It is also the one part of chunking no token can reach, and by a wide margin the largest, so it dominates the wait for the first chunk.
        // Chunks stream per section after the parse.
        private IEnumerable<Chunk> ChunkCore(string text, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(text))
                yield break;

            var sections = MarkdownSectionParser.Parse(text);
            var counter = new ChunkCounter();

            foreach (var section in sections)
            {
                var headingPath = string.Join(HeadingPathSeparator, section.HeadingPath);

                // The heading path is constant within a section, so one immutable instance serves every chunk of it.
                var sectionMetadata = new ChunkMetadata(new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    [HeadingPathMetadataKey] = JsonSerializer.SerializeToElement(headingPath)
                });

                foreach (var chunk in PackRun(text, section.Blocks, Tier.Blocks, sectionMetadata, counter, cancellationToken))
                    yield return chunk;
            }
        }

        // Packs one run of same-level units into chunks.
        // Because every section is packed independently, a chunk can never span two sections: headings are hard seams.
        // A unit that alone exceeds the budget is flushed around and descended into, so units on opposite sides of it never share a chunk.
        private IEnumerable<Chunk> PackRun(
            string text,
            IReadOnlyList<SectionBlock> units,
            Tier tier,
            ChunkMetadata sectionMetadata,
            ChunkCounter counter,
            CancellationToken cancellationToken)
        {
            var tokenCounts = CountUnitTokens(text, units, cancellationToken);
            var buffer = new List<int>();
            var bufferTokens = 0;

            for (var i = 0; i < units.Count; i++)
            {
                if (tokenCounts[i] > _maxTokens)
                {
                    if (buffer.Count > 0)
                        yield return BuildChunk(text, units, buffer, sectionMetadata, counter.Next());
                    buffer.Clear();
                    bufferTokens = 0;

                    foreach (var chunk in Descend(text, units[i], tier, sectionMetadata, counter, cancellationToken))
                        yield return chunk;
                    continue;
                }

                if (buffer.Count > 0 && bufferTokens + tokenCounts[i] > _maxTokens)
                {
                    yield return BuildChunk(text, units, buffer, sectionMetadata, counter.Next());
                    buffer.Clear();
                    bufferTokens = 0;
                }

                buffer.Add(i);
                bufferTokens += tokenCounts[i];
            }

            if (buffer.Count > 0)
                yield return BuildChunk(text, units, buffer, sectionMetadata, counter.Next());
        }

        // An oversized table, list or code block descends to its parts, and an oversized paragraph to its sentences.
        // Everything else (heading, quote, single row, line or sentence) has no smaller level left and goes straight to token windows.
        // See Descend in RecursiveChunker for why a dispatch-only method returns the next level's stream instead of becoming an iterator of its own.
        private IEnumerable<Chunk> Descend(
            string text,
            SectionBlock unit,
            Tier tier,
            ChunkMetadata sectionMetadata,
            ChunkCounter counter,
            CancellationToken cancellationToken)
        {
            if (unit.Parts is not null)
                return PackRun(text, unit.Parts, Tier.Blocks, sectionMetadata, counter, cancellationToken);

            if (tier == Tier.Sentences || unit.IsAtomic)
                return EmitTokenWindows(text, unit.Span, sectionMetadata, counter);

            return PackRun(text, SplitSentences(text, unit.Span), Tier.Sentences, sectionMetadata, counter, cancellationToken);
        }

        // See SplitSentences in RecursiveChunker: the paragraph is split as a standalone copy, then every returned position is shifted by its offset to point back into the document.
        private IReadOnlyList<SectionBlock> SplitSentences(string text, SentenceSpan paragraph)
        {
            var slice = text.Substring(paragraph.Start, paragraph.Length);
            var local = SentenceSplitter.Split(slice, _additionalAbbreviations);

            var mapped = new SectionBlock[local.Count];
            for (var i = 0; i < local.Count; i++)
            {
                // A sentence has no smaller structural level, so it is atomic by definition.
                mapped[i] = new SectionBlock(
                    new SentenceSpan(paragraph.Start + local[i].Start, local[i].Length),
                    IsAtomic: true);
            }

            return mapped;
        }

        // See CountSentenceTokens in SentenceAwareChunker: each unit is budgeted against the worse of the two positions it can occupy, because dropping the whitespace before it can raise its token count rather than lower it.
        private int[] CountUnitTokens(string text, IReadOnlyList<SectionBlock> units, CancellationToken cancellationToken)
        {
            var tokenCounts = new int[units.Count];

            for (var i = 0; i < units.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var unit = units[i].Span;
                var asChunkStart = _tokenizer.CountTokens(text.Substring(unit.Start, unit.Length));

                // The first unit has no preceding whitespace to lose, so it costs the same in either position.
                if (i == 0)
                {
                    tokenCounts[i] = asChunkStart;
                    continue;
                }

                var previousEnd = units[i - 1].Span.End;
                var insideChunk = _tokenizer.CountTokens(text.Substring(previousEnd, unit.End - previousEnd));

                tokenCounts[i] = Math.Max(asChunkStart, insideChunk);
            }

            return tokenCounts;
        }

        private Chunk BuildChunk(
            string text,
            IReadOnlyList<SectionBlock> units,
            List<int> bufferedUnits,
            ChunkMetadata sectionMetadata,
            int index)
        {
            var start = units[bufferedUnits[0]].Span.Start;
            var end = units[bufferedUnits[^1]].Span.End;
            var chunkText = text[start..end];

            return CreateChunk(index, chunkText, _tokenizer.CountTokens(chunkText), sectionMetadata, start, end - start);
        }

        // See EmitOversizedSentence in SentenceAwareChunker: a unit with no smaller structure left is cut into evenly balanced windows that all land on legal cuts, with extents shifted by its start to point back into the document.
        private IEnumerable<Chunk> EmitTokenWindows(
            string text,
            SentenceSpan unit,
            ChunkMetadata sectionMetadata,
            ChunkCounter counter)
        {
            var tokens = _tokenizer.Encode(text.Substring(unit.Start, unit.Length));
            var boundary = new TokenBoundary(_tokenizer, tokens);

            foreach (var window in TokenWindows.Balanced(tokens.Count, unit.Length, _maxTokens, boundary))
            {
                var sourceStart = unit.Start + window.CharStart;

                yield return CreateChunk(counter.Next(), text.Substring(sourceStart, window.CharLength),
                    window.Length, sectionMetadata, sourceStart, window.CharLength);
            }
        }

        private static Chunk CreateChunk(
            int index, 
            string text, 
            int tokenCount, 
            ChunkMetadata sectionMetadata,
            int sourceStart, 
            int sourceLength) =>
            new()
            {
                Index = index,
                Text = text,
                TokenCount = tokenCount,
                OverlapCount = 0,
                SourceStart = sourceStart,
                SourceLength = sourceLength,
                Metadata = sectionMetadata
            };
    }
}
