using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class OpenAIMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("content")]
    public object? Content { get; set; }
}
