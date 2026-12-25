using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Analysis;
using Chatbot.Application.Common;
using Chatbot.Application.Configuration;
using Chatbot.Application.Retrieval;
using Chatbot.Application.Routing;
using Chatbot.Domain.Conversations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Application.Chat;

/// <summary>
/// Orchestrates one chat turn: load or create the thread, retrieve grounding context,
/// pick a provider, generate, and persist both sides of the exchange.
/// </summary>
/// <remarks>
/// This is where the server takes control away from the client. The requested
/// <see cref="ChatMode"/> and dataset ids are inputs to a decision made here, and the mode
/// stored on the message is the one that actually happened.
/// </remarks>
public sealed class ChatService : IChatService
{
    private readonly IConversationRepository _conversations;
    private readonly IDatasetRouter _router;
    private readonly IRetrievalService _retrieval;
    private readonly IDatasetCalculator _calculator;
    private readonly IChatProviderSelector _selector;
    private readonly IOfflineChatProvider _offlineProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserAccessor _currentUser;
    private readonly IClock _clock;
    private readonly ChatOptions _options;
    private readonly ILogger<ChatService> _logger;

    public ChatService(
        IConversationRepository conversations,
        IDatasetRouter router,
        IRetrievalService retrieval,
        IDatasetCalculator calculator,
        IChatProviderSelector selector,
        IOfflineChatProvider offlineProvider,
        IUnitOfWork unitOfWork,
        ICurrentUserAccessor currentUser,
        IClock clock,
        IOptions<ChatOptions> options,
        ILogger<ChatService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _conversations = conversations;
        _router = router;
        _retrieval = retrieval;
        _calculator = calculator;
        _selector = selector;
        _offlineProvider = offlineProvider;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ChatResult> SendAsync(SendMessageCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userId = _currentUser.RequireUserId();
        var message = ValidateMessage(command.Message);
        var now = _clock.UtcNow;

        var (conversation, isNew) = await LoadOrStartConversationAsync(command.ConversationId, userId, now, cancellationToken)
            .ConfigureAwait(false);

        var history = isNew
            ? []
            : await LoadHistoryAsync(conversation.Id, userId, cancellationToken).ConfigureAwait(false);

        conversation.AddUserMessage(Guid.CreateVersion7(), message, now);

        // Where to look is decided here, not by the client: with no datasets picked by hand, the
        // router works out which of the user's own files - if any - the question is about. A scope
        // it proposes is still only a proposal; retrieval applies the same ownership gate to it as
        // to one the user chose.
        //
        // "And in June?" names no file. It is about whichever ones the question before it was
        // answered from, so it goes to those, through the same gate as files ticked by hand.
        var earlierQuestions = history.Where(turn => turn.Role == MessageRole.User).Select(turn => turn.Content).ToList();
        var asked = CalculationRequest.Resolve(
            earlierQuestions,
            message,
            DateOnly.FromDateTime(now.UtcDateTime),
            out var continues);

        var continued = continues
            && command.DatasetIds.Count == 0
            && command.Preference == ChatModePreference.Auto
            && conversation.ActiveDatasetIds.Count > 0;

        var route = await _router
            .RouteAsync(
                asked?.RoutingText ?? DatasetCalculator.PaymentRoutingText(message) ?? message,
                continued ? conversation.ActiveDatasetIds : command.DatasetIds,
                command.Preference,
                userId,
                cancellationToken)
            .ConfigureAwait(false);

        if (continued && route.Reason == DatasetRouteReason.UserSelected)
        {
            route = route with { Reason = DatasetRouteReason.Continued };
        }

        conversation.SetActiveDatasets(route.DatasetIds, now);

        // No scope means nothing to retrieve, so retrieval is skipped rather than run and
        // discarded - that keeps the decision visible in the logs.
        //
        // A question asking for a figure is worked out from every matching row. Only when that is
        // not possible does it fall to search, which returns the closest few.
        var calculation = route.HasScope
            ? await _calculator
                .TryCalculateAsync(message, earlierQuestions, route.DatasetIds, userId, cancellationToken)
                .ConfigureAwait(false)
            : null;

        var context = calculation is not null
            ? new RetrievedContext(
                PromptFactory.CalculatedResultLabel + "\n" + calculation.Answer,
                calculation.Citations,
                [calculation.DatasetName])
            : route.HasScope
                ? await _retrieval.RetrieveAsync(message, route.DatasetIds, userId, cancellationToken).ConfigureAwait(false)
                : RetrievedContext.Empty;

        var selection = await _selector.SelectAsync(cancellationToken).ConfigureAwait(false);

        var (response, servedOnline) = await GenerateWithFallbackAsync(
            context,
            history,
            message,
            selection,
            calculation,
            cancellationToken).ConfigureAwait(false);

        var effectiveMode = ResolveMode(servedOnline, context.HasContent);
        var origin = ResolveOrigin(context.HasContent, response.IsStrictlyGrounded);

        var assistantMessage = conversation.AddAssistantMessage(
            Guid.CreateVersion7(),
            response.Content,
            response.ModelUsed,
            effectiveMode,
            origin,
            context.Citations,
            _clock.UtcNow);

        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Answered conversation {ConversationId} using {Model} in {Mode} mode with {CitationCount} citations, scope chosen by {RouteReason}.",
            conversation.Id,
            response.ModelUsed,
            effectiveMode,
            assistantMessage.Citations.Count,
            route.Reason);

        return new ChatResult(
            conversation.Id,
            conversation.Title,
            assistantMessage.Id,
            assistantMessage.Content,
            response.ModelUsed,
            effectiveMode,
            assistantMessage.Origin ?? AnswerOrigin.GeneralKnowledge,
            servedOnline,
            assistantMessage.Citations,
            route,
            assistantMessage.CreatedAt)
        {
            Suggestions = calculation?.FollowUps ?? [],
        };
    }

