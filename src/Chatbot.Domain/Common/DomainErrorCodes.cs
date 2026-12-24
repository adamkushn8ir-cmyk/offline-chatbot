namespace Chatbot.Domain.Common;

/// <summary>
/// Stable error codes emitted by the domain. These are part of the API contract
/// so the values must not change once released.
/// </summary>
public static class DomainErrorCodes
{
    public const string InvalidIdentifier = "INVALID_IDENTIFIER";
    public const string InvalidDatasetName = "INVALID_DATASET_NAME";
    public const string InvalidDatasetTransition = "INVALID_DATASET_TRANSITION";
    public const string InvalidConversationTitle = "INVALID_CONVERSATION_TITLE";
    public const string InvalidMessageContent = "INVALID_MESSAGE_CONTENT";
    public const string InvalidChunk = "INVALID_CHUNK";
    public const string InvalidDocument = "INVALID_DOCUMENT";
    public const string InvalidEmail = "INVALID_EMAIL";
    public const string DatasetNotOwned = "DATASET_NOT_OWNED";
}
