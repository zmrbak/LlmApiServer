using Microsoft.Extensions.AI;

namespace LlmApiServer;

/// <summary>
/// 自定义回复生成接口。
/// 实现这个接口，你就可以完全控制 AI 的回复内容。
/// </summary>
public interface ICustomReplyGenerator
{
    /// <summary>
    /// 流式生成回复，每个 chunk 立即返回给客户端。
    /// </summary>
    /// <param name="history">完整的对话历史（system / user / assistant）</param>
    /// <param name="apiToken">请求中的 API Token（Authorization 头去掉 Bearer 前缀），无 token 时为 null</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>流式回复文本块</returns>
    IAsyncEnumerable<string> GenerateReplyStreamAsync(
        IEnumerable<ChatMessage> history,
        string? apiToken,
        CancellationToken cancellationToken = default);
}
