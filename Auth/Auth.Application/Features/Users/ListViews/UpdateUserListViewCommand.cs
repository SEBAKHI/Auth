using Auth.Application.DTOs;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.ListViews;

/// <summary>Replaces everything a view holds. For its owner only, shared or not.</summary>
public sealed record UpdateUserListViewCommand(
    Guid ViewId, Guid OwnerId, string Name, string Query, string Layout, bool IsShared)
    : IRequest<ErrorOr<UserListViewDto>>, IUserListViewFields;

/// <summary>Validates <see cref="UpdateUserListViewCommand"/>.</summary>
public sealed class UpdateUserListViewCommandValidator : UserListViewFieldsValidator<UpdateUserListViewCommand>;

/// <summary>Handles <see cref="UpdateUserListViewCommand"/>.</summary>
public sealed class UpdateUserListViewCommandHandler
    : IRequestHandler<UpdateUserListViewCommand, ErrorOr<UserListViewDto>>
{
    private readonly IUserListViewRepository _views;
    private readonly TimeProvider _time;

    public UpdateUserListViewCommandHandler(IUserListViewRepository views, TimeProvider time)
    {
        _views = views;
        _time = time;
    }

    public async Task<ErrorOr<UserListViewDto>> Handle(
        UpdateUserListViewCommand request, CancellationToken cancellationToken)
    {
        var view = await _views.GetByIdAsync(request.ViewId, cancellationToken);
        if (view is null)
        {
            return UserListViewErrors.NotFound;
        }

        var changed = view.Change(
            request.OwnerId, request.Name, request.Query, request.Layout, request.IsShared,
            _time.GetUtcNow().UtcDateTime);
        if (changed.IsError)
        {
            return changed.Errors;
        }

        if (!await _views.TryUpdateAsync(view, cancellationToken))
        {
            return UserListViewErrors.NameTaken;
        }

        return UserListViewDto.For(request.OwnerId, view, ownerName: null);
    }
}
