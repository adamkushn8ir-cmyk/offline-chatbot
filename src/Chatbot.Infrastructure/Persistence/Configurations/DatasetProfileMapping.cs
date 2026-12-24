using System.Text.Json;
using System.Text.Json.Serialization;
using Chatbot.Domain.Datasets;

namespace Chatbot.Infrastructure.Persistence.Configurations;

/// <summary>
/// Translates a <see cref="DatasetProfile"/> to and from the JSON stored in its column.
/// </summary>
/// <remarks>
/// <para>
/// The persisted shape is defined here rather than by serialising the domain type directly. That
/// costs a little mapping code and buys two things: the domain stays free of serialisation
/// attributes and constructor concessions, and the stored format becomes an explicit schema that
/// can be evolved deliberately instead of changing under us whenever a property is renamed.
/// </para>
/// <para>
/// The profile is a derived artefact - it is rebuilt whenever a dataset is re-imported - so a
/// document that cannot be read is discarded rather than treated as data loss. A dataset with no
/// readable profile is still fully searchable; it simply stops being a candidate for automatic
/// routing until it is imported again.
/// </para>
/// </remarks>
internal static class DatasetProfileMapping
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(DatasetProfile? profile)
    {
        if (profile is null || profile.IsEmpty)
        {
            return "{}";
        }

        var document = new ProfileDocument
        {
            Version = ProfileDocument.CurrentVersion,
            Terms = [.. profile.Terms.Select(term => new TermDocument { Text = term.Text, Frequency = term.Frequency })],
            FieldNames = [.. profile.FieldNames],
            SectionTitles = [.. profile.SectionTitles],
            Centroid = profile.Centroid,
            EmbeddingModel = profile.EmbeddingModel,
            SampledChunkCount = profile.SampledChunkCount,
            BuiltAt = profile.BuiltAt,
        };

        return JsonSerializer.Serialize(document, SerializerOptions);
    }

    public static DatasetProfile Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
        {
            return DatasetProfile.Empty;
        }

        try
        {
            var document = JsonSerializer.Deserialize<ProfileDocument>(json, SerializerOptions);

            if (document is null || document.Version != ProfileDocument.CurrentVersion)
            {
                // A profile written by an older build may have meant something different by the
                // same field names. Rebuilding it is cheap and correct; guessing is neither.
                return DatasetProfile.Empty;
            }

            return DatasetProfile.Create(
                [.. document.Terms.Select(term => new ProfileTerm(term.Text, term.Frequency))],
                document.FieldNames,
                document.SectionTitles,
                document.Centroid,
                document.EmbeddingModel,
                document.SampledChunkCount,
                document.BuiltAt);
        }
        catch (JsonException)
        {
            return DatasetProfile.Empty;
        }
    }

    /// <summary>The stored shape. Changing it means incrementing <see cref="CurrentVersion"/>.</summary>
    private sealed class ProfileDocument
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; }

        public List<TermDocument> Terms { get; set; } = [];

        public List<string> FieldNames { get; set; } = [];

        public List<string> SectionTitles { get; set; } = [];

        public float[]? Centroid { get; set; }

        public string? EmbeddingModel { get; set; }

        public int SampledChunkCount { get; set; }

        public DateTimeOffset BuiltAt { get; set; }
    }

    private sealed class TermDocument
    {
        public string Text { get; set; } = string.Empty;

        public double Frequency { get; set; }
    }
}
