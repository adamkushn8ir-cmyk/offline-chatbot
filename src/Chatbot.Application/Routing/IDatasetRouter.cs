using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Routing;

/// <summary>
/// Decides which of a user's datasets, if any, a question is about.
/// </summary>
/// <remarks>
/// The point of the feature: a user should not have to tick boxes to tell the application where
/// their own information lives. Everything this produces is still a <em>proposal</em> - the scope
/// it returns goes through the same ownership gate in
/// <see cref="Retrieval.RetrievalService"/> as an explicitly chosen one, and is never treated as
/// authorisation.
/// </remarks>
public interface IDatasetRouter
{
    /// <param name="question">The user's message, as typed.</param>
    /// <param name="requestedDatasetIds">
    /// Datasets the user picked by hand. Non-empty means the user has already answered the
    /// question this service exists to answer, and their choice stands.
    /// </param>
    /// <param name="preference">What the caller asked for, which is not what necessarily happens.</param>
    Task<DatasetRoute> RouteAsync(
        string question,
        IReadOnlyCollection<Guid> requestedDatasetIds,
        ChatModePreference preference,
        Guid userId,
        CancellationToken cancellationToken);
}

/// <summary>
/// The chosen search scope, together with enough of the reasoning to explain it to the user.
/// </summary>
/// <param name="DatasetIds">What to search, best match first. Empty means search nothing.</param>
/// <param name="Reason">Why the scope is what it is.</param>
/// <param name="Candidates">
/// Every dataset that was considered and how it scored, including the ones not chosen.
/// </param>
/// <remarks>
/// <see cref="Candidates"/> carries the rejected datasets deliberately. "I searched your reading
/// log" is useful; "I considered your reading log and your expenses, and the question looked like
/// the reading log" is what lets a user correct a wrong guess instead of assuming the application
/// is broken.
/// </remarks>
public sealed record DatasetRoute(
    IReadOnlyList<Guid> DatasetIds,
    DatasetRouteReason Reason,
    IReadOnlyList<DatasetRouteCandidate> Candidates)
{
    public static DatasetRoute None(DatasetRouteReason reason) => new([], reason, []);

    public static DatasetRoute None(DatasetRouteReason reason, IReadOnlyList<DatasetRouteCandidate> candidates) =>
        new([], reason, candidates);

    public bool HasScope => DatasetIds.Count > 0;
}

/// <summary>Why a scope ended up the way it did.</summary>
public enum DatasetRouteReason
{
    /// <summary>The user named the datasets themselves.</summary>
    UserSelected = 0,

    /// <summary>The question was matched against the user's datasets and some of them fit.</summary>
    Matched = 1,

    /// <summary>The user asked for general knowledge, so nothing was searched.</summary>
    GeneralRequested = 2,

    /// <summary>The user has no dataset that is ready to be searched.</summary>
    NoDatasetsAvailable = 3,

    /// <summary>
    /// Datasets were considered and none was a plausible match. The distinction from
    /// <see cref="NoDatasetsAvailable"/> matters to the user: "nothing you have looks relevant" and
    /// "you have nothing" call for different responses from them.
    /// </summary>
    NoRelevantDataset = 4,

    /// <summary>
    /// The question follows on from the one before it, so it went to the same datasets as that
    /// one did. Nobody ticked them and nothing was matched afresh.
    /// </summary>
    Continued = 5,
}

/// <summary>
/// One dataset that was weighed, with the evidence for it.
/// </summary>
/// <param name="Score">
/// Roughly, the share of the question this dataset accounts for; 0 to 1, comparable between
/// datasets of very different sizes.
/// </param>
/// <param name="MatchedTerms">
/// The words from the question this dataset recognised, in the order they were asked. This is the
/// explanation the user sees, so it holds what they typed rather than what it was expanded to.
/// </param>
public sealed record DatasetRouteCandidate(
    Guid DatasetId,
    string DatasetName,
    double Score,
    bool Selected,
    IReadOnlyList<string> MatchedTerms);
