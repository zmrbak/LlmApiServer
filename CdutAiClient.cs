using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LlmApiServer;

/// <summary>
/// CDUT AI 服务器客户端 —— 封装文件上传、会话创建、流式对话三个 API。
/// </summary>
public class CdutAiClient
{
    private readonly HttpClient _http;
    private readonly string _baseUrl;
    private readonly string _clientCode;
    private readonly string _corpId;
    private readonly string _projectId;
    private readonly string _apiToken;

    public CdutAiClient(
        HttpClient http,
        string baseUrl,
        string clientCode,
        string corpId,
        string projectId,
        string apiToken)
    {
        _http = http;
        _baseUrl = baseUrl.TrimEnd('/');
        _clientCode = clientCode;
        _corpId = corpId;
        _projectId = projectId;
        _apiToken = apiToken;

        SetDefaultHeaders(_http);
    }

    private void SetDefaultHeaders(HttpClient client)
    {
        client.DefaultRequestHeaders.Clear();
        client.DefaultRequestHeaders.Add("Accept", "application/json, text/plain, */*");
        client.DefaultRequestHeaders.Add("Authorization", _apiToken);
        client.DefaultRequestHeaders.Add("corp-id", _corpId);
        client.DefaultRequestHeaders.Add("corp_id", _corpId);
        client.DefaultRequestHeaders.Add("token", _apiToken);
        client.DefaultRequestHeaders.Add("client_code", _clientCode);
    }

    // ════════════════════════════════════════════════════════════
    //  API 1: 上传文件
    // ════════════════════════════════════════════════════════════

    public async Task<CdutUploadResult> UploadFileAsync(
        byte[] fileData,
        string fileName,
        string mimeType,
        string sessionId,
        CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();

        content.Add(new StringContent("true"), "needPrefix");
        content.Add(new StringContent(sessionId), "sessionid");
        content.Add(new StringContent(_clientCode), "client_code");
        content.Add(new StringContent(_projectId), "projectId");

        var fileContent = new ByteArrayContent(fileData);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
        content.Add(fileContent, "file", fileName);

        var response = await _http.PostAsync($"{_baseUrl}/ai/support/uploadFile", content, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        var result = JsonSerializer.Deserialize<CdutUploadResponse>(json, CdutJsonOptions);

        if (result?.Status != 0 || result.Result == null)
            throw new InvalidOperationException($"文件上传失败: {result?.Msg ?? "未知错误"}");

        return result.Result;
    }

    // ════════════════════════════════════════════════════════════
    //  API 2: 创建会话
    // ════════════════════════════════════════════════════════════

    public async Task<string> CreateSessionAsync(string sessionId, CancellationToken ct = default)
    {
        var payload = new
        {
            client_code = _clientCode,
            session_id = sessionId,
            sessionid = sessionId,
            projectId = _projectId,
        };

        var json = JsonSerializer.Serialize(payload);
        var response = await _http.PostAsync(
            $"{_baseUrl}/ai/search/newSession",
            new StringContent(json, Encoding.UTF8, "application/json"),
            ct);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(ct);
        var result = JsonSerializer.Deserialize<CdutSessionResponse>(body, CdutJsonOptions);

        if (result?.Status != 0 || result.Result?.SessionId == null)
            throw new InvalidOperationException($"创建会话失败: {result?.Msg ?? "未知错误"}");

        return result.Result.SessionId;
    }

    // ════════════════════════════════════════════════════════════
    //  API 3: 流式对话（yield 每个文本块，不等待全部完成）
    // ════════════════════════════════════════════════════════════

    public async IAsyncEnumerable<string> ChatStreamAsync(
        string message,
        string sessionId,
        List<CdutFileRef> files,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var chatId = $"chat_{Guid.NewGuid():N}"[..24];

        var payload = new
        {
            content = message,
            uid = chatId,
            sessionid = sessionId,
            client_code = _clientCode,
            chat_result_id = chatId,
            use_mcp = 1,
            file_list = files.Select(f => new
            {
                url = f.Url,
                type = f.MimeType,
            }).ToList(),
        };

        var json = JsonSerializer.Serialize(payload);
        var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/ai/streamMcp/chat")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));

        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        string? currentEvent = null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var line = await reader.ReadLineAsync(ct);
            if (line == null) break;

            if (line.StartsWith("event: "))
            {
                currentEvent = line[7..];
            }
            else if (line.StartsWith("data: ") && currentEvent == "message")
            {
                var data = line[6..];
                var content = TryParseAgentStreamContent(data);
                if (content != null)
                    yield return content;
            }
        }
    }

