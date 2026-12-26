using LantoChat.Shared;

namespace LantoChat.Server.Api;

/// <summary>
/// Глобальная обработка необработанных исключений: клиент всегда получает JSON
/// {"error": "server.internal_error"}, а подробности пишутся в лог.
/// </summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Клиент отключился — это штатная ситуация, ответ писать некуда.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Необработанная ошибка при обработке {Method} {Path}", context.Request.Method, context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync(JsonDefaults.Serialize(new ApiErrorResponse { Error = ErrorKeys.InternalError }));
            }
        }
    }
}
