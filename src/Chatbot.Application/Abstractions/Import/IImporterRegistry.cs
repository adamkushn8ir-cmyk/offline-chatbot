using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Abstractions.Import;

/// <summary>Resolves the importer for a file extension and reports what the system supports.</summary>
public interface IImporterRegistry
{
    /// <param name="fileExtension">Lower-case, with leading dot.</param>
    IDataImporter? Resolve(string fileExtension);

    /// <summary>Extensions with a registered importer, for the client's "supported formats" list.</summary>
    IReadOnlyCollection<string> SupportedExtensions { get; }
}

/// <summary>Maps a validated extension onto the domain's file type enum.</summary>
public interface IFileTypeResolver
{
    bool TryResolve(string fileExtension, out SourceFileType fileType);
}
