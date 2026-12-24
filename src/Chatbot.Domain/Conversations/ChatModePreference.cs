namespace Chatbot.Domain.Conversations;

/// <summary>
/// What the caller asks for, as opposed to <see cref="ChatMode"/>, which records what actually
/// happened.
/// </summary>
/// <remarks>
/// <para>
/// These are two different things and conflating them is how a system ends up telling a user its
/// answer came from their data when it did not. A request can only ever express a preference:
/// whether the network is reachable, whether any dataset turns out to be relevant, and whether
/// retrieval returns anything are all decided after the request arrives. So the request carries a
/// <see cref="ChatModePreference"/> and the stored message carries a <see cref="ChatMode"/>, and
/// there is deliberately no value here that could be recorded as an outcome.
/// </para>
/// <para>
/// <see cref="Auto"/> is the default because the user should not have to tell the application
/// where their own information lives.
/// </para>
/// </remarks>
public enum ChatModePreference
{
    /// <summary>
    /// Let the server decide. Any dataset ids supplied alongside this are treated as an explicit
    /// narrowing by the user and are honoured; with none supplied, the server chooses which of the
    /// user's datasets - if any - the question is about.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Answer from general knowledge and do not search the user's data at all, even if some of it
    /// would have matched. This is how a user asks a question that merely happens to share
    /// vocabulary with something they imported.
    /// </summary>
    General = 1,

    /// <summary>
    /// Search the user's data. With dataset ids supplied, those are the scope; with none, the
    /// server selects across everything the user owns. Unlike <see cref="Auto"/>, this does not
    /// allow the server to decide the question is not about their data.
    /// </summary>
    Dataset = 2,
}
