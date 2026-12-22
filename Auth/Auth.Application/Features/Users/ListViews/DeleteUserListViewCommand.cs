using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.ListViews;

/// <summary>
/// Deletes a view: the caller's own, or, for whoever manages users
/// (<paramref name="MayDeleteShared"/>), a shared one. Without that a shared view whose owner is
/// gone would stay in everybody's list for good.
/// </summary>
public sealed record DeleteUserListViewCommand(Guid ViewId, Guid UserId, bool MayDeleteShared)
    : IRequest<ErrorOr<Deleted>>;

/// <summary>Handles <see cref="DeleteUserListViewCommand"/>.</summary>
public sealed class DeleteUserListViewCommandHandler : IRequestHandler<DeleteUserListViewCommand, ErrorOr<Deleted>>
{
    private readonly IUserListViewRepository _views;

    public DeleteUserListViewCommandHandler(IUserListViewRepository views)
    {
        _views = views;
    }

    public async Task<ErrorOr<Deleted>> Handle(DeleteUserListViewCommand request, CancellationToken cancellationToken) =>
        await _views.DeleteAsync(request.ViewId, request.UserId, request.MayDeleteShared, cancellationToken)
            ? Result.Deleted
            : UserListViewErrors.NotFound;
}
