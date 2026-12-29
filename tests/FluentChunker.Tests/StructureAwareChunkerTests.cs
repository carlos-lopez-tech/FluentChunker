using FluentChunker.Chunkers.StructureAware;
using FluentChunker.Contracts;
using FluentChunker.Tokenizers;

namespace FluentChunker.Tests
{
    public class StructureAwareChunkerTests
    {
        // Three small paragraphs of about 10 tokens each, themed on the archive/retrieval corpus.
        private const string ParagraphOne = "The team reviewed the reports before the meeting started.";
        private const string ParagraphTwo = "The group compared results from the two search systems.";
        private const string ParagraphThree = "The notes described how context changed across the chunks.";

        // Two flat sections that easily fit a 100-token budget individually AND combined: only a hard seam at the second heading explains getting two chunks out of them.
        private const string TwoSectionDocument =
            "## Retrieval Notes\n\n" + ParagraphOne + "\n\n" +
            "## Ranking Results\n\n" + ParagraphTwo;

        // One section whose heading is deliberately long (about 8 tokens) so that at a 15-token budget the heading never packs together with a paragraph (8 + 12 > 15),
        // and no two paragraphs pack together either (10 + 12 > 15).
        private const string OversizedSection =
            "## Retrieval Notes From The Archive Session\n\n" +
            ParagraphOne + "\n\n" + ParagraphTwo + "\n\n" + ParagraphThree;

        private MicrosoftMLTokenizerAdapter _microsoftMLTokenizer;

        [SetUp]
        public void SetUp()
        {
            _microsoftMLTokenizer = new MicrosoftMLTokenizerAdapter("cl100k_base");
        }

