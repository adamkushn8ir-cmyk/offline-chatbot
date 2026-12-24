using System.Globalization;
using System.Text;
using System.Text.Json;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Configuration;
using Chatbot.Application.Datasets;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Import.Importers;

/// <summary>
/// Imports JSON and JSON Lines.
/// </summary>
/// <remarks>
/// Handles the three shapes real exports actually take: a top-level array of objects, an object
/// wrapping such an array under a property, and a single object. Arrays become numbered records
/// so citations can name a row; a lone object becomes one document.
/// Values are flattened to <c>path: value</c> lines, because nested JSON braces carry no meaning
/// for retrieval while the property path does.
/// </remarks>
internal sealed class JsonImporter : IDataImporter
{
    private static readonly string[] SupportedExtensions = [".json", ".jsonl", ".ndjson"];

    /// <summary>Guards against a pathologically nested document producing unbounded key paths.</summary>
    private const int MaxDepth = 8;

    private readonly ImportOptions _options;

    public JsonImporter(IOptions<ImportOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public bool CanHandle(string fileExtension) =>
        Array.Exists(SupportedExtensions, ext => string.Equals(ext, fileExtension, StringComparison.OrdinalIgnoreCase));

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public async Task<ImportedData> ImportAsync(Stream file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        // Read as text rather than streaming into the parser, because the JSON Lines format
        // cannot be recognised without looking at line structure. The upload limit bounds this.
        using var reader = new StreamReader(file, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var content = (await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false)).Trim();

        if (content.Length == 0)
        {
            return ImportedData.Empty(DatasetContentKind.Records);
        }

        // A whole-document parse is tried first: a pretty-printed object also has many lines, and
        // only this tells the two formats apart.
        JsonDocument? document = null;
        string parseError;
        try
        {
            document = JsonDocument.Parse(content, ParseOptions);
            parseError = string.Empty;
        }
        catch (JsonException ex)
        {
            parseError = ex.Message;
        }

        if (document is not null)
        {
            using (document)
            {
                var root = document.RootElement;

                var records = root.ValueKind switch
                {
                    JsonValueKind.Array => root,
                    JsonValueKind.Object when TryFindRecordArray(root, out var array) => array,
                    _ => default,
                };

                return records.ValueKind == JsonValueKind.Array
                    ? ImportRecords(records, cancellationToken)
                    : ImportSingleObject(root);
            }
        }

        if (TryImportNewlineDelimited(content, cancellationToken, out var newlineDelimited))
        {
            return newlineDelimited;
        }

        // A parse failure is the user's problem to fix, so it gets a message they can act on
        // rather than a generic import failure. The error from the whole-document attempt is
        // reported, because that is what almost every malformed file actually is.
        throw new DataProcessingException($"The file is not valid JSON: {parseError}");
    }

    /// <summary>
    /// Reads JSON Lines: one complete JSON value per line, which is how most log and export
    /// tools emit large datasets. Every non-blank line must parse, so a truncated file is
    /// rejected rather than silently imported minus its last record.
    /// </summary>
    private bool TryImportNewlineDelimited(
        string content,
        CancellationToken cancellationToken,
        out ImportedData result)
    {
        result = ImportedData.Empty(DatasetContentKind.Records);

        var segments = new List<ImportedSegment>();
        var warnings = new List<string>();
        var fieldNames = new OrderedFieldNames();
        var rowNumber = 0;

        foreach (var line in content.Split('\n'))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            rowNumber++;

            if (rowNumber > _options.MaxRecordsPerFile)
            {
                warnings.Add(
                    $"Only the first {_options.MaxRecordsPerFile:N0} records were imported; the rest were ignored.");
                break;
            }

            JsonDocument lineDocument;
            try
            {
                lineDocument = JsonDocument.Parse(trimmed, ParseOptions);
            }
            catch (JsonException)
            {
                return false;
            }

            using (lineDocument)
            {
                var builder = new StringBuilder();
                Flatten(lineDocument.RootElement, prefix: string.Empty, builder, depth: 0, fieldNames);

                var text = builder.ToString().Trim();
                if (text.Length > 0)
                {
                    segments.Add(new ImportedSegment(text) { RowNumber = rowNumber });
                }
            }
        }

        if (segments.Count == 0)
        {
            return false;
        }

        result = new ImportedData(
            DatasetContentKind.Records,
            [new ImportedDocument("Records", segments) { FieldNames = fieldNames.ToList() }],
            RecordCount: segments.Count)
        {
            Warnings = warnings,
        };

        return true;
    }

