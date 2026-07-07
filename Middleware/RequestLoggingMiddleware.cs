using System.Diagnostics;
using System.Text;

namespace LlmApiServer;

/// <summary>
/// 请求日志中间件 —— 记录每个请求体、响应体、状态码和耗时。
/// </summary>
public class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    private static readonly HashSet<string> LoggableContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json",
        "text/plain",
        "application/x-www-form-urlencoded",
    };

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var sw = Stopwatch.StartNew();
        var requestId = Guid.NewGuid().ToString("N")[..8];
        var path = context.Request.Path.Value ?? "/";
        var isHealth = path == "/health" || path == "/";
        var clientIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var method = context.Request.Method;
        var qs = context.Request.QueryString.HasValue ? context.Request.QueryString.Value : "";
        var contentType = context.Request.ContentType ?? "N/A";

        // ---- 安全读取请求体 ----
        string requestBody = "";
        if (!isHealth && LoggableContentTypes.Any(ct => contentType.StartsWith(ct, StringComparison.OrdinalIgnoreCase)))
        {
            context.Request.EnableBuffering();
            var originalBody = context.Request.Body;
            var bodyCopy = new MemoryStream();
            await originalBody.CopyToAsync(bodyCopy);
            bodyCopy.Position = 0;
            requestBody = Encoding.UTF8.GetString(bodyCopy.ToArray());
            bodyCopy.Position = 0;
            context.Request.Body = bodyCopy;
        }

        // ---- 请求日志 ----
        if (!isHealth)
        {
            _logger.LogInformation(
                "\n[{Id}] ═══ REQUEST ═══\n" +
                "[{Id}] Time : {Time}\n" +
                "[{Id}] IP   : {Ip}\n" +
                "[{Id}] {Method} {Path}{Qs}\n" +
                "[{Id}] CT   : {Ct}\n" +
                "[{Id}] Body : {Body}",
                requestId,
                requestId, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                requestId, clientIp,
                requestId, method, path, qs,
                requestId, contentType,
                requestId, Truncate(requestBody, 2000));
        }

        // ---- 捕获响应体 ----
        var originalResponseBody = context.Response.Body;
        using var responseCapture = new MemoryStream();
        context.Response.Body = responseCapture;

        string responseBody = "";
        try
        {
            await _next(context);
        }
        finally
        {
            sw.Stop();

            responseCapture.Position = 0;
            responseBody = await new StreamReader(responseCapture, Encoding.UTF8).ReadToEndAsync();
            responseCapture.Position = 0;
            await responseCapture.CopyToAsync(originalResponseBody);
            context.Response.Body = originalResponseBody;
        }

        // ---- 响应日志 ----
        if (!isHealth)
        {
            var sc = context.Response.StatusCode;
            var icon = sc switch { >= 200 and < 300 => "OK", >= 400 and < 500 => "WARN", _ => "ERR" };

            _logger.LogInformation(
                "[{Id}] ═══ RESPONSE ({Icon}) ═══ | {StatusCode} | {Elapsed}ms\n" +
                "[{Id}] Body : {RespBody}",
                requestId, icon, sc, sw.ElapsedMilliseconds,
                requestId, Truncate(responseBody, 2000));
        }
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return "(empty)";
        if (text.Length <= maxLen) return text;
        return text[..maxLen] + $"... [truncated, {text.Length} chars total]";
    }
}
