using Asp.Versioning;
using Auth_API.Authorization;
using Auth_API.Common;
using Auth_API.Common.Filters;
using Auth_API.Modules.AuditLogManagement.Contracts;
using Auth.Application.Features.AuditLogs.ExportAuditLogs;
using Auth.Application.Features.AuditLogs.GetAuditLogById;
using Auth.Application.Features.AuditLogs.GetAuditLogs;
using Auth.Application.Features.AuditLogs.GetAuditLogsByEntity;
using Auth.Application.Features.AuditLogs.GetAuditLogsByUser;
using Auth.Application.DTOs;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Auth_API.Modules.AuditLogManagement.Controllers;

/// <summary>
/// Controller for audit log query and export operations.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/audit-logs")]
[Authorize]
public class AuditLogsController : ApiController
{
    private readonly ISender _sender;

    public AuditLogsController(ISender sender)
    {
        _sender = sender;
    }

    /// <summary>
    /// Get a paginated list of audit logs with optional filtering.
    /// </summary>
    [HttpGet]
    [RequirePermission(PermissionCodes.AuditLogs.Read)]
    [ProducesResponseType(typeof(PagedAuditLogsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAuditLogs(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] Guid? participantId = null,
        [FromQuery] AuditParticipantRole? participantRole = null,
        [FromQuery] Guid? applicationId = null,
        [FromQuery] string? action = null,
        [FromQuery] string? actionType = null,
        [FromQuery] bool? isSuccess = null,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        // `actionType` and `isSuccess` are back, and this time they reach the
        // WHERE clause. They were removed when the columns did not exist, because
        // a filter that silently does nothing is worse than no filter: a reader
        // asking for failures got every row and read it as "no failures".
        //
        // `participantRole` is nullable rather than defaulted for the same
        // family of reason. Bound as a non-nullable enum it could not tell "the
        // caller said nothing" from "the caller said the widest option", and the
        // validator's pairing rule would have nothing to test.
        var query = new GetAuditLogsQuery(
            pageNumber, pageSize, participantId, participantRole, applicationId,
            action, actionType, isSuccess, fromDate, toDate, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            logs => Ok(logs),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get an audit log entry by ID.
    /// </summary>
    [HttpGet("{id:guid}")]
    [RequirePermission(PermissionCodes.AuditLogs.Read)]
    [ProducesResponseType(typeof(AuditLogDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAuditLog(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetAuditLogByIdQuery(id);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            log => Ok(log),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get audit logs for a specific user.
    /// </summary>
    [HttpGet("users/{userId:guid}")]
    [RequirePermission(PermissionCodes.AuditLogs.Read)]
    [ProducesResponseType(typeof(PagedAuditLogsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAuditLogsByUser(
        Guid userId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetAuditLogsByUserQuery(
            userId, pageNumber, pageSize, fromDate, toDate, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            logs => Ok(logs),
            errors => Problem(errors));
    }

    /// <summary>
    /// Get audit logs for a specific entity.
    /// </summary>
    [HttpGet("entities/{entityType}/{entityId:guid}")]
    [RequirePermission(PermissionCodes.AuditLogs.Read)]
    [ProducesResponseType(typeof(IReadOnlyList<AuditLogDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAuditLogsByEntity(
        string entityType,
        Guid entityId,
        [FromQuery] string? sortBy = null,
        [FromQuery] SortDirection sortDirection = SortDirection.Asc,
        CancellationToken cancellationToken = default)
    {
        var query = new GetAuditLogsByEntityQuery(entityType, entityId, sortBy, sortDirection);
        var result = await _sender.Send(query, cancellationToken);

        return result.Match(
            logs => Ok(logs),
            errors => Problem(errors));
    }

    /// <summary>
    /// Export audit logs to a file (CSV or JSON).
    /// </summary>
    [HttpPost("export")]
    [StopsWithItsCaller("It only reads, and the read is long")]
    [RequirePermission(PermissionCodes.AuditLogs.Export)]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ExportAuditLogs([FromBody] ExportAuditLogsRequest request, CancellationToken cancellationToken)
    {
        var userId = GetCurrentUserId();
        var command = new ExportAuditLogsCommand(
            request.Format,
            request.ParticipantId,
            request.ParticipantRole,
            request.ApplicationId,
            request.Action,
            request.ActionType,
            request.IsSuccess,
            request.FromDate,
            request.ToDate,
            request.MaxRecords,
            request.SortBy,
            request.SortDirection)
        {
            RequestedBy = userId
        };

        var result = await _sender.Send(command, cancellationToken);

        return result.Match<IActionResult>(
            export => File(export.Content, export.ContentType, export.FileName),
            errors => Problem(errors));
    }

}
