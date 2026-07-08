using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicMessagesRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = "claude-3-opus-20240229";

    [JsonPropertyName("messages")]
    public List<AnthropicMessage> Messages { get; set; } = new();

    [JsonPropertyName("max_tokens")]
    public int MaxTokens { get; set; } = 1024;

    [JsonPropertyName("stream")]
    public bool Stream { get; set; } = false;

    /// <summary>
    /// Anthropic API 支持两种 system 格式：
    ///   - 字符串（旧版）: "system": "you are a helpful assistant"
    ///   - 内容块数组（新版）: "system": [{"type":"text","text":"you are..."}]
    /// Claude Code 使用数组格式，所以用 JsonElement 兼容两者。
    /// </summary>
    [JsonPropertyName("system")]
    public JsonElement? SystemPrompt { get; set; }

    [JsonPropertyName("temperature")]
    public double? Temperature { get; set; }

    [JsonPropertyName("stop_sequences")]
    public List<string>? StopSequences { get; set; }

    [JsonPropertyName("metadata")]
    public Dictionary<string, object>? Metadata { get; set; }
}
