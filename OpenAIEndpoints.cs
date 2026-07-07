namespace LlmApiServer;

public static class OpenAIEndpoints
{
    public static void MapOpenAIEndpoints(this WebApplication app)
    {
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            var handler = context.RequestServices.GetRequiredService<UnifiedHandler>();
            await handler.HandleOpenAiAsync(context);
        });
    }
}
