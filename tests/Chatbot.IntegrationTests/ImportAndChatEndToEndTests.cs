using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Chatbot.IntegrationTests;

/// <summary>
/// The full journey: import a file, wait for it to be indexed, ask a question, get an answer with
/// citations that point at real rows.
/// </summary>
/// <remarks>
/// These run with no AI provider configured and no network access, which is the point: the
/// offline path is not a degraded mode to be tested last, it is the path that must always work.
/// </remarks>
[Collection(ApiSuite.Name)]
public sealed class ImportAndChatEndToEndTests
{
    private readonly ApiFixture _fixture;

    public ImportAndChatEndToEndTests(ApiFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ImportingACsvThenAskingAboutIt_AnswersFromTheRowsAndCitesThem()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("importer");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(
            user,
            "expenses.csv",
            ExpensesCsv);

        var answer = await DatasetIsolationEndToEndTests.AskAsync(
            user,
            "How much was the January electricity bill?",
            datasetId);

        // Offline throughout, and reported as such rather than presented as a normal online answer.
        Assert.Equal("Offline", answer.Mode);
        Assert.False(answer.IsOnline);
        Assert.Equal("ImportedData", answer.Origin);

        // The citation names the row the value is actually on. Row 2 is the electricity bill:
        // rows are numbered from 1 excluding the header.
        var citation = Assert.Single(answer.Citations, c => c.Excerpt.Contains("City Power", StringComparison.Ordinal));
        Assert.Equal("expenses.csv", citation.SourceFile);
        Assert.Equal(2, citation.RowNumber);
        Assert.Equal("expenses.csv - Row 2", citation.Display);
        Assert.Contains("143.55", citation.Excerpt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AskingForATotal_AddsUpEveryMatchingRowAndCitesEachOne()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("adder");

        // More matching rows than search ever returns, so a figure built from search results alone
        // would come out short.
        var csv = new StringBuilder("Date,Category,Amount\n");
        for (var day = 1; day <= 28; day++)
        {
            csv.Append(System.Globalization.CultureInfo.InvariantCulture, $"2026-02-{day:D2},Groceries,10.25\n");
        }

        csv.Append("2026-02-28,Transport,99.00\n");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "february.csv", csv.ToString());
        var answer = await DatasetIsolationEndToEndTests.AskAsync(user, "What did I spend on groceries?", datasetId);

        Assert.StartsWith("Total Amount: 287.00 from 28 rows", answer.Content, StringComparison.Ordinal);
        Assert.Equal("ImportedData", answer.Origin);
        Assert.NotEmpty(answer.Citations);
        Assert.All(answer.Citations, citation => Assert.Contains("Groceries", citation.Excerpt, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFollowUpQuestion_GoesToTheSameFileAndKeepsWhatWasAsked()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("follower");

        // Two files, and nothing ticked: each question has to find its own way to the right one.
        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "spending.csv", ThreeMonthsCsv);
        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "books.csv", "Title,Author,Rating\nPiranesi,Susanna Clarke,5\nThe Overstory,Richard Powers,4\n");
        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "lease.md", "# Tenancy agreement\n\nRent is 950 a month, paid on the first of each month. Spend on repairs is the landlord's.\n");

        var first = await AskInAsync(user, "What did I spend on groceries in January?", conversationId: null);

        Assert.StartsWith("Total Amount: 84.21 from 1 row", first.Content, StringComparison.Ordinal);
        Assert.Contains("And the average?", first.Suggestions);

        // "And in February?" names neither a file nor groceries.
        var second = await AskInAsync(user, "And in February?", first.ConversationId);

        Assert.StartsWith("Total Amount: 22.75 from 1 row", second.Content, StringComparison.Ordinal);
        Assert.Equal("ImportedData", second.Origin);
        Assert.Equal("Matched", first.Routing?.Reason);
        Assert.Equal("Continued", second.Routing?.Reason);

        var third = await AskInAsync(user, "What about transport?", first.ConversationId);

        Assert.StartsWith("Total Amount: 2.90 from 1 row", third.Content, StringComparison.Ordinal);

        // Every suggestion offered is one the same conversation can then answer.
        var whole = await AskInAsync(user, "How much did I spend in total?", first.ConversationId);

        Assert.Equal(["And by month?", "And by category?", "And the average?"], whole.Suggestions);

        var byCategory = await AskInAsync(user, "And by category?", first.ConversationId);

        Assert.StartsWith("Total Amount by Category: 486.91 from 8 rows", byCategory.Content, StringComparison.Ordinal);
        Assert.Contains("- Groceries: 196.96 (3 rows)", byCategory.Content, StringComparison.Ordinal);

        // "By month" must not send it off to the tenancy agreement, which talks about rent per month.
        var byMonth = await AskInAsync(user, "And by month?", first.ConversationId);

