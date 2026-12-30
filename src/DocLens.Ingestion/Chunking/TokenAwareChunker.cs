using System.Text;
using System.Text.RegularExpressions;
using DocLens.Core.Abstractions;
using DocLens.Core.Configuration;
using DocLens.Core.Documents;
using DocLens.Ingestion.Tokenization;

namespace DocLens.Ingestion.Chunking;

/// <summary>
/// Token-aware overlapping chunker. Prefers paragraph boundaries, then sentences, and splits a
/// sentence by tokens only when it is longer than a whole chunk. Never crosses section boundaries,
/// so PDF chunks stay on one page and Markdown chunks stay in one heading section.
/// </summary>
public sealed partial class TokenAwareChunker : IChunker
{
    private readonly ITokenCounter _tokens;
    private readonly TiktokenTokenCounter? _splitter;
    private readonly int _chunkTokens;
    private readonly int _overlapTokens;

    public TokenAwareChunker(ITokenCounter tokens, RagOptions options)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ChunkTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ChunkTokens must be positive.");
        }

        if (options.ChunkOverlapTokens < 0 || options.ChunkOverlapTokens >= options.ChunkTokens)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ChunkOverlapTokens must be between 0 and ChunkTokens - 1.");
        }

        _tokens = tokens;
        _splitter = tokens as TiktokenTokenCounter;
        _chunkTokens = options.ChunkTokens;
        _overlapTokens = options.ChunkOverlapTokens;
    }

    [GeneratedRegex(@"\n\s*\n+")]
    private static partial Regex ParagraphBreak();

    [GeneratedRegex(@"(?<=[.!?])\s+(?=\S)")]
    private static partial Regex SentenceBreak();

    private sealed record Unit(string Text, string SeparatorBefore, int Tokens);

    public IReadOnlyList<DocumentChunk> Chunk(string docId, string filename, IReadOnlyList<ExtractedSection> sections)
    {
        var chunks = new List<DocumentChunk>();
        var index = 0;

        foreach (var section in sections)
        {
            foreach (var content in ChunkSection(section.Content))
            {
                chunks.Add(new DocumentChunk
                {
                    DocId = docId,
                    Filename = filename,
                    PageNumber = section.PageNumber,
                    ChunkIndex = index++,
                    Section = section.Section,
                    Content = content,
                });
            }
        }

        return chunks;
    }

    private IEnumerable<string> ChunkSection(string text)
    {
        var units = BuildUnits(text);
        var results = new List<string>();
        var current = new List<Unit>();
        var freshSinceEmit = false;

        string Render(IReadOnlyList<Unit> list)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(list[i].SeparatorBefore);
                }

                sb.Append(list[i].Text);
            }

            return sb.ToString().Trim();
        }

        int TokensOf(IReadOnlyList<Unit> list) => list.Count == 0 ? 0 : _tokens.CountTokens(Render(list));

        void Emit()
        {
            var rendered = Render(current);
            if (rendered.Length > 0)
            {
                results.Add(rendered);
            }
        }

        foreach (var unit in units)
        {
            if (current.Count > 0 && TokensOf([.. current, unit]) > _chunkTokens)
            {
                if (freshSinceEmit)
                {
                    Emit();
                }

                // Build the overlap from the tail of the previous chunk.
                var overlap = new List<Unit>();
                for (var i = current.Count - 1; i >= 0; i--)
                {
                    var candidate = new List<Unit> { current[i] };
                    candidate.AddRange(overlap);
                    if (TokensOf(candidate) > _overlapTokens)
                    {
                        break;
                    }

                    overlap = candidate;
                }

                // Make sure the overlap plus the new unit still fits in one chunk.
                while (overlap.Count > 0 && TokensOf([.. overlap, unit]) > _chunkTokens)
                {
                    overlap.RemoveAt(0);
                }

                current = overlap;
                freshSinceEmit = false;
            }

            current.Add(unit);
            freshSinceEmit = true;
        }

        if (current.Count > 0 && freshSinceEmit)
        {
            Emit();
        }

        return results;
    }

    private List<Unit> BuildUnits(string text)
    {
        var units = new List<Unit>();
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var paragraphs = ParagraphBreak().Split(normalized);

        foreach (var rawParagraph in paragraphs)
        {
            var paragraph = rawParagraph.Trim();
            if (paragraph.Length == 0)
            {
                continue;
            }

            var first = true;
            foreach (var rawSentence in SentenceBreak().Split(paragraph))
            {
                var sentence = rawSentence.Trim();
                if (sentence.Length == 0)
                {
                    continue;
                }

                var separator = units.Count == 0 ? "" : first ? "\n\n" : " ";
                first = false;
                AddSentence(units, sentence, separator);
            }
        }

        return units;
    }

    private void AddSentence(List<Unit> units, string sentence, string separator)
    {
        var count = _tokens.CountTokens(sentence);
        if (count <= _chunkTokens)
        {
            units.Add(new Unit(sentence, separator, count));
            return;
        }

        // Oversized sentence: split on token boundaries (or words when no tokenizer splitter exists).
        var pieces = _splitter is not null
            ? _splitter.SplitByTokens(sentence, Math.Max(1, _chunkTokens - _overlapTokens))
            : SplitByWords(sentence);

        var firstPiece = true;
        foreach (var piece in pieces)
        {
            units.Add(new Unit(piece, firstPiece ? separator : " ", _tokens.CountTokens(piece)));
            firstPiece = false;
        }
    }

    private List<string> SplitByWords(string sentence)
    {
        var pieces = new List<string>();
        var sb = new StringBuilder();
        var budget = Math.Max(1, _chunkTokens - _overlapTokens);
        foreach (var word in sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = sb.Length == 0 ? word : sb + " " + word;
            if (sb.Length > 0 && _tokens.CountTokens(candidate) > budget)
            {
                pieces.Add(sb.ToString());
                sb.Clear();
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(word);
        }

        if (sb.Length > 0)
        {
            pieces.Add(sb.ToString());
        }

        return pieces;
    }
}
