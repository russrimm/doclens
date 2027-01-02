using System.Text;
using DocLens.Core;
using DocLens.Ingestion.Extractors;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace DocLens.Tests;

public class ExtractorTests
{
    internal static byte[] CreatePdf(params string[] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            var y = 780;
            foreach (var line in text.Split('\n'))
            {
                page.AddText(line, 12, new PdfPoint(40, y), font);
                y -= 18;
            }
        }

        return builder.Build();
    }

    private static MemoryStream Stream(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task Plain_text_is_one_section_without_page_number()
    {
        var sections = await new PlainTextExtractor().ExtractAsync(Stream("First line.\r\nSecond line."), "notes.txt");
        var section = Assert.Single(sections);
        Assert.Null(section.PageNumber);
        Assert.Equal("First line.\nSecond line.", section.Content);
    }

    [Fact]
    public async Task Plain_text_strips_utf8_bom()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("Bom text")).ToArray();
        var sections = await new PlainTextExtractor().ExtractAsync(new MemoryStream(bytes), "bom.txt");
        Assert.Equal("Bom text", Assert.Single(sections).Content);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Plain_text_decodes_bom_marked_utf16_and_utf32(bool bigEndian, bool utf32)
    {
        Encoding encoding = utf32
            ? new UTF32Encoding(bigEndian, byteOrderMark: true, throwOnInvalidCharacters: true)
            : new UnicodeEncoding(bigEndian, byteOrderMark: true, throwOnInvalidBytes: true);
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes("Log: café 😀\r\nNext")).ToArray();

        var sections = await new PlainTextExtractor().ExtractAsync(new MemoryStream(bytes), "log.txt");

        Assert.Equal("Log: café 😀\nNext", Assert.Single(sections).Content);
    }

    [Fact]
    public async Task Markdown_decodes_bom_marked_utf16_before_splitting_headings()
    {
        var encoding = new UnicodeEncoding(false, true, true);
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes("# Guide\r\nRésumé")).ToArray();

        var sections = await new MarkdownExtractor().ExtractAsync(new MemoryStream(bytes), "guide.md");

        var section = Assert.Single(sections);
        Assert.Equal("Guide", section.Section);
        Assert.Equal("Résumé", section.Content);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0xD8 })]
    [InlineData(new byte[] { 0xFE, 0xFF, 0x00 })]
    [InlineData(new byte[] { 0xFF, 0xFE, 0x00, 0x00, 0x00, 0xD8, 0x00, 0x00 })]
    [InlineData(new byte[] { 0x00, 0x00, 0xFE, 0xFF, 0x00, 0x11, 0x00, 0x00 })]
    public async Task Malformed_bom_marked_unicode_is_rejected(byte[] bytes)
    {
        await Assert.ThrowsAsync<DocLensException>(() => new PlainTextExtractor().ExtractAsync(new MemoryStream(bytes), "bad.txt"));
    }

    [Fact]
    public async Task Invalid_utf8_is_rejected()
    {
        var bytes = new byte[] { 0xC3, 0x28 };
        await Assert.ThrowsAsync<DocLensException>(() => new PlainTextExtractor().ExtractAsync(new MemoryStream(bytes), "bad.txt"));
    }

    [Fact]
    public async Task Markdown_is_split_by_heading_with_heading_path()
    {
        const string md = """
            Intro paragraph.

            # Guide
            Guide overview.

            ## Install
            Run the installer.

            ## Use
            Ask questions.

            # FAQ
            Answers.
            """;

        var sections = await new MarkdownExtractor().ExtractAsync(Stream(md), "readme.md");

        Assert.Equal(["", "Guide", "Guide > Install", "Guide > Use", "FAQ"], sections.Select(s => s.Section));
        Assert.Equal("Run the installer.", sections[2].Content);
        Assert.All(sections, s => Assert.Null(s.PageNumber));
    }

    [Fact]
    public void Markdown_headings_inside_code_fences_are_ignored()
    {
        var fence = new string((char)96, 3);
        var md = $"# Title\nBefore\n{fence}\n# not a heading\n{fence}\nAfter";
        var sections = MarkdownExtractor.Split(md);
        var section = Assert.Single(sections);
        Assert.Equal("Title", section.Section);
        Assert.Contains("# not a heading", section.Content);
    }

    [Fact]
    public async Task Pdf_text_is_extracted_per_page_with_page_numbers()
    {
        var pdf = CreatePdf("Alpha content on page one.", "", "Gamma content on page three.");
        var sections = await new PdfExtractor().ExtractAsync(new MemoryStream(pdf), "sample.pdf");

        Assert.Equal(2, sections.Count);
        Assert.Equal(1, sections[0].PageNumber);
        Assert.Equal(3, sections[1].PageNumber);
        Assert.Contains("Alpha content", sections[0].Content);
        Assert.Contains("Gamma content", sections[1].Content);
    }

    [Fact]
    public async Task Pdf_without_text_reports_that_ocr_is_needed()
    {
        var pdf = CreatePdf("", "");
        var ex = await Assert.ThrowsAsync<DocLensException>(() => new PdfExtractor().ExtractAsync(new MemoryStream(pdf), "scan.pdf"));
        Assert.Contains("OCR", ex.Message);
    }

    [Fact]
    public async Task File_renamed_to_pdf_without_signature_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<DocLensException>(() =>
            new PdfExtractor().ExtractAsync(Stream("just text"), "fake.pdf"));
        Assert.Contains("not a valid PDF", ex.Message);
    }

    [Fact]
    public void Resolver_maps_extensions_and_rejects_others()
    {
        var resolver = new TextExtractorResolver([new PdfExtractor(), new PlainTextExtractor(), new MarkdownExtractor()]);
        Assert.IsType<PdfExtractor>(resolver.Resolve("A.PDF"));
        Assert.IsType<PlainTextExtractor>(resolver.Resolve("a.txt"));
        Assert.IsType<MarkdownExtractor>(resolver.Resolve("a.md"));
        Assert.Throws<DocLensException>(() => resolver.Resolve("a.docx"));
    }
}
