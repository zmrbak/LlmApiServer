using System.Text.Json.Serialization;

namespace LlmApiServer.Models;

public class AnthropicContentBlock
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "text";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";

    /// <summary>
    /// 图片类型时的数据源（Anthropic image content block）
    /// </summary>
    [JsonPropertyName("source")]
    public AnthropicImageSource? Source { get; set; }
}
