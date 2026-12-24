using System.Globalization;
using System.Text;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Configuration;
using Chatbot.Application.Datasets;
using Chatbot.Domain.Datasets;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Import.Importers;

/// <summary>
/// Imports Excel workbooks: one document per worksheet, one segment per data row.
/// </summary>
/// <remarks>
/// Per-worksheet documents mean a citation names the sheet the value came from, which matters in
/// the multi-sheet workbooks people actually import. As with CSV, rows are rendered as
/// <c>Header: value</c> pairs so each value keeps its column name.
/// Rows are read through <see cref="OpenXmlReader"/> rather than by loading the sheet's DOM,
/// because a large workbook's XML expands to many times its file size in memory.
/// </remarks>
internal sealed class XlsxImporter : IDataImporter
{
    private readonly ImportOptions _options;

    public XlsxImporter(IOptions<ImportOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public bool CanHandle(string fileExtension) =>
        string.Equals(fileExtension, ".xlsx", StringComparison.OrdinalIgnoreCase);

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
    /// Reads the whole workbook from a seekable stream. Extraction is CPU-bound and entirely
    /// synchronous, so there is nothing here to await.
    /// </summary>
    private ImportedData Read(Stream source, CancellationToken cancellationToken)
    {
        source.Position = 0;

        using var document = OpenDocument(source);

        var workbookPart = document.WorkbookPart
            ?? throw new DataProcessingException("This workbook contains no readable content.");

        var sharedStrings = ReadSharedStrings(workbookPart);
        var documents = new List<ImportedDocument>();
        var warnings = new List<string>();
        var totalRows = 0;

        foreach (var sheet in workbookPart.Workbook.Sheets?.Elements<Sheet>() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (sheet.Id?.Value is not { } relationshipId
                || workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart)
            {
                continue;
            }

            var sheetName = sheet.Name?.Value ?? $"Sheet {documents.Count + 1}";
            var (segments, headers) = ReadSheet(worksheetPart, sharedStrings, cancellationToken);

            if (segments.Count == 0)
            {
                continue;
            }

            totalRows += segments.Count;
            documents.Add(new ImportedDocument(sheetName, segments) { FieldNames = headers });

            if (totalRows >= _options.MaxRecordsPerFile)
            {
                warnings.Add(
                    $"Only the first {_options.MaxRecordsPerFile:N0} rows were imported; the rest were ignored.");
                break;
            }
        }

        if (documents.Count == 0)
        {
            throw new DataProcessingException("No data rows were found in this workbook.");
        }

        return new ImportedData(DatasetContentKind.Records, documents, totalRows)
        {
            Warnings = warnings,
        };
    }

    private static SpreadsheetDocument OpenDocument(Stream source)
    {
        try
        {
            return SpreadsheetDocument.Open(source, isEditable: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new DataProcessingException(
                "This workbook could not be opened. It may be corrupt or password-protected.");
        }
    }

    /// <summary>
    /// Excel stores repeated text once in a shared-string table and references it by index, so
    /// this table is required to read any cell containing text.
    /// </summary>
    private static string[] ReadSharedStrings(WorkbookPart workbookPart)
    {
        var table = workbookPart.SharedStringTablePart?.SharedStringTable;
        if (table is null)
        {
            return [];
        }

        return [.. table.Elements<SharedStringItem>().Select(item => item.InnerText)];
    }

    private (List<ImportedSegment> Segments, string[] Headers) ReadSheet(
        WorksheetPart worksheetPart,
        string[] sharedStrings,
        CancellationToken cancellationToken)
    {
        var segments = new List<ImportedSegment>();
        string[]? headers = null;
        var dataRowNumber = 0;

        using var reader = OpenXmlReader.Create(worksheetPart);

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
            {
                continue;
            }

            var row = (Row)reader.LoadCurrentElement()!;
            var values = ReadRow(row, sharedStrings);

            if (values.Count == 0)
            {
                continue;
            }

            // The first non-empty row is taken as the header. Nearly every spreadsheet people
            // import is laid out this way, and it is what makes "Revenue: 4200" possible.
            if (headers is null)
            {
                headers = BuildHeaders(values);
                continue;
            }

            dataRowNumber++;

            var text = FormatRow(headers, values);
            if (text.Length > 0)
            {
                segments.Add(new ImportedSegment(text) { RowNumber = dataRowNumber });
            }

            if (segments.Count >= _options.MaxRecordsPerFile)
            {
                break;
            }
        }

        return (segments, headers ?? []);
    }

    /// <summary>
    /// Reads a row into a column-index-keyed map. Excel omits empty cells entirely, so positions
    /// come from each cell's reference ("C7") rather than from its ordinal position in the row.
    /// </summary>
    private static Dictionary<int, string> ReadRow(Row row, string[] sharedStrings)
    {
        var values = new Dictionary<int, string>();

        foreach (var cell in row.Elements<Cell>())
        {
            var value = ReadCellValue(cell, sharedStrings);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var columnIndex = GetColumnIndex(cell.CellReference?.Value);
            if (columnIndex >= 0)
            {
                values[columnIndex] = value.Trim();
            }
        }

        return values;
    }

    private static string? ReadCellValue(Cell cell, string[] sharedStrings)
    {
        var raw = cell.CellValue?.InnerText;

        if (cell.DataType?.Value == CellValues.SharedString)
        {
            if (raw is null || !int.TryParse(raw, CultureInfo.InvariantCulture, out var index))
            {
                return null;
            }

            return index >= 0 && index < sharedStrings.Length ? sharedStrings[index] : null;
        }

        // Inline strings are stored on the cell instead of the shared table.
        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return cell.InlineString?.Text?.Text ?? cell.InnerText;
        }

        return raw;
    }

    /// <summary>
    /// Converts a cell reference's column letters to a zero-based index
    /// (A =&gt; 0, Z =&gt; 25, AA =&gt; 26). Returns -1 when the reference is missing or malformed.
    /// </summary>
    internal static int GetColumnIndex(string? cellReference)
    {
        if (string.IsNullOrEmpty(cellReference))
        {
            return -1;
        }

        var index = 0;
        var letters = 0;

        foreach (var character in cellReference)
        {
            if (!char.IsAsciiLetter(character))
            {
                break;
            }

            index = (index * 26) + (char.ToUpperInvariant(character) - 'A' + 1);
            letters++;
        }

        return letters == 0 ? -1 : index - 1;
    }

    private static string[] BuildHeaders(Dictionary<int, string> headerRow)
    {
        var maxIndex = headerRow.Keys.Max();
        var headers = new string[maxIndex + 1];

        for (var i = 0; i <= maxIndex; i++)
        {
            headers[i] = headerRow.TryGetValue(i, out var value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : string.Create(CultureInfo.InvariantCulture, $"Column {i + 1}");
        }

        return headers;
    }

    private static string FormatRow(string[] headers, Dictionary<int, string> values)
    {
        var builder = new StringBuilder();

        foreach (var (columnIndex, value) in values.OrderBy(pair => pair.Key))
        {
            // A row can extend past the header row; those columns still carry data worth keeping.
            var header = columnIndex < headers.Length
                ? headers[columnIndex]
                : string.Create(CultureInfo.InvariantCulture, $"Column {columnIndex + 1}");

            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(header).Append(": ").Append(value);
        }

        return builder.ToString();
    }
}
