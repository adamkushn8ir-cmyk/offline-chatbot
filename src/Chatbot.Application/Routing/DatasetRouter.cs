using System.Globalization;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Configuration;
using Chatbot.Application.Text;
using Chatbot.Domain.Conversations;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Application.Routing;

/// <summary>
/// Matches a question against the profiles of the user's datasets and proposes a search scope.
/// </summary>
/// <remarks>
/// <para>
/// The measure is <em>coverage</em>: how much of what was asked this dataset can account for,
/// as a fraction. Not a raw match count, because that rewards a large file for containing more
/// words, and not a similarity, because the local embedder is lexical and cannot supply one worth
/// trusting. Coverage is comparable between a five-row file and a million-row one, and it is
/// meaningful on its own - which is what lets a fixed threshold mean "the file does not look
/// relevant" rather than "the file scored lower than another one".
/// </para>
/// <para>
/// How distinctive a word is depends on the user's other datasets, so it is measured here, at
/// query time, across the profiles they currently have: a word every file contains discriminates
/// nothing and is weighted down accordingly, and one that appears in a single file carries the
/// decision. That comparison cannot be made at import time - the answer changes whenever another
/// file is imported or deleted.
/// </para>
/// <para>
/// Nothing here reaches the index or widens access. The scope this produces is passed through the
/// same ownership gate as a hand-picked one; a bug in the scoring can send a question to the wrong
/// dataset of the user's own, and cannot send it to anybody else's.
/// </para>
/// </remarks>
public sealed class DatasetRouter : IDatasetRouter
{
    /// <summary>
    /// A question naming the dataset, or one of its columns or headings, is about that dataset.
    /// </summary>
    /// <remarks>
    /// Both are structural: they say the file is <em>organised around</em> the word, not merely
    /// that the word occurs somewhere inside it. That distinction is the one doing the work when a
    /// question mentions a month that appears as a date in one file and as a heading in another.
    /// </remarks>
    private const double NameMatchStrength = 1.0;

    private const double LabelMatchStrength = 1.0;

    /// <summary>
    /// A word occurring in the content is real evidence, but weaker than structure.
    /// </summary>
    /// <remarks>
    /// Deliberately flat rather than scaled by the term's frequency in the file. Frequency measures
    /// how much of a file a word is, which is not the same as how much of the question it answers:
    /// scaling by it makes a term in a long, varied file worth less than the identical term in a
    /// short one, so routing starts depending on file composition rather than on relevance.
    /// </remarks>
    private const double ContentMatchStrength = 0.6;

    /// <summary>
    /// What a match through the expansion lexicon is worth relative to the user's own word.
    /// </summary>
    /// <remarks>
    /// Below one because an association is an inference and the literal word is a fact. Two thirds
    /// is enough that a question phrased entirely in synonyms still clears the threshold, and low
    /// enough that a dataset matching only by association never outranks one matching literally.
    /// </remarks>
    private const double SynonymFormWeight = 0.6;

    /// <summary>Clauses considered in one question, past which the question is not really a question.</summary>
    private const int MaxClauses = 4;

    /// <summary>
    /// Where one question stops and the next begins.
    /// </summary>
    /// <remarks>
    /// "How much is my deposit and how much do I spend on transport?" is two questions sharing a
    /// sentence, and scoring it as one bag of words is what makes both answers mediocre: each
    /// dataset covers half of it, and half of a question looks exactly like a weak match. Routed
    /// separately and unioned, each half is a confident match to one file. Splitting is safe when
    /// it is wrong - "milk and bread" becomes two fragments that both point at the same dataset.
    /// </remarks>
    private static readonly string[] ClauseSeparators = [" and ", " also ", " as well as ", ";"];

    /// <summary>
    /// Words that say when, or shape the request, rather than what it is about.
    /// </summary>
    /// <remarks>
    /// "What did I spend on groceries in May?" is about groceries. A file of dates written as
    /// 2026-05-14 never contains the word "May", so counting it as an unmet part of the question
    /// turned away exactly the file that could answer. These count when some file does use them -
    /// a January heading is still evidence - and are otherwise left out of the sum.
    /// </remarks>
    private static readonly HashSet<string> CircumstanceWords = new(StringComparer.Ordinal)
    {
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
        "november", "december", "month", "months", "year", "years", "week", "weeks", "today", "yesterday",
        "last", "next", "since", "before", "after", "during", "most", "least", "total", "average", "altogether",
        "overall", "ever", "back", "each", "every",
    };

    private readonly IDatasetRepository _datasets;
    private readonly IEmbeddingGenerator _embeddings;
    private readonly RoutingOptions _options;
    private readonly ILogger<DatasetRouter> _logger;

