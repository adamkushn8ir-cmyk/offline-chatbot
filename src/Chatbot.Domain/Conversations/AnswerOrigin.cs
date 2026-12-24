namespace Chatbot.Domain.Conversations;

/// <summary>
/// What the answer was actually grounded in, so the UI can state it plainly
///.
/// </summary>
public enum AnswerOrigin
{
    /// <summary>Model knowledge only.</summary>
    GeneralKnowledge = 0,

    /// <summary>Entirely from retrieved chunks of the user's imported data.</summary>
    ImportedData = 1,

    /// <summary>Retrieved user data combined with model knowledge.</summary>
    Both = 2,
}
