using Auth.Application.Common;
using Auth.Application.DTOs;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.ListViews;

/// <summary>The saved views <paramref name="ReaderId"/> can open: their own, and every shared one.</summary>
public sealed record GetUserListViewsQuery(Guid ReaderId) : IRequest<ErrorOr<IReadOnlyList<UserListViewDto>>>;

/// <summary>Handles <see cref="GetUserListViewsQuery"/>.</summary>
public sealed class GetUserListViewsQueryHandler
    : IRequestHandler<GetUserListViewsQuery, ErrorOr<IReadOnlyList<UserListViewDto>>>
{
    private readonly IUserListViewRepository _views;
    private readonly IUserRepository _users;

    public GetUserListViewsQueryHandler(IUserListViewRepository views, IUserRepository users)
    {
        _views = views;
        _users = users;
    }

    public async Task<ErrorOr<IReadOnlyList<UserListViewDto>>> Handle(
        GetUserListViewsQuery request, CancellationToken cancellationToken)
    {
        var views = await _views.GetVisibleToAsync(request.ReaderId, cancellationToken);

        // Not the reader's own: the page names who saved the others. A deleted account is absent
        // from the names, and its shared views stay without one.
        var names = await NameLookupHelper.UserNamesAsync(
            _users,
            views.Select(view => view.OwnerId).Where(owner => owner != request.ReaderId),
            cancellationToken);

        return views
            .Select(view => UserListViewDto.For(
                request.ReaderId,
                view,
                view.OwnerId is { } owner ? names.GetValueOrDefault(owner) : null))
            .ToList();
    }
}
