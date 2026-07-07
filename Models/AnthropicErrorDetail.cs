using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicErrorDetail
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "invalid_request_error";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}
