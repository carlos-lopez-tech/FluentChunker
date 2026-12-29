using System.Text;
using FluentChunker.Chunkers.SentenceAware;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FluentChunker.Chunkers.StructureAware
{
    // Parses a Markdown document into sections using Markdig.
    // The ONLY type in the library that touches Markdig: everything downstream consumes the Section model,
    // so the parser can be swapped for another implementation without any public API change.
    // Content before the first heading becomes a preamble section with an empty path.
    internal static class MarkdownSectionParser
    {
        private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UsePreciseSourceLocation()
            .UsePipeTables()
            .Build();

        internal static IReadOnlyList<Section> Parse(string text)
        {
            var document = Markdown.Parse(text, Pipeline);

            var sections = new List<Section>();
            var headingTexts = new List<string>();
            var headingLevels = new List<int>();
            var blocks = new List<SectionBlock>();

            foreach (var block in BlocksInSourceOrder(document))
            {
                if (block is HeadingBlock heading)
                {
                    // Close the running section under its own path BEFORE mutating the stack for the new heading.
                    FlushSection(sections, headingTexts, blocks);

                    while (headingLevels.Count > 0 && headingLevels[^1] >= heading.Level)
                    {
                        headingLevels.RemoveAt(headingLevels.Count - 1);
                        headingTexts.RemoveAt(headingTexts.Count - 1);
                    }
                    headingLevels.Add(heading.Level);
                    headingTexts.Add(ExtractHeadingText(heading));

                    // The heading itself is the first unit of its section, atomic like any other non-paragraph block.
                    AddBlock(blocks, text, block, isAtomic: true);
                    continue;
                }

                // Paragraphs are the only block where a mid-block cut still reads as prose.
                AddBlock(blocks, text, block, isAtomic: block is not ParagraphBlock);
            }

            FlushSection(sections, headingTexts, blocks);
            return sections;
        }

        // Markdig gathers every link reference definition of the document into one group, placed where the first one stood and with a span that does not match the source.
        // The definitions inside it do carry correct spans, so each one is returned to where it was written.
        private static IEnumerable<Block> BlocksInSourceOrder(MarkdownDocument document)
        {
            var definitions = new Queue<Block>(document
                .OfType<LinkReferenceDefinitionGroup>()
                .SelectMany(group => group)
                .OrderBy(definition => definition.Span.Start));

            foreach (var block in document)
            {
                if (block is LinkReferenceDefinitionGroup)
                    continue;

                while (definitions.TryPeek(out var definition) && definition.Span.Start < block.Span.Start)
                    yield return definitions.Dequeue();

                // A definition written inside a quote, list or paragraph is already covered by that block's span.
                while (definitions.TryPeek(out var nested) && nested.Span.Start <= block.Span.End)
                    definitions.Dequeue();

                yield return block;
            }

            while (definitions.TryDequeue(out var trailing))
                yield return trailing;
        }

        private static void FlushSection(List<Section> sections, List<string> headingTexts,
            List<SectionBlock> blocks)
        {
            if (blocks.Count == 0)
                return;

            sections.Add(new Section
            {
                HeadingPath = headingTexts.ToArray(),
                Blocks = blocks.ToArray()
            });
            blocks.Clear();
        }

        // Markdig spans are inclusive of their last character.
        // Clamp defensively and trim to content so a chunk built from these spans never starts or ends on separator whitespace.
        private static void AddBlock(List<SectionBlock> blocks, string text, Block block, bool isAtomic)
        {
            var start = block.Span.Start;

            // A fence that is never closed runs to the end of the document, but Markdig ends its span inside the opening line.
            var end = block is FencedCodeBlock { ClosingFencedCharCount: 0 } ? text.Length : block.Span.End + 1;

            if (start < 0 || start >= end)
                return;
            end = Math.Min(end, text.Length);

            while (start < end && char.IsWhiteSpace(text[start]))
                start++;
            while (end > start && char.IsWhiteSpace(text[end - 1]))
                end--;

            if (start >= end)
                return;

            blocks.Add(new SectionBlock(new SentenceSpan(start, end - start), isAtomic));
        }

        // Builds the breadcrumb text from the heading's inline tree: literal text and inline code survive,
        // formatting markers (emphasis, links, backticks) are dropped.
        // Works for ATX and Setext headings alike, unlike slicing the raw source line.
        private static string ExtractHeadingText(HeadingBlock heading)
        {
            var builder = new StringBuilder();
            AppendInlineText(heading.Inline, builder);
            return builder.ToString().Trim();
        }

        private static void AppendInlineText(ContainerInline? container, StringBuilder builder)
        {
            if (container is null)
                return;

            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        builder.Append(literal.Content.ToString());
                        break;
                    case CodeInline code:
                        builder.Append(code.Content);
                        break;
                    case LineBreakInline:
                        builder.Append(' ');
                        break;
                    case ContainerInline nested:
                        AppendInlineText(nested, builder);
                        break;
                }
            }
        }
    }
}
