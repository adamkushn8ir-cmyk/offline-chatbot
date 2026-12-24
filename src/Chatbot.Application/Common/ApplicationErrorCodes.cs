namespace Chatbot.Application.Common;

/// <summary>
/// Machine-readable error codes returned to clients.
/// These are a published contract: add new values, never repurpose existing ones.
/// </summary>
public static class ApplicationErrorCodes
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string Unauthenticated = "UNAUTHENTICATED";
    public const string Forbidden = "FORBIDDEN";
    public const string Conflict = "CONFLICT";
    public const string Unexpected = "UNEXPECTED_ERROR";

    public const string ConversationNotFound = "CONVERSATION_NOT_FOUND";
    public const string DatasetNotFound = "DATASET_NOT_FOUND";
    public const string DatasetNotReady = "DATASET_NOT_READY";
    public const string UserNotFound = "USER_NOT_FOUND";

    public const string InvalidCredentials = "INVALID_CREDENTIALS";
    public const string EmailAlreadyRegistered = "EMAIL_ALREADY_REGISTERED";

    public const string UnsupportedFileType = "UNSUPPORTED_FILE_TYPE";
    public const string FileTooLarge = "FILE_TOO_LARGE";
    public const string EmptyFile = "EMPTY_FILE";
    public const string InvalidFileContent = "INVALID_FILE_CONTENT";
    public const string ImportFailed = "IMPORT_FAILED";

    public const string NoChatProviderAvailable = "NO_CHAT_PROVIDER_AVAILABLE";
    public const string ChatProviderFailed = "CHAT_PROVIDER_FAILED";
}
