using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Analysis;
using Chatbot.Application.Chat;
using Chatbot.Application.Common;
using Chatbot.Application.Retrieval;
using Chatbot.Application.Routing;
using Chatbot.Domain.Conversations;
using Chatbot.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Chatbot.UnitTests.Chat;

/// <summary>
/// What one chat turn does: keep working when the network does not and say so, and search the scope the server decided on rather than one the client asserted.
/// </summary>
public sealed class OfflineFallbackTests
{
    private static readonly Guid UserId = Guid.Parse("0195a000-0000-7000-8000-00000000a11c");

    [Fact]
    public async Task SendAsync_WhenTheOnlineProviderFailsMidFlight_AnswersFromTheLocalProvider()
    {
        var harness = new Harness();

        // Available at selection time, then fails on the actual call. This is the interesting
        // case: connectivity that disappears between the probe and the request. Treating it as
        // an error would make a dropped connection look like a broken application.
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);
        harness.OnlineProvider
            .GenerateResponseAsync(Arg.Any<ChatRequest>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("The provider is unreachable."));

        var result = await harness.Service.SendAsync(
            new SendMessageCommand("What did I spend on groceries?", [], null, ChatModePreference.General),
            CancellationToken.None);

        Assert.Equal("local/test", result.ModelUsed);
        Assert.False(result.IsOnline);
        Assert.Equal(ChatMode.Offline, result.Mode);

