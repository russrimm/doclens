using DocLens.Core.Configuration;
using DocLens.Core.Documents;
using DocLens.Ingestion.Chunking;
using DocLens.Ingestion.Tokenization;

namespace DocLens.Tests;

public class ChunkerTests
{
    private static readonly TiktokenTokenCounter Tokens = new();

    private static TokenAwareChunker Create(int chunk = 500, int overlap = 80) =>
        new(Tokens, new RagOptions { ChunkTokens = chunk, ChunkOverlapTokens = overlap });

    private static string Paragraph(string prefix, int sentences) =>
        string.Join(" ", Enumerable.Range(1, sentences).Select(i => $"{prefix} sentence number {i} describes item {i} in some detail."));

    [Fact]
    public void Empty_text_produces_no_chunks()
    {
        var chunks = Create().Chunk("d1", "a.txt", [new ExtractedSection("   \n\n  ")]);
        Assert.Empty(chunks);
    }

    [Fact]
    public void Short_text_is_a_single_chunk()
    {
        var chunks = Create().Chunk("d1", "a.txt", [new ExtractedSection("Hello world. This is short.")]);
        var chunk = Assert.Single(chunks);
        Assert.Equal("d1-0", chunk.Id);
        Assert.Equal(0, chunk.ChunkIndex);
        Assert.Contains("Hello world.", chunk.Content);
    }

    [Fact]
    public void Long_text_is_split_and_each_chunk_respects_the_token_limit()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 12).Select(i => Paragraph($"Paragraph {i}", 6)));
        var chunks = Create(120, 30).Chunk("d1", "a.txt", [new ExtractedSection(text)]);

        Assert.True(chunks.Count > 2, $"expected several chunks, got {chunks.Count}");
        Assert.All(chunks, c => Assert.True(Tokens.CountTokens(c.Content) <= 120, $"chunk too large: {Tokens.CountTokens(c.Content)}"));
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(c => c.ChunkIndex));
    }

    [Fact]
    public void Consecutive_chunks_overlap()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 10).Select(i => Paragraph($"Paragraph {i}", 5)));
        var chunks = Create(120, 40).Chunk("d1", "a.txt", [new ExtractedSection(text)]);

        Assert.True(chunks.Count >= 2);
        for (var i = 1; i < chunks.Count; i++)
        {
            // The next chunk starts by repeating text from the end of the previous chunk.
            var firstSentence = chunks[i].Content.Split(". ")[0].Trim();
            Assert.Contains(firstSentence, chunks[i - 1].Content);
        }
    }

    [Fact]
    public void Zero_overlap_does_not_repeat_sentences()
    {
        var text = string.Join("\n\n", Enumerable.Range(1, 8).Select(i => Paragraph($"Paragraph {i}", 5)));
        var chunks = Create(120, 0).Chunk("d1", "a.txt", [new ExtractedSection(text)]);

        var all = chunks.SelectMany(c => SentenceBreaks(c.Content)).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void Chunks_never_cross_pdf_pages()
    {
        var sections = new[]
        {
            new ExtractedSection("Page one text about apples.", 1),
            new ExtractedSection("Page two text about oranges.", 2),
            new ExtractedSection("Page three text about pears.", 3),
        };

        var chunks = Create().Chunk("doc", "fruit.pdf", sections);

        Assert.Equal(3, chunks.Count);
        Assert.Equal([1, 2, 3], chunks.Select(c => c.PageNumber!.Value));
        Assert.DoesNotContain("oranges", chunks[0].Content);
        Assert.Equal([0, 1, 2], chunks.Select(c => c.ChunkIndex));
    }

    [Fact]
    public void Long_pages_keep_their_page_number_on_every_chunk()
    {
        var page = string.Join("\n\n", Enumerable.Range(1, 10).Select(i => Paragraph($"Page two paragraph {i}", 5)));
        var chunks = Create(100, 20).Chunk("doc", "a.pdf", [new ExtractedSection("Short first page.", 1), new ExtractedSection(page, 2)]);

        Assert.Equal(1, chunks[0].PageNumber);
        Assert.True(chunks.Count > 2);
        Assert.All(chunks.Skip(1), c => Assert.Equal(2, c.PageNumber));
    }

    [Fact]
    public void Markdown_section_path_is_preserved()
    {
        var chunks = Create().Chunk("doc", "readme.md", [new ExtractedSection("Install steps.", null, "Guide > Install")]);
        Assert.Equal("Guide > Install", Assert.Single(chunks).Section);
        Assert.Null(chunks[0].PageNumber);
    }

    [Fact]
    public void Oversized_sentence_is_split_by_tokens()
    {
        var sentence = string.Join(" ", Enumerable.Range(1, 400).Select(i => $"word{i}")) + ".";
        var chunks = Create(60, 10).Chunk("doc", "a.txt", [new ExtractedSection(sentence)]);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(Tokens.CountTokens(c.Content) <= 60));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(100, -1)]
    public void Invalid_sizes_are_rejected(int chunk, int overlap)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Create(chunk, overlap));
    }

    private static List<string> SentenceBreaks(string content) =>
        content.Split([". "], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().TrimEnd('.'))
            .Where(s => s.Length > 0)
            .ToList();
}
