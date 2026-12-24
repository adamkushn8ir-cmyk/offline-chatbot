using Chatbot.Domain.Common;

namespace Chatbot.Domain.Datasets;

/// <summary>
/// A compact description of what a dataset contains, learned from its content during import.
/// </summary>
/// <remarks>
/// <para>
/// This is what lets the application answer "which of my files is this question about?" without
/// asking the user and without a network call. Searching every chunk of every dataset to find out
/// would work but is wasteful and gives no explanation; a profile is small enough to score all of
/// a user's datasets in microseconds and readable enough to tell the user <em>why</em> a file was
/// chosen.
/// </para>
/// <para>
/// Deliberately not a summary in prose. Generating one would need a model, which would make
/// routing depend on a network call and break the offline guarantee. Everything here is counted
/// or extracted, never generated.
/// </para>
/// <para>
/// Term weights are <em>within-dataset</em> frequencies only. How distinctive a term is depends on
/// the user's other datasets, which this dataset cannot know about at import time and which change
/// whenever another file is imported or deleted. That comparison is therefore made at query time,
/// across the profiles of whichever datasets the user currently has.
/// </para>
/// </remarks>
public sealed record DatasetProfile
{
    /// <summary>Terms kept per dataset. Enough to characterise a file, small enough to stay cheap to score.</summary>
    public const int MaxTerms = 200;

    /// <summary>Field and section names kept. Beyond this a file is unusual enough that the terms carry it.</summary>
    public const int MaxLabels = 80;

    private DatasetProfile(
        IReadOnlyList<ProfileTerm> terms,
        IReadOnlyList<string> fieldNames,
        IReadOnlyList<string> sectionTitles,
        float[]? centroid,
        string? embeddingModel,
        int sampledChunkCount,
        DateTimeOffset builtAt)
    {
        Terms = terms;
        FieldNames = fieldNames;
        SectionTitles = sectionTitles;
        Centroid = centroid;
        EmbeddingModel = embeddingModel;
        SampledChunkCount = sampledChunkCount;
        BuiltAt = builtAt;
    }

    /// <summary>
    /// The most frequent content terms, with their within-dataset frequency.
    /// </summary>
    /// <remarks>
    /// For a spreadsheet these are dominated by the values people actually ask about - "Groceries",
    /// "Utilities", "City Power" - which matters, because a question is far more often phrased in
    /// the vocabulary of a <em>value</em> than of a column.
    /// </remarks>
    public IReadOnlyList<ProfileTerm> Terms { get; }

    /// <summary>
    /// Column or field names, in the order they appear.
    /// </summary>
    /// <remarks>
    /// Weighted heavily by the router: a question naming a column ("what is my rating for…") is
    /// almost certainly about the file that has it, even when no value matches.
    /// </remarks>
    public IReadOnlyList<string> FieldNames { get; }

    /// <summary>Headings found in prose documents. The equivalent of field names for text.</summary>
    public IReadOnlyList<string> SectionTitles { get; }

    /// <summary>
    /// Mean of the dataset's chunk embeddings, normalised to unit length; null when nothing was
    /// embedded.
    /// </summary>
    /// <remarks>
    /// Gives the router a signal that survives when no term matches exactly. It is weak on its own -
    /// the local embedder is lexical - so it is used to break ties rather than to decide.
    /// </remarks>
    public float[]? Centroid { get; }

    /// <summary>
    /// Which embedder produced <see cref="Centroid"/>. Vectors from different models are not
    /// comparable, so a centroid from an older model is ignored rather than trusted.
    /// </summary>
    public string? EmbeddingModel { get; }

    /// <summary>How many chunks contributed. Lets the router discount a profile built from very little.</summary>
    public int SampledChunkCount { get; }

    public DateTimeOffset BuiltAt { get; }

    /// <summary>An empty profile, for a dataset that has not been processed yet.</summary>
    public static DatasetProfile Empty { get; } =
        new([], [], [], null, null, 0, DateTimeOffset.MinValue);

    public bool IsEmpty => Terms.Count == 0 && FieldNames.Count == 0 && SectionTitles.Count == 0;

    public static DatasetProfile Create(
        IReadOnlyList<ProfileTerm> terms,
        IReadOnlyList<string> fieldNames,
        IReadOnlyList<string> sectionTitles,
        float[]? centroid,
        string? embeddingModel,
        int sampledChunkCount,
        DateTimeOffset builtAt)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(fieldNames);
        ArgumentNullException.ThrowIfNull(sectionTitles);

        if (sampledChunkCount < 0)
        {
            throw new DomainException(
                DomainErrorCodes.InvalidDocument,
                "A dataset profile cannot be built from a negative number of chunks.");
        }

        if (centroid is not null && string.IsNullOrWhiteSpace(embeddingModel))
        {
            // An unattributed vector is worse than none: it would be compared against query
            // embeddings from a model that may not have produced it.
            throw new DomainException(
                DomainErrorCodes.InvalidDocument,
                "A profile centroid must record the model that produced it.");
        }

        return new DatasetProfile(
            [.. terms.Take(MaxTerms)],
            [.. fieldNames.Take(MaxLabels)],
            [.. sectionTitles.Take(MaxLabels)],
            centroid,
            centroid is null ? null : embeddingModel,
            sampledChunkCount,
            builtAt);
    }
}

/// <summary>
/// One term drawn from a dataset's content, with how often it occurs in it.
/// </summary>
/// <param name="Text">Lower-cased, letters and digits only.</param>
/// <param name="Frequency">
/// Share of the dataset's terms this one accounts for, in the range 0-1. A share rather than a
/// count, so a five-row file and a million-row file are directly comparable.
/// </param>
public sealed record ProfileTerm(string Text, double Frequency);
