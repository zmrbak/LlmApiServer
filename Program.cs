using System.Text;
using LlmApiServer;

// 控制台 UTF-8 编码，避免中文乱码
Console.OutputEncoding = Encoding.UTF8;

var builder = WebApplication.CreateBuilder(args);

// ========================================
// 注册服务
// ========================================

// 绑定 AiServerOptions 配置（从 appsettings.json 的 "AiServer" 节读取）
builder.Services.Configure<AiServerOptions>(builder.Configuration.GetSection(AiServerOptions.SectionName));
var aiServerConfig = builder.Configuration.GetSection(AiServerOptions.SectionName).Get<AiServerOptions>()!;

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
    bool isAnthropic = context.Request.Headers.ContainsKey("anthropic-version");

    // 关键：用 CherryStudio 能识别的模型 ID
    // 或 "claude-3-sonnet", "gemini-1.5-pro" 等
    string modelId = "gpt-4o";

    if (isAnthropic)
    {
        return Results.Json(new
        {
            data = new[]
            {
                new
                {
                    id = modelId,
                    type = "model",
                    display_name = "CDUT AI",
                    created_at = "2025-01-01T00:00:00Z"
                }
            },
            has_more = false,
            first_id = modelId,
            last_id = modelId,
        }, UnifiedHandler.JsonOptions);
    }

    return Results.Json(new
    {
        @object = "list",
        data = new[]
        {
            new
            {
                id = modelId, 
                @object = "model",
                owned_by = "cdut"
            }
        }
    });
});





// ========================================
// 首页 + 健康检查
// ========================================
app.MapGet("/", () => Results.Json(new
{
    service = "LLM Compatible API Server",
    version = "1.0.0",

    usage = new
    {
        protocols = new[]
        {
            "OpenAI Chat Completions: POST /v1/chat/completions",
            "Anthropic Messages: POST /v1/messages",
            "Models: GET /v1/models",
        },
        authentication = "使用 Authorization: Bearer {token} 或 x-api-key: {token} 传入 Token",
        token_origin = "Token 来源于 https://ai.cdut.edu.cn/ai/search/newSession 请求头中的 token 或 authorization 参数",
    },

    configuration = new
    {
        section = "appsettings.json → AiServer",
        properties = new
        {
            BaseUrl = new
            {
                value = aiServerConfig.BaseUrl,
                description = "AI 服务器地址，对应请求 ai.cdut.edu.cn 时的 Origin 请求头",
            },
            ClientCode = new
            {
                value = aiServerConfig.ClientCode,
                description = "客户端代码，对应 /ai/search/newSession 请求体中的 client_code 字段",
            },
            CorpId = new
            {
                value = aiServerConfig.CorpId,
                description = "企业 ID，对应 /ai/search/newSession 请求头中的 corp_id",
            },
            ProjectId = new
            {
                value = aiServerConfig.ProjectId,
                description = "项目 ID，对应 /ai/search/newSession 请求体中的 projectId 字段",
            }
        },
    },
}, UnifiedHandler.JsonOptions));

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

await app.RunAsync();