        Assert.StartsWith("Total Amount by month: 486.91 from 8 rows", byMonth.Content, StringComparison.Ordinal);

        // Says how to count but not what, so it is still about spending.
        var compared = await AskInAsync(user, "Compare January and February", first.ConversationId);

        Assert.StartsWith("Total Amount, February against January: 234.71 lower (-80.4%)", compared.Content, StringComparison.Ordinal);
        Assert.Equal("Continued", compared.Routing?.Reason);

        // A whole new question is matched afresh, and can land on a different file.
        var books = await AskInAsync(user, "What is the average rating of my books?", first.ConversationId);

        Assert.StartsWith("Average Rating: 4.50 from 2 rows", books.Content, StringComparison.Ordinal);
        Assert.Equal("Matched", books.Routing?.Reason);
    }

    [Fact]
    public async Task ABreakdownAndAComparison_AreWorkedOutFromEveryRow()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("comparer");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "spending.csv", ThreeMonthsCsv);

        var most = await DatasetIsolationEndToEndTests.AskAsync(user, "What did I spend the most on?", datasetId);
        var compared = await DatasetIsolationEndToEndTests.AskAsync(user, "Compare January and February spending", datasetId);

        Assert.StartsWith("Highest total Amount by Category: Groceries (196.96 of 486.91) from 8 rows", most.Content, StringComparison.Ordinal);
        Assert.StartsWith("Total Amount, February against January: 234.71 lower (-80.4%)", compared.Content, StringComparison.Ordinal);
        Assert.Equal("local/calculator-v1", compared.ModelUsed);
        Assert.Empty(compared.Suggestions);
    }

    private static async Task<ChatAnswer> AskInAsync(AuthenticatedClient client, string question, Guid? conversationId)
    {
        using var response = await client.Client.PostAsJsonAsync(
            new Uri("/api/chat", UriKind.Relative),
            new { message = question, datasetIds = Array.Empty<Guid>(), mode = "Auto", conversationId });

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<ChatAnswer>()
            ?? throw new InvalidOperationException("The chat endpoint returned no body.");
    }

    [Fact]
    public async Task AskingInDifferentWordsFromTheFile_StillFindsTheRightRow()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("rephraser");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "expenses.csv", ExpensesCsv);
        var answer = await DatasetIsolationEndToEndTests.AskAsync(user, "Who supplies my energy?", datasetId);

        // Nothing in the file says "energy"; the electricity bill is still the answer.
        Assert.Contains("City Power", answer.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AConversationSurvivesAReloadWithItsCitationsIntact()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("historian");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "expenses.csv", ExpensesCsv);
        var answer = await DatasetIsolationEndToEndTests.AskAsync(user, "electricity bill", datasetId);

        var conversation = await user.Client.GetFromJsonAsync<ConversationDetail>(
            new Uri($"/api/conversations/{answer.ConversationId}", UriKind.Relative));

        Assert.NotNull(conversation);
        Assert.Equal(2, conversation.Messages.Count);

        var question = conversation.Messages[0];
        var reply = conversation.Messages[1];

        Assert.Equal("User", question.Role);
        Assert.Equal("Assistant", reply.Role);

        // Citations are persisted alongside the message, so reopening a thread shows exactly the
        // sources the answer was given with rather than a fresh, possibly different, search.
        Assert.NotEmpty(reply.Citations);
        Assert.Equal(answer.Citations.Count, reply.Citations.Count);
        Assert.Equal(datasetId, reply.Citations[0].DatasetId);
    }

    [Fact]
    public async Task AFollowUpQuestion_ContinuesTheSameConversation()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("follower");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "expenses.csv", ExpensesCsv);
        var first = await DatasetIsolationEndToEndTests.AskAsync(user, "electricity bill", datasetId);

        using var response = await user.Client.PostAsJsonAsync(
            new Uri("/api/chat", UriKind.Relative),
            new
            {
                message = "What did I spend on groceries?",
                datasetIds = new[] { datasetId },
                conversationId = first.ConversationId,
                mode = "Dataset",
            });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var conversation = await user.Client.GetFromJsonAsync<ConversationDetail>(
            new Uri($"/api/conversations/{first.ConversationId}", UriKind.Relative));

        Assert.NotNull(conversation);
        Assert.Equal(["User", "Assistant", "User", "Assistant"], conversation.Messages.Select(message => message.Role));
    }

    [Fact]
    public async Task AskingWithNoDatasetSelected_AnswersWithoutCitingAnything()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("general");

        // Imported data exists, but none was selected. It must not be searched anyway.
        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "expenses.csv", ExpensesCsv);

        var answer = await DatasetIsolationEndToEndTests.AskAsync(user, "What is a budget?", datasetId: null);

        Assert.Equal("GeneralKnowledge", answer.Origin);
        Assert.Empty(answer.Citations);
        Assert.DoesNotContain("City Power", answer.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingADatasetRemovesItFromRetrieval()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("deleter");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "expenses.csv", ExpensesCsv);

        var before = await DatasetIsolationEndToEndTests.AskAsync(user, "electricity bill", datasetId);
        Assert.NotEmpty(before.Citations);

        using var delete = await user.Client.DeleteAsync(new Uri($"/api/datasets/{datasetId}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        // The chunks are gone from the database, not merely hidden from the list.
        var after = await DatasetIsolationEndToEndTests.AskAsync(user, "electricity bill", datasetId);
        Assert.Empty(after.Citations);
    }

    [Fact]
    public async Task UploadingTheSameFileTwice_IsRejectedAsADuplicate()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("duplicator");

        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "expenses.csv", ExpensesCsv);

        using var second = await UploadAsync(user, "expenses-copy.csv", ExpensesCsv, "text/csv");

        // Detected by content hash, so renaming the file does not get around it.
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Theory]
    [InlineData("payload.exe", "harmless text", "application/octet-stream", HttpStatusCode.BadRequest)]
    [InlineData("renamed.csv", "ELF binary", "text/csv", HttpStatusCode.BadRequest)]
    [InlineData("report.pdf", "not actually a pdf", "application/pdf", HttpStatusCode.BadRequest)]
    public async Task AnUnsafeUploadIsRejectedWithASafeMessage(
        string fileName,
        string content,
        string contentType,
        HttpStatusCode expected)
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("uploader");

        using var response = await UploadAsync(user, fileName, content, contentType);

        Assert.Equal(expected, response.StatusCode);

        var error = await response.Content.ReadFromJsonAsync<ApiError>();
        Assert.NotNull(error);

        // The message explains the rejection without leaking a path, a stack trace or the
        // content itself.
        Assert.NotEmpty(error.Message);
        Assert.DoesNotContain("Exception", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("/", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APathTraversalFileNameIsStrippedToItsLeafName()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("traverser");

        var datasetId = await DatasetIsolationEndToEndTests.UploadAndWaitAsync(
            user,
            "../../../../etc/passwd.csv",
            "Name,Value\nalice,1\n");

        var dataset = await user.Client.GetFromJsonAsync<DatasetDetail>(
            new Uri($"/api/datasets/{datasetId}", UriKind.Relative));

        Assert.NotNull(dataset);
        Assert.Equal("passwd.csv", dataset.OriginalFileName);
        Assert.DoesNotContain("..", dataset.OriginalFileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheHealthEndpointIsAnonymousAndReportsTheDatabase()
    {
        using var anonymous = _fixture.CreateClient();

        var health = await anonymous.GetFromJsonAsync<HealthPayload>(
            new Uri("/api/system/health", UriKind.Relative));

        Assert.NotNull(health);
        Assert.Equal("healthy", health.Status);
        Assert.True(health.Database);

        // No connection is configured in this suite, and that is not a health problem.
        Assert.False(health.IsOnline);
    }

    [Fact]
    public async Task TheStatusEndpointExposesLimitsButNothingSensitive()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("inspector");

        using var response = await user.Client.GetAsync(new Uri("/api/system/status", UriKind.Relative));
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync();

        Assert.Contains("supportedFileExtensions", body, StringComparison.Ordinal);
        Assert.Contains("maxUploadSizeInBytes", body, StringComparison.Ordinal);

        // Nothing about how the server talks to a provider or a database may appear here.
        Assert.DoesNotContain("apiKey", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signingKey", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("connectionString", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("baseUrl", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SigningInWithTheWrongPasswordSaysNothingAboutWhetherTheAccountExists()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("careful");
        using var anonymous = _fixture.CreateClient();

        using var wrongPassword = await anonymous.PostAsJsonAsync(
            new Uri("/api/auth/login", UriKind.Relative),
            new { email = user.Email, password = "definitely-not-the-password" });

        using var unknownAccount = await anonymous.PostAsJsonAsync(
            new Uri("/api/auth/login", UriKind.Relative),
            new { email = "nobody-at-all@example.test", password = "definitely-not-the-password" });

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownAccount.StatusCode);

        var first = await wrongPassword.Content.ReadFromJsonAsync<ApiError>();
        var second = await unknownAccount.Content.ReadFromJsonAsync<ApiError>();

        Assert.NotNull(first);
        Assert.NotNull(second);

        // Identical code and message: neither response reveals which addresses have accounts.
        Assert.Equal(first.Code, second.Code);
        Assert.Equal(first.Message, second.Message);
    }

    [Fact]
    public async Task AnUnhandledRouteReturnsTheStandardErrorShapeWithoutAStackTrace()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("prober");

        using var response = await user.Client.GetAsync(
            new Uri($"/api/datasets/{Guid.CreateVersion7()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Chatbot.Infrastructure", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Npgsql", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AQuestionThatNamesNothingInTheFile_StillFindsTheFileByWhatItHolds()
    {
        using var user = await _fixture.CreateAuthenticatedClientAsync("payer");

        // Two files, and nobody ticks either. "Was I charged twice?" has no word in common with any
        // row, so the file is found by its columns: who was paid, and how much.
        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "runs.csv", "Date,Session,Distance km\n2026-01-03,Run,8.2\n2026-01-09,Run,10.1\n");
        await DatasetIsolationEndToEndTests.UploadAndWaitAsync(user, "spending.csv", PaymentsCsv);

        var twice = await AskLeavingTheChoiceToTheAppAsync(user, "Was I charged twice?");
        var monthly = await AskLeavingTheChoiceToTheAppAsync(user, "What are my subscriptions?");

        Assert.StartsWith("Charged twice: 27.43 charged again from 2 rows", twice.Content, StringComparison.Ordinal);
        Assert.Equal([6, 7], twice.Citations.Select(citation => citation.RowNumber));
        Assert.All(twice.Citations, citation => Assert.Equal("spending.csv", citation.SourceFile));
        Assert.Equal("ImportedData", twice.Origin);
        Assert.Equal(["What do I pay every month?"], twice.Suggestions);
        Assert.StartsWith("Paid every month: 1 found, 9.99 a month from 4 rows", monthly.Content, StringComparison.Ordinal);
        Assert.Contains("- StreamBox: 9.99 (4 rows)", monthly.Content, StringComparison.Ordinal);
        Assert.Equal(["Was I charged twice?"], monthly.Suggestions);
    }

    /// <summary>Asks with no file ticked and no mode chosen, which is how the page asks by default.</summary>
    private static async Task<ChatAnswer> AskLeavingTheChoiceToTheAppAsync(AuthenticatedClient user, string question)
    {
        using var response = await user.Client.PostAsJsonAsync(
            new Uri("/api/chat", UriKind.Relative),
            new { message = question, datasetIds = Array.Empty<Guid>(), mode = "Auto" });

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<ChatAnswer>()
            ?? throw new InvalidOperationException("The chat endpoint returned no body.");
    }

    private const string PaymentsCsv = """
        Date,Category,Merchant,Amount
        2026-01-03,Subscriptions,StreamBox,9.99
        2026-02-03,Subscriptions,StreamBox,9.99
        2026-03-03,Subscriptions,StreamBox,9.99
        2026-03-20,Groceries,Corner Market,12.80
        2026-04-03,Subscriptions,StreamBox,9.99
        2026-04-11,Eating out,Olive & Thyme,27.43
        2026-04-11,Eating out,Olive & Thyme,27.43
        """;

    private static async Task<HttpResponseMessage> UploadAsync(
        AuthenticatedClient user,
        string fileName,
        string content,
        string contentType)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);

        return await user.Client.PostAsync(new Uri("/api/datasets", UriKind.Relative), form);
    }

    /// <summary>January 291.76, February 57.05, March 138.10: 486.91 in all.</summary>
    private const string ThreeMonthsCsv = """
        Date,Category,Merchant,Amount,Notes
        2026-01-04,Groceries,Whole Foods,84.21,Weekly shop
        2026-01-11,Utilities,City Power,143.55,Electricity
        2026-01-30,Transport,Northern Rail,64.00,Return ticket
        2026-02-03,Groceries,Corner Market,22.75,Milk and bread
        2026-02-14,Dining,Blue Fig Cafe,31.40,Lunch
        2026-02-20,Transport,Transit Authority,2.90,Subway fare
        2026-03-02,Groceries,Whole Foods,90.00,Weekly shop
        2026-03-09,Utilities,City Water,48.10,Water bill
        """;

    private const string ExpensesCsv = """
        Date,Category,Merchant,Amount,Notes
        2026-01-04,Groceries,Whole Foods,84.21,Weekly shop
        2026-01-11,Utilities,City Power,143.55,January electricity bill
        2026-01-19,Groceries,Corner Market,22.75,Milk and bread
        2026-01-28,Utilities,City Water,48.10,January water bill
        """;
}

internal sealed record ConversationDetail(Guid Id, string Title, IReadOnlyList<ConversationMessage> Messages);

internal sealed record ConversationMessage(
    Guid Id,
    string Role,
    string Content,
    string? Mode,
    string? Origin,
    IReadOnlyList<ChatCitation> Citations);

internal sealed record DatasetDetail(
    Guid Id,
    string Name,
    string OriginalFileName,
    string ProcessingStatus,
    int ChunkCount);

internal sealed record HealthPayload(string Status, bool Database, bool IsOnline);

internal sealed record ApiError(string Code, string Message, string TraceId);
