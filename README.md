# LlmApiServer

兼容 OpenAI 和 Anthropic 协议的 API 代理服务器，将客户端请求转发到 [CDUT AI](https://ai.cdut.edu.cn) 后端处理。

## 功能

- **双协议兼容** — 同时提供 OpenAI Chat Completions 和 Anthropic Messages 两个标准端点
- **真正的流式输出** — 边收边发，客户端无需等待完整响应
- **多模态支持** — 图片、Excel、PDF 等文件原样透传到 CDUT AI 处理
- **对话历史** — 将完整历史用 XML 标签格式化后发送，保证多轮对话一致性
- **Session 自动管理** — 每次请求创建新 Session，完成后自动清理

## API 端点

| 端点 | 协议 | 说明 |
|---|---|---|
| `POST /v1/chat/completions` | OpenAI | 流式和非流式均支持 |
| `POST /v1/messages` | Anthropic | 流式和非流式均支持 |
| `GET /v1/models` | 两者 | 根据 `anthropic-version` 请求头自动切换格式 |
| `GET /` | — | 服务信息 |
| `GET /health` | — | 健康检查 |

## 鉴权

提供以下任一方式传递 API Token（即 CDUT AI 的用户 token）：

```
Authorization: Bearer <your-cdut-token>
# 或
x-api-key: <your-cdut-token>
```

## 架构

```
客户端                      本服务                        CDUT AI 服务器
(CC Switch)                  (LlmApiServer)              (ai.cdut.edu.cn)
       │                        │                            │
       │  POST /v1/messages     │                            │
       │───────────────────────▶│                            │
       │                        │  解析请求，提取:             │
       │                        │  · API Token               │
       │                        │  · 对话历史                 │
       │                        │  · 附件文件                 │
       │                        │                            │
       │                        │  POST uploadFile ─────────▶│
       │                        │  POST newSession ─────────▶│
       │                        │  POST streamMcp/chat ─────▶│
       │                        │                            │
       │                        │  ◀── SSE: agent_stream ────│
       │  ◀── SSE: text_delta ──│                            │
       │                        │                            │
       │                        │  流式响应完毕                 │
       │                        │  POST lshhjl-sc (删除) ───▶│
```

### 核心模块

| 文件 | 职责 |
|---|---|
| `Program.cs` | 入口，注册服务，映射路由 |
| `UnifiedHandler.cs` | 统一请求处理：解析、转发、写 SSE |
| `DefaultReplyGenerator.cs` | 业务逻辑：构建历史→上传文件→创建会话→流式对话→删除会话 |
| `CdutAiClient.cs` | CDUT API 封装：上传文件、创建会话、流式对话、删除会话、签名 |
| `AiServerOptions.cs` | AI 服务器连接配置模型 |
| `ICustomReplyGenerator.cs` | 回复生成接口，可替换为自己的实现 |
| `OpenAIEndpoints.cs` | OpenAI 路由委托 |
| `AnthropicEndpoints.cs` | Anthropic 路由委托 |
| `Middleware/RequestLoggingMiddleware.cs` | 请求日志 |
| `Models/` | 全部请求/响应数据模型 |

### 对话历史格式

发送给 CDUT AI 的 content 使用 XML 标签包裹，避免内容与格式歧义：

```xml
<conversation_history>
  <message role="system">你是一个有用的助手</message>
  <message role="user">帮我分析一下这个文件</message>
  <message role="assistant">好的，请上传文件。</message>
  <message role="user">文件已上传，请分析。</message>
</conversation_history>
```

### Session 生命周期

每次请求 → `CreateSession` → 流式对话 → `finally` 块中 `DeleteSession`

用 `Guid.NewGuid()` 生成临时 Session ID，通过 MD5 签名（`lantu_token`）调用删除接口，失败静默忽略。

## 协议兼容说明

### System Prompt

Anthropic 的 `system` 字段兼容两种格式：

```jsonc
// 字符串（旧版客户端）
{ "system": "you are a helpful assistant" }

// 内容块数组（Claude Code 等新版客户端）
{ "system": [{"type": "text", "text": "you are a helpful assistant"}] }
```

### 多模态 Content

图片、文件等二进制数据作为 `DataContent` 原样透传，不做 base64 编码/解码以外的转换。文件类型（MIME）保持原始值透传给 CDUT 的 `file_list[].type`。

## 配置

所有配置在 `appsettings.json` 的 `AiServer` 节中，各参数来源于 CDUT AI 的前端 API 调用：

| 配置项 | 默认值 | 来源 |
|---|---|---|
| `BaseUrl` | `https://ai.cdut.edu.cn` | 请求 `ai.cdut.edu.cn` 时的 `Origin` 请求头 |
| `ClientCode` | `jwdwvlht` | `/ai/search/newSession` 请求体中的 `client_code` 字段 |
| `CorpId` | `483` | `/ai/search/newSession` 请求头中的 `corp_id` |
| `ProjectId` | `136000716` | `/ai/search/newSession` 请求体中的 `projectId` 字段 |
| `ModelName` | `cdut-ai` | 暴露给客户端的模型名称，修改后 `/v1/models` 返回的模型 ID 会同步变更 |

> **Token** 不是 `AiServer` 配置项，而是由客户端通过 `Authorization: Bearer {token}` 请求头动态传入。Token 来源于 `https://ai.cdut.edu.cn/ai/search/newSession` 请求头中的 `token` 或 `authorization` 参数。

### 构建与运行

```bash
# 构建
dotnet build

# 运行（默认监听 http://localhost:5000）
dotnet run

# 指定端口
dotnet run --urls "http://0.0.0.0:8080"
```

要求：**.NET 10.0 SDK**

## 客户端配置示例

### CC Switch

直接填入服务地址 `http://{host}:5000/v1` 作为 API Base URL，Token 填 CDUT 用户 token。

### 任意 OpenAI 兼容客户端

```bash
OPENAI_API_KEY=<your-cdut-token>
OPENAI_BASE_URL=http://{host}:5000/v1
```

## 扩展

如需接入其他 AI 后端（而非 CDUT），只需实现 `ICustomReplyGenerator` 接口并在 `Program.cs` 中替换注册即可：

```csharp
builder.Services.AddSingleton<ICustomReplyGenerator, MyReplyGenerator>();
```
