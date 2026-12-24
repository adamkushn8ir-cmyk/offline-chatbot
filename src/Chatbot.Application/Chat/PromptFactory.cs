using System.Text;
using Chatbot.Application.Retrieval;

namespace Chatbot.Application.Chat;

/// <summary>
/// Builds the system prompt. Kept separate from the orchestrator so the behavioural rules are
/// stated in one readable place and can be asserted directly by tests.
/// </summary>
public static class PromptFactory
{
    /// <summary>Marks a figure worked out from every matching row, as opposed to retrieved passages.</summary>
    public const string CalculatedResultLabel = "[calculated result]";

    private const string BaseIdentity =
        "You are a personal data assistant. You help with everyday questions and with questions " +
        "about data the user has imported.";

    private const string HonestyRules =
        "Rules you must follow:\n" +
        "- Never state something as fact unless you are confident in it.\n" +
        "- Clearly separate what you inferred from what you were told.\n" +
        "- If you do not know, say so plainly instead of guessing.\n" +
        "- Never invent a source, file name, page number or row number.";

    private const string OfflineNotice =
        "You are currently running offline with no internet access. If a question needs current " +
        "or external information, say clearly that you cannot verify it while offline, then answer " +
        "as far as your local knowledge and the user's data allow.";

    private const string GroundingRules =
        "Context from the user's imported data appears below, split into numbered sources.\n" +
        "- Prefer this context over your own knowledge when the two disagree.\n" +
        "- Use only the sources shown; do not assume the data contains anything not present here.\n" +
        "- If the context does not answer the question, say so instead of filling the gap.\n" +
        "- A section marked " + CalculatedResultLabel + " was worked out from every matching row. State its figure " +
        "exactly, and pass on anything it says was left out.\n" +
        "- Numbered sources are only the closest matches, never the whole file. Do not add them up or " +
        "present a figure from them as a complete total, average or count.\n" +
        "- Refer to sources naturally in your answer (for example \"according to your sales data\"). " +
        "The citation list is added automatically, so do not append one yourself.";

    /// <param name="context">Retrieved context; <see cref="RetrievedContext.Empty"/> when nothing was retrieved.</param>
    /// <param name="isOnline">Whether the serving provider has internet access.</param>
    public static string Build(RetrievedContext context, bool isOnline)
    {
        ArgumentNullException.ThrowIfNull(context);

        var builder = new StringBuilder();
        builder.AppendLine(BaseIdentity).AppendLine();

        if (!isOnline)
        {
            builder.AppendLine(OfflineNotice).AppendLine();
        }

        builder.AppendLine(HonestyRules).AppendLine();

        if (context.HasContent)
        {
            builder.AppendLine(GroundingRules).AppendLine();

            if (context.DatasetNames.Count > 0)
            {
                builder.Append("Active knowledge source")
                    .Append(context.DatasetNames.Count == 1 ? ": " : "s: ")
                    .AppendLine(string.Join(", ", context.DatasetNames))
                    .AppendLine();
            }

            builder.AppendLine("--- BEGIN CONTEXT ---")
                .AppendLine(context.ContextText)
                .AppendLine("--- END CONTEXT ---");
        }
        else
        {
            builder.AppendLine(
                "No imported data is in scope for this question. Answer from general knowledge, " +
                "and do not refer to the user's datasets as if you had read them.");
        }

        return builder.ToString().TrimEnd();
    }
}
