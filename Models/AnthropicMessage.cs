using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicMessage
{
    [JsonPropertyName("role")]
    public string Role { get; set; } = "user";

    [JsonPropertyName("content")]
    public JsonElement Content { get; set; } // string 或 ContentBlock[]
}