    /// <summary>
    /// 安全解析 SSE 事件中的 agent_stream 内容，失败返回 null。
    /// 抽到独立方法避免 try-catch 和 yield return 共存的问题。
    /// </summary>
    private static string? TryParseAgentStreamContent(string data)
    {
        try
        {
            var evt = JsonSerializer.Deserialize<CdutStreamEvent>(data, CdutJsonOptions);
            if (evt?.Type == "agent_stream" && !string.IsNullOrEmpty(evt.Content))
                return evt.Content;
        }
        catch (JsonException ex)
        {
            // 忽略单条事件的 JSON 解析错误：流式 SSE 可能包含非完整或非 JSON 的片段，
            // 不应因为单条解析失败而终止整个流；记录以便排查。
            Console.WriteLine($"TryParseAgentStreamContent JSON parse failed: {ex.Message}");
        }
        catch (Exception ex)
        {
            // 捕获并记录其它异常，避免影响流式产出。
            Console.WriteLine($"TryParseAgentStreamContent unexpected error: {ex}");
        }

        return null;
    }

    // ════════════════════════════════════════════════════════════
    //  API 4: 删除会话
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// 删除服务器上的会话。fire-and-forget，失败不抛异常。
    /// </summary>
    public async Task DeleteSessionAsync(string sessionId, CancellationToken ct = default)
    {
        try
        {
            var param = JsonSerializer.Serialize(new
            {
                session_id = sessionId,
                projectId = _projectId,
                device = "desktop",
            });

            var body = new Dictionary<string, object>
            {
                ["appKey"] = "uY29lgRz",
                ["secure"] = 0,
                ["param"] = param,
                ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

            // 签名：按 key 排序 → key=value 拼接 → 追加 lantu_token → MD5
            var signStr = string.Join("&",
                body.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => $"{kv.Key}={kv.Value}"))
                + $"&lantu_token={_apiToken}";

            body["sign"] = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(signStr)));

            var url = $"{_baseUrl}/interface/rest/http/auto_{_projectId}/lshhjl-sc.htm";
            var json = JsonSerializer.Serialize(body);
            var response = await _http.PostAsync(url,
                new StringContent(json, Encoding.UTF8, "application/json"), ct);

            response.EnsureSuccessStatusCode();
        }
        catch (Exception ex)
        {
            // 删除失败不影响主流程，记录原因后静默忽略（fire-and-forget）。
            Debug.WriteLine($"DeleteSessionAsync ignored error for session {sessionId}: {ex}");
        }
    }

    // ════════════════════════════════════════════════════════════
    //  辅助类型 & JSON 配置
    // ════════════════════════════════════════════════════════════

    private static readonly JsonSerializerOptions CdutJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private sealed record CdutUploadResponse(int Status, string Msg = "", CdutUploadResult? Result = null);


    private sealed record CdutSessionResponse(int Status, string Msg = "", CdutSessionResult? Result = null);
  

    private sealed record CdutSessionResult([property: JsonPropertyName("sessionid")] string? SessionId);


    private sealed record CdutStreamEvent(string? Type, string? Content);

}

/// <summary>
/// 文件上传后的返回结果
/// </summary>
public record CdutUploadResult
{
    public long Size { get; set; }
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Url { get; set; } = "";
    public string? FileType { get; set; }
}

/// <summary>
/// 对话请求中的文件引用
/// </summary>
public record CdutFileRef
{
    public string Url { get; set; } = "";
    public string MimeType { get; set; } = "application/octet-stream";
}
