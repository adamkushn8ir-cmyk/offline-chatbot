using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Text;
using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Routing;

/// <summary>
/// Builds a <see cref="DatasetProfile"/> incrementally as a dataset is imported.
/// </summary>
/// <remarks>
/// <para>
/// Incremental because the import pipeline already streams documents and embeds chunks in batches
/// to keep peak memory proportional to a batch rather than to the file. Building the profile in a
/// second pass would undo that; feeding it as the pipeline runs costs one dictionary and one
/// running vector sum.
/// </para>
/// <para>
/// Everything here is counted or copied. Nothing is generated, so profile building needs no model
/// and no network, and a dataset imported entirely offline is immediately routable.
/// </para>
/// </remarks>
public sealed class DatasetProfileAccumulator
{
    /// <summary>
    /// Chunks that contribute terms to the profile.
    /// </summary>
    /// <remarks>
    /// A profile exists to answer "is this question about this file?", and that is settled by the
    /// file's vocabulary, not by its size. Two thousand chunks contain every column name and
    /// essentially every distinct categorical value a spreadsheet has; reading a further hundred
    /// thousand rows to discover more instances of "Groceries" changes no routing decision.
    /// </remarks>
    private const int MaxSampledChunks = 2_000;

    /// <summary>
    /// Terms occurring only once in a large dataset are usually noise - a typo, a one-off
    /// reference number - and crowd out the values people actually ask about.
    /// </summary>
    private const int MinimumOccurrencesForLargeSample = 2;

    private const int LargeSampleThreshold = 50;

    private readonly Dictionary<string, int> _termCounts = new(StringComparer.Ordinal);
    private readonly List<string> _fieldNames = [];
    private readonly List<string> _sectionTitles = [];
    private readonly HashSet<string> _seenFieldNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenSectionTitles = new(StringComparer.OrdinalIgnoreCase);

    private double[]? _centroidSum;
    private int _embeddedChunkCount;
    private int _sampledChunkCount;
    private long _totalTermCount;

    /// <summary>
    /// Records a document's structure: its column names, and any headings its segments carry.
    /// </summary>
    /// <remarks>
    /// Structure is recorded for every document regardless of the chunk sample, because it is
    /// small and because a column name is the single strongest routing signal there is - a question
    /// naming a column is almost certainly about the file that has one.
    /// </remarks>
    public void AddDocument(ImportedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        foreach (var fieldName in document.FieldNames)
        {
            var trimmed = fieldName?.Trim();

            if (!string.IsNullOrEmpty(trimmed) && _seenFieldNames.Add(trimmed))
            {
                _fieldNames.Add(trimmed);
            }
        }

        foreach (var segment in document.Segments)
        {
            var title = segment.SectionTitle?.Trim();

            if (!string.IsNullOrEmpty(title) && _seenSectionTitles.Add(title))
            {
                _sectionTitles.Add(title);
            }
        }
    }

    /// <summary>
    /// Records the vocabulary and the embedding of a batch of chunks.
    /// </summary>
    /// <param name="contents">Chunk text, in the order it was stored.</param>
    /// <param name="embeddings">
    /// The vectors for those chunks, positionally aligned. Pass null when the chunks were not
    /// embedded; the profile is still built, just without a centroid.
    /// </param>
    public void AddChunks(IReadOnlyList<string> contents, IReadOnlyList<float[]>? embeddings)
    {
        ArgumentNullException.ThrowIfNull(contents);

        for (var i = 0; i < contents.Count; i++)
        {
            if (_sampledChunkCount >= MaxSampledChunks)
            {
                break;
            }

            _sampledChunkCount++;

            foreach (var term in TextTokenizer.Tokenize(contents[i]))
            {
                _termCounts[term] = _termCounts.GetValueOrDefault(term) + 1;
                _totalTermCount++;
            }

            if (embeddings is null || i >= embeddings.Count)
            {
                continue;
            }

            AddToCentroid(embeddings[i]);
        }
    }

    /// <summary>Produces the profile. Safe to call once; the accumulator is not reused afterwards.</summary>
    /// <param name="embeddingModel">The model that produced the vectors, recorded with the centroid.</param>
    /// <param name="utcNow">When the profile was built.</param>
    public DatasetProfile Build(string embeddingModel, DateTimeOffset utcNow)
    {
        var minimumOccurrences = _sampledChunkCount >= LargeSampleThreshold
            ? MinimumOccurrencesForLargeSample
            : 1;

        var terms = _totalTermCount == 0
            ? []
            : _termCounts
                .Where(entry => entry.Value >= minimumOccurrences)
                .OrderByDescending(entry => entry.Value)
                .ThenBy(entry => entry.Key, StringComparer.Ordinal)
                .Take(DatasetProfile.MaxTerms)
                .Select(entry => new ProfileTerm(entry.Key, entry.Value / (double)_totalTermCount))
                .ToList();

        return DatasetProfile.Create(
            terms,
            _fieldNames,
            _sectionTitles,
            BuildCentroid(),
            embeddingModel,
            _sampledChunkCount,
            utcNow);
    }

    private void AddToCentroid(float[] embedding)
    {
        if (embedding.Length == 0)
        {
            return;
        }

        if (_centroidSum is null)
        {
            _centroidSum = new double[embedding.Length];
        }
        else if (_centroidSum.Length != embedding.Length)
        {
            // Mixed dimensions mean mixed models. Averaging them would produce a vector that
            // represents nothing, so the centroid is abandoned rather than quietly corrupted.
            _centroidSum = null;
            _embeddedChunkCount = 0;
            return;
        }

        for (var i = 0; i < embedding.Length; i++)
        {
            _centroidSum[i] += embedding[i];
        }

        _embeddedChunkCount++;
    }

    /// <summary>
    /// Averages the accumulated vectors and normalises to unit length, so the centroid is directly
    /// comparable to a query embedding by cosine similarity.
    /// </summary>
    private float[]? BuildCentroid()
    {
        if (_centroidSum is null || _embeddedChunkCount == 0)
        {
            return null;
        }

        var magnitude = 0d;
        foreach (var component in _centroidSum)
        {
            magnitude += component * component;
        }

        magnitude = Math.Sqrt(magnitude);

        // Every vector cancelling out is possible in principle and leaves nothing to normalise.
        if (magnitude <= double.Epsilon)
        {
            return null;
        }

        var centroid = new float[_centroidSum.Length];
        for (var i = 0; i < centroid.Length; i++)
        {
            centroid[i] = (float)(_centroidSum[i] / magnitude);
        }

        return centroid;
    }
}
