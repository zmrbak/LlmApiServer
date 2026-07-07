using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicStreamUsage
{
    [JsonPropertyName("input_tokens")]
    public int? InputTokens { get; set; }

    [JsonPropertyName("output_tokens")]
    public int? OutputTokens { get; set; }
}
