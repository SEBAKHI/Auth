using Auth.Application.DTOs;
using Auth.Domain.Entities;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.ListViews;

/// <summary>Saves the Users page's filters, sort order and columns under a name.</summary>
public sealed record CreateUserListViewCommand(Guid OwnerId, string Name, string Query, string Layout, bool IsShared)
    : IRequest<ErrorOr<UserListViewDto>>, IUserListViewFields;

/// <summary>Validates <see cref="CreateUserListViewCommand"/>.</summary>
public sealed class CreateUserListViewCommandValidator : UserListViewFieldsValidator<CreateUserListViewCommand>;

/// <summary>Handles <see cref="CreateUserListViewCommand"/>.</summary>
public sealed class CreateUserListViewCommandHandler
    : IRequestHandler<CreateUserListViewCommand, ErrorOr<UserListViewDto>>
{
    private readonly IUserListViewRepository _views;
    private readonly TimeProvider _time;

    public CreateUserListViewCommandHandler(IUserListViewRepository views, TimeProvider time)
    {
        _views = views;
        _time = time;
    }

    public async Task<ErrorOr<UserListViewDto>> Handle(
        CreateUserListViewCommand request, CancellationToken cancellationToken)
    {
        var view = UserListView.Create(
            request.OwnerId, request.Name, request.Query, request.Layout, request.IsShared,
            _time.GetUtcNow().UtcDateTime);
        if (view.IsError)
        {
            return view.Errors;
        }

        if (await _views.CountOwnedByAsync(request.OwnerId, cancellationToken) >= UserListView.MaxPerOwner)
        {
            return UserListViewErrors.TooMany;
        }

        if (!await _views.TryCreateAsync(view.Value, cancellationToken))
        {
            return UserListViewErrors.NameTaken;
        }

        // The page shows an owner's name on other people's views only.
        return UserListViewDto.For(request.OwnerId, view.Value, ownerName: null);
    }
}
