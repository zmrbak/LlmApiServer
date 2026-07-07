namespace LlmApiServer;

public static class AnthropicEndpoints
{
    public static void MapAnthropicEndpoints(this WebApplication app)
    {
        app.MapPost("/v1/messages", async (HttpContext context) =>
        {
            var handler = context.RequestServices.GetRequiredService<UnifiedHandler>();
            await handler.HandleAnthropicAsync(context);
        });
    }
}
