using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Datasets;

public sealed record DatasetDto(
    Guid Id,
    string Name,
    string? Description,
    string OriginalFileName,
    SourceFileType FileType,
    long FileSizeBytes,
    DatasetContentKind ContentKind,
    DatasetProcessingStatus ProcessingStatus,
    int RecordCount,
    int DocumentCount,
    int ChunkCount,
    string? FailureReason,
    bool IsQueryable,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Lightweight polling payload for the import progress UI.</summary>
public sealed record DatasetStatusDto(
    Guid Id,
    DatasetProcessingStatus ProcessingStatus,
    int RecordCount,
    int DocumentCount,
    int ChunkCount,
    string? FailureReason,
    bool IsQueryable,
    DateTimeOffset UpdatedAt);

/// <summary>The uploaded file, decoupled from ASP.NET Core's <c>IFormFile</c>.</summary>
/// <param name="Content">Seekable stream owned by the caller.</param>
public sealed record DatasetUploadRequest(
    string FileName,
    string? ContentType,
    long SizeInBytes,
    Stream Content)
{
    /// <summary>Optional display name; falls back to the file name when absent.</summary>
    public string? Name { get; init; }

    public string? Description { get; init; }
}

/// <summary>Returned immediately after upload; processing continues in the background.</summary>
public sealed record DatasetImportResult(Guid DatasetId, DatasetProcessingStatus Status, string Message);