        [Test]
        public async Task Chunk_SentenceCheaperWithItsPrecedingSpace_StaysWithinBudget()
        {
            // Arrange - " Demonstrated words follow after it." costs 7 tokens, but a chunk starting at that sentence drops the space and costs 8
            const string text = "The opening sentence stands here. Demonstrated words follow after it.";
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 7);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.Not.Empty);
                Assert.That(result.Select(c => _microsoftMLTokenizer.CountTokens(c.Text)),
                    Has.All.LessThanOrEqualTo(7));
            }
        }

        [Test]
        public async Task Chunk_EmptyText_ReturnsEmptyList()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync("").ToListAsync();

            // Assert
            Assert.That(result, Is.Empty);
        }

        [Test]
        public async Task Chunk_WhitespaceOnlyText_ReturnsEmptyList()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync("  \n \t \n  ").ToListAsync();

            // Assert
            Assert.That(result, Is.Empty);
        }

        [Test]
        public async Task Chunk_TwoSmallSections_ProducesOneChunkPerSection()
        {
            // Arrange - both sections together are far below the budget; only the hard seam at the second heading forces two chunks
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(TwoSectionDocument).ToListAsync();

            // Assert
            Assert.That(result, Has.Count.EqualTo(2));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Text, Is.EqualTo("## Retrieval Notes\n\n" + ParagraphOne));
                Assert.That(result[1].Text, Is.EqualTo("## Ranking Results\n\n" + ParagraphTwo));
            }
        }

        [Test]
        public async Task Chunk_SectionChunks_CarryHeadingPathMetadata()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(TwoSectionDocument).ToListAsync();

            // Assert
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Metadata["headingPath"].GetString(), Is.EqualTo("Retrieval Notes"));
                Assert.That(result[1].Metadata["headingPath"].GetString(), Is.EqualTo("Ranking Results"));
            }
        }

        [Test]
        public async Task Chunk_NestedHeadings_JoinHeadingPathWithSeparator()
        {
            // Arrange
            var text = "# Archive Study\n\n" +
                       "## Findings\n\n" + ParagraphOne;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert - the h1 section is heading-only, the h2 section carries the full path
            Assert.That(result, Has.Count.EqualTo(2));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Metadata["headingPath"].GetString(), Is.EqualTo("Archive Study"));
                Assert.That(result[1].Metadata["headingPath"].GetString(), Is.EqualTo("Archive Study > Findings"));
            }
        }

        [Test]
        public async Task Chunk_PreambleChunk_HasEmptyHeadingPath()
        {
            // Arrange
            var text = ParagraphOne + "\n\n# Archive Study\n\n" + ParagraphTwo;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            Assert.That(result, Has.Count.EqualTo(2));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Metadata["headingPath"].GetString(), Is.EqualTo(""));
                Assert.That(result[0].Text, Is.EqualTo(ParagraphOne));
            }
        }

        [Test]
        public async Task Chunk_SectionFirstChunk_StartsWithHeadingLine()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(OversizedSection).ToListAsync();

            // Assert
            Assert.That(result[0].Text, Is.EqualTo("## Retrieval Notes From The Archive Session"));
        }

        [Test]
        public async Task Chunk_OversizedSection_SplitsAtBlockBoundaries()
        {
            // Arrange - heading and paragraphs each fit 15 tokens alone, no two fit together
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(OversizedSection).ToListAsync();

            // Assert - one chunk per block, each an exact verbatim slice
            Assert.That(result, Has.Count.EqualTo(4));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[1].Text, Is.EqualTo(ParagraphOne));
                Assert.That(result[2].Text, Is.EqualTo(ParagraphTwo));
                Assert.That(result[3].Text, Is.EqualTo(ParagraphThree));
            }
        }

        [Test]
        public async Task Chunk_OversizedSectionChunks_AllCarryTheSameHeadingPath()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(OversizedSection).ToListAsync();

            // Assert
            foreach (var chunk in result)
            {
                Assert.That(chunk.Metadata["headingPath"].GetString(),
                    Is.EqualTo("Retrieval Notes From The Archive Session"));
            }
        }

        [Test]
        public async Task Chunk_CodeFenceWithBlankLines_StaysWholeWhenItFits()
        {
            // Arrange - the blank line inside the fence would break recursive chunking's paragraph tier; the structure-aware strategy must keep the fence intact
            var text = "## Benchmark Configuration\n\n" +
                       "```text\nmaxTokens: 128\n\noverlap: 16\n```";
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            Assert.That(result, Has.Count.EqualTo(1));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Text, Does.Contain("maxTokens: 128"));
                Assert.That(result[0].Text, Does.Contain("overlap: 16"));
                Assert.That(result[0].Text, Does.EndWith("```"));
            }
        }

        [Test]
        public async Task Chunk_PlainTextWithoutMarkdown_PacksParagraphsWithEmptyHeadingPath()
        {
            // Arrange
            var text = ParagraphOne + "\n\n" + ParagraphTwo;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert - degrades gracefully: one packed chunk, empty breadcrumb
            Assert.That(result, Has.Count.EqualTo(1));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Text, Is.EqualTo(text));
                Assert.That(result[0].Metadata["headingPath"].GetString(), Is.EqualTo(""));
            }
        }

        [Test]
        public async Task Chunk_AllChunks_HaveZeroOverlapCount()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(OversizedSection).ToListAsync();

            // Assert - this strategy has no overlap by design
            foreach (var chunk in result)
            {
                Assert.That(chunk.OverlapCount, Is.Zero);
            }
        }

        [Test]
        public async Task Chunk_MultipleChunks_HasSequentialIndices()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(OversizedSection).ToListAsync();

            // Assert
            for (var i = 0; i < result.Count; i++)
            {
                Assert.That(result[i].Index, Is.EqualTo(i));
            }
        }

        [Test]
        public async Task Chunk_PackedChunks_RespectTokenBudget()
        {
            // Arrange
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(OversizedSection).ToListAsync();

            // Assert
            foreach (var chunk in result)
            {
                Assert.That(chunk.TokenCount, Is.LessThanOrEqualTo(15));
            }
        }

        // One paragraph of three sentences (about 25 tokens): oversized for a 15-token budget, while each sentence alone fits it.
        private const string ThreeSentenceParagraph =
            "The team compared several embedding models. Retrieval quality improved with token overlap. " +
            "Smaller chunks sharpened ranking precision.";

        // A single sentence (about 24 tokens) with no internal structure at all: forces the token-window floor for any budget below its size.
        private const string RunOnSentence =
            "The archive team spent the entire morning comparing retrieval pipelines and embedding " +
            "models while debating how overlapping chunks preserved context across long documents.";

        [Test]
        public async Task Chunk_OversizedParagraph_DescendsToWholeSentences()
        {
            // Arrange - the paragraph exceeds 15 tokens, its sentences do not
            var text = "## Overlap Findings\n\n" + ThreeSentenceParagraph;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert - after the heading chunk, every chunk is sentence-aligned and a verbatim slice of the source (token windows would cut mid-word and decode)
            Assert.That(result, Has.Count.GreaterThan(1));
            using (Assert.EnterMultipleScope())
            {
                foreach (var chunk in result.Skip(1))
                {
                    Assert.That(chunk.Text, Does.EndWith("."));
                    Assert.That(text, Does.Contain(chunk.Text));
                }
            }
        }

        [Test]
        public async Task Chunk_OversizedSentence_FallsBackToBalancedTokenWindows()
        {
            // Arrange - a single sentence over budget has no structure left to split on
            var text = "## Archive Session\n\n" + RunOnSentence;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert - heading chunk plus at least two window chunks, all within budget
            Assert.That(result, Has.Count.GreaterThanOrEqualTo(3));
            using (Assert.EnterMultipleScope())
            {
                foreach (var chunk in result)
                {
                    Assert.That(chunk.TokenCount, Is.LessThanOrEqualTo(15));
                    Assert.That(chunk.Metadata["headingPath"].GetString(), Is.EqualTo("Archive Session"));
                }
            }
        }

        // Row lengths differ on purpose, so evenly sized windows cannot land between two rows by accident.
        [TestCase("\n")]
        [TestCase("\r\n")]
        public async Task Chunk_OversizedTable_CutsBetweenRows(string newLine)
        {
            // Arrange - one token per character, so 60 tokens fit the header, the delimiter row and one data row, or two data rows
            string[] rows =
            [
                "| Strategy | Recall |",
                "| --- | --- |",
                "| fixed-size | 0.71 |",
                "| recursive | 0.83 |",
                "| sentence-aware chunking | 0.79 |",
                "| structure-aware | 0.88 |"
            ];
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 60);

            // Act
            var result = await chunker.ChunkAsync(string.Join(newLine, rows)).ToListAsync();

            // Assert
            Assert.That(result.Select(c => c.Text), Is.EqualTo(new[]
            {
                string.Join(newLine, rows[..3]), string.Join(newLine, rows[3..5]), rows[5]
            }));
        }

        [Test]
        public async Task Chunk_OversizedList_CutsBetweenItems()
        {
            // Arrange - the second item continues on its own line, which must not separate it from its marker
            string[] items =
            [
                "- Index the corpus.",
                "- Execute the query set\n  against both systems.",
                "- Archive the retrieval logs."
            ];
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 50);

            // Act
            var result = await chunker.ChunkAsync(string.Join("\n", items)).ToListAsync();

            // Assert
            Assert.That(result.Select(c => c.Text), Is.EqualTo(items));
        }

        [Test]
        public async Task Chunk_OversizedCodeFence_CutsBetweenLinesAndKeepsIndentation()
        {
            // Arrange
            string[] lines =
            [
                "```python",
                "def recall(hits, relevant):",
                "    found = hits & relevant",
                "",
                "    return len(found) / len(relevant)",
                "```"
            ];
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 45);

            // Act
            var result = await chunker.ChunkAsync(string.Join("\n", lines)).ToListAsync();

            // Assert
            Assert.That(result.Select(c => c.Text), Is.EqualTo(new[]
            {
                string.Join("\n", lines[..2]), lines[2], string.Join("\n", lines[4..])
            }));
        }

        [Test]
        public async Task Chunk_OversizedListItem_CutsBetweenItsNestedItemsAndLines()
        {
            // Arrange - the first item alone is over budget, and so are the nested list and the code block inside it
            var text =
                "- Prepare the run.\n" +
                "  - Load the archive letters.\n" +
                "  - Split them into chunks.\n" +
                "\n" +
                "  ```text\n" +
                "  maxTokens: 128 per chunk\n" +
                "  overlap: 16 between chunks\n" +
                "  ```\n" +
                "- Execute the queries.";
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 40);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            Assert.That(result.Select(c => c.Text), Is.EqualTo(new[]
            {
                "- Prepare the run.",
                "  - Load the archive letters.",
                "  - Split them into chunks.",
                "  ```text\n  maxTokens: 128 per chunk",
                "  overlap: 16 between chunks\n  ```",
                "- Execute the queries."
            }));
        }

        // Markdig reports no content for an item that holds nothing but a link definition, so cutting along its content alone would drop the definition.
        [Test]
        public async Task Chunk_OversizedListItemsWithLinkDefinitions_KeepsTheDefinitions()
        {
            // Arrange
            string[] items =
            [
                "- [archive]: https://example.com/archive",
                "- Read the notes.\n\n  [notes]: https://example.com/notes"
            ];
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 30);

            // Act
            var result = await chunker.ChunkAsync(string.Join("\n", items)).ToListAsync();

            // Assert
            Assert.That(string.Concat(result.Select(c => c.Text)), Is.EqualTo(string.Concat(items)));
        }

        [Test]
        public async Task Chunk_TableRowOverBudget_FallsBackToTokenWindowsForThatRowOnly()
        {
            // Arrange
            const string longRow = "| structure-aware | keeps every section of a document apart |";
            string[] rows = ["| Strategy | Note |", "| --- | --- |", longRow, "| recursive | fast |"];
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 40);

            // Act
            var result = await chunker.ChunkAsync(string.Join("\n", rows)).ToListAsync();

            // Assert
            Assert.That(result, Has.Count.EqualTo(4));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Text, Is.EqualTo("| Strategy | Note |\n| --- | --- |"));
                Assert.That(result[1].Text + result[2].Text, Is.EqualTo(longRow));
                Assert.That(result[3].Text, Is.EqualTo("| recursive | fast |"));
                Assert.That(result.Select(c => c.TokenCount), Has.All.LessThanOrEqualTo(40));
            }
        }

        [Test]
        public async Task Chunk_OversizedCodeFence_StaysWithinBudgetAndKeepsHeadingPath()
        {
            // Arrange
            var fenceLines = string.Join("\n",
                Enumerable.Range(1, 30).Select(i => $"retrieval-metric-{i}: score"));
            var text = "## Benchmark Configuration\n\n```text\n" + fenceLines + "\n```";
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 20);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            Assert.That(result, Has.Count.GreaterThan(2));
            using (Assert.EnterMultipleScope())
            {
                foreach (var chunk in result)
                {
                    Assert.That(chunk.TokenCount, Is.LessThanOrEqualTo(20));
                    Assert.That(chunk.OverlapCount, Is.Zero);
                    Assert.That(chunk.SliceOf(text), Is.EqualTo(chunk.Text));
                    Assert.That(chunk.Metadata["headingPath"].GetString(),
                        Is.EqualTo("Benchmark Configuration"));
                }
            }
        }

        [Test]
        public async Task Chunk_SmallBlocksAroundOversizedParagraph_StayInTheirOwnChunks()
        {
            // Arrange - plain text: small paragraph, oversized run-on paragraph, small paragraph; the small ones must never merge across the descent seam
            var text = ParagraphOne + "\n\n" + RunOnSentence + "\n\n" + ParagraphTwo;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 15);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            Assert.That(result, Has.Count.GreaterThanOrEqualTo(4));
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result[0].Text, Is.EqualTo(ParagraphOne));
                Assert.That(result[^1].Text, Is.EqualTo(ParagraphTwo));
            }
        }

        // At maxTokens 6, "Vgl. Abschnitt 3 im Buch." only stays together when "Vgl" is registered as an abbreviation; without the guard the first sentence chunk is exactly "Vgl." (same proven sizing as the sentence-aware builder test).
        [Test]
        public async Task Chunk_CustomAbbreviation_SuppressesFalseSentenceBreakDuringDescent()
        {
            // Arrange
            var text = "Vgl. Abschnitt 3 im Buch. Weiter geht es.";
            var abbreviations = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Vgl" };
            var unguarded = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 6);
            var guarded = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 6, abbreviations);

            // Act
            var unguardedResult = await unguarded.ChunkAsync(text).ToListAsync();
            var guardedResult = await guarded.ChunkAsync(text).ToListAsync();

            // Assert
            using (Assert.EnterMultipleScope())
            {
                Assert.That(unguardedResult[0].Text, Is.EqualTo("Vgl."));
                Assert.That(guardedResult[0].Text, Is.Not.EqualTo("Vgl."));
            }
        }

        [TestCase("\n")]
        [TestCase("\r\n")]
        public async Task Chunk_LinkDefinitionsUnderLaterHeading_ProducesOneVerbatimChunkPerSection(string newLine)
        {
            // Arrange
            var firstSection = string.Join(newLine, "## Retrieval Notes", "", "The team searched the [archive].");
            var secondSection = string.Join(newLine, "## Ranking Results", "", "The group compared both [systems].", "",
                "[archive]: https://example.com/archive", "[systems]: https://example.com/systems");
            var text = firstSection + newLine + newLine + secondSection + newLine;
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Select(c => c.Text), Is.EqualTo(new[] { firstSection, secondSection }));
                Assert.That(result.Select(c => c.SliceOf(text)), Is.EqualTo(result.Select(c => c.Text)));
            }
        }

        // The definition is longer than the text before it, the case that did not throw but silently left the definition out of the output.
        [Test]
        public async Task Chunk_LinkDefinitionLongerThanPrecedingText_KeepsTheDefinition()
        {
            // Arrange
            var text = "## Notes\n\nSee the [archive].\n\n[archive]: https://example.com/archive";
            var chunker = new StructureAwareChunker(_microsoftMLTokenizer, maxTokens: 100);

            // Act
            var result = await chunker.ChunkAsync(text).ToListAsync();

            // Assert
            Assert.That(result.Select(c => c.Text), Is.EqualTo(new[] { text }));
        }

        // Each definition is 38 characters, so a 40-token budget at one token per character fits exactly one.
        [Test]
        public async Task Chunk_LinkDefinitionsOverBudget_SplitsBetweenDefinitions()
        {
            // Arrange
            string[] definitions =
            [
                "[archive]: https://example.com/archive",
                "[systems]: https://example.com/systems",
                "[reports]: https://example.com/reports"
            ];
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 40);

            // Act
            var result = await chunker.ChunkAsync(string.Join("\n", definitions)).ToListAsync();

            // Assert
            Assert.That(result.Select(c => c.Text), Is.EqualTo(definitions));
        }

        // One token per character with an exact round trip, so packing math is predictable and the round-trip guard stays quiet.
        private sealed class CharTokenizer : FluentChunker.Tokenizers.ITokenizer
        {
            public IReadOnlyList<int> Encode(string text)
            {
                var tokens = new int[text.Length];

                for (var i = 0; i < text.Length; i++)
                {
                    tokens[i] = text[i];
                }

                return tokens;
            }

            public string Decode(IReadOnlyList<int> tokens)
            {
                var decoded = new System.Text.StringBuilder();

                foreach (var token in tokens)
                {
                    decoded.Append((char)token);
                }

                return decoded.ToString();
            }

            public int CountTokens(string text) => text.Length;
        }

        // Two sections of at most 23 characters each, so a 30-token budget packs each section into exactly one chunk and sections are hard seams, giving exactly two chunks.
        private const string TwoSectionMarkdown = "# Alpha\n\nIndexing note.\n\n# Beta\n\nRanking note.";

        [Test]
        public async Task ChunkAsync_EmptyText_YieldsNothing()
        {
            // Arrange
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 30);

            // Act
            var result = await chunker.ChunkAsync(string.Empty).ToListAsync();

            // Assert
            Assert.That(result, Is.Empty);
        }

        [Test]
        public void ChunkAsync_PreCancelledToken_ThrowsBeforeFirstChunk()
        {
            // Arrange
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 30);
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var consumed = new List<Chunk>();

            // Act
            async Task Consume()
            {
                await foreach (var chunk in chunker.ChunkAsync(TwoSectionMarkdown, cts.Token))
                {
                    consumed.Add(chunk);
                }
            }

            // Assert
            Assert.ThrowsAsync<OperationCanceledException>(Consume);
            Assert.That(consumed, Is.Empty);
        }

        [Test]
        public void ChunkAsync_TokenCancelledMidEnumeration_StopsBeforeNextChunk()
        {
            // Arrange
            var chunker = new StructureAwareChunker(new CharTokenizer(), maxTokens: 30);
            using var cts = new CancellationTokenSource();
            var consumed = new List<Chunk>();

            // Act
            async Task Consume()
            {
                await foreach (var chunk in chunker.ChunkAsync(TwoSectionMarkdown, cts.Token))
                {
                    consumed.Add(chunk);
                    cts.Cancel();
                }
            }

            // Assert
            Assert.ThrowsAsync<OperationCanceledException>(Consume);
            Assert.That(consumed, Has.Count.EqualTo(1));
        }
    }
}
