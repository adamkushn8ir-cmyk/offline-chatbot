using System.Text;
using Chatbot.Domain.Datasets;
using Chatbot.Infrastructure.Import;
using Chatbot.Infrastructure.Import.Importers;
using Chatbot.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Chatbot.UnitTests.Import;

/// <summary>
/// The importers.
/// </summary>
/// <remarks>
/// The assertions concentrate on provenance and on the awkward inputs real files contain -
/// ragged rows, blank headers, nested objects - because those are what turn an import into a
/// wrong citation rather than a crash.
/// </remarks>
public sealed class ImporterTests
{
    [Fact]
    public async Task CsvImporter_NumbersDataRowsFromOneExcludingTheHeader()
    {
        var importer = new CsvImporter(TestOptions.Import());
        using var file = Text("Date,Amount\n2026-01-04,84.21\n2026-01-07,2.90\n");

        var result = await importer.ImportAsync(file, CancellationToken.None);

        Assert.Equal(DatasetContentKind.Records, result.ContentKind);

        var segments = Assert.Single(result.Documents).Segments;
        Assert.Equal(2, segments.Count);
        Assert.Equal(1, segments[0].RowNumber);
        Assert.Equal(2, segments[1].RowNumber);
    }

    [Fact]
    public async Task CsvImporter_RendersValuesNextToTheirColumnNames()
    {
        var importer = new CsvImporter(TestOptions.Import());
        using var file = Text("Merchant,Amount\nCity Power,143.55\n");

        var result = await importer.ImportAsync(file, CancellationToken.None);

        var segment = Assert.Single(Assert.Single(result.Documents).Segments);

        // "City Power" alone is much harder to retrieve than "Merchant: City Power".
        Assert.Contains("Merchant: City Power", segment.Text, StringComparison.Ordinal);
        Assert.Contains("Amount: 143.55", segment.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CsvImporter_GivesBlankHeadersAUsableName()
    {
        var importer = new CsvImporter(TestOptions.Import());
        using var file = Text("Name,,Amount\nAlice,extra,10\n");

        var result = await importer.ImportAsync(file, CancellationToken.None);

        var segment = Assert.Single(Assert.Single(result.Documents).Segments);
        Assert.Contains("Column 2: extra", segment.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CsvImporter_SkipsEmptyRowsAndSaysSo()
    {
        var importer = new CsvImporter(TestOptions.Import());
        using var file = Text("Name,Amount\nAlice,10\n,\nBob,20\n");

        var result = await importer.ImportAsync(file, CancellationToken.None);

        Assert.Equal(2, Assert.Single(result.Documents).Segments.Count);

        // A silent skip would leave the user wondering where a row went.
        Assert.Contains(result.Warnings, warning => warning.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CsvImporter_StopsAtTheRecordLimitAndReportsIt()
    {
        var importer = new CsvImporter(TestOptions.Import(options => options.MaxRecordsPerFile = 100));

        var builder = new StringBuilder("Index\n");
        for (var i = 0; i < 250; i++)
        {
            builder.Append(i).Append('\n');
        }

        using var file = Text(builder.ToString());
        var result = await importer.ImportAsync(file, CancellationToken.None);

        Assert.Equal(100, Assert.Single(result.Documents).Segments.Count);
        Assert.Contains(result.Warnings, warning => warning.Contains("rows were imported", StringComparison.Ordinal));
    }

    [Fact]
    public async Task JsonImporter_TurnsAnArrayOfObjectsIntoNumberedRecords()
    {
        var importer = new JsonImporter(TestOptions.Import());
        using var file = Text("""
            [
              { "merchant": "City Power", "amount": 143.55 },
              { "merchant": "Corner Market", "amount": 22.75 }
            ]
            """);

        var result = await importer.ImportAsync(file, CancellationToken.None);

        var segments = Assert.Single(result.Documents).Segments;
        Assert.Equal(2, segments.Count);
        Assert.Equal(1, segments[0].RowNumber);
        Assert.Contains("City Power", segments[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task JsonImporter_ReadsNewlineDelimitedJson()
    {
        var importer = new JsonImporter(TestOptions.Import());
        using var file = Text("{\"a\":1}\n{\"a\":2}\n{\"a\":3}\n");

        var result = await importer.ImportAsync(file, CancellationToken.None);

        Assert.Equal(3, Assert.Single(result.Documents).Segments.Count);
    }

    [Fact]
    public async Task JsonImporter_WithMalformedJson_FailsWithAMessageAUserCanActOn()
    {
        var importer = new JsonImporter(TestOptions.Import());
        using var file = Text("{ this is not json");

        var exception = await Assert.ThrowsAsync<Chatbot.Application.Datasets.DataProcessingException>(
            () => importer.ImportAsync(file, CancellationToken.None));

        // The message must describe the problem without echoing parser internals or the content.
        Assert.Contains("JSON", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlainTextImporter_SplitsOnParagraphsAndKeepsMarkdownHeadings()
    {
        var importer = new PlainTextImporter();
        using var file = Text("# Pricing\n\nRates are reviewed each quarter.\n\n# Staffing\n\nWe hire twice a year.\n");

        var result = await importer.ImportAsync(file, CancellationToken.None);

        var segments = Assert.Single(result.Documents).Segments;

        Assert.Contains(segments, segment => segment.SectionTitle == "Pricing");
        Assert.Contains(segments, segment => segment.SectionTitle == "Staffing");
    }

    [Fact]
    public void ImporterRegistry_ResolvesEachSupportedExtensionAndNothingElse()
    {
        var registry = new ImporterRegistry(
        [
            new CsvImporter(TestOptions.Import()),
            new JsonImporter(TestOptions.Import()),
            new PlainTextImporter(),
        ]);

        Assert.NotNull(registry.Resolve(".csv"));
        Assert.NotNull(registry.Resolve(".json"));
        Assert.NotNull(registry.Resolve(".txt"));
        Assert.Null(registry.Resolve(".exe"));
        Assert.Null(registry.Resolve(".pdf"));

        Assert.Contains(".csv", registry.SupportedExtensions);
        Assert.DoesNotContain(".exe", registry.SupportedExtensions);
    }

    [Fact]
    public void ImporterRegistry_ResolutionIsCaseInsensitive()
    {
        var registry = new ImporterRegistry([new CsvImporter(TestOptions.Import())]);

        Assert.NotNull(registry.Resolve(".CSV"));
    }

    [Fact]
    public async Task LocalUploadStagingStore_NamesFilesFromTheDatasetIdNotTheUpload()
    {
        var root = Path.Combine(Path.GetTempPath(), $"chatbot-staging-{Guid.CreateVersion7():N}");

        try
        {
            var store = new LocalUploadStagingStore(
                TestOptions.Import(options => options.StagingDirectory = root),
                NullLogger<LocalUploadStagingStore>.Instance);

            var datasetId = Guid.CreateVersion7();
            using var content = Text("Name,Amount\nAlice,10\n");

            await store.StoreAsync(datasetId, content, CancellationToken.None);

            // Every staged file is named from a server-generated id. A client-supplied name never
            // reaches a path, so there is nothing for a traversal sequence to act on.
            var staged = Directory.GetFiles(root);
            var only = Assert.Single(staged);
            Assert.Equal($"{datasetId:N}.bin", Path.GetFileName(only));

            var read = await store.OpenAsync(datasetId, CancellationToken.None);
            Assert.NotNull(read);

            await using (read)
            {
                using var reader = new StreamReader(read);
                Assert.Contains("Alice", await reader.ReadToEndAsync(), StringComparison.Ordinal);
            }

            await store.DeleteAsync(datasetId, CancellationToken.None);
            Assert.Empty(Directory.GetFiles(root));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static MemoryStream Text(string content) => new(Encoding.UTF8.GetBytes(content));
}
