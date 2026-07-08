using LlmApiServer.Models;
using Microsoft.Extensions.AI;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmApiServer;

/// <summary>
/// 统一请求处理器 —— 所有客户端请求的"单一大脑"。
/// OpenAI 和 Anthropic 两个端点只负责路由，真正的工作全在这里。
/// </summary>
public sealed class UnifiedHandler
{
    private readonly ICustomReplyGenerator _generator;
    private readonly ILogger<UnifiedHandler> logger;

    private const string AssistantRole = "assistant";

    // ============================================================
    // 共享的 JSON 序列化选项
    // ============================================================
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public UnifiedHandler(ICustomReplyGenerator generator, ILogger<UnifiedHandler> logger)
    {
        _generator = generator;
        this.logger = logger;
    }

    // ════════════════════════════════════════════════════════════
    //  OpenAI Chat Completions
    // ════════════════════════════════════════════════════════════

    public async Task HandleOpenAiAsync(HttpContext context)
    {
        var ct = context.RequestAborted;

        try
        {
            var (history, model, stream) = await ParseOpenAiRequestAsync(context);
            var apiToken = ExtractApiToken(context);
            var chunks = _generator.GenerateReplyStreamAsync(history, apiToken, ct);

            if (stream)
                await WriteOpenAiStreamAsync(context, chunks, model, ct);
            else
                await WriteOpenAiResponseAsync(context, chunks, model, ct);
        }
        catch (OperationCanceledException ex)
        {
            logger.LogInformation(ex, "Operation was cancelled.");
        }
        catch (IOException ex) when (ct.IsCancellationRequested)
        {
            logger.LogInformation(ex, "IO operation was cancelled due to request cancellation.");
        }
        catch (Exception ex)
        {
            if (!context.Response.HasStarted)
                await WriteErrorAsync(context, 500, ex.Message);
        }
    }

    private static async Task<(IEnumerable<ChatMessage> history, string model, bool stream)>
        ParseOpenAiRequestAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        var request = JsonSerializer.Deserialize<OpenAIChatRequest>(body, JsonOptions);

        if (request?.Messages == null || request.Messages.Count == 0)
            throw new InvalidOperationException("messages is required");

        var messages = request.Messages
            .Select(m => new ChatMessage(
                m.Role switch
                {
                    "system" => ChatRole.System,
                    AssistantRole => ChatRole.Assistant,
                    _ => ChatRole.User,
                },
                BuildContentsFromObject(m.Content)))
            .ToList();