    public DatasetRouter(
        IDatasetRepository datasets,
        IEmbeddingGenerator embeddings,
        IOptions<RoutingOptions> options,
        ILogger<DatasetRouter> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _datasets = datasets;
        _embeddings = embeddings;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<DatasetRoute> RouteAsync(
        string question,
        IReadOnlyCollection<Guid> requestedDatasetIds,
        ChatModePreference preference,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestedDatasetIds);

        if (preference == ChatModePreference.General)
        {
            return DatasetRoute.None(DatasetRouteReason.GeneralRequested);
        }

        if (requestedDatasetIds.Count > 0)
        {
            return await RouteToChosenAsync(requestedDatasetIds, userId, cancellationToken).ConfigureAwait(false);
        }

        var routable = await LoadRoutableAsync(userId, cancellationToken).ConfigureAwait(false);

        if (routable.Count == 0)
        {
            return DatasetRoute.None(DatasetRouteReason.NoDatasetsAvailable);
        }

        return await MatchAsync(question, routable, preference, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Honours a hand-picked scope, narrowed to what the user actually owns and can query.
    /// </summary>
    /// <remarks>
    /// No scoring runs. The user has answered the question this service exists to answer, and
    /// second-guessing them - quietly dropping a dataset that scored low - would make an explicit
    /// choice behave unpredictably.
    /// </remarks>
    private async Task<DatasetRoute> RouteToChosenAsync(
        IReadOnlyCollection<Guid> requestedDatasetIds,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var chosen = await _datasets
            .GetQueryableAsync(requestedDatasetIds, userId, cancellationToken)
            .ConfigureAwait(false);

        if (chosen.Count == 0)
        {
            _logger.LogInformation(
                "Routing found none of the {RequestedCount} chosen datasets owned by the user and ready.",
                requestedDatasetIds.Count);

            return DatasetRoute.None(DatasetRouteReason.NoDatasetsAvailable);
        }

        return new DatasetRoute(
            [.. chosen.Select(dataset => dataset.Id)],
            DatasetRouteReason.UserSelected,
            [.. chosen.Select(dataset => new DatasetRouteCandidate(dataset.Id, dataset.Name, 1.0, true, []))]);
    }

    private async Task<IReadOnlyList<Dataset>> LoadRoutableAsync(Guid userId, CancellationToken cancellationToken)
    {
        var owned = await _datasets.ListAsync(userId, cancellationToken).ConfigureAwait(false);

        // A dataset with no profile predates this feature or failed to build one. It is still
        // searchable if the user picks it; it just cannot be picked automatically, because there
        // is nothing to match a question against.
        return [.. owned.Where(dataset => dataset.IsQueryable && !dataset.Profile.IsEmpty)];
    }

    private async Task<DatasetRoute> MatchAsync(
        string question,
        IReadOnlyList<Dataset> routable,
        ChatModePreference preference,
        CancellationToken cancellationToken)
    {
        var indexes = routable.Select(dataset => new ProfileIndex(dataset)).ToList();
        var scores = new double[routable.Count];
        var selected = new bool[routable.Count];
        var matchedTerms = new List<List<string>>(routable.Count);

        for (var i = 0; i < routable.Count; i++)
        {
            matchedTerms.Add([]);
        }

        foreach (var clause in SplitClauses(question))
        {
            var concepts = BuildConcepts(clause);

            if (concepts.Count == 0)
            {
                continue;
            }

            ScoreClause(concepts, indexes, scores, selected, matchedTerms);
        }

        var ranking = await RankAsync(question, routable, indexes, scores, cancellationToken).ConfigureAwait(false);

        var order = Enumerable.Range(0, routable.Count)
            .OrderByDescending(i => ranking[i])
            .ThenBy(i => routable[i].Name, StringComparer.Ordinal)
            .ToList();

        var chosen = order.Where(i => selected[i]).Take(_options.MaxDatasets).ToList();

        // "Search my data" is an instruction, not a question about whether the data is relevant.
        // With nothing clearing the threshold, the best available guess is served rather than
        // refusing - the user has already said they want their data consulted.
        if (chosen.Count == 0 && preference == ChatModePreference.Dataset)
        {
            chosen = [.. order.Take(_options.MaxDatasets)];
            chosen.ForEach(i => selected[i] = true);
        }

        var candidates = order
            .Select(i => new DatasetRouteCandidate(
                routable[i].Id,
                routable[i].Name,
                Math.Round(scores[i], 4),
                chosen.Contains(i),
                matchedTerms[i]))
            .ToList();

        if (chosen.Count == 0)
        {
            _logger.LogInformation(
                "Routing matched none of {CandidateCount} datasets; best score was {BestScore:F2} against a minimum of {Minimum:F2}.",
                routable.Count,
                order.Count == 0 ? 0 : scores[order[0]],
                _options.MinimumScore);

            return DatasetRoute.None(DatasetRouteReason.NoRelevantDataset, candidates);
        }

        _logger.LogInformation(
            "Routing selected {SelectedCount} of {CandidateCount} datasets, best score {BestScore:F2}.",
            chosen.Count,
            routable.Count,
            scores[chosen[0]]);

        return new DatasetRoute([.. chosen.Select(i => routable[i].Id)], DatasetRouteReason.Matched, candidates);
    }

    /// <summary>
    /// Scores one clause against every candidate and marks the ones that qualify, keeping each
    /// dataset's best score across the clauses of a compound question.
    /// </summary>
    private void ScoreClause(
        IReadOnlyList<Concept> concepts,
        IReadOnlyList<ProfileIndex> indexes,
        double[] scores,
        bool[] selected,
        List<List<string>> matchedTerms)
    {
        var strengths = new double[indexes.Count, concepts.Count];
        var documentFrequency = new int[concepts.Count];

        for (var d = 0; d < indexes.Count; d++)
        {
            for (var c = 0; c < concepts.Count; c++)
            {
                var strength = MatchStrength(indexes[d], concepts[c]);
                strengths[d, c] = strength;

                if (strength > 0)
                {
                    documentFrequency[c]++;
                }
            }
        }

        var weights = new double[concepts.Count];
        var totalWeight = 0d;

        for (var c = 0; c < concepts.Count; c++)
        {
            // A word in every dataset settles nothing; a word in one settles everything. Words in
            // no dataset keep their full weight and stay in the denominator, which is what makes a
            // question about something the user never imported score low everywhere instead of
            // being quietly rescored against the little it happened to match.
            // A month or a "most" that no file mentions is the exception: see CircumstanceWords.
            weights[c] = documentFrequency[c] == 0 && IsCircumstance(concepts[c].Term)
                ? 0
                : Math.Log(1 + (indexes.Count / (1.0 + documentFrequency[c])));
            totalWeight += weights[c];
        }

        if (totalWeight <= 0)
        {
            return;
        }

        var clauseScores = new double[indexes.Count];

        for (var d = 0; d < indexes.Count; d++)
        {
            var covered = 0d;

            for (var c = 0; c < concepts.Count; c++)
            {
                covered += weights[c] * strengths[d, c];

                if (strengths[d, c] > 0 && !matchedTerms[d].Contains(concepts[c].Term, StringComparer.Ordinal))
                {
                    matchedTerms[d].Add(concepts[c].Term);
                }
            }

            clauseScores[d] = covered / totalWeight;
            scores[d] = Math.Max(scores[d], clauseScores[d]);
        }

        var best = clauseScores.Max();

        if (best < _options.MinimumScore)
        {
            return;
        }

        for (var d = 0; d < indexes.Count; d++)
        {
            // A second dataset joins only if it is nearly as good an answer to this clause as the
            // best one. A question that merely brushes another file leaves it far behind; a genuine
            // two-dataset clause leaves them level.
            if (clauseScores[d] >= _options.MinimumScore && clauseScores[d] >= best * _options.CompanionScoreRatio)
            {
                selected[d] = true;
            }
        }
    }

    /// <summary>
    /// Produces the ordering key: the coverage score, nudged by how close the question sits to the
    /// dataset's centroid.
    /// </summary>
    /// <remarks>
    /// Applied after qualification, never before. The centroid is a weak, lexical signal and its
    /// job is to separate two datasets that scored level - not to promote one that did not score.
    /// Keeping it out of the threshold test is what guarantees it can never be the reason a dataset
    /// is searched.
    /// </remarks>
    private async Task<double[]> RankAsync(
        string question,
        IReadOnlyList<Dataset> routable,
        IReadOnlyList<ProfileIndex> indexes,
        double[] scores,
        CancellationToken cancellationToken)
    {
        var ranking = (double[])scores.Clone();

        if (_options.CentroidTieBreakWeight <= 0 || !indexes.Any(index => index.HasComparableCentroid(_embeddings.ModelId)))
        {
            return ranking;
        }

        float[] questionEmbedding;

        try
        {
            questionEmbedding = await _embeddings.GenerateAsync(question, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A tie-break is not worth failing a question over.
            _logger.LogWarning(ex, "Could not embed the question for routing; ordering by term coverage alone.");
            return ranking;
        }

        for (var d = 0; d < routable.Count; d++)
        {
            if (!indexes[d].HasComparableCentroid(_embeddings.ModelId))
            {
                continue;
            }

            var similarity = CosineSimilarity(questionEmbedding, routable[d].Profile.Centroid!);
            ranking[d] += _options.CentroidTieBreakWeight * Math.Max(0, similarity);
        }

        return ranking;
    }

    /// <summary>
    /// How strongly a dataset recognises one concept: the best of the user's own word and its
    /// associations, in the most structural place it appears.
    /// </summary>
    private static double MatchStrength(ProfileIndex index, Concept concept)
    {
        var literal = Strength(index, concept.Forms, formWeight: 1.0);

        // Nothing an association can offer beats a literal structural match, so it is not looked up.
        return literal >= NameMatchStrength
            ? literal
            : Math.Max(literal, Strength(index, concept.Associations, SynonymFormWeight));
    }

    private static double Strength(ProfileIndex index, IReadOnlyList<string> forms, double formWeight)
    {
        var best = 0d;

        foreach (var form in forms)
        {
            if (index.NameTerms.Contains(form))
            {
                best = Math.Max(best, NameMatchStrength);
            }

            if (index.LabelTerms.Contains(form))
            {
                best = Math.Max(best, LabelMatchStrength);
            }

            if (index.ContentTerms.Contains(form))
            {
                best = Math.Max(best, ContentMatchStrength);
            }
        }

        return formWeight * best;
    }

    private static List<Concept> BuildConcepts(string clause)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var concepts = new List<Concept>();

        foreach (var term in TextTokenizer.DistinctTerms(clause))
        {
            if (seen.Add(term))
            {
                concepts.Add(new Concept(term, TermVariants.Of(term), QueryExpansionLexicon.Expand(term)));
            }
        }

        return concepts;
    }

    private static List<string> SplitClauses(string question)
    {
        List<string> clauses = [question.ToLowerInvariant()];

        foreach (var separator in ClauseSeparators)
        {
            clauses =
            [
                .. clauses.SelectMany(clause =>
                    clause.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            ];
        }

        // A fragment carrying no searchable word is not a clause; dropping it keeps an empty half
        // of a sentence from diluting the half that means something.
        var usable = clauses.Where(clause => TextTokenizer.DistinctTerms(clause).Count > 0).Take(MaxClauses).ToList();

        return usable.Count == 0 ? [] : usable;
    }

    private static bool IsCircumstance(string term) =>
        CircumstanceWords.Contains(term)
        || (term.Length == 4 && int.TryParse(term, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1900 and <= 2100);

    private static double CosineSimilarity(float[] left, float[] right)
    {
        if (left.Length == 0 || left.Length != right.Length)
        {
            return 0;
        }

        var dot = 0d;
        var leftMagnitude = 0d;
        var rightMagnitude = 0d;

        for (var i = 0; i < left.Length; i++)
        {
            dot += left[i] * (double)right[i];
            leftMagnitude += left[i] * (double)left[i];
            rightMagnitude += right[i] * (double)right[i];
        }

        var denominator = Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude);

        return denominator <= double.Epsilon ? 0 : dot / denominator;
    }

    /// <summary>One word from the question, together with what it may also be taken to mean.</summary>
    /// <param name="Term">As the user typed it, lower-cased. Kept for the explanation.</param>
    /// <param name="Forms">The word itself and its inflections - a literal match, however spelled.</param>
    /// <param name="Associations">Words the lexicon relates it to, which are inferences rather than facts.</param>
    private sealed record Concept(string Term, IReadOnlyList<string> Forms, IReadOnlyList<string> Associations);

    /// <summary>
    /// A dataset's profile arranged for lookup, with every word already expanded into its variants
    /// so that scoring is a set membership test rather than a string comparison per pair.
    /// </summary>
    private sealed class ProfileIndex
    {
        private readonly string? _centroidModel;

        public ProfileIndex(Dataset dataset)
        {
            var profile = dataset.Profile;

            // The name and description are the user's own words for the file, which makes them the
            // most reliable statement of what it is - more so than anything inside it.
            NameTerms = TermVariants.SetOf(
                TextTokenizer.Tokenize(dataset.Name).Concat(TextTokenizer.Tokenize(dataset.Description)));

            LabelTerms = TermVariants.SetOf(profile.FieldNames
                .Concat(profile.SectionTitles)
                .SelectMany(TextTokenizer.TokenizeLabel));

            ContentTerms = TermVariants.SetOf(profile.Terms.Select(term => term.Text));

            _centroidModel = profile.Centroid is { Length: > 0 } ? profile.EmbeddingModel : null;
        }

        public HashSet<string> NameTerms { get; }

        public HashSet<string> LabelTerms { get; }

        public HashSet<string> ContentTerms { get; }

        /// <summary>
        /// True when the centroid was produced by the embedder now in use. Vectors from different
        /// models are not comparable, so an older one is ignored rather than trusted.
        /// </summary>
        public bool HasComparableCentroid(string embeddingModel) =>
            _centroidModel is not null && string.Equals(_centroidModel, embeddingModel, StringComparison.Ordinal);
    }
}
