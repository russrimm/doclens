using DocLens.Core.Abstractions;
using Microsoft.ML.Tokenizers;

namespace DocLens.Ingestion.Tokenization;

/// <summary>Offline o200k_base token counting using the bundled vocabulary (no downloads).</summary>
public sealed class TiktokenTokenCounter : ITokenCounter
{
    private readonly TiktokenTokenizer _tokenizer = TiktokenTokenizer.CreateForEncoding("o200k_base");

    public int CountTokens(string text) =>
        string.IsNullOrEmpty(text) ? 0 : _tokenizer.CountTokens(text);

    /// <summary>Splits text into pieces of at most <paramref name="maxTokens"/> tokens, on token boundaries.</summary>
    public IReadOnlyList<string> SplitByTokens(string text, int maxTokens)
    {
        var pieces = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return pieces;
        }

        var ids = _tokenizer.EncodeToIds(text);
        for (var start = 0; start < ids.Count; start += maxTokens)
        {
            var slice = ids.Skip(start).Take(maxTokens).ToArray();
            var piece = _tokenizer.Decode(slice);
            if (!string.IsNullOrWhiteSpace(piece))
            {
                pieces.Add(piece.Trim());
            }
        }

        return pieces;
    }
}
