using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Routing;
using Chatbot.Domain.Conversations;
using Chatbot.Domain.Datasets;
using Chatbot.Infrastructure.Ai.Embeddings;
using Chatbot.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Chatbot.UnitTests.Routing;

/// <summary>
/// Automatic dataset routing: deciding which of a user's files a question is about, without
/// asking them and without a network call.
/// </summary>
/// <remarks>
/// <para>
/// The corpus cases are the real test. They are questions with a destination a human would not
/// argue about, asked of profiles built by the actual import pipeline, so a passing run means the
/// feature works rather than that the scoring agrees with itself. The remaining tests cover the
/// properties the corpus cannot express: that an explicit choice is never overridden, and that
/// routing cannot widen what a user is allowed to read.
/// </para>
/// <para>
/// A failure here is a behaviour change, not a broken assertion. The rationale on each case says
/// what a human expects; if a scoring change breaks one, the question is which of the two is
/// wrong.
/// </para>
/// </remarks>
public sealed class DatasetRouterTests
{
    private static readonly Guid UserId = Guid.Parse("0195a000-0000-7000-8000-00000000c0de");

    public static TheoryData<string> CorpusQuestions
    {
        get
        {
            var questions = new TheoryData<string>();

            foreach (var routingCase in RoutingCorpus.Cases)
            {
                questions.Add(routingCase.Question);
            }

            return questions;
        }
    }

