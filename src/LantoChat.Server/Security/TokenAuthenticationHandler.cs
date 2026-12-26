using System.Security.Claims;
using System.Text.Encodings.Web;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace LantoChat.Server.Security;

/// <summary>
/// Схема аутентификации "Bearer-токен": читает заголовок Authorization,
/// проверяет токен через TokenService и формирует ClaimsPrincipal (id, имя, роль).
/// </summary>
public sealed class TokenAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    /// <summary>Имя схемы аутентификации.</summary>
    public const string SchemeName = "LantoToken";

    private readonly TokenService _tokens;

    public TokenAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        TokenService tokens)
        : base(options, logger, encoder)
    {
        _tokens = tokens;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var values))
            return AuthenticateResult.NoResult();

        var header = values.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var token = header["Bearer ".Length..].Trim();
        var user = await _tokens.ValidateAsync(token, Context.RequestAborted);
        if (user is null)
            return AuthenticateResult.Fail("Invalid or expired token");

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role)
        };
        var identity = new ClaimsIdentity(claims, SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return AuthenticateResult.Success(ticket);
    }

    /// <summary>Ответ 401 в едином формате ошибок API (код + ключ локализации).</summary>
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.ContentType = "application/json; charset=utf-8";
        await Response.WriteAsync(JsonDefaults.Serialize(new ApiErrorResponse { Error = ErrorKeys.Unauthorized }), Context.RequestAborted);
    }

    /// <summary>Ответ 403 в едином формате ошибок API.</summary>
    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.ContentType = "application/json; charset=utf-8";
        await Response.WriteAsync(JsonDefaults.Serialize(new ApiErrorResponse { Error = ErrorKeys.Forbidden }), Context.RequestAborted);
    }
}
