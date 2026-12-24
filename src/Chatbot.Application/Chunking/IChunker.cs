using Chatbot.Application.Abstractions.Import;

namespace Chatbot.Application.Chunking;

/// <summary>Turns extracted segments into the units that get embedded and retrieved.</summary>
public interface IChunker
{
    IReadOnlyList<ChunkDraft> Chunk(ImportedDocument document);
}

/// <summary>A chunk before it becomes a persisted <c>DocumentChunk</c>.</summary>
public sealed record ChunkDraft(
    string Text,
    int Sequence,
    int? PageNumber,
    int? RowNumber,
    string? SectionTitle);
