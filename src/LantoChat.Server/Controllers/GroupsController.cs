using LantoChat.Server.Api;
using LantoChat.Server.Services;
using LantoChat.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LantoChat.Server.Controllers;

/// <summary>Группы: список, создание, переименование, удаление, участники, вступление/выход.</summary>
[ApiController]
[Route("api/groups")]
[Authorize]
public sealed class GroupsController : ControllerBase
{
    private readonly GroupService _groups;

    public GroupsController(GroupService groups) => _groups = groups;

    /// <summary>Группы текущего пользователя. Системная группа всегда первая.</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var groups = await _groups.ListForUserAsync(User.GetUserId(), ct);
        return Ok(groups);
    }

    /// <summary>Создать группу.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateGroupRequest request, CancellationToken ct)
    {
        var (group, error) = await _groups.CreateAsync(request.Name, User.GetUserId(), ct);
        if (error is not null) return ApiResults.BadRequest(error);
        return CreatedAtAction(nameof(List), new { id = group!.Id }, group);
    }

    /// <summary>Переименовать группу (системную — нельзя).</summary>
    [HttpPut("{id:long}")]
    public async Task<IActionResult> Rename(long id, [FromBody] RenameGroupRequest request, CancellationToken ct)
    {
        var error = await _groups.RenameAsync(id, request.Name, ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Удалить группу (системную — нельзя).</summary>
    [HttpDelete("{id:long}")]
    public async Task<IActionResult> Delete(long id, CancellationToken ct)
    {
        var error = await _groups.DeleteAsync(id, User.GetUserId(), User.IsAdmin(), ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Вступить в группу.</summary>
    [HttpPost("{id:long}/join")]
    public async Task<IActionResult> Join(long id, CancellationToken ct)
    {
        var error = await _groups.JoinAsync(id, User.GetUserId(), ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Покинуть группу (системную — нельзя).</summary>
    [HttpPost("{id:long}/leave")]
    public async Task<IActionResult> Leave(long id, CancellationToken ct)
    {
        var error = await _groups.LeaveAsync(id, User.GetUserId(), ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Участники группы.</summary>
    [HttpGet("{id:long}/members")]
    public async Task<IActionResult> Members(long id, CancellationToken ct)
    {
        var (members, error) = await _groups.GetMembersAsync(id, ct);
        return error is null ? Ok(members) : MapError(error);
    }

    /// <summary>Добавить участника в группу.</summary>
    [HttpPost("{id:long}/members")]
    public async Task<IActionResult> AddMember(long id, [FromBody] AddMemberRequest request, CancellationToken ct)
    {
        var error = await _groups.AddMemberAsync(id, request.UserId, ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Исключить участника из группы.</summary>
    [HttpDelete("{id:long}/members/{userId:long}")]
    public async Task<IActionResult> RemoveMember(long id, long userId, CancellationToken ct)
    {
        var error = await _groups.RemoveMemberAsync(id, userId, ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Открыть приватный чат с пользователем (создаётся один раз, история сохраняется).</summary>
    [HttpPost("private/{userId:long}")]
    public async Task<IActionResult> OpenPrivate(long userId, CancellationToken ct)
    {
        var (group, error) = await _groups.OpenPrivateAsync(User.GetUserId(), userId, ct);
        if (error is not null) return MapError(error);
        return Ok(group);
    }

    /// <summary>Закрыть приватный чат в списке текущего пользователя (без удаления истории).</summary>
    [HttpDelete("private/{groupId:long}")]
    public async Task<IActionResult> ClosePrivate(long groupId, CancellationToken ct)
    {
        var error = await _groups.ClosePrivateAsync(User.GetUserId(), groupId, ct);
        return error is null ? NoContent() : MapError(error);
    }

    /// <summary>Сопоставление ключа ошибки с HTTP-статусом.</summary>
    private IActionResult MapError(string error) => error switch
    {
        ErrorKeys.GroupNotFound => ApiResults.NotFound(error),
        ErrorKeys.UserNotFound => ApiResults.NotFound(error),
        ErrorKeys.Forbidden => ApiResults.Forbidden(error),
        ErrorKeys.GroupCannotLeaveSystem => ApiResults.BadRequest(error),
        ErrorKeys.GroupCannotDeleteSystem => ApiResults.BadRequest(error),
        ErrorKeys.GroupCannotRenameSystem => ApiResults.BadRequest(error),
        _ => ApiResults.BadRequest(error)
    };
}
