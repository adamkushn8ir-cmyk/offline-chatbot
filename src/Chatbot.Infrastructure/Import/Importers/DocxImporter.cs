using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Datasets;
using Chatbot.Domain.Datasets;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Chatbot.Infrastructure.Import.Importers;

/// <summary>
/// Extracts text from Word documents, one segment per paragraph.
/// </summary>
/// <remarks>
/// Tracks the current heading as paragraphs are read, so body text inherits the section it sits
/// under. That section title becomes part of the citation and gives retrieval a useful signal
/// for questions phrased in terms of a document's structure ("what does the pricing section say").
/// </remarks>
internal sealed class DocxImporter : IDataImporter
{
    public bool CanHandle(string fileExtension) =>
        string.Equals(fileExtension, ".docx", StringComparison.OrdinalIgnoreCase);

    public async Task<ImportedData> ImportAsync(Stream file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        // The Open XML SDK opens a package, which needs random access; a staging or network
        // stream may not be seekable.
        if (file.CanSeek)
        {
            return Read(file, cancellationToken);
        }

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);

        return Read(buffer, cancellationToken);
    }

    /// <summary>
    /// Reads the whole document from a seekable stream. Extraction is CPU-bound and entirely
    /// synchronous, so there is nothing here to await.
    /// </summary>
    private static ImportedData Read(Stream source, CancellationToken cancellationToken)
    {
        source.Position = 0;

        using var document = OpenDocument(source);

        var body = document.MainDocumentPart?.Document.Body;
        if (body is null)
        {
            throw new DataProcessingException("This Word document contains no readable content.");
        }

        var segments = new List<ImportedSegment>();
        string? currentSection = null;

        foreach (var paragraph in body.Descendants<Paragraph>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var text = ReadParagraphText(paragraph);
            if (text.Length == 0)
            {
                continue;
            }

            if (IsHeading(paragraph))
            {
                // The heading is kept as a segment too: it is often the most direct answer
                // to a question about what the document covers.
                currentSection = text;
            }

            segments.Add(new ImportedSegment(text) { SectionTitle = currentSection });
        }

        if (segments.Count == 0)
        {
            throw new DataProcessingException("No text could be extracted from this Word document.");
        }

        return new ImportedData(
            DatasetContentKind.Documents,
            [new ImportedDocument("Document", segments)],
            RecordCount: segments.Count);
    }

    private static WordprocessingDocument OpenDocument(Stream source)
    {
        try
        {
            return WordprocessingDocument.Open(source, isEditable: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DataProcessingException(
                "This Word document could not be opened. It may be corrupt or password-protected.");
        }
    }

    /// <summary>
    /// Concatenates the paragraph's text runs. Word splits a sentence across runs whenever
    /// formatting changes, so reading runs individually would fragment ordinary prose.
    /// </summary>
    private static string ReadParagraphText(Paragraph paragraph) =>
        string.Concat(paragraph.Descendants<Text>().Select(text => text.Text)).Trim();

    /// <summary>
    /// Detects a heading by paragraph style. Word stores built-in heading styles with ids like
    /// <c>Heading1</c>; custom templates commonly follow the same convention.
    /// </summary>
    private static bool IsHeading(Paragraph paragraph)
    {
        var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
        return styleId is not null
            && styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase);
    }
}
