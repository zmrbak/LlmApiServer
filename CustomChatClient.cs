using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace LlmApiServer;

/// <summary>
/// 自定义 ChatClient，实现 Microsoft.Extensions.AI.IChatClient 接口。
/// 将请求转发给 ICustomReplyGenerator。
/// </summary>
public class CustomChatClient : IChatClient
{
    private readonly ICustomReplyGenerator _generator;
    private bool _disposed;

    public CustomChatClient(ICustomReplyGenerator generator)
    {
        _generator = generator;
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var msgList = messages.ToList();
        var lastUser = msgList.LastOrDefault(m => m.Role == ChatRole.User);
        var userText = lastUser?.Text ?? "";

        // 收集所有流式 chunk 拼接为完整回复
        var sb = new StringBuilder();
        await foreach (var chunk in _generator.GenerateReplyStreamAsync(msgList, apiToken: null, cancellationToken))
            sb.Append(chunk);
        var replyText = sb.ToString();

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, replyText))
        {
            ResponseId = $"chatcmpl-{Guid.NewGuid():N}"[..29],
            ModelId = options?.ModelId ?? "custom-model",
            Usage = new UsageDetails
            {
                InputTokenCount = EstimateTokenCount(userText),
                OutputTokenCount = EstimateTokenCount(replyText),
            }
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var msgList = messages.ToList();
        var lastUser = msgList.LastOrDefault(m => m.Role == ChatRole.User);
        var userText = lastUser?.Text ?? "";

        await foreach (var chunk in _generator.GenerateReplyStreamAsync(msgList, apiToken: null, cancellationToken))
        {
            yield return new ChatResponseUpdate
            {
                Role = ChatRole.Assistant,
                Contents = new List<AIContent> { new TextContent(chunk) }
            };
        }

        yield return new ChatResponseUpdate
        {
            Role = ChatRole.Assistant,
            Contents = new List<AIContent>
            {
                new UsageContent(new UsageDetails
                {
                    InputTokenCount = EstimateTokenCount(userText),
                    OutputTokenCount = 0,
                })
            }
        };
    }

    private static int EstimateTokenCount(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return Math.Max(1, (int)(text.Length * 0.75));
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;

        // 仅在正在释放且 _generator 实现 IDisposable 时调用 Dispose
        if (disposing && _generator is IDisposable disposableGenerator)
        {
            disposableGenerator.Dispose();
        }

        _disposed = true;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
}