    /// <summary>
    /// Runs the selected provider and falls back to the local one if it fails mid-flight.
    /// Losing connectivity between the availability probe and the call is normal, not an
    /// error state. The fallback prompt is rebuilt from the same
    /// retrieved context, so the offline answer stays grounded in exactly the same sources.
    /// </summary>
    private async Task<(ChatResponse Response, bool ServedOnline)> GenerateWithFallbackAsync(
        RetrievedContext context,
        IReadOnlyList<ChatTurn> history,
        string message,
        ChatProviderSelection selection,
        DatasetCalculation? calculation,
        CancellationToken cancellationToken)
    {
        // Offline, the worked-out answer is given as it stands: there is nothing a local model
        // could add to an exact figure except the chance of misquoting it.
        if (calculation is not null && !selection.IsOnline)
        {
            return (AsResponse(calculation), false);
        }

        var request = BuildRequest(context, history, message, selection.IsOnline);

        try
        {
            var response = await selection.Provider.GenerateResponseAsync(request, cancellationToken).ConfigureAwait(false);
            return (response, selection.IsOnline);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (selection.IsOnline)
        {
            _logger.LogWarning(
                ex,
                "Online provider {Provider} failed; falling back to the local provider.",
                selection.Provider.Name);

            if (calculation is not null)
            {
                return (AsResponse(calculation), false);
            }

            var offlineRequest = BuildRequest(context, history, message, isOnline: false);

            try
            {
                var fallback = await _offlineProvider.GenerateResponseAsync(offlineRequest, cancellationToken)
                    .ConfigureAwait(false);
                return (fallback, false);
            }
            catch (Exception fallbackException) when (fallbackException is not OperationCanceledException)
            {
                _logger.LogError(fallbackException, "Local provider also failed; no provider could answer.");
                throw new ChatGenerationException(
                    "Couldn't answer. Try again.",
                    fallbackException);
            }
        }
    }

    private static ChatResponse AsResponse(DatasetCalculation calculation) =>
        new(calculation.Answer, DatasetCalculation.CalculatorName) { IsStrictlyGrounded = true };

    private ChatRequest BuildRequest(
        RetrievedContext context,
        IReadOnlyList<ChatTurn> history,
        string message,
        bool isOnline) =>
        new()
        {
            SystemPrompt = PromptFactory.Build(context, isOnline),
            History = history,
            UserMessage = message,
            Mode = ResolveMode(isOnline, context.HasContent),
            GroundingContext = context.HasContent ? context.ContextText : null,
            MaxOutputTokens = _options.MaxOutputTokens,
            Temperature = _options.Temperature,
        };

    private async Task<(Conversation Conversation, bool IsNew)> LoadOrStartConversationAsync(
        Guid? conversationId,
        Guid userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (conversationId is not { } id)
        {
            var created = Conversation.Start(Guid.CreateVersion7(), userId, title: null, now);
            _conversations.Add(created);
            return (created, true);
        }

        var existing = await _conversations.FindAsync(id, userId, cancellationToken).ConfigureAwait(false);

        // Not found and not-yours are indistinguishable on purpose.
        if (existing is null)
        {
            throw new ResourceNotFoundException(
                ApplicationErrorCodes.ConversationNotFound,
                "The requested conversation could not be found.");
        }

        return (existing, false);
    }

    private async Task<IReadOnlyList<ChatTurn>> LoadHistoryAsync(
        Guid conversationId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (_options.HistoryTurnLimit == 0)
        {
            return [];
        }

        var recent = await _conversations
            .GetRecentMessagesAsync(conversationId, userId, _options.HistoryTurnLimit, cancellationToken)
            .ConfigureAwait(false);

        return [.. recent.Select(m => new ChatTurn(m.Role, m.Content))];
    }

    /// <summary>
    /// Offline is reported whenever the answer came from the local model, because that is the
    /// fact that most changes how the user should read it. Whether data was used is carried
    /// separately by <see cref="AnswerOrigin"/>.
    /// </summary>
    private static ChatMode ResolveMode(bool isOnline, bool hasContext)
    {
        if (!isOnline)
        {
            return ChatMode.Offline;
        }

        return hasContext ? ChatMode.Dataset : ChatMode.General;
    }

    private static AnswerOrigin ResolveOrigin(bool hasContext, bool isStrictlyGrounded)
    {
        if (!hasContext)
        {
            return AnswerOrigin.GeneralKnowledge;
        }

        return isStrictlyGrounded ? AnswerOrigin.ImportedData : AnswerOrigin.Both;
    }

    private string ValidateMessage(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            throw new InputValidationException(nameof(SendMessageCommand.Message), "A message is required.");
        }

        var trimmed = message.Trim();
        if (trimmed.Length > _options.MaxUserMessageLength)
        {
            throw new InputValidationException(
                nameof(SendMessageCommand.Message),
                $"A message may not exceed {_options.MaxUserMessageLength} characters.");
        }

        return trimmed;
    }
}

/// <summary>Raised when every configured provider failed to answer.</summary>
public sealed class ChatGenerationException(string message, Exception innerException)
    : ApplicationErrorException(ApplicationErrorCodes.ChatProviderFailed, message, innerException);