        // The user's question still produced an answer, which is the whole point.
        Assert.NotEmpty(result.Content);
    }

    [Fact]
    public async Task SendAsync_WhenOffline_RecordsOfflineModeRatherThanFailing()
    {
        var harness = new Harness();
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(false);

        var result = await harness.Service.SendAsync(
            new SendMessageCommand("Hello", [], null, ChatModePreference.General),
            CancellationToken.None);

        Assert.Equal(ChatMode.Offline, result.Mode);
        Assert.False(result.IsOnline);
    }

    [Fact]
    public async Task SendAsync_WithGroundedContext_ReportsTheAnswerAsComingFromImportedData()
    {
        var harness = new Harness();
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(false);
        harness.OfflineResponse = harness.OfflineResponse with { IsStrictlyGrounded = true };

        var citation = new MessageCitation(
            Guid.CreateVersion7(),
            "Expenses",
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "expenses.csv",
            PageNumber: null,
            RowNumber: 3,
            SectionTitle: null,
            Excerpt: "Category: Utilities; Amount: 143.55");

        harness.Retrieval
            .RetrieveAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyCollection<Guid>>(),
                UserId,
                Arg.Any<CancellationToken>())
            .Returns(new RetrievedContext("Category: Utilities; Amount: 143.55", [citation], ["Expenses"]));

        var result = await harness.Service.SendAsync(
            new SendMessageCommand("Electricity?", [Guid.CreateVersion7()], null, ChatModePreference.Dataset),
            CancellationToken.None);

        Assert.Equal(AnswerOrigin.ImportedData, result.Origin);

        // Exactly the retrieved citation, unchanged. Nothing is added, reworded or inferred.
        var only = Assert.Single(result.Citations);
        Assert.Equal("expenses.csv - Row 3", only.ToDisplayString());
    }

    [Fact]
    public async Task SendAsync_WithNoRetrievedContext_ReportsGeneralKnowledgeAndCitesNothing()
    {
        var harness = new Harness();
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);

        var result = await harness.Service.SendAsync(
            new SendMessageCommand("What is a mortgage?", [], null, ChatModePreference.General),
            CancellationToken.None);

        Assert.Equal(AnswerOrigin.GeneralKnowledge, result.Origin);

        // A fabricated source is impossible here, not merely absent: with no retrieved chunk
        // there is nothing to build a citation from.
        Assert.Empty(result.Citations);
    }

    [Fact]
    public async Task SendAsync_InGeneralMode_DoesNotSearchTheUsersData()
    {
        var harness = new Harness();
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);

        await harness.Service.SendAsync(
            new SendMessageCommand("Tell me a joke", [Guid.CreateVersion7()], null, ChatModePreference.General),
            CancellationToken.None);

        await harness.Retrieval.DidNotReceiveWithAnyArgs()
            .RetrieveAsync(default!, default!, default, default);
    }

    [Fact]
    public async Task SendAsync_WithNothingChosenByHand_SearchesTheScopeRoutingProposed()
    {
        var harness = new Harness();
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(false);

        var routed = Guid.CreateVersion7();
        harness.Router
            .RouteAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyCollection<Guid>>(),
                Arg.Any<ChatModePreference>(),
                Arg.Any<Guid>(),
                Arg.Any<CancellationToken>())
            .Returns(new DatasetRoute([routed], DatasetRouteReason.Matched, []));

        // The user named no dataset. What reaches retrieval is what routing worked out - which is
        // the entire point of the feature.
        await harness.Service.SendAsync(
            new SendMessageCommand("What are my energy costs?", [], null, ChatModePreference.Auto),
            CancellationToken.None);

        await harness.Retrieval.Received(1).RetrieveAsync(
            "What are my energy costs?",
            Arg.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(routed)),
            UserId,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendAsync_ReportsWhatWasConsideredEvenWhenNothingWasSearched()
    {
        var harness = new Harness();
        harness.OnlineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(false);

        var considered = new DatasetRouteCandidate(Guid.CreateVersion7(), "Reading log", 0.05, false, []);
        harness.Router
            .RouteAsync(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyCollection<Guid>>(),
                Arg.Any<ChatModePreference>(),
                Arg.Any<Guid>(),
                Arg.Any<CancellationToken>())
            .Returns(DatasetRoute.None(DatasetRouteReason.NoRelevantDataset, [considered]));

        var result = await harness.Service.SendAsync(
            new SendMessageCommand("What is a mortgage?", [], null, ChatModePreference.Auto),
            CancellationToken.None);

        // "I looked at your files and none of them seemed to be about this" is a different and
        // more useful statement than silence, so it survives all the way out to the caller.
        Assert.Equal(DatasetRouteReason.NoRelevantDataset, result.Routing.Reason);
        Assert.Equal("Reading log", Assert.Single(result.Routing.Candidates).DatasetName);
        Assert.Empty(result.Citations);
    }

    /// <summary>
    /// Wires a <see cref="ChatService"/> from substitutes, with an offline provider that always
    /// answers - mirroring the real composite provider, whose extractive fallback cannot fail.
    /// </summary>
    private sealed class Harness
    {
        public Harness()
        {
            var clock = new FixedClock();

            Conversations = Substitute.For<IConversationRepository>();
            Conversations
                .FindAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns((Conversation?)null);
            Conversations
                .GetRecentMessagesAsync(
                    Arg.Any<Guid>(),
                    Arg.Any<Guid>(),
                    Arg.Any<int>(),
                    Arg.Any<CancellationToken>())
                .Returns([]);

            // Routing has its own tests. Here it stands in for the decision only: honour a
            // hand-picked scope, and produce none when the caller wants general knowledge.
            Router = Substitute.For<IDatasetRouter>();
            Router
                .RouteAsync(
                    Arg.Any<string>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<ChatModePreference>(),
                    Arg.Any<Guid>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var requested = call.Arg<IReadOnlyCollection<Guid>>();

                    return call.Arg<ChatModePreference>() == ChatModePreference.General
                        ? DatasetRoute.None(DatasetRouteReason.GeneralRequested)
                        : requested.Count == 0
                            ? DatasetRoute.None(DatasetRouteReason.NoRelevantDataset)
                            : new DatasetRoute([.. requested], DatasetRouteReason.UserSelected, []);
                });

            Retrieval = Substitute.For<IRetrievalService>();
            Retrieval
                .RetrieveAsync(
                    Arg.Any<string>(),
                    Arg.Any<IReadOnlyCollection<Guid>>(),
                    Arg.Any<Guid>(),
                    Arg.Any<CancellationToken>())
                .Returns(RetrievedContext.Empty);

            OnlineProvider = Substitute.For<IOnlineChatProvider>();
            OnlineProvider.Name.Returns("online/test");
            OnlineProvider
                .GenerateResponseAsync(Arg.Any<ChatRequest>(), Arg.Any<CancellationToken>())
                .Returns(_ => new ChatResponse("An online answer.", "online/test"));

            OfflineProvider = Substitute.For<IOfflineChatProvider>();
            OfflineProvider.Name.Returns("local/test");
            OfflineProvider.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);
            OfflineProvider
                .GenerateResponseAsync(Arg.Any<ChatRequest>(), Arg.Any<CancellationToken>())
                .Returns(_ => OfflineResponse);

            var selector = Substitute.For<IChatProviderSelector>();
            selector.SelectAsync(Arg.Any<CancellationToken>()).Returns(async call =>
            {
                var online = await OnlineProvider.IsAvailableAsync(call.Arg<CancellationToken>());

                return online
                    ? new ChatProviderSelection(OnlineProvider, IsOnline: true)
                    : new ChatProviderSelection(OfflineProvider, IsOnline: false);
            });

            var currentUser = Substitute.For<ICurrentUserAccessor>();
            currentUser.UserId.Returns(UserId);
            currentUser.RequireUserId().Returns(UserId);

            Service = new ChatService(
                Conversations,
                Router,
                Retrieval,
                Calculator,
                selector,
                OfflineProvider,
                Substitute.For<IUnitOfWork>(),
                currentUser,
                clock,
                TestOptions.Chat(),
                NullLogger<ChatService>.Instance);
        }

        public IConversationRepository Conversations { get; }

        public IDatasetRouter Router { get; }

        public IRetrievalService Retrieval { get; }

        public IDatasetCalculator Calculator { get; } = Substitute.For<IDatasetCalculator>();

        public IOnlineChatProvider OnlineProvider { get; }

        public IOfflineChatProvider OfflineProvider { get; }

        public ChatResponse OfflineResponse { get; set; } = new("A local answer.", "local/test");

        public ChatService Service { get; }
    }
}
