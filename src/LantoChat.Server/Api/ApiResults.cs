using System.Security.Claims;
using LantoChat.Shared;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Api;

/// <summary>Единые ответы об ошибках API: {"error": "ключ", "details": ...}.</summary>
public static class ApiResults
{
    /// <summary>Ошибка с произвольным HTTP-статусом.</summary>
    public static IActionResult Error(string key, int statusCode, object? details = null) =>
        new ObjectResult(new ApiErrorResponse { Error = key, Details = details }) { StatusCode = statusCode };

    public static IActionResult BadRequest(string key, object? details = null) => Error(key, StatusCodes.Status400BadRequest, details);
    public static IActionResult Unauthorized(string key) => Error(key, StatusCodes.Status401Unauthorized);
    public static IActionResult Forbidden(string key) => Error(key, StatusCodes.Status403Forbidden);
    public static IActionResult NotFound(string key) => Error(key, StatusCodes.Status404NotFound);
    public static IActionResult Conflict(string key) => Error(key, StatusCodes.Status409Conflict);
}

/// <summary>Расширения для получения данных текущего пользователя из ClaimsPrincipal.</summary>
public static class ClaimsExtensions
{
    /// <summary>Идентификатор текущего пользователя.</summary>
    public static long GetUserId(this ClaimsPrincipal principal)
    {
        var raw = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        return long.TryParse(raw, out var id) ? id : 0;
    }

    /// <summary>Логин текущего пользователя.</summary>
    public static string GetUsername(this ClaimsPrincipal principal) =>
        principal.FindFirstValue(ClaimTypes.Name) ?? "";

    /// <summary>Является ли текущий пользователь администратором.</summary>
    public static bool IsAdmin(this ClaimsPrincipal principal) =>
        principal.IsInRole("admin");

    /// <summary>Извлечь Bearer-токен из заголовка Authorization.</summary>
    public static string? GetBearerToken(this HttpRequest request)
    {
        if (!request.Headers.TryGetValue("Authorization", out var values)) return null;
        var header = values.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        return header["Bearer ".Length..].Trim();
    }
}
