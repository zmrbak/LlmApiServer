using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicErrorResponse
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "error";

    [JsonPropertyName("error")]
    public AnthropicErrorDetail Error { get; set; } = new();
}
