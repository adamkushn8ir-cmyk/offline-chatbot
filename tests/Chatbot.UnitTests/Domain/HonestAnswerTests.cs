using Chatbot.Domain.Common;
using Chatbot.Domain.Conversations;
using Chatbot.Domain.Datasets;
using Chatbot.UnitTests.TestSupport;

namespace Chatbot.UnitTests.Domain;

/// <summary>
/// The domain rules that keep an answer honest.
/// </summary>
/// <remarks>
/// These are enforced in the entity rather than in a service, so no future caller can produce a
/// message that claims a source it does not have. A rule that lives in one service is a
/// convention; a rule that lives in the constructor is a guarantee.
/// </remarks>
public sealed class HonestAnswerTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 14, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void FromAssistant_ClaimingImportedDataWithoutCitations_IsDowngradedToGeneralKnowledge()
    {
        var message = Message.FromAssistant(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "The electricity bill was 143.55.",
            "test-model",
            ChatMode.Dataset,
            AnswerOrigin.ImportedData,
            citations: [],
            utcNow: Now);

        // Saying "from your data" with nothing to point at is exactly the failure mode the
        // specification forbids, so the entity refuses to record it.
        Assert.Equal(AnswerOrigin.GeneralKnowledge, message.Origin);
        Assert.Empty(message.Citations);
    }

    [Fact]
    public void FromAssistant_WithCitations_KeepsTheStatedOrigin()
    {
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

        var message = Message.FromAssistant(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "The electricity bill was 143.55.",
            "test-model",
            ChatMode.Dataset,
            AnswerOrigin.ImportedData,
            citations: [citation],
            utcNow: Now);

        Assert.Equal(AnswerOrigin.ImportedData, message.Origin);
        Assert.Single(message.Citations);
    }

    [Theory]
    [InlineData(12, null, null, "expenses.pdf - Page 12")]
    [InlineData(null, 143, null, "expenses.pdf - Row 143")]
    [InlineData(null, null, "Pricing", "expenses.pdf - Pricing")]
    [InlineData(null, null, null, "expenses.pdf")]
    public void ToDisplayString_NamesThePreciseLocationWhenThereIsOne(
        int? page,
        int? row,
        string? section,
        string expected)
    {
        var citation = new MessageCitation(
            Guid.CreateVersion7(),
            "Expenses",
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "expenses.pdf",
            page,
            row,
            section,
            Excerpt: "…");

        Assert.Equal(expected, citation.ToDisplayString());
    }

    [Fact]
    public void MarkReady_OnADatasetThatWasNeverProcessing_IsRejected()
    {
        var dataset = CreateDataset();

        // Going straight to Ready would advertise a dataset as queryable before anything was
        // indexed, and the first question against it would silently return nothing.
        Assert.Throws<DomainException>(() =>
            dataset.MarkReady(recordCount: 1, documentCount: 1, chunkCount: 1, utcNow: Now));
    }

    [Fact]
    public void AFailedDataset_IsNotQueryable()
    {
        var dataset = CreateDataset();
        dataset.MarkProcessing(Now);
        dataset.MarkFailed("The file could not be read.", Now);

        Assert.False(dataset.IsQueryable);
        Assert.Equal(DatasetProcessingStatus.Failed, dataset.ProcessingStatus);
        Assert.Equal("The file could not be read.", dataset.FailureReason);
    }

    [Fact]
    public void AReadyDatasetWithNoChunks_IsNotQueryable()
    {
        var dataset = CreateDataset();
        dataset.MarkProcessing(Now);
        dataset.MarkReady(recordCount: 0, documentCount: 0, chunkCount: 0, utcNow: Now);

        // "Ready" with nothing indexed would appear in the picker and answer nothing.
        Assert.False(dataset.IsQueryable);
    }

    [Fact]
    public void AReadyDatasetWithChunks_IsQueryable()
    {
        var dataset = CreateDataset();
        dataset.MarkProcessing(Now);
        dataset.MarkReady(recordCount: 7, documentCount: 1, chunkCount: 7, utcNow: Now);

        Assert.True(dataset.IsQueryable);
    }

    [Fact]
    public void User_Register_NormalisesTheEmailAddress()
    {
        var user = Chatbot.Domain.Users.User.Register(
            Guid.CreateVersion7(),
            "  Alice@Example.COM ",
            "Alice",
            "hash",
            Now);

        // Sign-in has to find the account regardless of how the address was typed, and the
        // unique index has to prevent a second account differing only in case.
        Assert.Equal("alice@example.com", user.Email);
    }

    private static Dataset CreateDataset() =>
        Dataset.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "Expenses",
            description: null,
            originalFileName: "expenses.csv",
            fileType: SourceFileType.Csv,
            fileSizeBytes: 512,
            contentHash: new string('a', 64),
            contentKind: DatasetContentKind.Records,
            utcNow: new FixedClock().UtcNow);
}
