using Ylm.Core;
using Ylm.Contracts.Localization;

namespace Ylm.Server.Infrastructure;

public sealed record ApiError(string Code, string Message, object? Details = null);

public sealed class ApiException(int status, string code, string message, object? details = null) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public object? Details { get; } = details;

    /// <param name="what">Bereits übersetzt, z. B. <c>L.T("Key")</c>.</param>
    public static ApiException NotFound(string? what = null) => new(404, "not_found", L.F($"{what ?? L.T("Eintrag")} nicht gefunden."));
    public static ApiException BadRequest(string code, string message, object? details = null) => new(400, code, message, details);
    public static ApiException Conflict(string code, string message) => new(409, code, message);
    public static ApiException Forbidden(string? message = null) => new(403, "forbidden", message ?? L.T("Keine Berechtigung für diese Aktion."));
}

public sealed class ApiExceptionMiddleware(RequestDelegate next, ILogger<ApiExceptionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (ApiException ex) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = ex.Status;
            await context.Response.WriteAsJsonAsync(new ApiError(ex.Code, ex.Message, ex.Details));
        }
        catch (DomainException ex) when (!context.Response.HasStarted)
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsJsonAsync(new ApiError(ex.Code, ex.Message));
        }
        catch (Graph.GraphException ex) when (!context.Response.HasStarted)
        {
            logger.LogWarning(ex, "Graph call failed");
            context.Response.StatusCode = 502;
            await context.Response.WriteAsJsonAsync(new ApiError("graph_error", ex.Message, new { ex.StatusCode, ex.GraphCode }));
        }
        catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested
                                   && context.Request.Path.StartsWithSegments("/api"))
        {
            // Unexpected errors: a readable JSON answer instead of an empty 500 ("Fehler 500" in the browser).
            logger.LogError(ex, "Unerwarteter Fehler bei {Method} {Path}", context.Request.Method, context.Request.Path);
            context.Response.StatusCode = 500;
            await context.Response.WriteAsJsonAsync(new ApiError("internal_error",
                L.F($"Unerwarteter Fehler auf dem Server ({ex.GetType().Name}). Details stehen im Server-Protokoll (docker compose logs server).")));
        }
    }
}
