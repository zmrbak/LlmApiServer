using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicImageSource
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "base64";

    [JsonPropertyName("media_type")]
    public string MediaType { get; set; } = "";

    [JsonPropertyName("data")]
    public string Data { get; set; } = "";
}
