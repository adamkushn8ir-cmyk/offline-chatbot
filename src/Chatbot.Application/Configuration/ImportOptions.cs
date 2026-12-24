using System.ComponentModel.DataAnnotations;

namespace Chatbot.Application.Configuration;

public sealed class ImportOptions
{
    public const string SectionName = "Import";

    /// <summary>
    /// Hard ceiling on an uploaded file. Enforced by the validator, by the request body limit
    /// and by the multipart form options, so the limit holds even if one layer is bypassed.
    /// </summary>
    [Range(1024, 1024L * 1024 * 512)]
    public long MaxFileSizeInBytes { get; set; } = 25L * 1024 * 1024;

    /// <summary>Directory for staged uploads awaiting background processing.</summary>
    [Required]
    public string StagingDirectory { get; set; } = "./storage/staging";

    /// <summary>Cap on chunks per dataset, so one pathological file cannot exhaust the database.</summary>
    [Range(100, 5_000_000)]
    public int MaxChunksPerDataset { get; set; } = 200_000;

    /// <summary>Rows read from a tabular file before the importer gives up.</summary>
    [Range(100, 10_000_000)]
    public int MaxRecordsPerFile { get; set; } = 1_000_000;
}
