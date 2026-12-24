using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Abstractions.Import;

/// <summary>
/// Extracts text and structure from one file format.
/// </summary>
/// <remarks>
/// One importer per format. Adding a format means adding a class and registering it -
/// no existing importer is edited, and there is no central switch statement to grow.
/// </remarks>
public interface IDataImporter
{
    /// <param name="fileExtension">Lower-case, with leading dot, e.g. <c>.csv</c>.</param>
    bool CanHandle(string fileExtension);

    /// <summary>
    /// Reads <paramref name="file"/> and returns the extracted content.
    /// Implementations must not write to disk, execute the file, or trust its contents.
    /// </summary>
    Task<ImportedData> ImportAsync(Stream file, CancellationToken cancellationToken);
}

/// <summary>Result of extraction, before chunking and embedding.</summary>
public sealed record ImportedData(
    DatasetContentKind ContentKind,
    IReadOnlyList<ImportedDocument> Documents,
    int RecordCount)
{
    /// <summary>Non-fatal problems worth surfacing, e.g. "3 rows were skipped as empty".</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static ImportedData Empty(DatasetContentKind kind) => new(kind, [], 0);
}

/// <summary>
/// A logical document within the file: the file itself for prose formats, a worksheet for
/// XLSX, or the table for CSV.
/// </summary>
public sealed record ImportedDocument(string Title, IReadOnlyList<ImportedSegment> Segments)
{
    /// <summary>Page count for paginated formats; null otherwise.</summary>
    public int? PageCount { get; init; }

    /// <summary>
    /// Column or property names for record-shaped formats, in the order they appear; empty for
    /// prose.
    /// </summary>
    /// <remarks>
    /// Surfaced explicitly rather than recovered later by parsing the formatted segment text,
    /// because that text is a presentation choice each importer makes and anything depending on
    /// its shape would break the moment one of them changed. A column name is the strongest signal
    /// available for deciding which file a question is about, so it is worth carrying properly.
    /// </remarks>
    public IReadOnlyList<string> FieldNames { get; init; } = [];
}

/// <summary>
/// The smallest addressable piece of extracted content, carrying wherever it came from so
/// citations can be exact.
/// </summary>
public sealed record ImportedSegment(string Text)
{
    /// <summary>1-based page number for PDFs.</summary>
    public int? PageNumber { get; init; }

    /// <summary>1-based row number for tabular formats, excluding the header row.</summary>
    public int? RowNumber { get; init; }

    public string? SectionTitle { get; init; }
}
