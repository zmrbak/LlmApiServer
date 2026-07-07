using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicStreamDelta
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "text_delta";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    [JsonPropertyName("stop_reason")]
    public string? StopReason { get; set; }

    [JsonPropertyName("stop_sequence")]
    public string? StopSequence { get; set; }
}
