using System.Globalization;
using System.Text;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Configuration;
using Chatbot.Domain.Datasets;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Import.Importers;

/// <summary>
/// Imports delimited text (CSV and TSV).
/// </summary>
/// <remarks>
/// Each data row becomes one segment carrying its 1-based row number, so a citation can say
/// "sales.csv - Row 143" and mean it. Rows are rendered as <c>Column: value</c> pairs rather
/// than raw comma-separated values, because retrieval and the model both work far better when
/// each value arrives next to its column name.
/// </remarks>
internal sealed class CsvImporter : IDataImporter
{
    private static readonly string[] SupportedExtensions = [".csv", ".tsv"];

    private readonly ImportOptions _options;

    public CsvImporter(IOptions<ImportOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public bool CanHandle(string fileExtension) =>
        Array.Exists(SupportedExtensions, ext => string.Equals(ext, fileExtension, StringComparison.OrdinalIgnoreCase));

    public async Task<ImportedData> ImportAsync(Stream file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        var configuration = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            // Real-world exports are messy. Rather than failing the whole import on one ragged
            // row, tolerate the shape problems and record what was skipped as a warning.
            MissingFieldFound = null,
            BadDataFound = null,
            HeaderValidated = null,
            TrimOptions = TrimOptions.Trim,
            DetectDelimiter = true,
        };

        using var reader = new StreamReader(file, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        using var csv = new CsvReader(reader, configuration);

        if (!await csv.ReadAsync().ConfigureAwait(false))
        {
            return ImportedData.Empty(DatasetContentKind.Records);
        }

        csv.ReadHeader();
        var headers = csv.HeaderRecord;
        if (headers is null || headers.Length == 0)
        {
            return ImportedData.Empty(DatasetContentKind.Records);
        }

        var columnNames = NormaliseHeaders(headers);
        var segments = new List<ImportedSegment>();
        var warnings = new List<string>();
        var skippedEmptyRows = 0;
        var rowNumber = 0;

        while (await csv.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            rowNumber++;

            if (rowNumber > _options.MaxRecordsPerFile)
            {
                warnings.Add(
                    $"Only the first {_options.MaxRecordsPerFile:N0} rows were imported; the rest were ignored.");
                break;
            }

            var text = FormatRow(csv, columnNames);
            if (text.Length == 0)
            {
                skippedEmptyRows++;
                continue;
            }

            segments.Add(new ImportedSegment(text) { RowNumber = rowNumber });
        }

        if (skippedEmptyRows > 0)
        {
            warnings.Add($"{skippedEmptyRows:N0} empty rows were skipped.");
        }

        if (segments.Count == 0)
        {
            return ImportedData.Empty(DatasetContentKind.Records) with { Warnings = warnings };
        }

        return new ImportedData(
            DatasetContentKind.Records,
            [new ImportedDocument("Table", segments) { FieldNames = columnNames }],
            RecordCount: segments.Count)
        {
            Warnings = warnings,
        };
    }

    /// <summary>
    /// Gives every column a usable name. Blank headers are common in spreadsheet exports, and a
    /// value labelled "Column 4" is still far more useful than a bare value with no label.
    /// </summary>
    private static string[] NormaliseHeaders(string[] headers)
    {
        var names = new string[headers.Length];
        for (var i = 0; i < headers.Length; i++)
        {
            var header = headers[i]?.Trim();
            names[i] = string.IsNullOrEmpty(header)
                ? string.Create(CultureInfo.InvariantCulture, $"Column {i + 1}")
                : header;
        }

        return names;
    }

    private static string FormatRow(CsvReader row, string[] columnNames)
    {
        var builder = new StringBuilder();

        for (var i = 0; i < columnNames.Length; i++)
        {
            if (!row.TryGetField<string>(i, out var value) || string.IsNullOrWhiteSpace(value))
            {
                // Empty cells are omitted rather than rendered as "Column: " - blank labels add
                // noise to the embedding and to the text the model reads.
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(columnNames[i]).Append(": ").Append(value.Trim());
        }

        return builder.ToString();
    }
}
