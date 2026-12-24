using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Analysis;

/// <summary>
/// Answers questions that ask for a figure - a total, an average, a count, the highest or lowest -
/// by working it out from every matching row.
/// </summary>
public interface IDatasetCalculator
{
    /// <summary>
    /// Returns the worked-out answer, or null when the question does not ask for a calculation or
    /// asks for one that cannot be carried out with certainty. Null is not a failure: the question
    /// is simply answered from the closest passages instead.
    /// </summary>
    /// <param name="earlierQuestions">
    /// What the user asked before in this conversation, oldest first, so that "and in June?" can be
    /// read as the question it continues.
    /// </param>
    Task<DatasetCalculation?> TryCalculateAsync(
        string question,
        IReadOnlyList<string> earlierQuestions,
        IReadOnlyCollection<Guid> datasetIds,
        Guid userId,
        CancellationToken cancellationToken);
}

/// <param name="Answer">The figure, how it was reached, and anything that was left out.</param>
/// <param name="DatasetName">The dataset it came from.</param>
/// <param name="Citations">The rows the figure was worked out from.</param>
public sealed record DatasetCalculation(
    string Answer,
    string DatasetName,
    IReadOnlyList<MessageCitation> Citations)
{
    /// <summary>Recorded as the model used, so a calculated answer is never mistaken for a generated one.</summary>
    public const string CalculatorName = "local/calculator-v1";

    /// <summary>Follow-up questions this answer can certainly take, ready to be sent as they are.</summary>
    public IReadOnlyList<string> FollowUps { get; init; } = [];
}
