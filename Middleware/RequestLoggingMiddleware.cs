using System.Diagnostics;
using System.Text;

namespace LlmApiServer;

/// <summary>
/// 请求日志中间件 —— 记录每个请求体、响应体、状态码和耗时。
/// 流式响应（text/event-stream）不会被缓冲：使用 TeeStream 在写原始流的同时捕获副本用于日志。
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

        // ---- 使用 TeeStream 捕获响应体（同时实时透传到客户端） ----
        var originalResponseBody = context.Response.Body;
        using var tee = new TeeStream(originalResponseBody);
        context.Response.Body = tee;

        string responseBody = "";
        try
        {
            await _next(context);
        }
        finally
        {
            sw.Stop();
            context.Response.Body = originalResponseBody;

            // 从 TeeStream 中读取捕获的响应体用于日志
            responseBody = tee.GetCapturedText();
        }

        // ---- 响应日志 ----
        if (!isHealth)
        {
            var sc = context.Response.StatusCode;
            var icon = sc switch { >= 200 and < 300 => "OK", >= 400 and < 500 => "WARN", _ => "ERR" };

            // 流式响应只记录前若干字符，避免 SSE 帧刷屏
            var maxLen = context.Response.ContentType?.StartsWith("text/event-stream") == true
                ? 500
                : 2000;

            _logger.LogInformation(
                "[{Id}] ═══ RESPONSE ({Icon}) ═══ | {StatusCode} | {Elapsed}ms\n" +
                "[{Id}] Body : {RespBody}",
                requestId, icon, sc, sw.ElapsedMilliseconds,
                requestId, Truncate(responseBody, maxLen));
        }
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text)) return "(empty)";
        if (text.Length <= maxLen) return text;
        return text[..maxLen] + $"... [truncated, {text.Length} chars total]";
    }

    /// <summary>
    /// TeeStream：写入时同时写到原始流和捕获缓冲区。
    /// 每次 Write 都会立即 Flush 原始流，确保流式数据实时到达客户端。
    /// </summary>
    private sealed class TeeStream : Stream
    {
        private readonly Stream _original;
        private readonly MemoryStream _capture = new();

        public TeeStream(Stream original)
        {
            _original = original;
        }

        public string GetCapturedText()
        {
            if (_capture.Length == 0) return "";

            _capture.Position = 0;
            using var reader = new StreamReader(_capture, Encoding.UTF8, leaveOpen: true);
            var text = reader.ReadToEnd();
            _capture.Position = 0;
            return text;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => _original.Flush();

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await _original.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
            => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin)
            => throw new NotSupportedException();

        public override void SetLength(long value)
            => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _capture.Write(buffer, offset, count);
            _original.Write(buffer, offset, count);
            _original.Flush();
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            // 先写捕获缓冲区（同步即可，只写内存）
            _capture.Write(buffer, offset, count);

            // 再写原始流并立即刷新 —— 这是流式生效的关键
            await _original.WriteAsync(buffer, offset, count, cancellationToken);
            await _original.FlushAsync(cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _capture.Dispose();
                // 不释放 _original，它由 ASP.NET Core 管理
            }
            base.Dispose(disposing);
        }
    }
}
