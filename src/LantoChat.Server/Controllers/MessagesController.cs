using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>История сообщений группы (REST). Отправка сообщений идёт через WebSocket.</summary>
[ApiController]
[Route("api/groups/{groupId:long}/messages")]
[Authorize]
public sealed class MessagesController : ControllerBase
{
    private readonly MessageService _messages;

    public MessagesController(MessageService messages) => _messages = messages;

    /// <summary>
    /// История сообщений группы. Параметры: beforeId — брать сообщения старше указанного id,
    /// limit — количество (по умолчанию 50, максимум 100). Возвращает сообщения в хронологическом порядке.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> History(long groupId, [FromQuery] long? beforeId, [FromQuery] int? limit, CancellationToken ct)
    {
        var (response, error) = await _messages.GetHistoryAsync(groupId, User.GetUserId(), beforeId, limit ?? 50, ct);
        if (error is null) return Ok(response);

        return error switch
        {
            ErrorKeys.GroupNotFound => ApiResults.NotFound(error),
            ErrorKeys.NotGroupMember => ApiResults.Forbidden(error),
            _ => ApiResults.BadRequest(error)
        };
    }
}
