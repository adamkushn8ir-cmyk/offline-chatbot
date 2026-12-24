using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Chatbot.IntegrationTests;

/// <summary>
/// Dataset isolation, asserted through HTTP against a real database.
/// </summary>
/// <remarks>
/// The unit tests prove the retrieval service refuses a foreign dataset id. These prove the whole
/// stack does - routing, authentication, the repository's SQL and the background worker included.
/// One of those layers could be correct in isolation and still leak once assembled.
/// </remarks>
[Collection(ApiSuite.Name)]
public sealed class DatasetIsolationEndToEndTests
{
    private readonly ApiFixture _fixture;

    public DatasetIsolationEndToEndTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AUserCannotSeeReadOrDeleteAnotherUsersDataset()
    {
        using var alice = await _fixture.CreateAuthenticatedClientAsync("alice");
        using var mallory = await _fixture.CreateAuthenticatedClientAsync("mallory");

        var datasetId = await UploadAndWaitAsync(alice, "alice-expenses.csv", SampleCsv);

        // Listing shows only her own, so the id is not discoverable in the first place.
        var malloryDatasets = await mallory.Client.GetFromJsonAsync<List<DatasetSummary>>(
            new Uri("/api/datasets", UriKind.Relative));

        Assert.NotNull(malloryDatasets);
        Assert.Empty(malloryDatasets);

        // Even holding the id, every route denies her. 404 rather than 403 throughout: telling
        // her the id exists would itself be a disclosure.
        await AssertNotFoundAsync(mallory.Client.GetAsync(Route($"/api/datasets/{datasetId}")));
        await AssertNotFoundAsync(mallory.Client.GetAsync(Route($"/api/datasets/{datasetId}/status")));
        await AssertNotFoundAsync(mallory.Client.DeleteAsync(Route($"/api/datasets/{datasetId}")));

        // And the dataset is still there afterwards - the delete attempt did not partially apply.
        using var aliceRead = await alice.Client.GetAsync(Route($"/api/datasets/{datasetId}"));
        Assert.Equal(HttpStatusCode.OK, aliceRead.StatusCode);
    }