    private ImportedData ImportRecords(JsonElement array, CancellationToken cancellationToken)
    {
        var segments = new List<ImportedSegment>();
        var warnings = new List<string>();
        var fieldNames = new OrderedFieldNames();
        var rowNumber = 0;

        foreach (var element in array.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            rowNumber++;

            if (rowNumber > _options.MaxRecordsPerFile)
            {
                warnings.Add(
                    $"Only the first {_options.MaxRecordsPerFile:N0} records were imported; the rest were ignored.");
                break;
            }

            var builder = new StringBuilder();
            Flatten(element, prefix: string.Empty, builder, depth: 0, fieldNames);

            var text = builder.ToString().Trim();
            if (text.Length > 0)
            {
                segments.Add(new ImportedSegment(text) { RowNumber = rowNumber });
            }
        }

        if (segments.Count == 0)
        {
            return ImportedData.Empty(DatasetContentKind.Records) with { Warnings = warnings };
        }

        return new ImportedData(
            DatasetContentKind.Records,
            [new ImportedDocument("Records", segments) { FieldNames = fieldNames.ToList() }],
            RecordCount: segments.Count)
        {
            Warnings = warnings,
        };
    }

    private static ImportedData ImportSingleObject(JsonElement root)
    {
        var builder = new StringBuilder();
        Flatten(root, prefix: string.Empty, builder, depth: 0);

        var text = builder.ToString().Trim();
        if (text.Length == 0)
        {
            return ImportedData.Empty(DatasetContentKind.Documents);
        }

        // Split back into lines so the chunker can group related properties rather than
        // receiving the whole object as one indivisible blob.
        var segments = text
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => new ImportedSegment(line))
            .ToList();

        return new ImportedData(
            DatasetContentKind.Documents,
            [new ImportedDocument("Document", segments)],
            RecordCount: 1);
    }

    /// <summary>
    /// Finds the array in a wrapper object such as <c>{"data": [...]}</c>. Picks the longest
    /// array present, which is reliably the payload rather than an incidental list of tags.
    /// </summary>
    private static bool TryFindRecordArray(JsonElement root, out JsonElement array)
    {
        array = default;
        var bestLength = 0;

        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var length = property.Value.GetArrayLength();
            if (length > bestLength)
            {
                bestLength = length;
                array = property.Value;
            }
        }

        return bestLength > 0;
    }

    /// <summary>
    /// Renders an element as <c>path: value</c> lines. The dotted path preserves the structural
    /// context that makes a bare value meaningful ("address.city: Leeds", not "Leeds").
    /// </summary>
    private static void Flatten(
        JsonElement element,
        string prefix,
        StringBuilder builder,
        int depth,
        OrderedFieldNames? fieldNames = null)
    {
        if (depth > MaxDepth)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var path = prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}";
                    Flatten(property.Value, path, builder, depth + 1, fieldNames);
                }

                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    var path = string.Create(CultureInfo.InvariantCulture, $"{prefix}[{index++}]");
                    Flatten(item, path, builder, depth + 1, fieldNames);
                }

                break;

            case JsonValueKind.Null or JsonValueKind.Undefined:
                // Nulls carry no information for retrieval; emitting them only adds noise.
                break;

            default:
                var value = element.ValueKind == JsonValueKind.String
                    ? element.GetString()
                    : element.GetRawText();

                if (!string.IsNullOrWhiteSpace(value))
                {
                    builder.Append(prefix).Append(": ").AppendLine(value.Trim());
                    fieldNames?.Add(prefix);
                }

                break;
        }
    }
}

/// <summary>
/// Collects distinct property paths in the order they were first seen.
/// </summary>
/// <remarks>
/// Order matters because these become the dataset's field-name list, which is shown to the user
/// when explaining why a file was chosen - and "id, name, amount" reads like the file while a
/// hash-ordered list reads like noise. Bounded, because a deeply nested or highly irregular
/// document can otherwise produce a distinct path per record.
/// </remarks>
internal sealed class OrderedFieldNames
{
    private const int MaxFieldNames = 200;

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<string> _ordered = [];

    public void Add(string path)
    {
        if (string.IsNullOrEmpty(path) || _ordered.Count >= MaxFieldNames)
        {
            return;
        }

        if (_seen.Add(path))
        {
            _ordered.Add(path);
        }
    }

    public List<string> ToList() => [.. _ordered];
}