        return (messages, request.Model ?? "cdut-ai", request.Stream == true);
    }

    private static async Task WriteOpenAiResponseAsync(
        HttpContext context, IAsyncEnumerable<string> chunks, string model, CancellationToken ct)
    {
        var sb = new StringBuilder();
        await foreach (var chunk in chunks.WithCancellation(ct))
            sb.Append(chunk);
        var reply = sb.ToString();

        var id = NewId("chatcmpl-", 29);
        var result = new
        {
            id,
            @object = "chat.completion",
            created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            model,
            choices = new[]
            {
                new
                {
                    index = 0,
                    finish_reason = "stop",
                    message = new { role = AssistantRole, content = reply }
                }
            },
            usage = BuildOpenAiUsage(reply),
        };

        await context.Response.WriteAsJsonAsync(result, JsonOptions);
    }

    private static async Task WriteOpenAiStreamAsync(
        HttpContext context, IAsyncEnumerable<string> chunks, string model, CancellationToken ct)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        var id = NewId("chatcmpl-", 29);
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var stopped = false;

        await foreach (var textChunk in chunks.WithCancellation(ct))
        {
            if (ct.IsCancellationRequested)
            {
                Console.WriteLine($"[{id}] 客户端停止了生成");
                stopped = true;
                break;
            }

            var chunk = new
            {
                id,
                @object = "chat.completion.chunk",
                created,
                model,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        delta = new { role = AssistantRole, content = textChunk },
                        finish_reason = (string?)null,
                    }
                }
            };

            if (!await TryWriteSseAsync(context, JsonSerializer.Serialize(chunk, JsonOptions), ct))
            {
                stopped = true;
                break;
            }
        }

        var done = new
        {
            id,
            @object = "chat.completion.chunk",
            created,
            model,
            choices = new[]
            {
                new
                {
                    index = 0,
                    delta = new { },
                    finish_reason = stopped ? "cancelled" : "stop",
                }
            }
        };

        try
        {
            await context.Response.WriteAsync(
                $"data: {JsonSerializer.Serialize(done, JsonOptions)}\n\ndata: [DONE]\n\n",
                Encoding.UTF8);
            await context.Response.Body.FlushAsync();
        }
        catch (Exception ex)
        {
            // 最终 flush 失败通常是因为客户端断开连接，记录以便排查但不抛出
            Console.WriteLine($"[{id}] Failed to finalize SSE response: {ex}");
        }
    }

    // ════════════════════════════════════════════════════════════
    //  Anthropic Messages
    // ════════════════════════════════════════════════════════════

    public async Task HandleAnthropicAsync(HttpContext context)
    {
        var ct = context.RequestAborted;

        try
        {
            var (history, model, stream) = await ParseAnthropicRequestAsync(context);
            var apiToken = ExtractApiToken(context);
            var chunks = _generator.GenerateReplyStreamAsync(history, apiToken, ct);

            if (stream)
                await WriteAnthropicStreamAsync(context, chunks, model, ct);
            else
                await WriteAnthropicResponseAsync(context, chunks, model, ct);
        }
        catch (OperationCanceledException ex)
        {
            // 记录取消信息，避免吞掉异常
            logger.LogInformation(ex, "Operation was cancelled.");
        }
        catch (IOException ex) when (ct.IsCancellationRequested)
        {
            // IO 因取消导致的异常，记录以便排查
            logger.LogInformation(ex, "IO operation was cancelled due to request cancellation.");
        }
        catch (Exception ex)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 500;
                await context.Response.WriteAsJsonAsync(new AnthropicErrorResponse
                {
                    Error = new AnthropicErrorDetail
                    {
                        Type = "server_error",
                        Message = ex.Message
                    }
                }, JsonOptions);
            }
        }
    }

    private static async Task<(IEnumerable<ChatMessage> history, string model, bool stream)>
        ParseAnthropicRequestAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        var request = JsonSerializer.Deserialize<AnthropicMessagesRequest>(body, JsonOptions);

        if (request == null || request.Messages.Count == 0)
            throw new InvalidOperationException("messages is required");

        // 构建 ChatMessage 历史
        var history = new List<ChatMessage>();

        // system 字段：兼容字符串和 [{type:"text", text:"..."}] 两种格式
        var systemText = ExtractSystemText(request.SystemPrompt);
        if (!string.IsNullOrEmpty(systemText))
            history.Add(new ChatMessage(ChatRole.System, systemText));

        foreach (var msg in request.Messages)
        {
            history.Add(new ChatMessage(
                msg.Role switch
                {
                    AssistantRole => ChatRole.Assistant,
                    _ => ChatRole.User,
                },
                BuildContentsFromJsonElement(msg.Content)));
        }

        return (history, request.Model ?? "cdut-ai", request.Stream);
    }

    private static async Task WriteAnthropicResponseAsync(
        HttpContext context, IAsyncEnumerable<string> chunks, string model, CancellationToken ct)
    {
        var sb = new StringBuilder();
        await foreach (var chunk in chunks.WithCancellation(ct))
            sb.Append(chunk);
        var reply = sb.ToString();
        var response = new AnthropicMessagesResponse
        {
            Id = NewId("msg_", 24),
            Model = model,
            Content = new List<AnthropicContentBlock>
            {
                new() { Type = "text", Text = reply }
            },
            Usage = new AnthropicUsage
            {
                InputTokens = 0,
                OutputTokens = EstimateTokens(reply),
            }
        };

        await context.Response.WriteAsJsonAsync(response, JsonOptions);
    }

    private static async Task WriteAnthropicStreamAsync(
        HttpContext context, IAsyncEnumerable<string> chunks, string model, CancellationToken ct)
    {
        var responseId = NewId("msg_", 24);
        var outputTokens = 0; // 流式时先不估算，最后更新

        context.Response.ContentType = "text/event-stream";
        context.Response.Headers["Cache-Control"] = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        var stream = context.Response.Body;

        // message_start
        await WriteAnthropicSse(stream, "message_start", new AnthropicStreamEvent
        {
            Type = "message_start",
            Message = new AnthropicStreamMessage
            {
                Id = responseId,
                Model = model,
                Role = AssistantRole,
                Content = new List<object>(),
                Usage = new AnthropicStreamUsage { InputTokens = 0, OutputTokens = outputTokens }
            }
        });

        // content_block_start
        await WriteAnthropicSse(stream, "content_block_start", new AnthropicStreamEvent
        {
            Type = "content_block_start",
            Index = 0,
            ContentBlock = new AnthropicContentBlock { Type = "text", Text = "" }
        });

        // content_block_delta — 真正的流式：来一块发一块
        var stopped = false;
        var totalText = new StringBuilder();
        await foreach (var textChunk in chunks.WithCancellation(ct))
        {
            if (ct.IsCancellationRequested)
            {
                Console.WriteLine($"[{responseId}] 客户端停止了生成");
                stopped = true;
                break;
            }

            try
            {
                totalText.Append(textChunk);
                await WriteAnthropicSse(stream, "content_block_delta", new AnthropicStreamEvent
                {
                    Type = "content_block_delta",
                    Index = 0,
                    Delta = new AnthropicStreamDelta { Type = "text_delta", Text = textChunk }
                });
            }
            catch (OperationCanceledException) { stopped = true; break; }
            catch (IOException)
            {
                Console.WriteLine($"[{responseId}] 客户端断开了连接");
                stopped = true;
                break;
            }
        }

        try
        {
            await WriteAnthropicSse(stream, "content_block_stop", new AnthropicStreamEvent { Type = "content_block_stop", Index = 0 });
        }
        catch (Exception ex)
        {
            // 忽略发送失败，但记录以便排查（通常是客户端断开）
            Console.WriteLine($"[{responseId}] Failed to send content_block_stop: {ex}");
        }

        try
        {
            await WriteAnthropicSse(stream, "message_delta", new AnthropicStreamEvent
            {
                Type = "message_delta",
                Delta = new AnthropicStreamDelta { Type = "text_delta", Text = "", StopReason = stopped ? "cancelled" : "end_turn" },
                Usage = new AnthropicStreamUsage { OutputTokens = EstimateTokens(totalText.ToString()) }
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{responseId}] Failed to send message_delta: {ex}");
        }

        try
        {
            await WriteAnthropicSse(stream, "message_stop", new AnthropicStreamEvent { Type = "message_stop" });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{responseId}] Failed to send message_stop: {ex}");
        }
    }

    private static async Task WriteAnthropicSse(Stream stream, string eventType, AnthropicStreamEvent data)
    {
        var json = JsonSerializer.Serialize(data, JsonOptions);
        await stream.WriteAsync(Encoding.UTF8.GetBytes($"event: {eventType}\ndata: {json}\n\n"));
        await stream.FlushAsync();
    }

    // ════════════════════════════════════════════════════════════
    //  共享工具方法
    // ════════════════════════════════════════════════════════════

    private static string NewId(string prefix, int maxLen)
        => $"{prefix}{Guid.NewGuid():N}"[..maxLen];

    /// <summary>
    /// 从 HTTP 请求头提取 API Token。
    /// 优先取 Authorization: Bearer xxx，其次 x-api-key。
    /// </summary>
    private static string? ExtractApiToken(HttpContext context)
    {
        var auth = context.Request.Headers["Authorization"].FirstOrDefault();
        if (!string.IsNullOrEmpty(auth) && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth[7..];

        return context.Request.Headers["x-api-key"].FirstOrDefault();
    }

    internal static int EstimateTokens(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return Math.Max(1, (int)(text.Length * 0.75));
    }

    private static object BuildOpenAiUsage(string reply)
    {
        var tokens = EstimateTokens(reply);
        return new { prompt_tokens = 0, completion_tokens = tokens, total_tokens = tokens };
    }

    /// <summary>
    /// 安全写入 SSE 数据，失败返回 false
    /// </summary>
    private static async Task<bool> TryWriteSseAsync(HttpContext context, string json, CancellationToken ct)
    {
        try
        {
            await context.Response.WriteAsync($"data: {json}\n\n", Encoding.UTF8, ct);
            await context.Response.Body.FlushAsync(ct);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// 统一错误响应
    /// </summary>
    private static async Task WriteErrorAsync(HttpContext context, int statusCode, string message)
    {
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(new { error = new { message } }, JsonOptions);
    }

    // ════════════════════════════════════════════════════════════
    //  Content 解析 —— 原样透传，不丢弃任何数据
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// OpenAI content（string 或 JsonElement 数组）→ AIContent 列表
    /// </summary>
    private static List<AIContent> BuildContentsFromObject(object? content)
    {
        return content switch
        {
            string s => new List<AIContent> { new TextContent(s) },
            JsonElement e when e.ValueKind == JsonValueKind.Array =>
                e.EnumerateArray().Select(ContentBlockToAIContent).Where(c => c != null).Select(c => c!).ToList(),
            JsonElement e =>
                new List<AIContent> { ContentBlockToAIContent(e) ?? new TextContent(e.GetRawText()) },
            _ => new List<AIContent> { new TextContent(content?.ToString() ?? "") },
        };
    }

    /// <summary>
    /// Anthropic content（string 或 ContentBlock[]）→ AIContent 列表
    /// </summary>
    private static List<AIContent> BuildContentsFromJsonElement(JsonElement content)
    {
        return content.ValueKind switch
        {
            JsonValueKind.String => new List<AIContent> { new TextContent(content.GetString() ?? "") },
            JsonValueKind.Array => content.EnumerateArray()
                .Select(ContentBlockToAIContent)
                .Where(c => c != null).Select(c => c!).ToList(),
            _ => new List<AIContent> { new TextContent(content.GetRawText()) },
        };
    }

    /// <summary>
    /// 单个 content block（两种协议共用）→ AIContent。
    /// 图片 → ImageContent，附件/未知类型 → DataContent（原样透传），其他按类型处理。
    /// </summary>
    private static AIContent? ContentBlockToAIContent(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
            return new TextContent(element.GetString() ?? "");

        if (!element.TryGetProperty("type", out var typeProp))
            return new DataContent(
                new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(element.GetRawText())), "application/json");

        var type = typeProp.GetString() ?? "";

        switch (type)
        {
            case "text":
                {
                    var text = element.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
                    return new TextContent(text);
                }

            case "image":
                {
                    // Anthropic: {"type":"image","source":{"type":"base64","media_type":"image/png","data":"..."}}
                    if (element.TryGetProperty("source", out var src))
                    {
                        var mime = src.TryGetProperty("media_type", out var mt) ? mt.GetString() : null;
                        var b64 = src.TryGetProperty("data", out var d) ? d.GetString() : null;
                        if (!string.IsNullOrEmpty(b64))
                            return new DataContent(
                                new ReadOnlyMemory<byte>(Convert.FromBase64String(b64)), mime ?? "application/octet-stream");
                    }
                    return null;
                }

            case "image_url":
                {
                    // OpenAI:  {"type":"image_url","image_url":{"url":"data:image/png;base64,..."}}
                    if (element.TryGetProperty("image_url", out var iu) &&
                        iu.TryGetProperty("url", out var urlProp))
                    {
                        var url = urlProp.GetString() ?? "";
                        var (mime, bytes) = ParseDataUri(url);
                        var mediaType = mime ?? "application/octet-stream";
                        if (bytes != null)
                            return new DataContent(new ReadOnlyMemory<byte>(bytes), mediaType);
                        if (!string.IsNullOrEmpty(url))
                            return new UriContent(url, mediaType);
                    }
                    return null;
                }

            case "tool_use":
            case "tool_calls":
            case "tool_result":
            default:
                // 不识别、不转换 —— 原样塞 DataContent 透传
                return new DataContent(
                    new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(element.GetRawText())), "application/json");
        }
    }

    /// <summary>
    /// 解析 data: URI（如 "data:image/png;base64,XXXXX"）
    /// </summary>
    private static (string? mime, byte[]? data) ParseDataUri(string uri)
    {
        if (!uri.StartsWith("data:")) return (null, null);

        var comma = uri.IndexOf(',');
        if (comma < 0) return (null, null);

        var header = uri[5..comma]; // 去掉 "data:"
        var isBase64 = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        var mime = isBase64 ? header[..^7] : header;
        var payload = uri[(comma + 1)..];

        try
        {
            var data = isBase64 ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(payload);
            return (mime, data);
        }
        catch
        {
            return (null, null);
        }
    }

    /// <summary>
    /// 从 Anthropic system 字段提取文本。
    /// 兼容两种格式：
    ///   - 字符串: "system": "you are a helpful assistant"
    ///   - 数组:   "system": [{"type":"text","text":"you are..."}]
    /// </summary>
    private static string? ExtractSystemText(JsonElement? element)
    {
        if (element == null) return null;

        return element.Value.ValueKind switch
        {
            JsonValueKind.String => element.Value.GetString(),
            JsonValueKind.Array => string.Join("\n",
                element.Value.EnumerateArray()
                    .Where(e => e.TryGetProperty("type", out var t) && t.GetString() == "text")
                    .Select(e => e.TryGetProperty("text", out var txt) ? txt.GetString() ?? "" : "")),
            _ => null
        };
    }
}
