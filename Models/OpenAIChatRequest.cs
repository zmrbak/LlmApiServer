using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class OpenAIChatRequest
{
    [JsonPropertyName("model")]
    public string? Model { get; set; }

    [JsonPropertyName("messages")]
    public List<OpenAIMessage> Messages { get; set; } = new();

    [JsonPropertyName("stream")]
    public bool? Stream { get; set; }
}
