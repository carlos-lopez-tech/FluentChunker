using FluentChunker.Chunkers.SentenceAware;

namespace FluentChunker.Chunkers.StructureAware
{
    internal sealed record Section
    {
        public required IReadOnlyList<string> HeadingPath { get; init; }
        public required IReadOnlyList<SectionBlock> Blocks { get; init; }
    }

    // Parts are the pieces an atomic block may be cut into once it exceeds the budget, null when it has no structure to cut along.
    // Together they cover everything in the block except whitespace.
    internal readonly record struct SectionBlock(SentenceSpan Span, bool IsAtomic, IReadOnlyList<SectionBlock>? Parts = null);
}
