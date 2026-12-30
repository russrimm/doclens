using System.Text;
using System.Text.RegularExpressions;
using DocLens.Core.Abstractions;
using DocLens.Core.Documents;

namespace DocLens.Ingestion.Extractors;

/// <summary>Splits Markdown by ATX headings and keeps the heading path as the section.</summary>
public sealed partial class MarkdownExtractor : ITextExtractor
{
    private const string BacktickFence = "\u0060\u0060\u0060";

    public IReadOnlyCollection<string> SupportedExtensions { get; } = [".md", ".markdown"];

    [GeneratedRegex(@"^(#{1,6})\s+(.*?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    public async Task<IReadOnlyList<ExtractedSection>> ExtractAsync(Stream content, string fileName, CancellationToken cancellationToken = default)
    {
        var bytes = await ExtractorSupport.ReadAllBytesAsync(content, cancellationToken).ConfigureAwait(false);
        var text = ExtractorSupport.NormalizeNewlines(ExtractorSupport.DecodeUtf8(bytes, fileName));
        return Split(text);
    }

    private static bool IsFence(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith(BacktickFence, StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal);
    }

    public static IReadOnlyList<ExtractedSection> Split(string text)
    {
        var sections = new List<ExtractedSection>();
        var headings = new List<(int Level, string Title)>();
        var body = new StringBuilder();
        var inFence = false;

        void Flush()
        {
            var content = body.ToString().Trim();
            var path = string.Join(" > ", headings.Select(h => h.Title));
            if (content.Length > 0)
            {
                sections.Add(new ExtractedSection(content, null, path));
            }
            else if (headings.Count > 0 && path.Length > 0)
            {
                // A heading with no body still carries meaning (for example a title); keep it as content.
                sections.Add(new ExtractedSection(headings[^1].Title, null, path));
            }

            body.Clear();
        }

        foreach (var line in text.Split('\n'))
        {
            if (IsFence(line))
            {
                inFence = !inFence;
                body.Append(line).Append('\n');
                continue;
            }

            var match = inFence ? Match.Empty : HeadingRegex().Match(line);
            if (match.Success)
            {
                Flush();
                var level = match.Groups[1].Value.Length;
                while (headings.Count > 0 && headings[^1].Level >= level)
                {
                    headings.RemoveAt(headings.Count - 1);
                }

                headings.Add((level, match.Groups[2].Value.Trim()));
                continue;
            }

            body.Append(line).Append('\n');
        }

        Flush();
        return sections;
    }
}
