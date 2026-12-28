using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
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
    private readonly GroupRepository _groups;
    private readonly ConnectionManager _connections;
    private readonly SessionSyncService _sync;

    public MessagesController(MessageService messages, GroupRepository groups,
        ConnectionManager connections, SessionSyncService sync)
    {
        _messages = messages;
        _groups = groups;
        _connections = connections;
        _sync = sync;
    }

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

    /// <summary>
    /// Удалить сообщение (правый клик в клиенте): автор сообщения или администратор.
    /// Мягкое удаление; всем участникам группы рассылается message_deleted,
    /// счётчики непрочитанных пересчитываются.
    /// </summary>
    [HttpDelete("{messageId:long}")]
    public async Task<IActionResult> Delete(long groupId, long messageId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var error = await _messages.DeleteAsync(userId, groupId, messageId, User.IsAdmin(), ct);
        if (error is not null)
        {
            return error switch
            {
                ErrorKeys.MessageNotFound => ApiResults.NotFound(error),
                ErrorKeys.NotGroupMember => ApiResults.Forbidden(error),
                _ => ApiResults.Forbidden(error)
            };
        }

        // Убрать сообщение у всех сессий участников и пересчитать непрочитанные
        // (удалённое непрочитанное сообщение больше не считается).
        var payload = JsonDefaults.Serialize(new { type = WsMessageTypes.MessageDeleted, messageId, groupId });
        await _connections.BroadcastToGroupAsync(groupId, payload, ct);

        var memberIds = await _groups.GetMemberIdsAsync(groupId, ct);
        foreach (var memberId in memberIds.Distinct())
            await _sync.NotifyUnreadForGroupAsync(memberId, groupId, ct);

        return NoContent();
    }

    /// <summary>
    /// Изменить текст собственного сообщения. После сохранения участникам группы
    /// рассылается message_edited с новым текстом и временем редактирования.
    /// </summary>
    [HttpPut("{messageId:long}")]
    public async Task<IActionResult> Edit(long groupId, long messageId, [FromBody] EditMessageRequest request, CancellationToken ct)
    {
        var (message, error) = await _messages.EditTextAsync(User.GetUserId(), groupId, messageId, request.Text, ct);
        if (error is not null)
        {
            return error switch
            {
                ErrorKeys.MessageNotFound or ErrorKeys.GroupNotFound => ApiResults.NotFound(error),
                ErrorKeys.NotGroupMember or ErrorKeys.Forbidden => ApiResults.Forbidden(error),
                _ => ApiResults.BadRequest(error)
            };
        }

        var payload = JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.MessageEdited,
            groupId,
            messageId,
            text = message!.Text,
            editedAt = message.EditedAt
        });
        await _connections.BroadcastToGroupAsync(groupId, payload, ct);

        return Ok(message);
    }
}
