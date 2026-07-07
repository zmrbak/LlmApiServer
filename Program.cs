using System.Text;
using LlmApiServer;

// 控制台 UTF-8 编码，避免中文乱码
Console.OutputEncoding = Encoding.UTF8;

var builder = WebApplication.CreateBuilder(args);

// ========================================
// 增大请求体限制，支持二进制文件（base64 图片等）
// ========================================
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 100 * 1024 * 1024; // 100 MB
});

// ========================================
// 注册服务
// ========================================

// HttpClient（用于调用 CDUT AI 等外部服务）
builder.Services.AddHttpClient();

// 自定义回复生成器 —— 你的业务逻辑入口
builder.Services.AddSingleton<ICustomReplyGenerator, DefaultReplyGenerator>();

// 统一请求处理器 —— 所有协议请求的"大脑"
builder.Services.AddSingleton<UnifiedHandler>();

var app = builder.Build();

// ========================================
// 请求日志中间件（最先注册）
// ========================================
app.UseMiddleware<RequestLoggingMiddleware>();

// ========================================
// 映射端点 —— 全部在 /v1/ 下
// ========================================

// → OpenAI Chat Completions:  POST /v1/chat/completions
app.MapOpenAIEndpoints();

// → Anthropic Messages API:   POST /v1/messages
app.MapAnthropicEndpoints();

// → Models (OpenAI + Anthropic 共用同一路由，根据请求头区分)
app.MapGet("/v1/models", (HttpContext context) =>
{
    // Anthropic 客户端会带 anthropic-version 头
    if (context.Request.Headers.ContainsKey("anthropic-version"))
    {
        return Results.Json(new
        {
            data = new[]
            {
                // 客户端靠模型 ID 前缀判断能力（claude-3-* = 支持图片）
                new { id = "cdut-ai", type = "model", display_name = "CDUT AI", created_at = "2025-01-01T00:00:00Z" },
                new { id = "claude-3-5-sonnet-20241022", type = "model", display_name = "CDUT AI (Claude Compatible)", created_at = "2024-10-22T00:00:00Z" },
            },
            has_more = false,
            first_id = "cdut-ai",
            last_id = "claude-3-5-sonnet-20241022",
        }, UnifiedHandler.JsonOptions);
    }

    // 默认返回 OpenAI 格式
    return Results.Json(new
    {
        @object = "list",
        data = new[]
        {
            new { id = "cdut-ai", @object = "model", owned_by = "cdut" },
            // 客户端靠模型 ID 判断能力（gpt-4o = 支持图片）
            new { id = "gpt-4o", @object = "model", owned_by = "cdut" },
        }
    });
});

// ========================================
// 首页 + 健康检查
// ========================================
app.MapGet("/", () => Results.Ok(new
{
    service = "LLM Compatible API Server",
    protocols = new[]
    {
        "OpenAI Chat Completions: POST /v1/chat/completions",
        "Anthropic Messages: POST /v1/messages",
    },
    version = "1.0.0"
}));

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.Run();
