using System.ComponentModel.DataAnnotations;

namespace Chatbot.Application.Configuration;

public sealed class ChatOptions
{
    public const string SectionName = "Chat";

    /// <summary>Prior turns replayed to the model. Bounded so a long thread cannot grow the prompt without limit.</summary>
    [Range(0, 100)]
    public int HistoryTurnLimit { get; set; } = 12;

    [Range(64, 8192)]
    public int MaxOutputTokens { get; set; } = 1_024;

    /// <summary>Low by default: this assistant should stay close to the user's data.</summary>
    [Range(0.0, 2.0)]
    public double Temperature { get; set; } = 0.2;

    [Range(1, 8000)]
    public int MaxUserMessageLength { get; set; } = 8_000;
}
