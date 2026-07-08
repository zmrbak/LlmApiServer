namespace LlmApiServer;

/// <summary>
/// AI 服务器连接配置，从 appsettings.json 的 "AiServer" 节绑定。
/// </summary>
public class AiServerOptions
{
    public const string SectionName = "AiServer";

    /// <summary>AI 服务器地址</summary>
    public string BaseUrl { get; set; } = "https://ai.cdut.edu.cn";

    /// <summary>客户端代码（标识接入方）</summary>
    public string ClientCode { get; set; } = "jwdwvlht";

    /// <summary>企业 ID</summary>
    public string CorpId { get; set; } = "483";

    /// <summary>项目 ID</summary>
    public string ProjectId { get; set; } = "136000716";

    /// <summary>暴露给客户端的模型名称</summary>
    public string ModelName { get; set; } = "cdut-ai";
}
