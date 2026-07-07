using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace LlmApiServer;

/// <summary>
/// 默认的回复生成器 —— 将请求转发到 CDUT AI 服务器处理。
/// </summary>
public class DefaultReplyGenerator : ICustomReplyGenerator
{
    private readonly IHttpClientFactory _httpClientFactory;

    // CDUT AI 服务器配置（可通过 appsettings.json 覆盖）
    private const string DefaultBaseUrl = "https://ai.cdut.edu.cn";
    private const string DefaultClientCode = "jwdwvlht";
    private const string DefaultCorpId = "483";
    private const string DefaultProjectId = "136000716";

    public DefaultReplyGenerator(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async IAsyncEnumerable<string> GenerateReplyStreamAsync(
        IEnumerable<ChatMessage> history,
        string? apiToken,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(apiToken))
        {
            yield return "未提供 API Token，无法处理请求。";
            yield break;
        }

        var msgList = history.ToList();
        var lastUser = msgList.LastOrDefault(m => m.Role == ChatRole.User);
        if (lastUser == null)
        {
            yield return "你好，请问有什么可以帮你的？";
            yield break;
        }

        // 1. 构建完整对话历史文本（XML 标签包裹，避免内容与格式歧义）
        var transcript = new StringBuilder();
        transcript.AppendLine("<conversation_history>");

        foreach (var msg in msgList)
        {
            var role = msg.Role.Value switch
            {
                "system" => "system",
                "user" => "user",
                "assistant" => "assistant",
                _ => msg.Role.Value
            };

            var text = new StringBuilder();
            foreach (var c in msg.Contents)
            {
                switch (c)
                {
                    case TextContent txt:
                        text.Append(txt.Text);
                        break;
                    case UriContent uri:
                        if (uri.Uri != null)
                            text.Append($" [链接: {uri.Uri}]");
                        break;
                }
            }

            if (text.Length > 0)
            {
                // XML 转义：防止消息内容中的 < > & 破坏标签结构
                var escaped = text.ToString()
                    .Replace("&", "&amp;")
                    .Replace("<", "&lt;")
                    .Replace(">", "&gt;");
                transcript.AppendLine($"  <message role=\"{role}\">{escaped}</message>");
            }
        }

        transcript.AppendLine("</conversation_history>");

        // 2. 从最后一条用户消息中提取文件
        var files = new List<(byte[] Data, string FileName, string MimeType)>();

        foreach (var content in lastUser.Contents)
        {
            if (content is DataContent data && !data.Data.IsEmpty)
            {
                var mime = data.MediaType ?? "application/octet-stream";
                var fileName = mime.StartsWith("image/")
                    ? $"image.{mime[(mime.IndexOf('/') + 1)..]}"
                    : "file.bin";
                files.Add((data.Data.ToArray(), fileName, mime));
            }
        }

        var message = transcript.ToString().Trim();
        if (string.IsNullOrEmpty(message) && files.Count == 0)
        {
            yield return "你好，请问有什么可以帮你的？";
            yield break;
        }

        var cdut = new CdutAiClient(
            _httpClientFactory.CreateClient(),
            DefaultBaseUrl,
            DefaultClientCode,
            DefaultCorpId,
            DefaultProjectId,
            apiToken);

        // 上传文件 + 创建会话（抽到辅助方法，避开 try-catch 里 yield 的限制）
        var setup = await PrepareSessionAsync(cdut, files, cancellationToken);

        if (setup.Error != null)
        {
            yield return setup.Error;
            yield break;
        }

        // 真正的流式：边收边发
        bool hasContent = false;
        try
        {
            await foreach (var chunk in cdut.ChatStreamAsync(message, setup.SessionId!, setup.UploadedFiles, cancellationToken))
            {
                hasContent = true;
                yield return chunk;
            }

            if (!hasContent)
                yield return "AI 未返回内容，请稍后重试。";
        }
        finally
        {
            // 请求完成后删除服务器上的 Session（fire-and-forget，不影响主流程）
            _ = cdut.DeleteSessionAsync(setup.SessionId!, CancellationToken.None);
        }
    }

    /// <summary>
    /// 上传文件 + 创建服务端会话，返回准备好的会话信息。
    /// 抽到非迭代方法中，因为 try-catch 不能和 yield return 共存。
    /// </summary>
    private static async Task<SessionSetupResult> PrepareSessionAsync(
        CdutAiClient cdut,
        List<(byte[] Data, string FileName, string MimeType)> files,
        CancellationToken cancellationToken)
    {
        try
        {
            var tempSessionId = Guid.NewGuid().ToString("N");
            var uploadedFiles = new List<CdutFileRef>();

            foreach (var (data, fileName, mimeType) in files)
            {
                var result = await cdut.UploadFileAsync(data, fileName, mimeType, tempSessionId, cancellationToken);
                uploadedFiles.Add(new CdutFileRef
                {
                    Url = result.Url,
                    MimeType = result.FileType == "image" ? mimeType : mimeType,
                });
            }

            var serverSessionId = await cdut.CreateSessionAsync(tempSessionId, cancellationToken);

            return new SessionSetupResult
            {
                SessionId = serverSessionId,
                UploadedFiles = uploadedFiles,
            };
        }
        catch (OperationCanceledException)
        {
            return new SessionSetupResult { Error = "请求已取消。" };
        }
        catch (HttpRequestException ex)
        {
            return new SessionSetupResult { Error = $"请求 CDUT AI 服务器失败: {ex.Message}" };
        }
        catch (Exception ex)
        {
            return new SessionSetupResult { Error = $"处理请求时出错: {ex.Message}" };
        }
    }

    private class SessionSetupResult
    {
        public string? SessionId { get; set; }
        public string? Error { get; set; }
        public List<CdutFileRef> UploadedFiles { get; set; } = new();
    }
}
