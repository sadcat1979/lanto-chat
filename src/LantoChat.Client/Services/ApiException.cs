namespace LantoChat.Client.Services;

/// <summary>Ошибка обращения к REST API сервера: ключ локализации и HTTP-статус.</summary>
public sealed class ApiException : Exception
{
    public ApiException(string errorKey, int statusCode, string? message = null)
        : base(message ?? errorKey)
    {
        ErrorKey = errorKey;
        StatusCode = statusCode;
    }

    /// <summary>Ключ ошибки из ErrorKeys (например, "auth.invalid_credentials").</summary>
    public string ErrorKey { get; }

    /// <summary>HTTP-статус ответа.</summary>
    public int StatusCode { get; }

    /// <summary>Текст ошибки на языке интерфейса.</summary>
    public string LocalizedMessage => Services.LocalizationService.Instance.Error(ErrorKey);
}
