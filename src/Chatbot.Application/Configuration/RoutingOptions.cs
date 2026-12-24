using System.ComponentModel.DataAnnotations;

namespace Chatbot.Application.Configuration;

/// <summary>
/// Tunables for deciding which datasets a question is about.
/// </summary>
/// <remarks>
/// The defaults are not arbitrary. They are the values under which the routing corpus in
/// <c>tests/Chatbot.UnitTests/TestSupport/RoutingCorpus.cs</c> is answered correctly, with the
/// worst true positive scoring roughly twice the best true negative. Change one and run those
/// tests: they exist to tell you what the change costs.
/// </remarks>
public sealed class RoutingOptions
{
    public const string SectionName = "Routing";

    /// <summary>
    /// How much of a question a dataset must account for before it is searched at all.
    /// </summary>
    /// <remarks>
    /// This is the setting that decides whether "what is a mortgage?" quietly drags in the lease.
    /// Too low and every question touches every file; too high and the user is told their own data
    /// has nothing to say about it. Scores are coverage fractions, so this reads as "a third of
    /// what was asked has to be recognisable in the file".
    /// </remarks>
    [Range(0.0, 1.0)]
    public double MinimumScore { get; set; } = 0.35;

    /// <summary>
    /// How close to the best dataset a second one must score to be searched alongside it.
    /// </summary>
    /// <remarks>
    /// A genuine two-dataset question ("my deposit and my transport spending") scores the two
    /// almost level, while a question that merely brushes a second file leaves it well behind. The
    /// gap between those two situations is what this threshold cuts.
    /// </remarks>
    [Range(0.0, 1.0)]
    public double CompanionScoreRatio { get; set; } = 0.65;

    /// <summary>
    /// Ceiling on datasets searched for one question.
    /// </summary>
    /// <remarks>
    /// Retrieval has a fixed chunk budget, so widening the scope does not add context - it splits
    /// the same context across more files and makes every one of them shallower.
    /// </remarks>
    [Range(1, 20)]
    public int MaxDatasets { get; set; } = 3;

    /// <summary>
    /// How much the profile centroid may shift the ordering of datasets that already qualify.
    /// </summary>
    /// <remarks>
    /// Small on purpose. The local embedder is lexical, so a centroid agrees with the term scoring
    /// far more often than it adds to it; its job is to separate two datasets that scored level,
    /// not to promote one that did not score at all. It is applied after the minimum score is
    /// tested, so it can never be the reason a dataset is searched.
    /// </remarks>
    [Range(0.0, 0.5)]
    public double CentroidTieBreakWeight { get; set; } = 0.05;
}
