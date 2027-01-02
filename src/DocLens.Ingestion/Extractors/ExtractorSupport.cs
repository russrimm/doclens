using System.Text;
using DocLens.Core;

namespace DocLens.Ingestion.Extractors;

internal static class ExtractorSupport
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    // UTF-32 LE's BOM starts with the UTF-16 LE BOM, so longer markers must come first.
    private static readonly Encoding[] BomEncodings =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true)
    ];

    public static async Task<byte[]> ReadAllBytesAsync(Stream content, CancellationToken cancellationToken)
    {
        if (content.CanSeek)
        {
            content.Position = 0;
        }

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    public static string DecodeText(byte[] bytes, string fileName)
    {
        var span = bytes.AsSpan();
        Encoding encoding = StrictUtf8;
        foreach (var candidate in BomEncodings)
        {
            var preamble = candidate.Preamble;
            if (span.StartsWith(preamble))
            {
                encoding = candidate;
                span = span[preamble.Length..];
                break;
            }
        }

        try
        {
            return encoding.GetString(span);
        }
        catch (DecoderFallbackException ex)
        {
            throw new DocLensException($"'{fileName}' is not valid text in a supported encoding. Use UTF-8 or BOM-marked UTF-16/UTF-32 and upload it again.", ex);
        }
    }

    public static string NormalizeNewlines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