    [Theory]
    [MemberData(nameof(CorpusQuestions))]
    public async Task RouteAsync_SendsEachCorpusQuestionWhereAHumanWould(string question)
    {
        var expected = RoutingCorpus.Cases.Single(c => c.Question == question);
        var (router, datasets) = await CorpusRouterAsync().ConfigureAwait(true);

        var route = await router.RouteAsync(question, [], ChatModePreference.Auto, UserId, CancellationToken.None);

        var chosen = NamesOf(route, datasets);

        Assert.True(
            expected.ExpectedDatasets.Order(StringComparer.Ordinal).SequenceEqual(chosen.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            $"""
             "{question}"
               expected: {Describe(expected.ExpectedDatasets)}
               actual:   {Describe(chosen)}
               because:  {expected.Rationale}
               scores:   {string.Join(", ", route.Candidates.Select(c => $"{c.DatasetName} {c.Score:F2}"))}
             """);
    }

    [Theory]
    [InlineData("What did I spend on groceries in May?", "Household expenses")]
    [InlineData("When do I get my deposit back?", "Flat lease")]
    [InlineData("Which month did I spend the most on utilities?", "Household expenses")]
    [InlineData("What is a mortgage?", null)]
    public async Task RouteAsync_IgnoresWordsForWhenThatNoFileUses(string question, string? expected)
    {
        // Three files that all talk about paying for things, none of which writes a month as a word.
        var datasets = await RoutingCorpusBuilder.BuildAsync(
            UserId,
            [
                ("Household expenses", "spending.csv", "Date,Category,Merchant,Amount\n2026-05-01,Groceries,Corner Market,6.77\n2026-05-23,Utilities,City Power,121.80\n"),
                ("Training log", "runs.csv", "Date,Session,Minutes\n2026-05-03,Long run,96\n"),
                ("Flat lease", "lease.md", "# Rent\n\nRent is paid on the first working day.\n\n# Deposit\n\nThe deposit is held in a protected scheme.\n"),
            ]).ConfigureAwait(true);
        var repository = Substitute.For<IDatasetRepository>();
        repository.ListAsync(UserId, Arg.Any<CancellationToken>()).Returns(datasets);

        var route = await RouterFor(repository).RouteAsync(question, [], ChatModePreference.Auto, UserId, CancellationToken.None);

        Assert.Equal(expected is null ? [] : [expected], NamesOf(route, datasets));
    }

    [Fact]
    public async Task RouteAsync_WhenNothingMatches_SaysSoRatherThanGuessing()
    {
        var (router, _) = await CorpusRouterAsync().ConfigureAwait(true);

        var route = await router.RouteAsync(
            "What is a mortgage?",
            [],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.Equal(DatasetRouteReason.NoRelevantDataset, route.Reason);
        Assert.False(route.HasScope);

        // The rejected datasets are still reported, so the user can see the guess was considered
        // and correct it, rather than concluding their files were ignored.
        Assert.Equal(RoutingCorpus.Files.Count, route.Candidates.Count);
        Assert.All(route.Candidates, candidate => Assert.False(candidate.Selected));
    }

    [Fact]
    public async Task RouteAsync_ExplainsItselfWithTheWordsTheUserTyped()
    {
        var (router, _) = await CorpusRouterAsync().ConfigureAwait(true);

        var route = await router.RouteAsync(
            "How much was the January electricity bill?",
            [],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        var expenses = route.Candidates.Single(c => c.DatasetName == RoutingCorpus.ExpensesName);

        Assert.True(expenses.Selected);
        Assert.Contains("electricity", expenses.MatchedTerms, StringComparer.Ordinal);
    }

    [Fact]
    public async Task RouteAsync_BridgesAVocabularyGapWithoutANetworkCall()
    {
        // The case the whole feature turns on: nothing in the file says "energy". An offline
        // lexical embedder cannot close that gap on its own, so if this passes, the local
        // expansion is doing its job.
        var (router, datasets) = await CorpusRouterAsync().ConfigureAwait(true);

        var route = await router.RouteAsync(
            "What are my energy costs?",
            [],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.Equal([RoutingCorpus.ExpensesName], NamesOf(route, datasets));
    }

    [Fact]
    public async Task RouteAsync_WithDatasetsChosenByHand_DoesNotSecondGuessThem()
    {
        var datasets = await RoutingCorpusBuilder.BuildAsync(UserId).ConfigureAwait(true);
        var books = datasets.Single(d => d.Name == RoutingCorpus.BooksName);

        var repository = Substitute.For<IDatasetRepository>();
        repository
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), UserId, Arg.Any<CancellationToken>())
            .Returns([books]);

        var router = RouterFor(repository);

        // A question that scores nothing against the reading log. The user's choice still stands:
        // an explicit selection that silently does something else is worse than a wrong answer.
        var route = await router.RouteAsync(
            "How much was the electricity bill?",
            [books.Id],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.Equal(DatasetRouteReason.UserSelected, route.Reason);
        Assert.Equal([books.Id], route.DatasetIds);
        await repository.DidNotReceive().ListAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RouteAsync_ForAnotherUsersDatasetId_ProducesNoScope()
    {
        var repository = Substitute.For<IDatasetRepository>();

        // The repository is the gate: asked on this user's behalf, it confirms none of the
        // requested ids are theirs. Routing must not manufacture a scope from the request.
        repository
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), UserId, Arg.Any<CancellationToken>())
            .Returns([]);

        var router = RouterFor(repository);

        var route = await router.RouteAsync(
            "How much was the electricity bill?",
            [Guid.CreateVersion7()],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.False(route.HasScope);
        Assert.Equal(DatasetRouteReason.NoDatasetsAvailable, route.Reason);
    }

    [Fact]
    public async Task RouteAsync_InGeneralMode_SearchesNothingEvenWhenAFileWouldHaveMatched()
    {
        var repository = Substitute.For<IDatasetRepository>();
        var router = RouterFor(repository);

        var route = await router.RouteAsync(
            "How much was the January electricity bill?",
            [],
            ChatModePreference.General,
            UserId,
            CancellationToken.None);

        Assert.False(route.HasScope);
        Assert.Equal(DatasetRouteReason.GeneralRequested, route.Reason);

        // Not merely unused - never even looked at.
        await repository.DidNotReceive().ListAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RouteAsync_InDatasetModeWithNoMatch_StillSearchesTheBestCandidate()
    {
        var (router, _) = await CorpusRouterAsync().ConfigureAwait(true);

        // "Search my data" is an instruction about what to do, not a question about whether the
        // data is relevant. Refusing here would leave the user no way to insist.
        var route = await router.RouteAsync(
            "What is a mortgage?",
            [],
            ChatModePreference.Dataset,
            UserId,
            CancellationToken.None);

        Assert.True(route.HasScope);
        Assert.Equal(DatasetRouteReason.Matched, route.Reason);
    }

    [Fact]
    public async Task RouteAsync_NeverExceedsTheDatasetCap()
    {
        var datasets = await RoutingCorpusBuilder.BuildAsync(UserId).ConfigureAwait(true);
        var repository = ListingRepository(datasets);
        var router = RouterFor(repository, options => options.MaxDatasets = 1);

        // A question that legitimately spans two datasets, asked when only one may be searched.
        var route = await router.RouteAsync(
            "How much is my deposit and how much do I spend on transport?",
            [],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.Single(route.DatasetIds);
    }

    [Fact]
    public async Task RouteAsync_IgnoresDatasetsWithNoProfile()
    {
        var datasets = await RoutingCorpusBuilder.BuildAsync(UserId).ConfigureAwait(true);
        var expenses = datasets.Single(d => d.Name == RoutingCorpus.ExpensesName);

        // A dataset imported before profiles existed. It is still searchable if the user picks it;
        // it just cannot be picked automatically, because there is nothing to match against.
        expenses.SetProfile(DatasetProfile.Empty, DateTimeOffset.UtcNow);

        var router = RouterFor(ListingRepository(datasets));

        var route = await router.RouteAsync(
            "How much was the January electricity bill?",
            [],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.DoesNotContain(route.Candidates, candidate => candidate.DatasetId == expenses.Id);
    }

    [Fact]
    public async Task RouteAsync_OrdersTheScopeBestMatchFirst()
    {
        var (router, datasets) = await CorpusRouterAsync().ConfigureAwait(true);

        var route = await router.RouteAsync(
            "How much is my deposit and how much do I spend on transport?",
            [],
            ChatModePreference.Auto,
            UserId,
            CancellationToken.None);

        Assert.Equal(2, route.DatasetIds.Count);

        var scores = route.Candidates.Select(candidate => candidate.Score).ToList();
        Assert.Equal(scores.OrderByDescending(score => score), scores);

        // Both are in scope, so the order is a presentation detail - but the names must be right.
        Assert.Contains(RoutingCorpus.LeaseName, NamesOf(route, datasets), StringComparer.Ordinal);
        Assert.Contains(RoutingCorpus.ExpensesName, NamesOf(route, datasets), StringComparer.Ordinal);
    }

    private static async Task<(IDatasetRouter Router, IReadOnlyList<Dataset> Datasets)> CorpusRouterAsync()
    {
        var datasets = await RoutingCorpusBuilder.BuildAsync(UserId).ConfigureAwait(false);

        return (RouterFor(ListingRepository(datasets)), datasets);
    }

    private static IDatasetRepository ListingRepository(IReadOnlyList<Dataset> datasets)
    {
        var repository = Substitute.For<IDatasetRepository>();
        repository.ListAsync(UserId, Arg.Any<CancellationToken>()).Returns(datasets);

        return repository;
    }

    private static DatasetRouter RouterFor(
        IDatasetRepository repository,
        Action<Application.Configuration.RoutingOptions>? configure = null) =>
        new DatasetRouter(
            repository,
            new LocalHashingEmbeddingGenerator(),
            TestOptions.Routing(configure),
            NullLogger<DatasetRouter>.Instance);

    private static IReadOnlyList<string> NamesOf(DatasetRoute route, IReadOnlyList<Dataset> datasets) =>
        [.. route.DatasetIds.Select(id => datasets.Single(dataset => dataset.Id == id).Name)];

    private static string Describe(IReadOnlyList<string> names) =>
        names.Count == 0 ? "(no dataset)" : string.Join(", ", names);
}