    [Fact]
    public async Task AskingAboutAnotherUsersDatasetReturnsNoneOfItsContent()
    {
        using var alice = await _fixture.CreateAuthenticatedClientAsync("alice");
        using var mallory = await _fixture.CreateAuthenticatedClientAsync("mallory");

        var datasetId = await UploadAndWaitAsync(alice, "alice-expenses.csv", SampleCsv);

        // Alice's own question finds the row, which proves the data is genuinely there and
        // retrievable - without this the next assertion would pass for the wrong reason.
        var aliceAnswer = await AskAsync(alice, "How much was the January electricity bill?", datasetId);
        Assert.NotEmpty(aliceAnswer.Citations);
        Assert.Contains("143.55", aliceAnswer.Citations[0].Excerpt, StringComparison.Ordinal);

        var malloryAnswer = await AskAsync(mallory, "How much was the January electricity bill?", datasetId);

        Assert.Empty(malloryAnswer.Citations);
        Assert.DoesNotContain("143.55", malloryAnswer.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("City Power", malloryAnswer.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AUserCannotReadAnotherUsersConversation()
    {
        using var alice = await _fixture.CreateAuthenticatedClientAsync("alice");
        using var mallory = await _fixture.CreateAuthenticatedClientAsync("mallory");

        var answer = await AskAsync(alice, "What is a budget?", datasetId: null);

        await AssertNotFoundAsync(mallory.Client.GetAsync(Route($"/api/conversations/{answer.ConversationId}")));
        await AssertNotFoundAsync(mallory.Client.DeleteAsync(Route($"/api/conversations/{answer.ConversationId}")));

        var malloryConversations = await mallory.Client.GetFromJsonAsync<PagedConversations>(
            new Uri("/api/conversations", UriKind.Relative));

        Assert.NotNull(malloryConversations);
        Assert.Empty(malloryConversations.Items);
    }

    [Fact]
    public async Task EveryDataRouteRequiresAuthentication()
    {
        using var anonymous = _fixture.CreateClient();
        var someId = Guid.CreateVersion7();

        string[] routes =
        [
            "/api/datasets",
            $"/api/datasets/{someId}",
            $"/api/datasets/{someId}/status",
            "/api/conversations",
            $"/api/conversations/{someId}",
            "/api/system/status",
            "/api/auth/me",
        ];

        foreach (var route in routes)
        {
            using var response = await anonymous.GetAsync(Route(route));

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        using var chat = await anonymous.PostAsJsonAsync(
            Route("/api/chat"),
            new { message = "hello", datasetIds = Array.Empty<Guid>(), mode = "General" });

        Assert.Equal(HttpStatusCode.Unauthorized, chat.StatusCode);
    }

    private static async Task AssertNotFoundAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static Uri Route(string path) => new(path, UriKind.Relative);

    private const string SampleCsv = """
        Date,Category,Merchant,Amount,Notes
        2026-01-04,Groceries,Whole Foods,84.21,Weekly shop
        2026-01-11,Utilities,City Power,143.55,January electricity bill
        2026-01-19,Groceries,Corner Market,22.75,Milk and bread
        """;

    /// <summary>Uploads a file and waits for the background worker to finish importing it.</summary>
    internal static async Task<Guid> UploadAndWaitAsync(AuthenticatedClient client, string fileName, string content)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", fileName);

        using var upload = await client.Client.PostAsync(Route("/api/datasets"), form);
        Assert.Equal(HttpStatusCode.Accepted, upload.StatusCode);

        var accepted = await upload.Content.ReadFromJsonAsync<UploadAccepted>();
        Assert.NotNull(accepted);

        // Polling with a deadline rather than a fixed sleep: fast when the import is quick, and
        // it fails with a clear message instead of hanging if the worker never runs.
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);

        while (DateTimeOffset.UtcNow < deadline)
        {
            var status = await client.Client.GetFromJsonAsync<DatasetStatus>(
                Route($"/api/datasets/{accepted.DatasetId}/status"));

            Assert.NotNull(status);

            if (status.ProcessingStatus == "Ready")
            {
                Assert.True(status.IsQueryable);
                return accepted.DatasetId;
            }

            Assert.False(
                status.ProcessingStatus == "Failed",
                $"The import failed: {status.FailureReason}");

            await Task.Delay(200);
        }

        throw new TimeoutException("The dataset did not finish importing within 30 seconds.");
    }

    internal static async Task<ChatAnswer> AskAsync(AuthenticatedClient client, string question, Guid? datasetId)
    {
        using var response = await client.Client.PostAsJsonAsync(
            Route("/api/chat"),
            new
            {
                message = question,
                datasetIds = datasetId is { } id ? new[] { id } : [],
                mode = datasetId is null ? "General" : "Dataset",
            });

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<ChatAnswer>()
            ?? throw new InvalidOperationException("The chat endpoint returned no body.");
    }
}

internal sealed record UploadAccepted(Guid DatasetId, string Status, string Message);

internal sealed record DatasetStatus(
    Guid Id,
    string ProcessingStatus,
    int ChunkCount,
    string? FailureReason,
    bool IsQueryable);

internal sealed record DatasetSummary(Guid Id, string Name, string ProcessingStatus, bool IsQueryable);

internal sealed record ChatAnswer(
    Guid ConversationId,
    string Content,
    string ModelUsed,
    string Mode,
    string Origin,
    bool IsOnline,
    IReadOnlyList<ChatCitation> Citations)
{
    public IReadOnlyList<string> Suggestions { get; init; } = [];

    public ChatRouting? Routing { get; init; }
}

internal sealed record ChatRouting(string Reason);

internal sealed record ChatCitation(
    Guid DatasetId,
    string DatasetName,
    string SourceFile,
    int? PageNumber,
    int? RowNumber,
    string Excerpt,
    string Display);

internal sealed record PagedConversations(IReadOnlyList<ConversationSummary> Items, int Total);

internal sealed record ConversationSummary(Guid Id, string Title, int MessageCount);
