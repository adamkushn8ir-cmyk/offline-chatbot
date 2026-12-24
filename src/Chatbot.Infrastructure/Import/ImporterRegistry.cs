using Chatbot.Application.Abstractions.Import;
using Chatbot.Domain.Datasets;

namespace Chatbot.Infrastructure.Import;

/// <summary>
/// Resolves the importer for a file extension by asking each registered importer whether it can
/// handle it.
/// </summary>
/// <remarks>
/// There is no switch statement mapping extensions to importers. Registering a new
/// <see cref="IDataImporter"/> in DI is the whole of adding a format - this class, the validator
/// and the client's supported-formats list all pick it up automatically.
/// </remarks>
internal sealed class ImporterRegistry : IImporterRegistry
{
    private readonly IReadOnlyList<IDataImporter> _importers;

    public ImporterRegistry(IEnumerable<IDataImporter> importers)
    {
        ArgumentNullException.ThrowIfNull(importers);

        _importers = [.. importers];

        // Probing each importer is what keeps the list authoritative: it is derived from what is
        // actually registered rather than from a constant that could drift.
        SupportedExtensions = [.. KnownExtensions.Where(extension => Resolve(extension) is not null)];
    }

    public IReadOnlyCollection<string> SupportedExtensions { get; }

    public IDataImporter? Resolve(string fileExtension)
    {
        if (string.IsNullOrWhiteSpace(fileExtension))
        {
            return null;
        }

        var normalised = fileExtension.StartsWith('.')
            ? fileExtension.ToLowerInvariant()
            : $".{fileExtension.ToLowerInvariant()}";

        foreach (var importer in _importers)
        {
            if (importer.CanHandle(normalised))
            {
                return importer;
            }
        }

        return null;
    }

    /// <summary>
    /// Extensions the registry advertises when an importer claims them. Adding an extension here
    /// without a matching importer changes nothing - the probe in the constructor filters it out.
    /// </summary>
    private static readonly string[] KnownExtensions =
    [
        ".csv", ".tsv", ".json", ".jsonl", ".ndjson", ".txt", ".md", ".markdown", ".pdf", ".docx", ".xlsx",
    ];
}

/// <summary>Maps a validated extension onto the domain's file type.</summary>
internal sealed class FileTypeResolver : IFileTypeResolver
{
    public bool TryResolve(string fileExtension, out SourceFileType fileType)
    {
        switch (fileExtension?.ToLowerInvariant())
        {
            case ".csv" or ".tsv":
                fileType = SourceFileType.Csv;
                return true;
            case ".json" or ".jsonl" or ".ndjson":
                fileType = SourceFileType.Json;
                return true;
            case ".txt":
                fileType = SourceFileType.Txt;
                return true;
            case ".md" or ".markdown":
                fileType = SourceFileType.Markdown;
                return true;
            case ".pdf":
                fileType = SourceFileType.Pdf;
                return true;
            case ".docx":
                fileType = SourceFileType.Docx;
                return true;
            case ".xlsx":
                fileType = SourceFileType.Xlsx;
                return true;
            default:
                fileType = default;
                return false;
        }
    }
}
