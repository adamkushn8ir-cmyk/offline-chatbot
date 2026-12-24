namespace Chatbot.Application.Abstractions.Ai;

/// <summary>
/// Turns text into a unit-length vector for retrieval.
/// </summary>
/// <remarks>
/// The default implementation runs locally with no network access, because offline dataset
/// questions must work with no external call at all. Swapping in a hosted
/// or ONNX embedder is a registration change; nothing above this interface changes.
/// Vectors from different <see cref="ModelId"/> values are not comparable, so retrieval
/// filters on it.
/// </remarks>
public interface IEmbeddingGenerator
{
    /// <summary>Identifier persisted next to each vector, e.g. <c>local-hash-v1</c>.</summary>
    string ModelId { get; }

    int Dimensions { get; }

    /// <summary>True when the generator needs internet access to work.</summary>
    bool RequiresNetwork { get; }

    Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken);

    /// <summary>
    /// Batched generation. Returns one vector per input, in the same order.
    /// Implementations must not reorder or drop entries.
    /// </summary>
    Task<IReadOnlyList<float[]>> GenerateBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken);
}
