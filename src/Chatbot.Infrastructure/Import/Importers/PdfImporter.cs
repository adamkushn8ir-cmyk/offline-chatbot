using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Datasets;
using Chatbot.Domain.Datasets;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Chatbot.Infrastructure.Import.Importers;

/// <summary>
/// Extracts text from PDFs, one segment per page.
/// </summary>
/// <remarks>
/// Page-level segmentation is what makes "BusinessPlan.pdf - Page 12" an honest citation: the
/// chunker never merges across a page boundary, so a page number always refers to text that is
/// genuinely on that page.
/// Words are reassembled with a layout-aware extractor rather than read in raw content-stream
/// order, which is frequently not reading order.
/// </remarks>
internal sealed class PdfImporter : IDataImporter
{
    public bool CanHandle(string fileExtension) =>
        string.Equals(fileExtension, ".pdf", StringComparison.OrdinalIgnoreCase);

    public async Task<ImportedData> ImportAsync(Stream file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        // PdfPig needs random access; a network or staging stream may not be seekable.
        if (file.CanSeek)
        {
            return Read(file, cancellationToken);
        }

        await using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);

        return Read(buffer, cancellationToken);
    }

    /// <summary>
    /// Reads the whole document from a seekable stream. Extraction itself is CPU-bound and
    /// entirely synchronous, so there is nothing here to await.
    /// </summary>
    private static ImportedData Read(Stream source, CancellationToken cancellationToken)
    {
        using var document = OpenDocument(source);

        var segments = new List<ImportedSegment>(document.NumberOfPages);
        var warnings = new List<string>();
        var pagesWithoutText = 0;

        for (var pageNumber = 1; pageNumber <= document.NumberOfPages; pageNumber++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var page = document.GetPage(pageNumber);
            var words = NearestNeighbourWordExtractor.Instance.GetWords(page.Letters);
            var text = string.Join(' ', words.Select(word => word.Text)).Trim();

            if (text.Length == 0)
            {
                pagesWithoutText++;
                continue;
            }

            segments.Add(new ImportedSegment(text) { PageNumber = pageNumber });
        }

        if (pagesWithoutText > 0)
        {
            // Almost always a scanned page: there is no text layer to extract, and this
            // application does not perform OCR. Saying so is better than silently
            // producing a dataset that is missing half the document.
            warnings.Add(
                $"{pagesWithoutText:N0} of {document.NumberOfPages:N0} pages contained no extractable text " +
                "(they may be scanned images, which are not read).");
        }

        if (segments.Count == 0)
        {
            throw new DataProcessingException(
                "No text could be extracted from this PDF. If it is a scan, it needs to be converted to a " +
                "text-based PDF before importing.");
        }

        return new ImportedData(
            DatasetContentKind.Documents,
            [new ImportedDocument("Document", segments) { PageCount = document.NumberOfPages }],
            RecordCount: segments.Count)
        {
            Warnings = warnings,
        };
    }

    private static PdfDocument OpenDocument(Stream source)
    {
        source.Position = 0;

        try
        {
            return PdfDocument.Open(source);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Includes encrypted PDFs, which are a common and specifically fixable case.
            throw new DataProcessingException(
                "This PDF could not be opened. It may be corrupt or password-protected.");
        }
    }
}
