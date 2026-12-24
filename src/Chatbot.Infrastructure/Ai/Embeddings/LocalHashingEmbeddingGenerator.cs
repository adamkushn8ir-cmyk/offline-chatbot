using System.Globalization;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Infrastructure.Retrieval;

namespace Chatbot.Infrastructure.Ai.Embeddings;

/// <summary>
/// Embedding generator that runs locally with no model download and no network call.
/// </summary>
/// <remarks>
/// <para>
/// This is the <i>hashing trick</i>: text is reduced to features - word unigrams, word bigrams
/// and character trigrams - and each feature is hashed onto one of a fixed number of
/// dimensions with a signed contribution. Term frequency is dampened logarithmically and the
/// result is L2-normalised, so cosine similarity behaves like a smoothed TF weighting.
/// </para>
/// <para>
/// What it does well: near-duplicate text, shared vocabulary, morphological variants and
/// typos, all without a model file. What it does not do: recognise that "revenue" and
/// "turnover" mean the same thing. It is a lexical embedding, not a semantic one, and it is
/// named accordingly so nothing downstream mistakes it for a transformer model. This is why
/// retrieval also runs an independent full-text path and fuses the two.
/// </para>
/// <para>
/// It exists because offline dataset questions must work with no external call at all
///, and because a first run should not depend on downloading anything.
/// To use a real semantic model, register a different <see cref="IEmbeddingGenerator"/>:
/// vectors carry their <see cref="ModelId"/>, so a switch cannot silently mix incomparable
/// vectors, and affected datasets simply need re-importing.
/// </para>
/// </remarks>
internal sealed class LocalHashingEmbeddingGenerator : IEmbeddingGenerator
{
    /// <summary>
    /// Bumping the suffix invalidates existing vectors: retrieval only compares chunks whose
    /// stored model id matches the active generator.
    /// </summary>
    public string ModelId => "local-hash-v1";

    /// <summary>
    /// Wide enough that unrelated features rarely collide, small enough that a chunk's vector
    /// costs about 1.5 KB in PostgreSQL.
    /// </summary>
    public int Dimensions => 384;

    public bool RequiresNetwork => false;

    private const int CharacterGramLength = 3;

    public Task<float[]> GenerateAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Embed(text));
    }

    public Task<IReadOnlyList<float[]>> GenerateBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);

        var results = new float[texts.Count][];
        for (var i = 0; i < texts.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results[i] = Embed(texts[i]);
        }

        return Task.FromResult<IReadOnlyList<float[]>>(results);
    }

    private float[] Embed(string text)
    {
        var vector = new float[Dimensions];

        if (string.IsNullOrWhiteSpace(text))
        {
            return vector;
        }

        var tokens = Tokenise(text);
        if (tokens.Count == 0)
        {
            return vector;
        }

        // Accumulate raw counts first so the frequency damping below sees true counts rather
        // than partially-damped ones.
        var counts = new Dictionary<uint, float>(tokens.Count * 3);

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i].AsSpan();

            // Features are hashed straight from spans with a one-character namespace prefix.
            // Building "w:{token}" strings instead would allocate several times per token, and
            // this runs for every chunk of every import.
            Accumulate(counts, Hash(Hash(FnvOffsetBasis, 'w'), token), weight: 1f);

            if (i + 1 < tokens.Count)
            {
                // Bigrams give word order some influence, which unigrams alone discard entirely.
                var bigram = Hash(Hash(Hash(Hash(FnvOffsetBasis, 'b'), token), '_'), tokens[i + 1].AsSpan());
                Accumulate(counts, bigram, weight: 0.7f);
            }

            // Character trigrams make matching robust to plurals, endings and small typos.
            if (token.Length > CharacterGramLength)
            {
                for (var start = 0; start <= token.Length - CharacterGramLength; start++)
                {
                    var gram = Hash(Hash(FnvOffsetBasis, 'c'), token.Slice(start, CharacterGramLength));
                    Accumulate(counts, gram, weight: 0.3f);
                }
            }
        }

        foreach (var (feature, count) in counts)
        {
            var index = (int)(feature % (uint)Dimensions);

            // The sign comes from the top bit, which the modulo above does not use. Signed
            // contributions make collisions cancel on average instead of always inflating a
            // dimension.
            var sign = (feature & 0x8000_0000u) == 0 ? 1f : -1f;

            // Sublinear damping: a term repeated fifty times is not fifty times as meaningful.
            vector[index] += sign * (float)(1d + Math.Log(count));
        }

        VectorMath.NormaliseInPlace(vector);
        return vector;
    }

    private static void Accumulate(Dictionary<uint, float> counts, uint feature, float weight) =>
        counts[feature] = counts.TryGetValue(feature, out var existing) ? existing + weight : weight;

    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;

    /// <summary>
    /// FNV-1a over a span, continuing from an existing hash state so features can be composed
    /// without concatenating strings. Deterministic across processes and runs, unlike
    /// <see cref="string.GetHashCode()"/> which is randomised per process - vectors written
    /// today must still be comparable after a restart.
    /// </summary>
    private static uint Hash(uint state, ReadOnlySpan<char> value)
    {
        foreach (var c in value)
        {
            state = (state ^ c) * FnvPrime;
        }

        return state;
    }

    private static uint Hash(uint state, char value) => (state ^ value) * FnvPrime;

    /// <summary>
    /// Splits on anything that is not a letter or digit and lower-cases the result. Deliberately
    /// simple: a language-specific tokeniser would be a dependency, and the full-text path
    /// already applies proper linguistic processing.
    /// </summary>
    private static List<string> Tokenise(string text)
    {
        var tokens = new List<string>();
        var start = -1;

        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]))
            {
                if (start < 0)
                {
                    start = i;
                }

                continue;
            }

            if (start >= 0)
            {
                tokens.Add(text[start..i].ToLower(CultureInfo.InvariantCulture));
                start = -1;
            }
        }

        if (start >= 0)
        {
            tokens.Add(text[start..].ToLower(CultureInfo.InvariantCulture));
        }

        return tokens;
    }
}
